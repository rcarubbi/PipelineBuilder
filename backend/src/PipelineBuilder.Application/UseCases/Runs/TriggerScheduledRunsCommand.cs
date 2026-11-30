using ErrorOr;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record TriggerScheduledRunsInput(Guid ScheduleId, DateTimeOffset FiredAt = default) : ITransactionalInput;
public sealed record TriggerScheduledRunsOutput(int Queued, int Skipped, int Rejected);
public sealed partial class TriggerScheduledRunsCommand(IScheduleQueries schedules, IScheduleRepository scheduleRepository,
    IDesignerQueries queries, IPipelineRepository repository, ICronExpressions cron, IRunFailureAlerts failureAlerts,
    ILogger<TriggerScheduledRunsCommand> logger)
    : IUseCase<TriggerScheduledRunsInput, TriggerScheduledRunsOutput>
{
    public async Task<ErrorOr<TriggerScheduledRunsOutput>> Handle(TriggerScheduledRunsInput input, CancellationToken ct)
    {
        await scheduleRepository.LockForTrigger(input.ScheduleId, ct);
        // The scheduler registration may be stale; the persisted schedule is authoritative.
        var schedule = await schedules.GetSchedule(input.ScheduleId, ct);
        if (schedule is not { IsActive: true }) return new TriggerScheduledRunsOutput(0, 0, 0);
        var now = input.FiredAt == default ? DateTimeOffset.UtcNow : input.FiredAt.ToUniversalTime();
        var occurrence = cron.GetLatestOccurrence(schedule.CronExpression, schedule.LastFiredAt, now);
        if (occurrence is null) return new TriggerScheduledRunsOutput(0, 0, 0);
        var trigger = RunTriggers.Scheduled(schedule.Alias);
        int queued = 0, skipped = 0, rejected = 0;
        foreach (var link in schedule.Pipelines)
        {
            if (link.AttachedAt >= occurrence.Value) continue;
            var pipeline = await queries.GetPipeline(link.PipelineId, ct);
            if (pipeline is null) continue;
            // Overlap is per environment: the dev and test runs of one trigger must not block each other.
            if (await queries.HasActiveRun(pipeline.Id, link.Environment, ct))
            {
                Log.Skipped(logger, pipeline.Id, link.Environment, schedule.Alias);
                skipped++;
                continue;
            }
            var snapshot = RunSnapshotFactory.Create(pipeline, link.Environment, trigger);
            if (!snapshot.IsError) snapshot = snapshot.Value with { TriggeredBy = "Scheduler" };
            var run = snapshot.IsError ? snapshot.Errors : await repository.Enqueue(pipeline.Id, pipeline.Revision, snapshot.Value, ct);
            if (run.IsError && run.FirstError.Code == "Run.AlreadyActive")
            {
                skipped++;
                continue;
            }
            if (!run.IsError) { queued++; continue; }
            var error = string.Join(" ", run.Errors.Select(e => e.Description));
            var rejectedRun = await repository.RecordRejected(pipeline.Id, pipeline.Revision, link.Environment, trigger, error, ct);
            await failureAlerts.Queue(new(rejectedRun.Id, pipeline.Id, pipeline.Document.Name, pipeline.Revision,
                link.Environment, trigger, null, error), ct);
            rejected++;
        }
        await scheduleRepository.SetLastFiredAt(schedule.Id, occurrence.Value, ct);
        return new TriggerScheduledRunsOutput(queued, skipped, rejected);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Skipped scheduled run of pipeline {PipelineId} ({Environment}) by {Alias}: an execution is already queued or running.")]
        public static partial void Skipped(ILogger logger, Guid pipelineId, string environment, string alias);
    }
}
