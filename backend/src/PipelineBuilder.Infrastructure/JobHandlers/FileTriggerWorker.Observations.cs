using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Persistence;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed partial class FileTriggerWorker
{
    private async Task<Watch[]> Reconcile(Watch[] previous, CancellationToken ct)
    {
        try { return await RefreshWatches(ct); }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            Log.ObservationFailed(logger, exception);
            return previous;
        }
    }

    private async Task<Watch[]> RefreshWatches(CancellationToken ct)
    {
        var watches = new List<Watch>();
        await using var scope = scopeFactory.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
        var admission = scope.ServiceProvider.GetRequiredService<RunAdmission>();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        var active = new HashSet<(Guid PipelineId, string TriggerId)>();
        foreach (var pipeline in await queries.GetAllPipelines(ct))
        {
            foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<FileTriggerRecord>())
            {
                active.Add((pipeline.Id, trigger.Id));
                if (ResolveWatchPath(pipeline, trigger) is not { } fullPath) continue;
                var watch = new Watch(pipeline, trigger, fullPath);
                watches.Add(watch);
                await RefreshObservation(watch, admission, db, ct);
            }
        }
        var stale = (await db.FileTriggerObservations.ToArrayAsync(ct))
            .Where(row => !active.Contains((row.PipelineId, row.TriggerId))).ToArray();
        db.FileTriggerObservations.RemoveRange(stale);
        if (stale.Length > 0) await db.SaveChangesAsync(ct);
        return watches.ToArray();
    }

    private async Task ObserveChanges(Watch[] watches, HashSet<string> changedPaths, CancellationToken ct)
    {
        try
        {
            var affected = watches.Where(watch => IsAffected(watch.FullPath, changedPaths)).ToArray();
            if (affected.Length == 0) return;

            await using var scope = scopeFactory.CreateAsyncScope();
            var admission = scope.ServiceProvider.GetRequiredService<RunAdmission>();
            var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
            foreach (var watch in affected)
            {
                if (!PathComparer.Equals(ResolveWatchPath(watch.Pipeline, watch.Trigger), watch.FullPath)) continue;
                var observation = await FindObservation(watch, db, ct);
                if (observation is not null && MatchesRegistration(observation, watch))
                    await Observe(watch, observation, Fingerprint(watch.FullPath), admission, db, ct);
            }
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            Log.ObservationFailed(logger, exception);
        }
    }

    private static bool IsAffected(string fullPath, HashSet<string> changedPaths) =>
        changedPaths.Contains(fullPath) || changedPaths.Any(path =>
            fullPath.StartsWith(Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar, PathComparison));

    private string? ResolveWatchPath(SavedPipelineRecord pipeline, FileTriggerRecord trigger)
    {
        try { return paths.WatchInput(trigger.Path); }
        catch (PipelineDataException exception)
        {
            Log.InvalidPath(logger, pipeline.Id, trigger.Id, exception.Message);
            return null;
        }
    }

    private async Task RefreshObservation(Watch watch, RunAdmission admission, PipelineDbContext db, CancellationToken ct)
    {
        var (pipeline, trigger, fullPath) = watch;
        var fingerprint = Fingerprint(fullPath);
        var observation = await FindObservation(watch, db, ct);
        if (observation is null)
        {
            db.FileTriggerObservations.Add(new FileTriggerObservationEntity
            {
                PipelineId = pipeline.Id, TriggerId = trigger.Id, Path = fullPath,
                Change = trigger.Change, Fingerprint = fingerprint
            });
        }
        else if (!MatchesRegistration(observation, watch))
        {
            observation.Path = fullPath;
            observation.Change = trigger.Change;
            observation.Fingerprint = fingerprint;
        }
        else
        {
            await Observe(watch, observation, fingerprint, admission, db, ct);
            return;
        }

        await db.SaveChangesAsync(ct);
    }

    private static ValueTask<FileTriggerObservationEntity?> FindObservation(Watch watch, PipelineDbContext db, CancellationToken ct) =>
        db.FileTriggerObservations.FindAsync([watch.Pipeline.Id, watch.Trigger.Id], ct);

    private async Task Observe(Watch watch, FileTriggerObservationEntity observation, string? fingerprint,
        RunAdmission admission, PipelineDbContext db, CancellationToken ct)
    {
        if (fingerprint is not null && IsTriggerChange(watch.Trigger.Change, observation.Fingerprint, fingerprint))
        {
            await QueueChange(watch, observation, fingerprint, admission, db, ct);
            return;
        }

        if (observation.Fingerprint == fingerprint) return;
        observation.Fingerprint = fingerprint;
        await db.SaveChangesAsync(ct);
    }

    private static bool MatchesRegistration(FileTriggerObservationEntity observation, Watch watch) =>
        PathComparer.Equals(observation.Path, watch.FullPath) && observation.Change == watch.Trigger.Change;

    private static bool IsTriggerChange(string change, string? previous, string current) =>
        change == FileChangeTypes.Added ? previous is null : previous is not null && previous != current;

    private async Task QueueChange(Watch watch, FileTriggerObservationEntity observation, string fingerprint, RunAdmission admission,
        PipelineDbContext db, CancellationToken ct)
    {
        var (pipeline, trigger, _) = watch;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = $"file-trigger|{pipeline.Id:D}|{trigger.Id}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        var entry = db.Entry(observation);
        await entry.ReloadAsync(ct);
        if (entry.State == EntityState.Detached || !MatchesRegistration(observation, watch)) return;
        if (!IsTriggerChange(trigger.Change, observation.Fingerprint, fingerprint)) return;

        var version = observation.Sequence + 1;
        var eventIdentity = $"{version}:{fingerprint}";
        foreach (var environment in trigger.Environments)
        {
            var enqueued = await admission.QueueFileChange(pipeline, environment, trigger, eventIdentity, ct);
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
}
