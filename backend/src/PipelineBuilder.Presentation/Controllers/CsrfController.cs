using Asp.Versioning;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace PipelineBuilder.Presentation.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/auth/csrf")]
public sealed class CsrfController(IAntiforgery antiforgery) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet]
    [ProducesResponseType<RequestTokenResponse>(StatusCodes.Status200OK)]
    public ActionResult<RequestTokenResponse> GetToken()
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new RequestTokenResponse(tokens.RequestToken!));
    }

    public sealed record RequestTokenResponse(string RequestToken);
}
