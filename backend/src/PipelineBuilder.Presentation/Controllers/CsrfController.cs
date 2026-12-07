using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace PipelineBuilder.Presentation.Controllers;

[ApiController]
[Route(ApiRoutes.Csrf)]
public sealed class CsrfController(IAntiforgery antiforgery) : ApiController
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
