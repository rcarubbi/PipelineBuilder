using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Infrastructure.Persistence;

namespace PipelineBuilder.Infrastructure.JobHandlers;

/// <summary>Polls saved file triggers; registrations are naturally added or removed with saved definitions.</summary>
public sealed partial class FileTriggerWorker(IServiceScopeFactory scopeFactory, ServerPaths paths,
    ILogger<FileTriggerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await Poll(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { Log.PollFailed(logger, exception); }
        }
    }

    private async Task Poll(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
        var repository = scope.ServiceProvider.GetRequiredService<IPipelineRepository>();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        var active = new HashSet<(Guid PipelineId, string TriggerId)>();
        foreach (var pipeline in await queries.GetAllPipelines(ct))
        {
            foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<FileTriggerRecord>())
            {
                active.Add((pipeline.Id, trigger.Id));
                string fullPath;
                try { fullPath = paths.WatchInput(trigger.Path); }
                catch (PipelineDataException exception)
                {
                    Log.InvalidPath(logger, pipeline.Id, trigger.Id, exception.Message);
                    continue;
                }
                var fingerprint = Fingerprint(fullPath);
                var observation = await db.FileTriggerObservations.FindAsync([pipeline.Id, trigger.Id], ct);
                if (observation is null)
                {
                    db.FileTriggerObservations.Add(new FileTriggerObservationEntity
                    {
                        PipelineId = pipeline.Id, TriggerId = trigger.Id, Path = fullPath,
                        Change = trigger.Change, Fingerprint = fingerprint
                    });
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                if (!string.Equals(observation.Path, fullPath, StringComparison.Ordinal) || observation.Change != trigger.Change)
                {
                    observation.Path = fullPath;
                    observation.Change = trigger.Change;
                    observation.Fingerprint = fingerprint;
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                var changed = trigger.Change == "added"
                    ? observation.Fingerprint is null && fingerprint is not null
                    : observation.Fingerprint is not null && fingerprint is not null && observation.Fingerprint != fingerprint;
                if (!changed) { observation.Fingerprint = fingerprint; await db.SaveChangesAsync(ct); continue; }
                await QueueChange(pipeline, trigger, observation, fingerprint!, repository, db, ct);
            }
        }
        var stale = (await db.FileTriggerObservations.ToArrayAsync(ct))
            .Where(row => !active.Contains((row.PipelineId, row.TriggerId))).ToArray();
        db.FileTriggerObservations.RemoveRange(stale);
        if (stale.Length > 0) await db.SaveChangesAsync(ct);
    }

    private async Task QueueChange(SavedPipelineRecord pipeline, FileTriggerRecord trigger,
        FileTriggerObservationEntity observation, string fingerprint, IPipelineRepository repository,
        PipelineDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = $"file-trigger|{pipeline.Id:D}|{trigger.Id}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        await db.Entry(observation).ReloadAsync(ct);
        if (observation.Path != paths.WatchInput(trigger.Path) || observation.Change != trigger.Change)
            return;
        var stillChanged = trigger.Change == "added"
            ? observation.Fingerprint is null && fingerprint is not null
            : observation.Fingerprint is not null && observation.Fingerprint != fingerprint;
        if (!stillChanged) return;

        var version = observation.Sequence + 1;
        var eventIdentity = $"{version}:{fingerprint}";
        foreach (var environment in trigger.Environments)
        {
            var snapshot = RunSnapshotFactory.Create(pipeline, environment, RunTriggers.FileChanged(trigger.Id, eventIdentity));
            if (snapshot.IsError)
            {
                Log.EnqueueFailed(logger, pipeline.Id, trigger.Id, environment,
                    string.Join(" ", snapshot.Errors.Select(error => error.Description)));
                return;
            }
            var enqueued = await repository.Enqueue(pipeline.Id, pipeline.Revision,
                snapshot.Value with { TriggeredBy = $"File {trigger.Change}: {trigger.Path}" }, ct);
            if (enqueued.IsError)
            {
                Log.EnqueueFailed(logger, pipeline.Id, trigger.Id, environment,
                    string.Join(" ", enqueued.Errors.Select(error => error.Description)));
                return;
            }
        }

        observation.Fingerprint = fingerprint;
        observation.Sequence = version;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static string? Fingerprint(string path)
    {
        if (!File.Exists(path)) return null;
        var file = new FileInfo(path);
        return $"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{file.CreationTimeUtc.Ticks}";
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "File trigger polling failed.")]
        public static partial void PollFailed(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = "File trigger {TriggerId} on pipeline {PipelineId} has an invalid watched path: {Reason}")]
        public static partial void InvalidPath(ILogger logger, Guid pipelineId, string triggerId, string reason);

        [LoggerMessage(Level = LogLevel.Error, Message = "File trigger {TriggerId} on pipeline {PipelineId} could not queue for {Environment}: {Reason}")]
        public static partial void EnqueueFailed(ILogger logger, Guid pipelineId, string triggerId, string environment, string reason);
    }
}
