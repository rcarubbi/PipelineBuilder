using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed class RunAdmission(IPipelineRepository repository)
{
    public Task<ErrorOr<RunRecord>> QueueManual(SavedPipelineRecord pipeline, string environment, string? actor, CancellationToken ct) =>
        Queue(pipeline, environment, RunTriggers.Manual, actor, ct);

    public Task<ErrorOr<RunRecord>> QueueScheduled(SavedPipelineRecord pipeline, string environment, string scheduleAlias, CancellationToken ct) =>
        Queue(pipeline, environment, RunTriggers.Scheduled(scheduleAlias), "Scheduler", ct, RunOverlapPolicy.SkipIfActive);

    public Task<ErrorOr<RunRecord>> QueueFileChange(SavedPipelineRecord pipeline, string environment, FileTriggerRecord trigger,
        string eventIdentity, CancellationToken ct) =>
        Queue(pipeline, environment, RunTriggers.FileChanged(trigger.Id, eventIdentity), $"File {trigger.Change}: {trigger.Path}", ct);

    public Task<ErrorOr<RunRecord>> QueueRabbitMqStart(SavedPipelineRecord pipeline, string environment,
        ReactiveStartTriggerRecord trigger, string messageId, CancellationToken ct) =>
        Queue(pipeline, environment, RunTriggers.RabbitMqStarted(trigger.Id, messageId), $"RabbitMQ message {messageId}", ct);

    public Task<ErrorOr<RunRecord>> QueueKafkaStart(SavedPipelineRecord pipeline, string environment,
        ReactiveStartTriggerRecord trigger, string topic, int partition, long offset, CancellationToken ct) =>
        Queue(pipeline, environment, RunTriggers.KafkaStarted(trigger.Id, topic, partition, offset),
            $"Kafka message {topic}:{partition}:{offset}", ct);

    public Task<ErrorOr<RunRecord>> QueuePluginStart(SavedPipelineRecord pipeline, string environment,
        string moduleId, string kindId, string triggerId, string eventIdentity, CancellationToken ct) =>
        Queue(pipeline, environment, RunTriggers.PluginStarted(moduleId, kindId, triggerId, environment, eventIdentity),
            $"Plugin {moduleId}/{kindId} event", ct);

    /// <summary>Returns no outcome when the downstream snapshot cannot be created.</summary>
    public async Task<ErrorOr<RunRecord>?> QueueCompletion(SavedPipelineRecord pipeline, string environment,
        PipelineCompletionTriggerRecord trigger, Guid sourceRunId, CancellationToken ct)
    {
        var snapshot = RunSnapshotFactory.Create(pipeline, environment, RunTriggers.PipelineCompleted(trigger.Id, sourceRunId, trigger.Result));
        if (snapshot.IsError) return null;
        return await Enqueue(pipeline, snapshot.Value, "Pipeline completion", ct, sourceRunId);
    }

    private async Task<ErrorOr<RunRecord>> Queue(SavedPipelineRecord pipeline, string environment, string trigger, string? actor,
        CancellationToken ct, RunOverlapPolicy overlapPolicy = RunOverlapPolicy.Allow)
    {
        var snapshot = RunSnapshotFactory.Create(pipeline, environment, trigger);
        if (snapshot.IsError) return snapshot.Errors;
        return await Enqueue(pipeline, snapshot.Value, actor, ct, overlapPolicy: overlapPolicy);
    }

    private Task<ErrorOr<RunRecord>> Enqueue(SavedPipelineRecord pipeline, RunSnapshotRecord snapshot, string? actor,
        CancellationToken ct, Guid? parentRunId = null, RunOverlapPolicy overlapPolicy = RunOverlapPolicy.Allow) =>
        repository.Enqueue(pipeline.Id, pipeline.Revision, snapshot with { TriggeredBy = actor }, ct, parentRunId, overlapPolicy);
}
