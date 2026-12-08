using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;

namespace PipelineBuilder.Application.UseCases.Pipelines;

public sealed record DeletePipelineSecretInput(Guid PipelineId, string Environment, string Name) : ITransactionalInput;
public sealed record DeletePipelineSecretOutput(bool Deleted);

public sealed class DeletePipelineSecretCommand(IDesignerQueries queries, IPipelineRepository pipelines, IPipelineSecretRepository secrets)
    : IUseCase<DeletePipelineSecretInput, DeletePipelineSecretOutput>
{
    public async Task<ErrorOr<DeletePipelineSecretOutput>> Handle(DeletePipelineSecretInput input, CancellationToken ct)
    {
        await pipelines.LockTriggerGraph(ct);
        var pipeline = await queries.GetPipeline(input.PipelineId, ct);
        if (pipeline is null) return Error.NotFound(PipelineErrorCodes.NotFound, "Pipeline not found.");
        if (!pipeline.Document.Environments.ContainsKey(input.Environment))
            return Error.Validation(ConfigurationErrorCodes.Environment, "Select an existing environment.");

        var references = PipelineSecretReferences.InDocument(pipeline.Document, input.Environment)
            .Where(reference => reference.Name == input.Name)
            .Select(reference => reference.BlockId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (references.Length > 0)
            return Error.Conflict(PipelineSecretErrorCodes.InUse,
                $"Remove {input.Name} references from these blocks before deleting it: {string.Join(", ", references)}.");

        return new DeletePipelineSecretOutput(await secrets.Delete(input.PipelineId, input.Environment, input.Name, ct));
    }
}

public sealed class DeletePipelineSecretValidator : AbstractValidator<DeletePipelineSecretInput>
{
    public DeletePipelineSecretValidator()
    {
        RuleFor(input => input.PipelineId).NotEmpty();
        RuleFor(input => input.Environment).NotEmpty().MaximumLength(128);
        RuleFor(input => input.Name).NotEmpty().MaximumLength(128).Matches("^[A-Za-z0-9_]+$");
    }
}
