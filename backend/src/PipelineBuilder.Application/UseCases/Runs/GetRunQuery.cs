using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record GetRunInput(Guid Id) : IInput;
public sealed record GetRunOutput(RunRecord Run, StepExecutionLogRecord[] StepLogs);
public sealed class GetRunQuery(IDesignerQueries queries) : IUseCase<GetRunInput, GetRunOutput>
{
    public async Task<ErrorOr<GetRunOutput>> Handle(GetRunInput input, CancellationToken ct)
    {
        var run = await queries.GetRun(input.Id, ct);
        return run is null ? Error.NotFound(RunErrorCodes.NotFound, "Run not found.")
            : new GetRunOutput(run, await queries.GetRunStepLogs(input.Id, ct));
    }
}
