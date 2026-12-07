using System.Text.Json;
using ErrorOr;
using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineRepository(PipelineDbContext db) : IPipelineRepository
{
    public Task LockTriggerGraph(CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"pipeline-trigger-graph"}))", ct);

    public async Task<ErrorOr<SavedPipelineRecord>> Save(Guid id, int expectedRevision, DocumentRecord document, CancellationToken ct)
    {
        // A per-pipeline lock also protects the first save, where no row exists yet.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({id.ToString()}))", ct);
        var entity = await db.Pipelines.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (entity?.IsDeleted == true) return Error.NotFound("Pipeline.NotFound", "Pipeline not found.");
        if ((entity?.Revision ?? 0) != expectedRevision) return Error.Conflict("Pipeline.Revision", "Pipeline changed. Reload before saving.");
        if (entity is null) { entity = new PipelineEntity { Id = id }; db.Pipelines.Add(entity); }
        entity.Revision++;
        entity.Document = JsonSerializer.Serialize(document, StoredJson.Options);
        await db.SaveChangesAsync(ct);
        return entity.MapTo();
    }

    public async Task<ErrorOr<bool>> Delete(Guid id, int expectedRevision, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({id.ToString()}))", ct);
        var entity = await db.Pipelines.SingleOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct);
        if (entity is null) return Error.NotFound("Pipeline.NotFound", "Pipeline not found.");
        if (entity.Revision != expectedRevision) return Error.Conflict("Pipeline.Revision", "Pipeline changed. Refresh the list before deleting.");
        if (await db.Runs.AnyAsync(r => r.PipelineId == id && (r.Status == "Queued" || r.Status == "Running"), ct))
            return Error.Conflict("Pipeline.ActiveRuns", "Wait for queued or running executions to finish before deleting this pipeline.");
        entity.IsDeleted = true;
        entity.Revision++;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ErrorOr<RunRecord>> Enqueue(Guid pipelineId, int revision, RunSnapshotRecord snapshot, CancellationToken ct, Guid? parentRunId = null)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var lockKey = $"{pipelineId:D}|{snapshot.Environment}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        var triggerKind = RunTriggers.KindOf(snapshot.Trigger);
        if (triggerKind == RunTriggerKind.Completion && parentRunId is { } sourceRunId &&
            await db.Runs.AnyAsync(run => run.ParentRunId == sourceRunId && run.Environment == snapshot.Environment && run.Trigger == snapshot.Trigger, ct))
            return Error.Conflict("Run.DuplicateTrigger", "This source run already triggered the pipeline in the selected environment.");
        if (triggerKind == RunTriggerKind.FileChange &&
            await db.Runs.AnyAsync(run => run.PipelineId == pipelineId && run.Environment == snapshot.Environment &&
                run.Trigger == snapshot.Trigger, ct))
            return Error.Conflict("Run.DuplicateTrigger", "This file event already triggered the pipeline in the selected environment.");
        if (triggerKind == RunTriggerKind.MessageBroker &&
            await db.Runs.AnyAsync(run => run.PipelineId == pipelineId && run.Environment == snapshot.Environment &&
                run.Trigger == snapshot.Trigger, ct))
            return Error.Conflict("Run.DuplicateTrigger", "This message already started the pipeline in the selected environment.");
        if (!await db.Pipelines.AnyAsync(p => p.Id == pipelineId && p.Revision == revision && !p.IsDeleted, ct))
            return Error.Conflict("Pipeline.Revision", "Pipeline changed before the run was queued.");
        var entity = new RunEntity
        {
            Id = Guid.NewGuid(), PipelineId = pipelineId, Revision = revision, Environment = snapshot.Environment,
            Snapshot = JsonSerializer.Serialize(snapshot, StoredJson.Options), CreatedAt = DateTimeOffset.UtcNow,
            Trigger = snapshot.Trigger, TriggeredBy = snapshot.TriggeredBy, ParentRunId = parentRunId
        };
        db.Runs.Add(entity);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return entity.MapTo();
    }

    public async Task<ErrorOr<RunRecord>> Retry(Guid runId, string? triggeredBy, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var source = await db.Runs.AsNoTracking().SingleOrDefaultAsync(run => run.Id == runId, ct);
        if (source is null) return Error.NotFound("Run.NotFound", "Run not found.");
        var lockKey = $"{source.PipelineId:D}|{source.Environment}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        if (source.Status is not ("Failed" or "Interrupted"))
            return Error.Conflict("Run.NotRetryable", "Only failed or interrupted runs can be retried.");
        if (await db.Runs.AnyAsync(run => run.ParentRunId == source.Id && (run.Status == "Queued" || run.Status == "Running"), ct))
            return Error.Conflict("Run.RetryActive", "A retry of this run is already queued or running.");

        RunSnapshotRecord? snapshot;
        try { snapshot = JsonSerializer.Deserialize<RunSnapshotRecord>(source.Snapshot, StoredJson.Options); }
        catch (JsonException) { snapshot = null; }
        if (snapshot is null || snapshot.Definition is null)
            return Error.Conflict("Run.SnapshotUnavailable", "This run has no executable snapshot to retry.");

        var retry = new RunEntity
        {
            Id = Guid.NewGuid(),
            PipelineId = source.PipelineId,
            Revision = source.Revision,
            Environment = source.Environment,
            Snapshot = JsonSerializer.Serialize(snapshot with { Trigger = RunTriggers.Retry, TriggeredBy = triggeredBy }, StoredJson.Options),
            Trigger = RunTriggers.Retry,
            TriggeredBy = triggeredBy,
            ParentRunId = source.Id,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Runs.Add(retry);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return retry.MapTo();
    }

    public async Task<RunRecord> RecordRejected(Guid pipelineId, int revision, string environment, string trigger, string error, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        // No executable snapshot exists for an attempt rejected before queueing.
        var entity = new RunEntity
        {
            Id = Guid.NewGuid(), PipelineId = pipelineId, Revision = revision, Environment = environment, Snapshot = "{}",
            Status = "Failed", Trigger = trigger, CreatedAt = now, StartedAt = now, FinishedAt = now, Error = error
        };
        db.Runs.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.MapTo();
    }

    public async Task<ClaimedRunRecord?> ClaimNext(CancellationToken ct, int regularCapacity = int.MaxValue, int longRunningCapacity = int.MaxValue)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"pipeline-runner-pools"}))", ct);
        var runs = await db.Runs.FromSqlInterpolated($$"""
            SELECT candidate.*
            FROM "Runs" AS candidate
            WHERE candidate."Status" = 'Queued'
              AND (
                ({{longRunningCapacity}} > 0 AND candidate."Snapshot" #>> '{definition,steps,0,continuous}' = 'true' AND
                  (SELECT COUNT(*) FROM "Runs" active WHERE active."Status" = 'Running' AND active."Snapshot" #>> '{definition,steps,0,continuous}' = 'true') < {{longRunningCapacity}})
                OR
                ({{regularCapacity}} > 0 AND COALESCE(candidate."Snapshot" #>> '{definition,steps,0,continuous}', 'false') <> 'true' AND
                  (SELECT COUNT(*) FROM "Runs" active WHERE active."Status" = 'Running' AND COALESCE(active."Snapshot" #>> '{definition,steps,0,continuous}', 'false') <> 'true') < {{regularCapacity}})
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM "Runs" AS earlier
                  WHERE earlier."PipelineId" = candidate."PipelineId"
                    AND earlier."Environment" = candidate."Environment"
                    AND earlier."Status" IN ('Queued', 'Running')
                    AND (earlier."CreatedAt", earlier."Id") < (candidate."CreatedAt", candidate."Id")
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM "Runs" AS active
                  WHERE active."PipelineId" = candidate."PipelineId"
                    AND active."Environment" = candidate."Environment"
                    AND active."Status" = 'Running'
              )
            ORDER BY candidate."CreatedAt", candidate."Id"
            LIMIT 1
            FOR UPDATE OF candidate SKIP LOCKED
            """).ToArrayAsync(ct);
        var run = runs.FirstOrDefault();
        if (run is null) return null;
        var lockKey = $"{run.PipelineId:D}|{run.Environment}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        var earlierOrActive = await db.Runs.AnyAsync(other =>
            other.Id != run.Id && other.PipelineId == run.PipelineId && other.Environment == run.Environment &&
            (other.Status == "Running" ||
             (other.Status == "Queued" &&
              (other.CreatedAt < run.CreatedAt || (other.CreatedAt == run.CreatedAt && other.Id.CompareTo(run.Id) < 0)))), ct);
        if (earlierOrActive)
        {
            await transaction.RollbackAsync(ct);
            return null;
        }
        run.Status = "Running";
        run.StartedAt = DateTimeOffset.UtcNow;
        run.StopState = "None";
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(run.Id, run.PipelineId, run.Revision, JsonSerializer.Deserialize<RunSnapshotRecord>(run.Snapshot, StoredJson.Options)!);
    }

    public async Task Complete(Guid id, string status, ExecutionResultRecord? result, string? error, string? blockId, CancellationToken ct)
    {
        var finishedAt = DateTimeOffset.UtcNow;
        if (status == "Stopped")
            await db.Runs.Where(run => run.Id == id && run.Status == "Running" && run.StopState == "Requested")
                .ExecuteUpdateAsync(set => set.SetProperty(run => run.Status, "Stopped")
                    .SetProperty(run => run.StopState, "Completed").SetProperty(run => run.FinishedAt, finishedAt)
                    .SetProperty(run => run.RowsRead, result?.RowsRead ?? 0).SetProperty(run => run.RowsWritten, result?.RowsWritten ?? 0)
                    .SetProperty(run => run.RowsRejected, result?.RowsRejected ?? 0).SetProperty(run => run.Error, (string?)null)
                    .SetProperty(run => run.BlockId, (string?)null), ct);
        else if (status == "Failed")
            await db.Runs.Where(run => run.Id == id && run.Status == "Running")
                .ExecuteUpdateAsync(set => set.SetProperty(run => run.Status, "Failed")
                    .SetProperty(run => run.StopState, "Completed").SetProperty(run => run.FinishedAt, finishedAt)
                    .SetProperty(run => run.RowsRead, result?.RowsRead ?? 0).SetProperty(run => run.RowsWritten, result?.RowsWritten ?? 0)
                    .SetProperty(run => run.RowsRejected, result?.RowsRejected ?? 0).SetProperty(run => run.Error, error)
                    .SetProperty(run => run.BlockId, blockId), ct);
        else
            await db.Runs.Where(r => r.Id == id && r.Status == "Running").ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, status).SetProperty(r => r.FinishedAt, finishedAt)
                .SetProperty(r => r.StopState, "Completed")
                .SetProperty(r => r.RowsRead, result == null ? 0 : result.RowsRead).SetProperty(r => r.RowsWritten, result == null ? 0 : result.RowsWritten)
                .SetProperty(r => r.RowsRejected, result == null ? 0 : result.RowsRejected)
                .SetProperty(r => r.Error, error).SetProperty(r => r.BlockId, blockId), ct);
        var pendingSteps = db.RunSteps.Where(step => step.RunId == id && step.Status == "Running");
        if (status == "Failed" && blockId is not null)
        {
            await pendingSteps.Where(step => step.StepId == blockId).ExecuteUpdateAsync(set => set
                .SetProperty(step => step.Status, "Failed")
                .SetProperty(step => step.FinishedAt, finishedAt)
                .SetProperty(step => step.Error, error), ct);
        }
        var remainingStatus = status;
        await pendingSteps.ExecuteUpdateAsync(set => set
            .SetProperty(step => step.Status, remainingStatus)
            .SetProperty(step => step.FinishedAt, finishedAt), ct);
    }

    public async Task RecordStepLog(Guid runId, StepExecutionLogRecord record, CancellationToken ct)
    {
        var step = await db.RunSteps.FindAsync([runId, record.StepId], ct);
        if (step is null)
        {
            db.RunSteps.Add(new RunStepEntity
            {
                RunId = runId, StepId = record.StepId, StepType = record.StepType, Status = record.Status,
                StartedAt = record.StartedAt, FinishedAt = record.FinishedAt, Error = record.Error
            });
        }
        else
        {
            step.StepType = record.StepType;
            step.Status = record.Status;
            step.StartedAt = record.StartedAt;
            step.FinishedAt = record.FinishedAt;
            step.Error = record.Error;
        }
        await db.SaveChangesAsync(ct);
    }

    public Task<bool> IsCancellationRequested(Guid id, CancellationToken ct) => db.Runs.AsNoTracking().AnyAsync(r => r.Id == id && r.CancellationRequested, ct);

    public Task<bool> IsStopRequested(Guid id, CancellationToken ct) =>
        db.Runs.AsNoTracking().AnyAsync(run => run.Id == id && run.StopState == "Requested", ct);

    public async Task LockRun(Guid id, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Runs\" WHERE \"Id\" = {id} FOR UPDATE", ct);

    public async Task<(string Status, string StopState)?> GetRunState(Guid id, CancellationToken ct)
    {
        var row = await db.Runs.AsNoTracking().Where(run => run.Id == id)
            .Select(run => new { run.Status, run.StopState }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.Status, row.StopState);
    }

    public async Task<bool> Cancel(Guid id, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.Runs.Where(r => r.Id == id && (r.Status == "Queued" || r.Status == "Running")).ExecuteUpdateAsync(set => set
            .SetProperty(r => r.CancellationRequested, true)
            .SetProperty(r => r.FinishedAt, r => r.Status == "Queued" ? now : r.FinishedAt)
            .SetProperty(r => r.Status, r => r.Status == "Queued" ? "Cancelled" : r.Status)
            .SetProperty(r => r.StopState, r => r.Status == "Queued" ? "Completed" : r.StopState), ct) > 0;
    }

    public async Task<bool> Stop(Guid id, CancellationToken ct) =>
        await db.Runs.Where(run => run.Id == id && run.Status == "Running" && run.StopState == "None")
            .ExecuteUpdateAsync(set => set.SetProperty(run => run.StopState, "Requested"), ct) > 0;
}
