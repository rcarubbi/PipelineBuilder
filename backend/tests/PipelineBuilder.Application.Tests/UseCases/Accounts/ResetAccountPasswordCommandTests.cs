using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Accounts;

[TestClass]
public sealed class ResetAccountPasswordCommandTests
{
    private readonly Mock<IAccountGateway> _accounts = new();
    private ResetAccountPasswordCommand _sut = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;

    public ResetAccountPasswordCommandTests() => CreateSut();

    private void CreateSut() => _sut = new(_accounts.Object);

    [TestMethod]
    public async Task Handle_WhenAdministratorResetsPassword_ThenDelegatesTheAccountAndNewPassword()
    {
        _accounts.Setup(accounts => accounts.ResetPasswordByAdmin("user@example.test", "New-Correct-123!", _ct))
            .ReturnsAsync(true);

        var result = await _sut.Handle(new("user@example.test", "New-Correct-123!"), _ct);

        result.Value.Reset.ShouldBeTrue();
    }
}
