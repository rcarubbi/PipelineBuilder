using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record SignOutInput : IInput;
public sealed record SignOutOutput(bool SignedOut);

public sealed class SignOutCommand(IAccountGateway accounts) : IUseCase<SignOutInput, SignOutOutput>
{
    public async Task<ErrorOr<SignOutOutput>> Handle(SignOutInput input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await accounts.SignOut();
        return new SignOutOutput(true);
    }
}
