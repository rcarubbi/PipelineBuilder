using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
public sealed class PipelineSecretProtectorTests
{
    private static readonly PipelineSecretProtector _sut = CreateProtector();

    [TestMethod]
    public void Protect_WhenStored_ThenEncryptsAndAuthenticatesItsPipelineEnvironmentAndName()
    {
        var pipelineId = Guid.NewGuid();
        const string environment = "production";
        const string name = "API_TOKEN";
        const string value = "private-token-value";
        var encrypted = _sut.Protect(pipelineId, environment, name, value);

        encrypted.ShouldNotBe(Encoding.UTF8.GetBytes(value));
        _sut.Unprotect(pipelineId, environment, name, encrypted).ShouldBe(value);
        Should.Throw<InvalidOperationException>(() => _sut.Unprotect(pipelineId, "test", name, encrypted));
        Should.Throw<InvalidOperationException>(() => _sut.Unprotect(pipelineId, environment, "OTHER_TOKEN", encrypted));
    }

    [TestMethod]
    public void Unprotect_WhenPayloadIsChanged_ThenRejectsIt()
    {
        var pipelineId = Guid.NewGuid();
        var encrypted = _sut.Protect(pipelineId, "test", "TOKEN", "private-token-value");
        encrypted[^1] ^= 0x40;

        Should.Throw<InvalidOperationException>(() => _sut.Unprotect(pipelineId, "test", "TOKEN", encrypted));
    }

    private static PipelineSecretProtector CreateProtector() => new(Options.Create(new PipelineSecretsOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
    }));
}
