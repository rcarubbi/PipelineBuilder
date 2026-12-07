using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record ListManagedOutputsInput : IInput;
public sealed record ListManagedOutputsOutput(ManagedOutputRecord[] Files);

public sealed class ListManagedOutputsQuery(IManagedFileCatalog catalog) : IUseCase<ListManagedOutputsInput, ListManagedOutputsOutput>
{
    public async Task<ErrorOr<ListManagedOutputsOutput>> Handle(ListManagedOutputsInput input, CancellationToken ct) =>
        new ListManagedOutputsOutput(await catalog.ListOutputs(ct));
}
