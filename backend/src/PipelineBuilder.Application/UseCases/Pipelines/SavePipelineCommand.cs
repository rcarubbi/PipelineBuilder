using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Validation;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.UseCases.Pipelines;

public sealed record SavePipelineInput(Guid Id, int ExpectedRevision, DocumentRecord Document) : ITransactionalInput;
public sealed record SavePipelineOutput(SavedPipelineRecord Pipeline);
public sealed class SavePipelineCommand(IPipelineRepository repository, IScheduleQueries schedules, IDesignerQueries queries,
    IPipelineSecretRepository secrets) : IUseCase<SavePipelineInput, SavePipelineOutput>
{
    public async Task<ErrorOr<SavePipelineOutput>> Handle(SavePipelineInput input, CancellationToken ct)
    {
        var analysis = PipelineValidation.Analyze(input.Document.Definition.MapTo());
        if (analysis.Issues.Length > 0) return analysis.Issues.Select(i => Error.Validation(i.BlockId, i.Message)).ToList();
        var triggers = PipelineTriggerValidation.Normalize(input.Document);
        if (triggers.IsError) return triggers.Errors;
        var document = input.Document with { Triggers = triggers.Value };
        await repository.LockTriggerGraph(ct);
        var references = await PipelineTriggerValidation.ValidateReferences(input.Id, document, schedules, queries, ct);
        if (references.IsError) return references.Errors;
        var previous = await queries.GetPipeline(input.Id, ct);
        var result = await repository.Save(input.Id, input.ExpectedRevision, document, ct);
        if (!result.IsError && previous is not null)
        {
            var removedEnvironments = previous.Document.Environments.Keys.Except(document.Environments.Keys, StringComparer.Ordinal).ToArray();
            if (removedEnvironments.Length > 0) await secrets.DeleteEnvironments(input.Id, removedEnvironments, ct);
        }
        return result.IsError ? result.Errors : new SavePipelineOutput(result.Value);
    }
}
public sealed class SavePipelineValidator : AbstractValidator<SavePipelineInput>
{
    public SavePipelineValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Document).NotNull().SetValidator(new DocumentValidator());
    }
}
