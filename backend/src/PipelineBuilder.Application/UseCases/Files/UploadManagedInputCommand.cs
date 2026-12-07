using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Files;

public sealed record UploadManagedInputInput(Stream Content, string Name, Guid? PipelineId) : IInput;
public sealed record UploadManagedInputOutput(ManagedInputRecord File);

public sealed class UploadManagedInputCommand(IManagedFileCatalog catalog)
    : IUseCase<UploadManagedInputInput, UploadManagedInputOutput>
{
    public async Task<ErrorOr<UploadManagedInputOutput>> Handle(UploadManagedInputInput input, CancellationToken ct) =>
        new UploadManagedInputOutput(await catalog.Upload(input.Content, input.Name, input.PipelineId, ct));
}
