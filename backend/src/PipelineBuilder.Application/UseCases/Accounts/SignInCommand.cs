using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record SignInInput(string Email, string Password) : IInput;
public sealed record SignInOutput(AccountSession? Session);

public sealed class SignInCommand(IAccountGateway accounts) : IUseCase<SignInInput, SignInOutput>
{
    public async Task<ErrorOr<SignInOutput>> Handle(SignInInput input, CancellationToken ct) =>
        new SignInOutput(await accounts.SignIn(input.Email, input.Password, ct));
}
