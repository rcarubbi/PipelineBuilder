using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed partial class PipelineRepository
{
    // Claims already serialize on a database advisory lock; queue in-process first so waiting workers hold no connection.
    private static readonly SemaphoreSlim ClaimGate = new(1, 1);

    public async Task<ClaimedRunRecord?> ClaimNext(CancellationToken ct, int regularCapacity = int.MaxValue, int longRunningCapacity = int.MaxValue)
    {
        await ClaimGate.WaitAsync(ct);
        try { return await ClaimNextExclusive(regularCapacity, longRunningCapacity, ct); }
        finally { ClaimGate.Release(); }
    }

    private async Task<ClaimedRunRecord?> ClaimNextExclusive(int regularCapacity, int longRunningCapacity, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"pipeline-runner-pools"}))", ct);
        var run = await SelectNextEligibleRun(regularCapacity, longRunningCapacity, ct);
        if (run is null) return null;

        var lockKey = $"{run.PipelineId:D}|{run.Environment}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        // Admission can change the queue between candidate selection and acquisition of this lock.
        if (await HasBlockingRun(run, ct)) return null;

        run.Status = RunStatuses.Running;
        run.StartedAt = DateTimeOffset.UtcNow;
        run.StopState = RunStopStates.None;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(run.Id, run.PipelineId, run.Revision, JsonSerializer.Deserialize<RunSnapshotRecord>(run.Snapshot, StoredJson.Options)!);
    }

    private async Task<RunEntity?> SelectNextEligibleRun(int regularCapacity, int longRunningCapacity, CancellationToken ct)
    {
        var runs = await db.Runs.FromSqlInterpolated($$"""
            WITH classified_runs AS NOT MATERIALIZED (
                SELECT "Id", "Status",
                       COALESCE("Snapshot" #>> '{isContinuous}', 'false') = 'true' AS is_continuous
                FROM "Runs"
            ), pool_usage AS (
                SELECT COUNT(*) FILTER (WHERE is_continuous) AS continuous_count,
                       COUNT(*) FILTER (WHERE NOT is_continuous) AS regular_count
                FROM classified_runs
                WHERE "Status" = {{RunStatuses.Running}}
            )
            SELECT candidate.*
            FROM "Runs" AS candidate
            JOIN classified_runs AS queued ON queued."Id" = candidate."Id"
            CROSS JOIN pool_usage
            WHERE candidate."Status" = {{RunStatuses.Queued}}
              AND CASE WHEN queued.is_continuous THEN pool_usage.continuous_count < {{longRunningCapacity}}
                       ELSE pool_usage.regular_count < {{regularCapacity}} END
              AND NOT EXISTS (
                   SELECT 1
                   FROM "Runs" AS other
                   WHERE other."PipelineId" = candidate."PipelineId"
                     AND other."Environment" = candidate."Environment"
                     AND (other."Status" = {{RunStatuses.Running}} OR
                          (other."Status" = {{RunStatuses.Queued}} AND
                           (other."CreatedAt", other."Id") < (candidate."CreatedAt", candidate."Id")))
               )
            ORDER BY candidate."CreatedAt", candidate."Id"
            LIMIT 1
            FOR UPDATE OF candidate SKIP LOCKED
            """).ToArrayAsync(ct);
        return runs.SingleOrDefault();
    }

    private Task<bool> HasBlockingRun(RunEntity run, CancellationToken ct) =>
        db.Runs.AnyAsync(other =>
            other.Id != run.Id && other.PipelineId == run.PipelineId && other.Environment == run.Environment &&
            (other.Status == RunStatuses.Running ||
             (other.Status == RunStatuses.Queued &&
              (other.CreatedAt < run.CreatedAt || (other.CreatedAt == run.CreatedAt && other.Id.CompareTo(run.Id) < 0)))), ct);
}
