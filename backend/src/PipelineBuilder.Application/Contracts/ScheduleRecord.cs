namespace PipelineBuilder.Application.Contracts;

public sealed record ScheduledPipelineRecord(Guid PipelineId, string PipelineName, string Environment, DateTimeOffset AttachedAt = default);
public sealed record ScheduleRecord(Guid Id, string Alias, string CronExpression, bool IsEnabled, int Revision,
    ScheduledPipelineRecord[] Pipelines, DateTimeOffset LastFiredAt = default)
{
    /// <summary>Schedules are registered while enabled; pipeline subscriptions are read from each pipeline definition.</summary>
    public bool IsActive => IsEnabled;
}
