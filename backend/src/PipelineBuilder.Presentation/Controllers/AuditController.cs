using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Presentation.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/audit")]
[Authorize(Policy = "PipelineAdmin")]
public sealed class AuditController(IAuditLogService audit) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AuditEventRecord[]>> Recent([FromQuery] int count = 100, CancellationToken ct = default)
    {
        if (count is < 1 or > 500) return BadRequest(new { title = "Count must be between 1 and 500." });
        return Ok(new { events = await audit.GetRecent(count, ct) });
    }
}
