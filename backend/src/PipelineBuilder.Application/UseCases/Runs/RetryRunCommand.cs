using FluentValidation;
using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record RetryRunInput(Guid RunId, string? TriggeredBy = null) : ITransactionalInput;
public sealed record RetryRunOutput(RunRecord Run);

public sealed class RetryRunCommand(IPipelineRepository repository) : IUseCase<RetryRunInput, RetryRunOutput>
{
    public async Task<ErrorOr<RetryRunOutput>> Handle(RetryRunInput input, CancellationToken ct)
    {
        var result = await repository.Retry(input.RunId, input.TriggeredBy, ct);
        return result.IsError ? result.Errors : new RetryRunOutput(result.Value);
    }
}

public sealed class RetryRunValidator : AbstractValidator<RetryRunInput>
{
    public RetryRunValidator() => RuleFor(input => input.RunId).NotEmpty();
}
