using ErrorOr;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record ExecuteNextRunInput : IInput;
public sealed record ExecuteNextRunOutput(bool Executed);
public sealed partial class ExecuteNextRunCommand(IPipelineRepository repository, IDesignerQueries queries, IPipelineFiles files,
    IManagedFileCatalog catalog, IUnitOfWork unitOfWork, IRunFailureAlerts failureAlerts, ILogger<ExecuteNextRunCommand> logger)
    : IUseCase<ExecuteNextRunInput, ExecuteNextRunOutput>
{
    public async Task<ErrorOr<ExecuteNextRunOutput>> Handle(ExecuteNextRunInput input, CancellationToken ct)
    {
        var run = await repository.ClaimNext(ct);
        if (run is null) return new ExecuteNextRunOutput(false);
        try
        {
            var result = await files.Execute(run.Id, run.Snapshot.Definition,
                token => repository.IsCancellationRequested(run.Id, token),
                (record, token) => repository.RecordStepLog(run.Id, record, token), ct);
            await using var transaction = await unitOfWork.Begin(ct);
            await catalog.PublishOutputs(run.Id, ct);
            await repository.Complete(run.Id, "Succeeded", result, null, null, ct);
            await QueueCompletionTriggers(run, "Success", ct);
            await transaction.Commit(ct);
        }
        catch (PipelineDataException ex)
        {
            await CompleteFailure(run, ex.Message, ex.BlockId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            await using var transaction = await unitOfWork.Begin(ct);
            await repository.Complete(run.Id, "Cancelled", null, null, null, ct);
            await transaction.Commit(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failed(logger, run.Id, ex);
            await CompleteFailure(run, "An infrastructure failure interrupted execution. Consult server logs using the run ID.", null, ct);
        }
        return new ExecuteNextRunOutput(true);
    }

    private async Task CompleteFailure(ClaimedRunRecord run, string error, string? blockId, CancellationToken ct)
    {
        var pipelineName = await queries.GetPipelineName(run.PipelineId, ct) ?? "Pipeline";
        await using var transaction = await unitOfWork.Begin(ct);
        await repository.Complete(run.Id, "Failed", null, error, blockId, ct);
        await failureAlerts.Queue(new(run.Id, run.PipelineId, pipelineName, run.Revision, run.Snapshot.Environment,
            run.Snapshot.Trigger, blockId, error), ct);
        await QueueCompletionTriggers(run, "Error", ct);
        await transaction.Commit(ct);
    }

    private async Task QueueCompletionTriggers(ClaimedRunRecord completed, string result, CancellationToken ct)
    {
        await repository.LockTriggerGraph(ct);
        const int pageSize = 100;
        var count = await queries.CountPipelines(ct);
        for (var skip = 0; skip < count; skip += pageSize)
        {
            foreach (var pipelineId in (await queries.GetPipelines(skip, pageSize, ct)).Select(summary => summary.Id))
            {
                if (pipelineId == completed.PipelineId) continue;
                var pipeline = await queries.GetPipeline(pipelineId, ct);
                if (pipeline is null) continue;
                foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<PipelineCompletionTriggerRecord>())
                {
                    if (!string.Equals(trigger.SourcePipelineId, completed.PipelineId.ToString(), StringComparison.OrdinalIgnoreCase) ||
                        trigger.Result != result ||
                        trigger.SourceEnvironment != "Any" && trigger.SourceEnvironment != completed.Snapshot.Environment)
                        continue;
                    foreach (var environment in trigger.Environments)
                    {
                        var snapshot = RunSnapshotFactory.Create(pipeline, environment,
                            RunTriggers.PipelineCompleted(trigger.Id, completed.Id, result));
                        if (snapshot.IsError) continue;
                        var queued = await repository.Enqueue(pipeline.Id, pipeline.Revision,
                            snapshot.Value with { TriggeredBy = "Pipeline completion" }, ct, completed.Id);
                        if (queued.IsError && queued.FirstError.Code != "Run.DuplicateTrigger")
                            Log.TriggerRejected(logger, pipeline.Id, trigger.Id, environment,
                                string.Join(" ", queued.Errors.Select(error => error.Description)));
                    }
                }
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Execution failed for run {RunId}.")]
        public static partial void Failed(ILogger logger, Guid runId, Exception exception);

        [LoggerMessage(Level = LogLevel.Error, Message = "Completion trigger {TriggerId} for pipeline {PipelineId} ({Environment}) could not queue: {Reason}")]
        public static partial void TriggerRejected(ILogger logger, Guid pipelineId, string triggerId, string environment, string reason);
    }
}
