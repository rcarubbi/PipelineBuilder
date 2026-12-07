using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record CreateInitialAdminInput(string Email, string Password) : IInput;
public sealed record CreateInitialAdminOutput(AccountRecord Account);

public sealed class CreateInitialAdminCommand(IAccountGateway accounts)
    : IUseCase<CreateInitialAdminInput, CreateInitialAdminOutput>
{
    public async Task<ErrorOr<CreateInitialAdminOutput>> Handle(CreateInitialAdminInput input, CancellationToken ct)
    {
        var result = await accounts.CreateInitialAdmin(input.Email, input.Password, ct);
        return result.IsError ? result.Errors : new CreateInitialAdminOutput(result.Value);
    }
}
