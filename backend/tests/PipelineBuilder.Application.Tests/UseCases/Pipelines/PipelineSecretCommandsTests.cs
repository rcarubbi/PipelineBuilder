using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Pipelines;

[TestClass]
public sealed class PipelineSecretCommandsTests
{
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineRepository> _pipelines = new();
    private readonly Mock<IPipelineSecretRepository> _secrets = new();
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    private readonly Guid _pipelineId = Guid.NewGuid();
    private DocumentRecord _document = null!;

    public PipelineSecretCommandsTests() => CreateSut();

    private void CreateSut()
    {
        _queries.Reset(); _pipelines.Reset(); _secrets.Reset();
        _document = new DocumentRecord("Test", new(1, [
            new ReadRecord("read", new PostgresProviderRecord("postgres", "db", "5432", "sales", "reader",
                "${secret.DB_PASSWORD}", "Require", "SELECT 1", [])),
            new WriteRecord("write", new CsvProviderRecord("csv", "out.csv", []))
        ]), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new() { ["test"] = new() });
        _queries.Setup(queries => queries.GetPipeline(_pipelineId, _ct)).ReturnsAsync(new SavedPipelineRecord(_pipelineId, 1, _document));
        _pipelines.Setup(repository => repository.LockTriggerGraph(_ct)).Returns(Task.CompletedTask);
        _secrets.Setup(repository => repository.ListNames(_pipelineId, "test", _ct)).ReturnsAsync(["UNUSED"]);
        _secrets.Setup(repository => repository.Delete(_pipelineId, "test", "UNUSED", _ct)).ReturnsAsync(true);
    }

    [TestMethod]
    public async Task List_WhenSecretIsReferenced_ThenReturnsOnlyItsNameAndUsage()
    {
        _secrets.Setup(repository => repository.ListNames(_pipelineId, "test", _ct)).ReturnsAsync(["UNUSED"]);
        var sut = new ListPipelineSecretsQuery(_queries.Object, _secrets.Object);

        var result = await sut.Handle(new(_pipelineId, "test"), _ct);

        result.Value.Secrets.Select(secret => (secret.Name, secret.Configured)).ShouldBe([
            ("DB_PASSWORD", false), ("UNUSED", true)
        ]);
        result.Value.Secrets[0].ReferencedBy.ShouldBe(["postgres"]);
        result.Value.Secrets[1].ReferencedBy.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Set_WhenEnvironmentExists_ThenStoresValueForThatPipelineEnvironment()
    {
        var sut = new SetPipelineSecretCommand(_queries.Object, _pipelines.Object, _secrets.Object);

        var result = await sut.Handle(new(_pipelineId, "test", "DB_PASSWORD", "private-value"), _ct);

        result.Value.Saved.ShouldBeTrue();
        _secrets.Verify(repository => repository.Set(_pipelineId, "test", "DB_PASSWORD", "private-value", _ct), Times.Once);
    }

    [TestMethod]
    public async Task Delete_WhenSecretIsReferenced_ThenRejectsDeletionAndNamesItsBlock()
    {
        var sut = new DeletePipelineSecretCommand(_queries.Object, _pipelines.Object, _secrets.Object);

        var result = await sut.Handle(new(_pipelineId, "test", "DB_PASSWORD"), _ct);

        result.FirstError.Code.ShouldBe(PipelineSecretErrorCodes.InUse);
        result.FirstError.Description.ShouldContain("postgres");
        _secrets.Verify(repository => repository.Delete(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), _ct), Times.Never);
    }

    [TestMethod]
    public async Task Delete_WhenSecretIsUnused_ThenRemovesOnlyThatEnvironmentValue()
    {
        var sut = new DeletePipelineSecretCommand(_queries.Object, _pipelines.Object, _secrets.Object);

        var result = await sut.Handle(new(_pipelineId, "test", "UNUSED"), _ct);

        result.Value.Deleted.ShouldBeTrue();
        _secrets.Verify(repository => repository.Delete(_pipelineId, "test", "UNUSED", _ct), Times.Once);
    }
}
