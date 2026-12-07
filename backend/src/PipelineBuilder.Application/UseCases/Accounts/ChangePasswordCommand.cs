using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record ChangePasswordInput(string UserId, string CurrentPassword, string NewPassword) : IInput;
public sealed record ChangePasswordOutput(bool Changed);

public sealed class ChangePasswordCommand(IAccountGateway accounts) : IUseCase<ChangePasswordInput, ChangePasswordOutput>
{
    public async Task<ErrorOr<ChangePasswordOutput>> Handle(ChangePasswordInput input, CancellationToken ct)
    {
        var result = await accounts.ChangePassword(input.UserId, input.CurrentPassword, input.NewPassword, ct);
        return result.IsError ? result.Errors : new ChangePasswordOutput(result.Value);
    }
}
