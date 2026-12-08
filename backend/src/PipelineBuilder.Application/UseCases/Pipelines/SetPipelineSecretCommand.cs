using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Pipelines;

public sealed record SetPipelineSecretInput(Guid PipelineId, string Environment, string Name, string Value) : ITransactionalInput;
public sealed record SetPipelineSecretOutput(bool Saved);

public sealed class SetPipelineSecretCommand(IDesignerQueries queries, IPipelineRepository pipelines, IPipelineSecretRepository secrets)
    : IUseCase<SetPipelineSecretInput, SetPipelineSecretOutput>
{
    public async Task<ErrorOr<SetPipelineSecretOutput>> Handle(SetPipelineSecretInput input, CancellationToken ct)
    {
        await pipelines.LockTriggerGraph(ct);
        var pipeline = await queries.GetPipeline(input.PipelineId, ct);
        if (pipeline is null) return Error.NotFound(PipelineErrorCodes.NotFound, "Pipeline not found.");
        if (!pipeline.Document.Environments.ContainsKey(input.Environment))
            return Error.Validation(ConfigurationErrorCodes.Environment, "Select an existing environment.");

        await secrets.Set(input.PipelineId, input.Environment, input.Name, input.Value, ct);
        return new SetPipelineSecretOutput(true);
    }
}

public sealed class SetPipelineSecretValidator : AbstractValidator<SetPipelineSecretInput>
{
    public SetPipelineSecretValidator()
    {
        RuleFor(input => input.PipelineId).NotEmpty();
        RuleFor(input => input.Environment).NotEmpty().MaximumLength(128);
        RuleFor(input => input.Name).NotEmpty().MaximumLength(128)
            .Matches("^[A-Za-z0-9_]+$");
        RuleFor(input => input.Value).NotEmpty().MaximumLength(4096);
    }
}
