using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Accounts)]
[Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
public sealed class AccountsController(IOptions<AuthenticationOptions> authenticationOptions) : ApiController
{
    [HttpGet]
    public async Task<ActionResult<AccountListResponse>> List(
        [FromServices] IUseCase<ListAccountsInput, ListAccountsOutput> list, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        return Respond(await list.Handle(new(), ct), output => new AccountListResponse(output.Accounts));
    }

    [HttpPost]
    public async Task<ActionResult<AccountRecord>> Create(CreateUserRequest request,
        [FromServices] IUseCase<CreateAccountInput, CreateAccountOutput> create, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        return Respond(await create.Handle(new(request.Email, request.Password, request.Role), ct), output => output.Account);
    }

    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<DeleteAccountResponse>> Delete(Guid id,
        [FromServices] IUseCase<DeleteAccountInput, DeleteAccountOutput> delete, CancellationToken ct)
    {
        if (authenticationOptions.Value.UsesJwt) return NotFound();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId)) return Unauthorized();
        return Respond(await delete.Handle(new(id, actorId), ct), output => new DeleteAccountResponse(output.Deleted));
    }

    public sealed record AccountListResponse(AccountRecord[] Users);
    public sealed record DeleteAccountResponse(bool Deleted);
    public sealed record CreateUserRequest([param: Required, EmailAddress] string Email,
        [param: Required] string Password, [param: Required] string Role);
}
