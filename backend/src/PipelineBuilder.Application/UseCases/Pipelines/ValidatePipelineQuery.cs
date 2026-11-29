using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Validation;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Application.UseCases.Runs;

namespace PipelineBuilder.Application.UseCases.Pipelines;

public sealed record ValidatePipelineInput(DefinitionRecord Definition) : IInput;
public sealed record ValidatePipelineOutput(AnalysisRecord Analysis);
public sealed class ValidatePipelineQuery : IUseCase<ValidatePipelineInput, ValidatePipelineOutput>
{
    public Task<ErrorOr<ValidatePipelineOutput>> Handle(ValidatePipelineInput input, CancellationToken ct) =>
        Task.FromResult<ErrorOr<ValidatePipelineOutput>>(new ValidatePipelineOutput(PipelineValidation.Analyze(input.Definition.MapTo()).MapTo()));
}
public sealed class ValidatePipelineValidator : AbstractValidator<ValidatePipelineInput>
{
    public ValidatePipelineValidator() => RuleFor(x => x.Definition).NotNull().SetValidator(new DefinitionValidator());
}

public sealed record ValidateEnvironmentInput(DocumentRecord Document, string Environment) : IInput;
public sealed record ValidateEnvironmentOutput(bool Valid);
public sealed class ValidateEnvironmentQuery : IUseCase<ValidateEnvironmentInput, ValidateEnvironmentOutput>
{
    public Task<ErrorOr<ValidateEnvironmentOutput>> Handle(ValidateEnvironmentInput input, CancellationToken ct)
    {
        var snapshot = RunSnapshotFactory.Create(new(Guid.Empty, 0, input.Document), input.Environment, RunTriggers.Manual);
        return Task.FromResult<ErrorOr<ValidateEnvironmentOutput>>(snapshot.IsError
            ? snapshot.Errors
            : new ValidateEnvironmentOutput(true));
    }
}
public sealed class ValidateEnvironmentValidator : AbstractValidator<ValidateEnvironmentInput>
{
    public ValidateEnvironmentValidator()
    {
        RuleFor(x => x.Document).NotNull().SetValidator(new DocumentValidator());
        RuleFor(x => x.Environment).NotEmpty();
    }
}
