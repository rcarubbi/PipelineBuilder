using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record RequestPasswordResetInput(string Email) : IInput;
public sealed record RequestPasswordResetOutput(bool Accepted);

public sealed class RequestPasswordResetCommand(IAccountGateway accounts)
    : IUseCase<RequestPasswordResetInput, RequestPasswordResetOutput>
{
    public async Task<ErrorOr<RequestPasswordResetOutput>> Handle(RequestPasswordResetInput input, CancellationToken ct)
    {
        await accounts.SendPasswordReset(input.Email, ct);
        return new RequestPasswordResetOutput(true);
    }
}
