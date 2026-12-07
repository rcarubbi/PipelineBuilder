using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record GetManagedInputInput(Guid Id) : IInput;
public sealed record GetManagedInputOutput(ManagedFileDownload? File);

public sealed class GetManagedInputQuery(IManagedFileCatalog catalog) : IUseCase<GetManagedInputInput, GetManagedInputOutput>
{
    public async Task<ErrorOr<GetManagedInputOutput>> Handle(GetManagedInputInput input, CancellationToken ct) =>
        new GetManagedInputOutput(await catalog.GetInput(input.Id, ct));
}
