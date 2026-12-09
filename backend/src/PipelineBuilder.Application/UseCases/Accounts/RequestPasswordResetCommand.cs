using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record RequestPasswordResetInput(string Email) : IInput;
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "S2094:Classes should not be empty",
    Justification = "The use-case contract requires a distinct success result with no payload.")]
public sealed record RequestPasswordResetOutput;

public sealed class RequestPasswordResetCommand(IAccountGateway accounts)
    : IUseCase<RequestPasswordResetInput, RequestPasswordResetOutput>
{
    public async Task<ErrorOr<RequestPasswordResetOutput>> Handle(RequestPasswordResetInput input, CancellationToken ct)
    {
        await accounts.SendPasswordReset(input.Email, ct);
        return new RequestPasswordResetOutput();
    }
}
