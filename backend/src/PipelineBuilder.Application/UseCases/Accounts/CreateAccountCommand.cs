using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record CreateAccountInput(string Email, string Password, string Role) : IInput;
public sealed record CreateAccountOutput(AccountRecord Account);

public sealed class CreateAccountCommand(IAccountGateway accounts) : IUseCase<CreateAccountInput, CreateAccountOutput>
{
    public async Task<ErrorOr<CreateAccountOutput>> Handle(CreateAccountInput input, CancellationToken ct)
    {
        var result = await accounts.CreateUser(input.Email, input.Password, input.Role, ct);
        return result.IsError ? result.Errors : new CreateAccountOutput(result.Value);
    }
}
