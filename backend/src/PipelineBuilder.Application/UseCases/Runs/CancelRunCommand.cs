using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record CancelRunInput(Guid Id) : ITransactionalInput;
public sealed record CancelRunOutput(bool CancellationRequested);
public sealed class CancelRunCommand(IPipelineRepository repository) : IUseCase<CancelRunInput, CancelRunOutput>
{
    public async Task<ErrorOr<CancelRunOutput>> Handle(CancelRunInput input, CancellationToken ct) =>
        await repository.Cancel(input.Id, ct) ? new CancelRunOutput(true)
            : Error.Conflict(RunErrorCodes.Cancel, "Run is absent, already running, or finished.");
}

public sealed record StopRunInput(Guid Id) : ITransactionalInput;
public sealed record StopRunOutput(bool StopRequested);
public sealed class StopRunCommand(IPipelineRepository repository) : IUseCase<StopRunInput, StopRunOutput>
{
    public async Task<ErrorOr<StopRunOutput>> Handle(StopRunInput input, CancellationToken ct) =>
        await repository.Stop(input.Id, ct)
            ? new StopRunOutput(true)
            : Error.Conflict(RunErrorCodes.Stop, "Run is absent, queued, or already stopping or finished.");
}
