using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Pipelines;

public sealed record DeletePipelineInput(Guid Id, int ExpectedRevision) : ITransactionalInput;
public sealed record DeletePipelineOutput(bool Deleted);
public sealed class DeletePipelineCommand(IPipelineRepository repository, IDesignerQueries queries, IPipelineSecretRepository secrets)
    : IUseCase<DeletePipelineInput, DeletePipelineOutput>
{
    public async Task<ErrorOr<DeletePipelineOutput>> Handle(DeletePipelineInput input, CancellationToken ct)
    {
        await repository.LockTriggerGraph(ct);
        foreach (var pipeline in await queries.GetAllPipelines(ct))
            if (pipeline.Id != input.Id && pipeline.Document.Triggers?.OfType<PipelineCompletionTriggerRecord>()
                .Any(trigger => Guid.TryParse(trigger.SourcePipelineId, out var sourceId) && sourceId == input.Id) == true)
                return Error.Conflict(PipelineErrorCodes.HasTriggers, $"Remove completion trigger blocks in '{pipeline.Document.Name}' before deleting this pipeline.");
        var result = await repository.Delete(input.Id, input.ExpectedRevision, ct);
        if (!result.IsError) await secrets.DeleteAll(input.Id, ct);
        return result.IsError ? result.Errors : new DeletePipelineOutput(result.Value);
    }
}
public sealed class DeletePipelineValidator : AbstractValidator<DeletePipelineInput>
{
    public DeletePipelineValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedRevision).GreaterThan(0);
    }
}
