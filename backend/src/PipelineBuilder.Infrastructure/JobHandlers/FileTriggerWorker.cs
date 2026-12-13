using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Infrastructure.Files;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed partial class FileTriggerWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopeFactory;
    private readonly ServerPaths paths;
    private readonly ILogger<FileTriggerWorker> logger;

    public FileTriggerWorker(IServiceScopeFactory scopeFactory, ServerPaths paths, ILogger<FileTriggerWorker> logger)
    {
        this.scopeFactory = scopeFactory;
        this.paths = paths;
        this.logger = logger;
    }

    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan EventBatchDelay = TimeSpan.FromMilliseconds(250);
    private const int EventBufferSize = 256;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private sealed record Watch(SavedPipelineRecord Pipeline, FileTriggerRecord Trigger, string Environment, string FullPath);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var eventsDropped = 0;
        var changes = Channel.CreateBounded<string?>(new BoundedChannelOptions(EventBufferSize)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite
        }, _ => Interlocked.Exchange(ref eventsDropped, 1));
        FileSystemWatcher? watcher = null;
        Watch[] watches = [];
        try
        {
            watcher = TryWatchInputRoot(changes.Writer);
            watches = await Reconcile(watches, stoppingToken);
            var tick = Task.Delay(ReconcileInterval, stoppingToken);
            var ready = changes.Reader.WaitToReadAsync(stoppingToken).AsTask();
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.WhenAny(tick, ready);
                var changedPaths = new HashSet<string>(PathComparer);
                var watcherFailed = false;
                if (ready.IsCompleted && await ready)
                {
                    await Task.Delay(EventBatchDelay, stoppingToken);
                    for (var count = 0; count < EventBufferSize && changes.Reader.TryRead(out var path); count++)
                    {
                        if (path is null) watcherFailed = true;
                        else changedPaths.Add(path);
                    }
                    ready = changes.Reader.WaitToReadAsync(stoppingToken).AsTask();
                }

                if (Interlocked.Exchange(ref eventsDropped, 0) != 0) watcherFailed = true;
                if (watcherFailed)
                {
                    watcher?.Dispose();
                    watcher = null;
                }

                if (tick.IsCompleted || watcherFailed)
                {
                    if (tick.IsCompleted)
                    {
                        await tick;
                        tick = Task.Delay(ReconcileInterval, stoppingToken);
                    }
                    watcher ??= TryWatchInputRoot(changes.Writer);
                    watches = await Reconcile(watches, stoppingToken);
                    continue;
                }

                await ObserveChanges(watches, changedPaths, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        finally
        {
            watcher?.Dispose();
        }
    }

    private FileSystemWatcher? TryWatchInputRoot(ChannelWriter<string?> changes)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(paths.InputRoot)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Created += (_, args) => changes.TryWrite(args.FullPath);
            watcher.Changed += (_, args) => changes.TryWrite(args.FullPath);
            watcher.Deleted += (_, args) => changes.TryWrite(args.FullPath);
            watcher.Renamed += (_, args) =>
            {
                changes.TryWrite(args.OldFullPath);
                changes.TryWrite(args.FullPath);
            };
            watcher.Error += (_, args) =>
            {
                changes.TryWrite(null);
                Log.WatcherFailed(logger, args.GetException());
            };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            watcher?.Dispose();
            Log.WatcherFailed(logger, exception);
            return null;
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "File trigger observation failed.")]
        public static partial void ObservationFailed(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = "File system watcher failed; file triggers will reconcile from disk.")]
        public static partial void WatcherFailed(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = "File trigger {TriggerId} on pipeline {PipelineId} has an invalid watched path: {Reason}")]
        public static partial void InvalidPath(ILogger logger, Guid pipelineId, string triggerId, string reason);

        [LoggerMessage(Level = LogLevel.Error, Message = "File trigger {TriggerId} on pipeline {PipelineId} could not queue for {Environment}: {Reason}")]
        public static partial void EnqueueFailed(ILogger logger, Guid pipelineId, string triggerId, string environment, string reason);
    }
}
