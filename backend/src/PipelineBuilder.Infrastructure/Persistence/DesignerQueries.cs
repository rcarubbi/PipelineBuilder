using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class DesignerQueries(PipelineDbContext db) : IDesignerQueries
{
    public async Task<SavedPipelineRecord?> GetPipeline(Guid id, CancellationToken ct) => (await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct))?.MapTo();
    public async Task<SavedPipelineRecord[]> GetAllPipelines(CancellationToken ct) =>
        (await db.Pipelines.AsNoTracking().Where(p => !p.IsDeleted).ToArrayAsync(ct)).Select(p => p.MapTo()).ToArray();

    public async Task<PipelineSummaryRecord[]> GetPipelines(int skip, int take, CancellationToken ct)
    {
        var rows = await db.Database.SqlQueryRaw<PipelineSummaryRow>("""
            SELECT p."Id", p."Revision", p."Document" ->> 'name' AS "Name",
                ARRAY(SELECT jsonb_object_keys(p."Document" -> 'environments') ORDER BY 1) AS "Environments"
            FROM "Pipelines" p WHERE NOT p."IsDeleted"
            """).OrderBy(p => p.Name).ThenBy(p => p.Id).Skip(skip).Take(take).ToArrayAsync(ct);
        return rows.Select(p => new PipelineSummaryRecord(p.Id, p.Name, p.Revision, p.Environments)).ToArray();
    }
    public Task<int> CountPipelines(CancellationToken ct) => db.Pipelines.CountAsync(p => !p.IsDeleted, ct);
    public async Task<RunRecord?> GetRun(Guid id, CancellationToken ct)
    {
        var run = (await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct))?.MapTo();
        return run is null ? null : run with { PipelineName = await GetPipelineName(run.PipelineId, ct) };
    }

    public async Task<StepExecutionLogRecord[]> GetRunStepLogs(Guid id, CancellationToken ct) =>
        await db.RunSteps.AsNoTracking().Where(step => step.RunId == id).OrderBy(step => step.StartedAt)
            .Select(step => new StepExecutionLogRecord(step.StepId, step.StepType, step.Status, step.StartedAt,
                step.FinishedAt, step.Error)).ToArrayAsync(ct);

    public Task<string?> GetPipelineName(Guid id, CancellationToken ct) => db.Database.SqlQuery<string>($"""
        SELECT "Document" ->> 'name' AS "Value"
        FROM "Pipelines" WHERE "Id" = {id}
        """).SingleOrDefaultAsync(ct);

    public async Task<RunRecord[]> GetRuns(int skip, int take, Guid? pipelineId, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<RunHistoryRow>($"""
            SELECT r."Id", r."PipelineId", r."Revision", r."Environment", r."Status", r."CreatedAt",
                r."StartedAt", r."FinishedAt", r."RowsRead", r."RowsWritten", r."RowsRejected", r."Error", r."BlockId", r."Trigger", r."TriggeredBy", r."ParentRunId", r."StopState",
                p."Document" ->> 'name' AS "PipelineName"
            FROM "Runs" r JOIN "Pipelines" p ON p."Id" = r."PipelineId"
            WHERE r."PipelineId" = COALESCE({pipelineId}, r."PipelineId")
            ORDER BY r."CreatedAt" DESC, r."Id" DESC
            OFFSET {skip} LIMIT {take}
            """).ToArrayAsync(ct);
        return rows.Select(run => new RunRecord(run.Id, run.PipelineId, run.Revision, run.Environment, run.Status, run.CreatedAt,
            run.StartedAt, run.FinishedAt, run.RowsRead, run.RowsWritten, run.Error, run.BlockId, run.Trigger,
            run.PipelineName, run.TriggeredBy, run.RowsRejected, run.ParentRunId, run.StopState)).ToArray();
    }

    public Task<int> CountRuns(Guid? pipelineId, CancellationToken ct) => db.Runs.AsNoTracking()
        .CountAsync(r => !pipelineId.HasValue || r.PipelineId == pipelineId.Value, ct);

    public Task<bool> HasActiveRun(Guid pipelineId, string environment, CancellationToken ct) =>
        db.Runs.AsNoTracking().AnyAsync(run => run.PipelineId == pipelineId && run.Environment == environment &&
            (run.Status == RunStatuses.Queued || run.Status == RunStatuses.Running), ct);

    public Task<bool> PipelineNameExists(string name, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT 1 FROM "Pipelines" WHERE NOT "IsDeleted" AND lower("Document" ->> 'name') = lower({name})) AS "Value"
        """).SingleAsync(ct);

    private sealed record PipelineSummaryRow(Guid Id, string Name, int Revision, string[] Environments);
    private sealed record RunHistoryRow(Guid Id, Guid PipelineId, int Revision, string Environment, string Status, DateTimeOffset CreatedAt,
        DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long RowsRead, long RowsWritten, long RowsRejected, string? Error, string? BlockId,
        string Trigger, string? TriggeredBy, Guid? ParentRunId, string StopState, string? PipelineName);
}
