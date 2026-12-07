using ErrorOr;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Accounts;

[TestClass]
public sealed class CreateInitialAdminCommandTests
{
    private readonly Mock<IAccountGateway> _accounts = new();
    private CreateInitialAdminCommand _sut = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;

    public CreateInitialAdminCommandTests() => CreateSut();

    private void CreateSut() => _sut = new(_accounts.Object);

    [TestMethod]
    public async Task Handle_WhenInitialAdminCanBeCreated_ThenReturnsTheCreatedAccount()
    {
        var account = new AccountRecord(Guid.NewGuid(), "admin@example.test", [PipelineRoles.Admin], null, true);
        _accounts.Setup(accounts => accounts.CreateInitialAdmin("admin@example.test", "Correct-Horse-123!", _ct))
            .ReturnsAsync(account);

        var result = await _sut.Handle(new("admin@example.test", "Correct-Horse-123!"), _ct);

        result.Value.Account.ShouldBe(account);
    }
}
