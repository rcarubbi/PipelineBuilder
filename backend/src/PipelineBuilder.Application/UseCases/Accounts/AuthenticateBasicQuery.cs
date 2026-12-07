using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record AuthenticateBasicInput(string Email, string Password) : IInput;
public sealed record AuthenticateBasicOutput(AccountIdentity? Account);

public sealed class AuthenticateBasicQuery(IAccountGateway accounts) : IUseCase<AuthenticateBasicInput, AuthenticateBasicOutput>
{
    public async Task<ErrorOr<AuthenticateBasicOutput>> Handle(AuthenticateBasicInput input, CancellationToken ct) =>
        new AuthenticateBasicOutput(await accounts.AuthenticateBasic(input.Email, input.Password, ct));
}
