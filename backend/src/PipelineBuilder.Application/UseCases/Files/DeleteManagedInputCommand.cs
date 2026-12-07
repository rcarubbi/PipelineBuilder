using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record DeleteManagedInputInput(Guid Id) : IInput;
public sealed record DeleteManagedInputOutput(bool Deleted);

public sealed class DeleteManagedInputCommand(IManagedFileCatalog catalog)
    : IUseCase<DeleteManagedInputInput, DeleteManagedInputOutput>
{
    public async Task<ErrorOr<DeleteManagedInputOutput>> Handle(DeleteManagedInputInput input, CancellationToken ct) =>
        new DeleteManagedInputOutput(await catalog.Delete(input.Id, ct));
}
