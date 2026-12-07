using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record GetAccountSessionInput(string UserId) : IInput;
public sealed record GetAccountSessionOutput(AccountSession? Session);

public sealed class GetAccountSessionQuery(IAccountGateway accounts) : IUseCase<GetAccountSessionInput, GetAccountSessionOutput>
{
    public async Task<ErrorOr<GetAccountSessionOutput>> Handle(GetAccountSessionInput input, CancellationToken ct) =>
        new GetAccountSessionOutput(await accounts.GetSession(input.UserId, ct));
}
