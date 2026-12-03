using System.ComponentModel.DataAnnotations;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Presentation.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/auth/users")]
[Authorize(Policy = "PipelineAdmin")]
public sealed class AccountsController(
    IAccountService accounts,
    PipelineBuilder.Presentation.DependencyInjection.AuthenticationMode authenticationMode) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AccountRecord[]>> List(CancellationToken ct) =>
        authenticationMode.UsesJwt ? NotFound() : Ok(new { users = await accounts.GetUsers(ct) });

    [HttpPost]
    public async Task<IActionResult> Create(CreateUserRequest request)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        var result = await accounts.CreateUser(request.Email, request.Password, request.Role, HttpContext.RequestAborted);
        if (result.IsError)
            return BadRequest(new { errors = result.Errors.Select(error => new { message = error.Description }) });
        return Created("/api/v1/auth/users", result.Value);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(currentUserId, out var actorId)) return Unauthorized();
        var result = await accounts.DeleteUser(id, actorId, ct);
        if (!result.IsError) return Ok(new { deleted = true });
        var statusCode = result.FirstError.Type switch
        {
            ErrorOr.ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorOr.ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return StatusCode(statusCode, new { errors = result.Errors.Select(error => new { message = error.Description }) });
    }

    public sealed record CreateUserRequest([param: Required, EmailAddress] string Email,
        [param: Required] string Password, [param: Required] string Role);
}
