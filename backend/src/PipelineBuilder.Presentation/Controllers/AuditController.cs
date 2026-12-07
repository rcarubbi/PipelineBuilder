using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Audit;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Audit)]
[Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
public sealed class AuditController : ApiController
{
    [HttpGet]
    public async Task<ActionResult<AuditEventsResponse>> Recent(
        [FromServices] IUseCase<GetAuditEventsInput, GetAuditEventsOutput> get,
        [FromQuery] int count = 100, CancellationToken ct = default)
    {
        if (count is < 1 or > 500) return BadRequest(new { title = "Count must be between 1 and 500." });
        return Respond(await get.Handle(new(count), ct), output => new AuditEventsResponse(output.Events));
    }

    public sealed record AuditEventsResponse(AuditEventRecord[] Events);
}
