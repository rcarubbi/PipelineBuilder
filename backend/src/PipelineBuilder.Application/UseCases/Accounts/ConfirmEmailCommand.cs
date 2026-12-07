using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record ConfirmEmailInput(string Email, string Token) : IInput;
public sealed record ConfirmEmailOutput(bool Confirmed);

public sealed class ConfirmEmailCommand(IAccountGateway accounts) : IUseCase<ConfirmEmailInput, ConfirmEmailOutput>
{
    public async Task<ErrorOr<ConfirmEmailOutput>> Handle(ConfirmEmailInput input, CancellationToken ct)
    {
        var result = await accounts.ConfirmEmail(input.Email, input.Token, ct);
        return result.IsError ? result.Errors : new ConfirmEmailOutput(result.Value);
    }
}
