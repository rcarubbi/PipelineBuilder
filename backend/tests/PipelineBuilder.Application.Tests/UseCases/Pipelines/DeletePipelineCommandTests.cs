using ErrorOr;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Pipelines;

[TestClass]
public sealed class DeletePipelineCommandTests
{
    private readonly Mock<IPipelineRepository> _repository = new();
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineSecretRepository> _secrets = new();
    private DeletePipelineCommand _sut = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    public DeletePipelineCommandTests() => CreateSut();

    private void CreateSut()
    {
        _repository.Reset(); _queries.Reset(); _secrets.Reset();
        _queries.Setup(q => q.GetAllPipelines(_ct)).ReturnsAsync([]);
        _secrets.Setup(repository => repository.DeleteAll(It.IsAny<Guid>(), _ct)).Returns(Task.CompletedTask);
        _sut = new(_repository.Object, _queries.Object, _secrets.Object);
    }

    [TestMethod]
    public async Task Handle_When_RepositoryRejectsDeletion_Then_PreservesConflict()
    {
        var id = Guid.NewGuid();
        _repository.Setup(r => r.Delete(id, 3, _ct)).ReturnsAsync(Error.Conflict("Pipeline.ActiveRuns", "Pipeline has active runs."));

        var result = await _sut.Handle(new(id, 3), _ct);

        result.FirstError.Code.ShouldBe("Pipeline.ActiveRuns");
    }

    [TestMethod]
    public async Task Handle_When_DeletionSucceeds_Then_ReturnsDeleted()
    {
        var id = Guid.NewGuid();
        _repository.Setup(r => r.Delete(id, 3, _ct)).ReturnsAsync(true);

        var result = await _sut.Handle(new(id, 3), _ct);

        result.Value.Deleted.ShouldBeTrue();
        _secrets.Verify(repository => repository.DeleteAll(id, _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_PipelineIsReferencedByCompletionTrigger_Then_RejectsDeletion()
    {
        var id = Guid.NewGuid();
        var watcher = Guid.NewGuid();
        var document = new DocumentRecord("Watcher", new(1, []), System.Text.Json.JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, Dictionary<string, string>>(), [
                new PipelineCompletionTriggerRecord("completion", id.ToString(), "Any", "Success", ["test"])]);
        _queries.Setup(q => q.GetAllPipelines(_ct)).ReturnsAsync([new(watcher, 1, document)]);

        var result = await _sut.Handle(new(id, 3), _ct);

        result.FirstError.Code.ShouldBe("Pipeline.HasTriggers");
        _repository.Verify(r => r.Delete(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ValidateAsync_When_IdOrRevisionMissing_Then_RejectsRequest()
    {
        var result = await new DeletePipelineValidator().ValidateAsync(new DeletePipelineInput(Guid.Empty, 0), _ct);

        result.IsValid.ShouldBeFalse();
    }
}
