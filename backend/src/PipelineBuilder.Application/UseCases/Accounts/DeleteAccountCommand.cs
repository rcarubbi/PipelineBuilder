using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record DeleteAccountInput(Guid UserId, Guid ActorId) : IInput;
public sealed record DeleteAccountOutput(bool Deleted);

public sealed class DeleteAccountCommand(IAccountGateway accounts) : IUseCase<DeleteAccountInput, DeleteAccountOutput>
{
    public async Task<ErrorOr<DeleteAccountOutput>> Handle(DeleteAccountInput input, CancellationToken ct)
    {
        var result = await accounts.DeleteUser(input.UserId, input.ActorId, ct);
        return result.IsError ? result.Errors : new DeleteAccountOutput(result.Value);
    }
}
