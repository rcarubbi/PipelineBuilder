using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;

namespace PipelineBuilder.Presentation;

public sealed class SwaggerBasicAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IUseCase<AuthenticateBasicInput, AuthenticateBasicOutput> authenticate)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header) ||
            !string.Equals(header.Scheme, AuthenticationSchemes.Basic, StringComparison.OrdinalIgnoreCase) ||
            header.Parameter is null)
            return AuthenticateResult.NoResult();
        try
        {
            var credentials = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter));
            var separator = credentials.IndexOf(':');
            if (separator < 1) return AuthenticateResult.Fail("Invalid Basic credentials.");
            var result = await authenticate.Handle(new(credentials[..separator], credentials[(separator + 1)..]), Context.RequestAborted);
            if (result.IsError || result.Value.Account is not { } account)
                return AuthenticateResult.Fail("Invalid email or password.");
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, account.Id.ToString()),
                new(ClaimTypes.Name, account.Email),
                new(ClaimTypes.Email, account.Email)
            };
            claims.AddRange(account.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
        }
        catch (FormatException)
        {
            return AuthenticateResult.Fail("Invalid Basic credentials.");
        }
    }
}
