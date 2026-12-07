using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record ResetAccountPasswordInput(string Email, string NewPassword) : IInput;
public sealed record ResetAccountPasswordOutput(bool Reset);

public sealed class ResetAccountPasswordCommand(IAccountGateway accounts)
    : IUseCase<ResetAccountPasswordInput, ResetAccountPasswordOutput>
{
    public async Task<ErrorOr<ResetAccountPasswordOutput>> Handle(ResetAccountPasswordInput input, CancellationToken ct)
    {
        var result = await accounts.ResetPasswordByAdmin(input.Email, input.NewPassword, ct);
        return result.IsError ? result.Errors : new ResetAccountPasswordOutput(result.Value);
    }
}
