using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record ListManagedInputsInput : IInput;
public sealed record ListManagedInputsOutput(ManagedInputRecord[] Files);

public sealed class ListManagedInputsQuery(IManagedFileCatalog catalog) : IUseCase<ListManagedInputsInput, ListManagedInputsOutput>
{
    public async Task<ErrorOr<ListManagedInputsOutput>> Handle(ListManagedInputsInput input, CancellationToken ct) =>
        new ListManagedInputsOutput(await catalog.ListInputs(ct));
}
