using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Files;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Files)]
public sealed class FilesController : ApiController
{
    private const long MaxUploadBytes = 25 * 1024 * 1024;
    private const string SharedFolder = "shared";
    private const string DownloadContentType = "application/octet-stream";

    [HttpGet("inputs")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<ManagedInputRecord[]>> Inputs(
        [FromServices] IUseCase<ListManagedInputsInput, ListManagedInputsOutput> list, CancellationToken ct) =>
        Respond(await list.Handle(new(), ct), output => output.Files);

    [HttpPost("inputs")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    [RequestSizeLimit(MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile? file, [FromForm] string? folder,
        [FromServices] IUseCase<UploadManagedInputInput, UploadManagedInputOutput> upload, CancellationToken ct)
    {
        if (file is null || file.Length is <= 0 or > MaxUploadBytes)
            return BadRequest(new { title = "Choose a file smaller than 25 MiB." });
        var name = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(name)) return BadRequest(new { title = "Choose a file." });
        Guid? pipelineId = null;
        if (!string.IsNullOrEmpty(folder) && folder != SharedFolder)
        {
            if (!Guid.TryParse(folder, out var parsedPipelineId)) return BadRequest(new { title = "Choose a valid folder." });
            pipelineId = parsedPipelineId;
        }
        try
        {
            await using var content = file.OpenReadStream();
            var result = await upload.Handle(new(content, name, pipelineId), ct);
            return result.IsError ? RespondError(result) : Ok(result.Value.File);
        }
        catch (KeyNotFoundException) { return NotFound(new { title = "Pipeline not found." }); }
    }

    [HttpDelete("inputs/{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<IActionResult> Delete(Guid id,
        [FromServices] IUseCase<DeleteManagedInputInput, DeleteManagedInputOutput> delete, CancellationToken ct)
    {
        var result = await delete.Handle(new(id), ct);
        if (result.IsError) return RespondError(result);
        return result.Value.Deleted ? NoContent() : NotFound();
    }

    [HttpGet("inputs/{id:guid}/download")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<object>> DownloadInput(Guid id,
        [FromServices] IUseCase<GetManagedInputInput, GetManagedInputOutput> get, CancellationToken ct)
    {
        var result = await get.Handle(new(id), ct);
        if (result.IsError) return RespondError(result);
        var file = result.Value.File;
        return file is null ? NotFound() : PhysicalFile(file.Path, DownloadContentType, file.FileName);
    }

    [HttpGet("outputs/{runId:guid}/{fileName}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<object>> DownloadOutput(Guid runId, string fileName,
        [FromServices] IUseCase<GetManagedOutputInput, GetManagedOutputOutput> get, CancellationToken ct)
    {
        var result = await get.Handle(new(runId, fileName), ct);
        if (result.IsError) return RespondError(result);
        var file = result.Value.File;
        return file is null ? NotFound() : PhysicalFile(file.Path, DownloadContentType, file.FileName);
    }
}
