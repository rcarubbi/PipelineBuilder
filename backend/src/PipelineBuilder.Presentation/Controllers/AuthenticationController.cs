using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.RateLimiting;

namespace PipelineBuilder.Presentation.Controllers;

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthenticationController(
    IAccountService accounts,
    PipelineBuilder.Presentation.DependencyInjection.AuthenticationMode authenticationMode) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("session")]
    [ProducesResponseType<AccountSession>(StatusCodes.Status200OK)]
    public async Task<AccountSession> Session(CancellationToken ct)
    {
        if (authenticationMode.UsesJwt) return new(false, null, []);
        if (User.Identity?.IsAuthenticated != true) return new(false, null, []);
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return userId is null ? new(false, null, []) : await accounts.GetSession(userId, ct) ?? new(false, null, []);
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        var session = await accounts.SignIn(request.Email, request.Password, HttpContext.RequestAborted);
        return session is null ? Unauthorized(new { title = "Invalid email or password." }) : Ok(session);
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (authenticationMode.UsesJwt) return NotFound();
        await accounts.SignOut();
        return Ok(new { loggedOut = true });
    }

    [Authorize]
    [HttpPost("password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        var result = await accounts.ChangePassword(userId, request.CurrentPassword, request.NewPassword, ct);
        if (result.IsError)
            return BadRequest(new { errors = result.Errors.Select(error => new { message = error.Description }) });
        return Ok(new { changed = true });
    }

    [AllowAnonymous]
    [EnableRateLimiting("password-reset")]
    [HttpPost("password-reset")]
    public async Task<IActionResult> RequestPasswordReset(PasswordResetRequest request, CancellationToken ct)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        await accounts.SendPasswordReset(request.Email, ct);
        return Accepted(new { message = "If the account exists, a password-reset email has been sent." });
    }

    [AllowAnonymous]
    [EnableRateLimiting("password-reset")]
    [HttpPost("password-reset/confirm")]
    public async Task<IActionResult> ConfirmPasswordReset(ConfirmPasswordResetRequest request, CancellationToken ct)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        var result = await accounts.ResetPassword(request.Email, request.Token, request.NewPassword, ct);
        return result.IsError
            ? BadRequest(new { errors = result.Errors.Select(error => new { message = error.Description }) })
            : Ok(new { reset = true });
    }

    [AllowAnonymous]
    [EnableRateLimiting("password-reset")]
    [HttpPost("email/confirm")]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest request, CancellationToken ct)
    {
        if (authenticationMode.UsesJwt) return NotFound();
        var result = await accounts.ConfirmEmail(request.Email, request.Token, ct);
        return result.IsError
            ? BadRequest(new { errors = result.Errors.Select(error => new { message = error.Description }) })
            : Ok(new { confirmed = true });
    }

    public sealed record LoginRequest([param: Required, EmailAddress] string Email, [param: Required] string Password);
    public sealed record ChangePasswordRequest(
        [param: Required] string CurrentPassword,
        [param: Required] string NewPassword);
    public sealed record PasswordResetRequest([param: Required, EmailAddress] string Email);
    public sealed record ConfirmPasswordResetRequest(
        [param: Required, EmailAddress] string Email,
        [param: Required] string Token,
        [param: Required] string NewPassword);
    public sealed record ConfirmEmailRequest(
        [param: Required, EmailAddress] string Email,
        [param: Required] string Token);
}
