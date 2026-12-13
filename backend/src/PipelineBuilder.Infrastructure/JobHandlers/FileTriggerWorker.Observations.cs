using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Infrastructure.Files;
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
        var secrets = scope.ServiceProvider.GetRequiredService<IPipelineSecretRepository>();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        var active = new HashSet<(Guid PipelineId, string TriggerId, string Environment)>();
        foreach (var pipeline in await queries.GetAllPipelines(ct))
        {
            foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<FileTriggerRecord>())
            {
                foreach (var environment in trigger.Environments)
                {
                    active.Add((pipeline.Id, trigger.Id, environment));
                    var resolved = await ResolveWatch(pipeline, trigger, environment, secrets, ct);
                    if (resolved is null) continue;
                    var watch = new Watch(pipeline, resolved.Value.Trigger, environment, resolved.Value.FullPath);
                    watches.Add(watch);
                    await RefreshObservation(watch, admission, db, ct);
                }
            }
        }
        var stale = (await db.FileTriggerObservations.ToArrayAsync(ct))
            .Where(row => !active.Contains((row.PipelineId, row.TriggerId, row.Environment))).ToArray();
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

    private async Task<(FileTriggerRecord Trigger, string FullPath)?> ResolveWatch(
        SavedPipelineRecord pipeline, FileTriggerRecord trigger, string environment,
        IPipelineSecretRepository secrets, CancellationToken ct)
    {
        try
        {
            if (!pipeline.Document.Environments.TryGetValue(environment, out var variables))
                throw new PipelineDataException($"Environment '{environment}' is not configured.", trigger.Id);
            var declarations = (pipeline.Document.Definition.Variables ?? [])
                .Where(variable => !string.IsNullOrWhiteSpace(variable.Name))
                .GroupBy(variable => variable.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
            var resolver = new TextResolver(environment, variables, declarations);
            var path = resolver.Path(trigger.Path, trigger.PathExpression);
            var references = PipelineSecretReferences.InText(path, trigger.Id).ToArray();
            var secretValues = await secrets.GetValues(pipeline.Id, environment,
                references.Select(reference => reference.Name).Distinct(StringComparer.Ordinal).ToArray(), ct);
            path = PipelineSecretResolver.Resolve(path, secretValues, trigger.Id) ?? "";
            return (trigger with { Path = path, PathExpression = null }, paths.WatchInput(path));
        }
        catch (PipelineDataException exception)
        {
            Log.InvalidPath(logger, pipeline.Id, trigger.Id, exception.Message);
            return null;
        }
    }

    private async Task RefreshObservation(Watch watch, RunAdmission admission, PipelineDbContext db, CancellationToken ct)
    {
        var (pipeline, trigger, environment, fullPath) = watch;
        var fingerprint = Fingerprint(fullPath);
        var observation = await FindObservation(watch, db, ct);
        if (observation is null)
        {
            db.FileTriggerObservations.Add(new FileTriggerObservationEntity
            {
                PipelineId = pipeline.Id, TriggerId = trigger.Id, Environment = environment, Path = fullPath,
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
        db.FileTriggerObservations.FindAsync([watch.Pipeline.Id, watch.Trigger.Id, watch.Environment], ct);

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
        var (pipeline, trigger, environment, _) = watch;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = $"file-trigger|{pipeline.Id:D}|{trigger.Id}|{environment}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        var entry = db.Entry(observation);
        await entry.ReloadAsync(ct);
        if (entry.State == EntityState.Detached || !MatchesRegistration(observation, watch)) return;
        if (!IsTriggerChange(trigger.Change, observation.Fingerprint, fingerprint)) return;

        var version = observation.Sequence + 1;
        var eventIdentity = $"{version}:{fingerprint}";
        var enqueued = await admission.QueueFileChange(pipeline, environment, trigger, eventIdentity, ct);
        if (enqueued.IsError)
        {
            Log.EnqueueFailed(logger, pipeline.Id, trigger.Id, environment,
                string.Join(" ", enqueued.Errors.Select(error => error.Description)));
            return;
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
