using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Authentication)]
public sealed class AuthenticationController(IOptions<AuthenticationOptions> authenticationOptions) : ApiController
{
    [AllowAnonymous]
    [HttpGet("session")]
    [ProducesResponseType<AccountSession>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AccountSession>> Session(
        [FromServices] IUseCase<GetAccountSessionInput, GetAccountSessionOutput> getSession, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt || User.Identity?.IsAuthenticated != true) return new AccountSession(false, null, []);
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return new AccountSession(false, null, []);
        var result = await getSession.Handle(new(userId), ct);
        return Respond(result, output => output.Session ?? new AccountSession(false, null, []));
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<AccountSession>> Login(LoginRequest request,
        [FromServices] IUseCase<SignInInput, SignInOutput> signIn, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        var result = await signIn.Handle(new(request.Email, request.Password), ct);
        if (result.IsError) return Respond(result, output => output.Session ?? new AccountSession(false, null, []));
        return result.Value.Session is { } session ? Ok(session) : Unauthorized(new { title = "Invalid email or password." });
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<ActionResult<object>> Logout(
        [FromServices] IUseCase<SignOutInput, SignOutOutput> signOut, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        var result = await signOut.Handle(new(), ct);
        if (result.IsError) return RespondError(result);
        return Ok(new { loggedOut = result.Value.SignedOut });
    }

    [Authorize]
    [HttpPost("password")]
    public async Task<ActionResult<object>> ChangePassword(ChangePasswordRequest request,
        [FromServices] IUseCase<ChangePasswordInput, ChangePasswordOutput> changePassword, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Unauthorized();
        var result = await changePassword.Handle(new(userId, request.CurrentPassword, request.NewPassword), ct);
        return result.IsError ? RespondError(result) : Ok(new { changed = result.Value.Changed });
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthorizationPolicies.PasswordReset)]
    [HttpPost("password-reset")]
    public async Task<ActionResult<object>> RequestPasswordReset(PasswordResetRequest request,
        [FromServices] IUseCase<RequestPasswordResetInput, RequestPasswordResetOutput> requestReset, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        var result = await requestReset.Handle(new(request.Email), ct);
        return result.IsError ? RespondError(result)
            : Accepted(new { message = "If the account exists, a password-reset email has been sent." });
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthorizationPolicies.PasswordReset)]
    [HttpPost("password-reset/confirm")]
    public async Task<ActionResult<object>> ConfirmPasswordReset(ConfirmPasswordResetRequest request,
        [FromServices] IUseCase<ResetPasswordInput, ResetPasswordOutput> resetPassword, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        var result = await resetPassword.Handle(new(request.Email, request.Token, request.NewPassword), ct);
        return result.IsError ? RespondError(result) : Ok(new { reset = result.Value.Reset });
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthorizationPolicies.PasswordReset)]
    [HttpPost("email/confirm")]
    public async Task<ActionResult<object>> ConfirmEmail(ConfirmEmailRequest request,
        [FromServices] IUseCase<ConfirmEmailInput, ConfirmEmailOutput> confirmEmail, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        var result = await confirmEmail.Handle(new(request.Email, request.Token), ct);
        return result.IsError ? RespondError(result) : Ok(new { confirmed = result.Value.Confirmed });
    }

    public sealed record LoginRequest([param: Required, EmailAddress] string Email, [param: Required] string Password);
    public sealed record ChangePasswordRequest([param: Required] string CurrentPassword, [param: Required] string NewPassword);
    public sealed record PasswordResetRequest([param: Required, EmailAddress] string Email);
    public sealed record ConfirmPasswordResetRequest([param: Required, EmailAddress] string Email,
        [param: Required] string Token, [param: Required] string NewPassword);
    public sealed record ConfirmEmailRequest([param: Required, EmailAddress] string Email, [param: Required] string Token);
}
