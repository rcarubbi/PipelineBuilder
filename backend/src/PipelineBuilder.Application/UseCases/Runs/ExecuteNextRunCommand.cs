using ErrorOr;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record ExecuteNextRunInput(int RegularCapacity = int.MaxValue, int LongRunningCapacity = int.MaxValue) : IInput;
public sealed record ExecuteNextRunOutput(bool Executed);
public sealed partial class ExecuteNextRunCommand(IPipelineRepository repository, RunAdmission admission, IDesignerQueries queries, IPipelineFiles files,
    IManagedFileCatalog catalog, IUnitOfWork unitOfWork, IRunFailureAlerts failureAlerts, IRunStopSubscriptions stopSubscriptions,
    IPipelineSecretRepository secrets, ILogger<ExecuteNextRunCommand> logger)
    : IUseCase<ExecuteNextRunInput, ExecuteNextRunOutput>
{
    public async Task<ErrorOr<ExecuteNextRunOutput>> Handle(ExecuteNextRunInput input, CancellationToken ct)
    {
        var run = await repository.ClaimNext(ct,
            input.RegularCapacity > 0 ? input.RegularCapacity : int.MaxValue,
            input.LongRunningCapacity > 0 ? input.LongRunningCapacity : int.MaxValue);
        if (run is null) return new ExecuteNextRunOutput(false);
        try
        {
            var references = PipelineSecretReferences.InExecution(run.Snapshot.Definition, run.Snapshot.StopTriggers,
                run.Snapshot.EnvironmentExpressions, run.Snapshot.VariableExpressions).ToArray();
            var secretValues = await secrets.GetValues(run.PipelineId, run.Snapshot.Environment,
                references.Select(reference => reference.Name).Distinct(StringComparer.Ordinal).ToArray(), ct);
            var missing = references.Where(reference => !secretValues.ContainsKey(reference.Name)).ToArray();
            if (missing.Length > 0)
                throw new PipelineDataException(
                    $"Missing pipeline secrets for environment '{run.Snapshot.Environment}': {string.Join(", ", missing.Select(item => item.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}.",
                    missing[0].BlockId);

            await stopSubscriptions.Open(run, secretValues, ct);
            var result = await files.Execute(run.Id, run.Snapshot.Definition, run.Snapshot.Environment,
                run.Snapshot.Variables, run.Snapshot.EnvironmentExpressions ?? [], run.Snapshot.VariableExpressions ?? [], secretValues,
                token => repository.IsExecutionAbortRequested(run.Id, token),
                token => repository.IsStopRequested(run.Id, token),
                (record, token) => repository.RecordStepLog(run.Id, record, token), ct);
            await using var transaction = await unitOfWork.Begin(ct);
            await repository.LockRun(run.Id, ct);
            var state = await repository.GetRunState(run.Id, ct);
            if (state is not { Status: RunStatuses.Running }) return new ExecuteNextRunOutput(true);
            if (state.InterruptionRequested)
            {
                await repository.Complete(run.Id, RunStatuses.Interrupted, result, state.Error, null, ct);
                await transaction.Commit(ct);
                return new ExecuteNextRunOutput(true);
            }
            // Catalog publication and run success commit together. A finalized file
            // from a rolled-back transaction stays unlisted on disk.
            foreach (var output in result.Outputs ?? (result.Output is { } single ? [single] : []))
                await catalog.PublishOutput(run.Id, output, ct);
            var stopped = await repository.IsStopRequested(run.Id, ct);
            if (!await repository.Complete(run.Id, stopped ? RunStatuses.Stopped : RunStatuses.Succeeded, result, null, null, ct))
                return new ExecuteNextRunOutput(true);
            if (!stopped) await QueueCompletionTriggers(run, PipelineTriggerValues.Success, ct);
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
            await repository.LockRun(run.Id, ct);
            var state = await repository.GetRunState(run.Id, ct);
            if (state is not { Status: RunStatuses.Running }) return new ExecuteNextRunOutput(true);
            var status = state is { InterruptionRequested: true } ? RunStatuses.Interrupted : RunStatuses.Cancelled;
            await repository.Complete(run.Id, status, null, status == RunStatuses.Interrupted ? state.Error : null, null, ct);
            await transaction.Commit(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failed(logger, run.Id, ex);
            await CompleteFailure(run, "An infrastructure failure interrupted execution. Consult server logs using the run ID.", null, ct);
        }
        finally { await stopSubscriptions.Close(run.Id); }
        return new ExecuteNextRunOutput(true);
    }

    private async Task CompleteFailure(ClaimedRunRecord run, string error, string? blockId, CancellationToken ct)
    {
        var pipelineName = await queries.GetPipelineName(run.PipelineId, ct) ?? "Pipeline";
        await using var transaction = await unitOfWork.Begin(ct);
        await repository.LockRun(run.Id, ct);
        var state = await repository.GetRunState(run.Id, ct);
        if (state is not { Status: RunStatuses.Running }) return;
        if (state.InterruptionRequested)
        {
            if (await repository.Complete(run.Id, RunStatuses.Interrupted, null, state.Error, null, ct))
                await transaction.Commit(ct);
            return;
        }
        if (!await repository.Complete(run.Id, RunStatuses.Failed, null, error, blockId, ct)) return;
        await failureAlerts.Queue(new(run.Id, run.PipelineId, pipelineName, run.Revision, run.Snapshot.Environment,
            run.Snapshot.Trigger, blockId, error), ct);
        await QueueCompletionTriggers(run, PipelineTriggerValues.Error, ct);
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
                        trigger.SourceEnvironment != PipelineTriggerValues.AnyEnvironment && trigger.SourceEnvironment != completed.Snapshot.Environment)
                        continue;
                    foreach (var environment in trigger.Environments)
                    {
                        var queued = await admission.QueueCompletion(pipeline, environment, trigger, completed.Id, ct);
                        if (queued is { IsError: true } rejected && rejected.FirstError.Code != RunErrorCodes.DuplicateTrigger)
                            Log.TriggerRejected(logger, pipeline.Id, trigger.Id, environment,
                                string.Join(" ", rejected.Errors.Select(error => error.Description)));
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
