using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Accounts;

public sealed record ListAccountsInput : IInput;
public sealed record ListAccountsOutput(AccountRecord[] Accounts);

public sealed class ListAccountsQuery(IAccountGateway accounts) : IUseCase<ListAccountsInput, ListAccountsOutput>
{
    public async Task<ErrorOr<ListAccountsOutput>> Handle(ListAccountsInput input, CancellationToken ct) =>
        new ListAccountsOutput(await accounts.GetUsers(ct));
}
