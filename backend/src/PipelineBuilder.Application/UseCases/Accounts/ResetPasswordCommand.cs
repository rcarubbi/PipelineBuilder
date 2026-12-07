using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record ResetPasswordInput(string Email, string Token, string NewPassword) : IInput;
public sealed record ResetPasswordOutput(bool Reset);

public sealed class ResetPasswordCommand(IAccountGateway accounts) : IUseCase<ResetPasswordInput, ResetPasswordOutput>
{
    public async Task<ErrorOr<ResetPasswordOutput>> Handle(ResetPasswordInput input, CancellationToken ct)
    {
        var result = await accounts.ResetPassword(input.Email, input.Token, input.NewPassword, ct);
        return result.IsError ? result.Errors : new ResetPasswordOutput(result.Value);
    }
}
