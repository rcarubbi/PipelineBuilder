using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Presentation.Controllers;

[ApiController]
[Route("api/v{version:apiVersion}/files")]
public sealed class FilesController(IManagedFileCatalog files) : ControllerBase
{
    private const long MaxUploadBytes = 25 * 1024 * 1024;
    [HttpGet("inputs")]
    [Authorize(Policy = "PipelineRead")]
    public async Task<ActionResult<ManagedInputRecord[]>> Inputs(CancellationToken ct) => Ok(await files.ListInputs(ct));

    [HttpPost("inputs")]
    [Authorize(Policy = "PipelineRead")]
    [RequestSizeLimit(MaxUploadBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload([FromForm] IFormFile? file, [FromForm] string? folder, CancellationToken ct)
    {
        if (file is null || file.Length is <= 0 or > MaxUploadBytes)
            return BadRequest(new { title = "Choose a file smaller than 25 MiB." });
        var name = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(name))
            return BadRequest(new { title = "Choose a file." });
        Guid? pipelineId = null;
        if (string.IsNullOrEmpty(folder) || folder == "shared") pipelineId = null;
        else if (Guid.TryParse(folder, out var parsedPipelineId)) pipelineId = parsedPipelineId;
        else return BadRequest(new { title = "Choose a valid folder." });
        try
        {
            await using var content = file.OpenReadStream();
            return Ok(await files.Upload(content, name, pipelineId, ct));
        }
        catch (KeyNotFoundException) { return NotFound(new { title = "Pipeline not found." }); }
    }

    [HttpDelete("inputs/{id:guid}")]
    [Authorize(Policy = "PipelineRead")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await files.Delete(id, ct) ? NoContent() : NotFound();

    [HttpGet("inputs/{id:guid}/download")]
    [Authorize(Policy = "PipelineRead")]
    public async Task<IActionResult> DownloadInput(Guid id, CancellationToken ct)
    {
        var file = await files.GetInput(id, ct);
        return file is null ? NotFound() : PhysicalFile(file.Path, "application/octet-stream", file.FileName);
    }

    [HttpGet("outputs/{runId:guid}/{fileName}")]
    [Authorize(Policy = "PipelineRead")]
    public async Task<IActionResult> DownloadOutput(Guid runId, string fileName, CancellationToken ct)
    {
        var file = await files.GetOutput(runId, fileName, ct);
        return file is null ? NotFound() : PhysicalFile(file.Path, "application/octet-stream", file.FileName);
    }
}
