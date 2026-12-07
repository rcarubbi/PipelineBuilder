using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record GetManagedOutputInput(Guid RunId, string FileName) : IInput;
public sealed record GetManagedOutputOutput(ManagedFileDownload? File);

public sealed class GetManagedOutputQuery(IManagedFileCatalog catalog) : IUseCase<GetManagedOutputInput, GetManagedOutputOutput>
{
    public async Task<ErrorOr<GetManagedOutputOutput>> Handle(GetManagedOutputInput input, CancellationToken ct) =>
        new GetManagedOutputOutput(await catalog.GetOutput(input.RunId, input.FileName, ct));
}
