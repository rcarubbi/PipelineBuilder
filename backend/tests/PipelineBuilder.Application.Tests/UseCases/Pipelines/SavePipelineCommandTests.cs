using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using PipelineBuilder.Application.Validation;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Pipelines;

[TestClass]
public sealed class SavePipelineCommandTests
{
    private readonly Mock<IPipelineRepository> _repository = new();
    private readonly Mock<IScheduleQueries> _schedules = new();
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineSecretRepository> _secrets = new();
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    private readonly Guid _pipelineId = Guid.NewGuid();
    private SavePipelineCommand _sut = null!;

    public SavePipelineCommandTests() => CreateSut();

    private void CreateSut()
    {
        _repository.Reset(); _schedules.Reset(); _queries.Reset(); _secrets.Reset();
        _repository.Setup(repository => repository.LockTriggerGraph(_ct)).Returns(Task.CompletedTask);
        _queries.Setup(queries => queries.CountPipelines(_ct)).ReturnsAsync(0);
        _sut = new(_repository.Object, _schedules.Object, _queries.Object, _secrets.Object);
    }

    [TestMethod]
    public async Task Handle_WhenEnvironmentIsRemoved_ThenDeletesOnlyItsSecrets()
    {
        var oldDocument = Document(new() { ["development"] = new(), ["production"] = new() });
        var updatedDocument = Document(new() { ["production"] = new() });
        _queries.Setup(queries => queries.GetPipeline(_pipelineId, _ct)).ReturnsAsync(new SavedPipelineRecord(_pipelineId, 3, oldDocument));
        _repository.Setup(repository => repository.Save(_pipelineId, 3, It.IsAny<DocumentRecord>(), _ct))
            .ReturnsAsync(new SavedPipelineRecord(_pipelineId, 4, updatedDocument));

        var result = await _sut.Handle(new(_pipelineId, 3, updatedDocument), _ct);

        result.IsError.ShouldBeFalse();
        _secrets.Verify(repository => repository.DeleteEnvironments(_pipelineId,
            It.Is<IReadOnlyCollection<string>>(environments => environments.SequenceEqual(new[] { "development" })), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Validate_WhenEnvironmentNameIsTooLong_ThenRejectsIt()
    {
        var document = Document(new() { [new string('e', 129)] = new() });

        var result = await new DocumentValidator().ValidateAsync(document, _ct);

        result.Errors.ShouldContain(error => error.ErrorMessage == "Environment names must be at most 128 characters.");
    }

    private static DocumentRecord Document(Dictionary<string, Dictionary<string, string>> environments) => new("Test", new(1, [
        new ReadRecord("read", new CsvProviderRecord("source", "input.csv", [new("id", ColumnTypeRecord.Int64)])),
        new WriteRecord("write", new CsvProviderRecord("destination", "output.csv", []))
    ]), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), environments);
}
