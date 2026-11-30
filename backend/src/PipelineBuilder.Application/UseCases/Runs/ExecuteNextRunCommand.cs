using ErrorOr;
using Microsoft.Extensions.Logging;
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
        await transaction.Commit(ct);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Execution failed for run {RunId}.")]
        public static partial void Failed(ILogger logger, Guid runId, Exception exception);
    }
}
