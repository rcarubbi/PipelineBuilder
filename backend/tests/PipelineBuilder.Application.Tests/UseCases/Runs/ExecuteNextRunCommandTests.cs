using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Runs;

[TestClass]
public sealed class ExecuteNextRunCommandTests
{
    private readonly Mock<IPipelineRepository> _repository = new();
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineFiles> _files = new();
    private readonly Mock<IManagedFileCatalog> _catalog = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<ICommandTransaction> _transaction = new();
    private readonly Mock<IRunFailureAlerts> _failureAlerts = new();
    private readonly Mock<IRunStopSubscriptions> _stopSubscriptions = new();
    private readonly Mock<IPipelineSecretRepository> _secrets = new();
    private readonly FinalizedRunOutput _output = new("customers.csv", 42);
    private ExecuteNextRunCommand _sut = null!;
    private ClaimedRunRecord _run = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;

    public ExecuteNextRunCommandTests() => CreateSut();

    private void CreateSut()
    {
        _repository.Reset(); _queries.Reset(); _files.Reset(); _catalog.Reset(); _unitOfWork.Reset(); _transaction.Reset();
        _failureAlerts.Reset(); _stopSubscriptions.Reset(); _secrets.Reset();
        var definition = new DefinitionRecord(1, [
            TestSteps.CsvIn("input", "input.csv", [new("id", ColumnTypeRecord.Int64)]),
            TestSteps.CsvOut("output", "output.csv")
        ]);
        _run = new ClaimedRunRecord(Guid.NewGuid(), Guid.NewGuid(), 2,
            new RunSnapshotRecord(definition, "test", new(), "1"));
        _queries.Setup(queries => queries.GetPipelineName(_run.PipelineId, _ct)).ReturnsAsync("Customers");
        _repository.Setup(repository => repository.IsExecutionAbortRequested(_run.Id, _ct)).ReturnsAsync(false);
        _repository.Setup(repository => repository.IsStopRequested(_run.Id, _ct)).ReturnsAsync(false);
        _repository.Setup(repository => repository.LockRun(_run.Id, _ct)).Returns(Task.CompletedTask);
        _repository.Setup(repository => repository.GetRunState(_run.Id, _ct))
            .ReturnsAsync(new RunExecutionState("Running", "None", false, null));
        _repository.Setup(repository => repository.ClaimNext(_ct, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(_run);
        _secrets.Setup(repository => repository.GetValues(_run.PipelineId, "test", It.IsAny<IReadOnlyCollection<string>>(), _ct))
            .ReturnsAsync(new Dictionary<string, string>(StringComparer.Ordinal));
        _repository.Setup(repository => repository.RecordStepLog(_run.Id, It.IsAny<StepExecutionLogRecord>(), _ct))
            .Returns(Task.CompletedTask);
        _repository.Setup(repository => repository.LockTriggerGraph(_ct)).Returns(Task.CompletedTask);
        _repository.Setup(repository => repository.Complete(_run.Id, It.IsAny<string>(),
            It.IsAny<ExecutionResultRecord?>(), It.IsAny<string?>(), It.IsAny<string?>(), _ct)).ReturnsAsync(true);
        _files.Setup(files => files.Execute(_run.Id, definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(),
            It.IsAny<Func<CancellationToken, Task<bool>>>(),
            It.IsAny<Func<CancellationToken, Task<bool>>?>(),
            It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ReturnsAsync(new ExecutionResultRecord(4, 4));
        _catalog.Setup(catalog => catalog.PublishOutput(_run.Id, _output, _ct)).Returns(Task.CompletedTask);
        _unitOfWork.Setup(unit => unit.Begin(_ct)).ReturnsAsync(_transaction.Object);
        _transaction.Setup(transaction => transaction.Commit(_ct)).Returns(Task.CompletedTask);
        _transaction.Setup(transaction => transaction.DisposeAsync()).Returns(ValueTask.CompletedTask);
        _failureAlerts.Setup(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct)).Returns(Task.CompletedTask);
        _stopSubscriptions.Setup(subscriptions => subscriptions.Open(_run, It.IsAny<IReadOnlyDictionary<string, string>>(), _ct)).Returns(Task.CompletedTask);
        _stopSubscriptions.Setup(subscriptions => subscriptions.Close(_run.Id)).Returns(Task.CompletedTask);
        _sut = new(_repository.Object, new RunAdmission(_repository.Object), _queries.Object, _files.Object, _catalog.Object,
            _unitOfWork.Object, _failureAlerts.Object, _stopSubscriptions.Object, _secrets.Object, NullLogger<ExecuteNextRunCommand>.Instance);
    }

    [TestMethod]
    public async Task Handle_WhenRunSucceeds_ThenPublishesOutputsAndCompletesWithoutAlert()
    {
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<Func<CancellationToken, Task<bool>>>(),
            It.IsAny<Func<CancellationToken, Task<bool>>?>(),
            It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ReturnsAsync(new ExecutionResultRecord(4, 4) { Output = _output });
        var sequence = new MockSequence();
        _unitOfWork.InSequence(sequence).Setup(unit => unit.Begin(_ct)).ReturnsAsync(_transaction.Object);
        _repository.InSequence(sequence).Setup(repository => repository.LockRun(_run.Id, _ct)).Returns(Task.CompletedTask);
        _repository.InSequence(sequence).Setup(repository => repository.GetRunState(_run.Id, _ct))
            .ReturnsAsync(new RunExecutionState("Running", "None", false, null));
        _catalog.InSequence(sequence).Setup(catalog => catalog.PublishOutput(_run.Id, _output, _ct)).Returns(Task.CompletedTask);
        _repository.InSequence(sequence).Setup(repository => repository.IsStopRequested(_run.Id, _ct)).ReturnsAsync(false);
        _repository.InSequence(sequence).Setup(repository => repository.Complete(_run.Id, "Succeeded",
            It.IsAny<ExecutionResultRecord?>(), null, null, _ct)).ReturnsAsync(true);
        _transaction.InSequence(sequence).Setup(transaction => transaction.Commit(_ct)).Returns(Task.CompletedTask);

        var result = await _sut.Handle(new(), _ct);

        result.Value.Executed.ShouldBeTrue();
        _catalog.Verify(catalog => catalog.PublishOutput(_run.Id, _output, _ct), Times.Once);
        _repository.Verify(repository => repository.Complete(_run.Id, "Succeeded", It.IsAny<ExecutionResultRecord>(),
            null, null, _ct), Times.Once);
        _failureAlerts.Verify(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct), Times.Never);
        _transaction.Verify(transaction => transaction.Commit(_ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_WhenReferencedSecretIsMissing_ThenFailsBeforeOpeningProviders()
    {
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new PostgresProviderRecord("postgres", "db.example", "5432", "sales", "reader",
                "${secret.DB_PASSWORD}", "Require", "SELECT 1", [])),
            new WriteRecord("write", new CsvProviderRecord("output", "out.csv", []))
        ]);
        _run = _run with { Snapshot = _run.Snapshot with { Definition = definition } };
        _repository.Setup(repository => repository.ClaimNext(_ct, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(_run);
        _secrets.Setup(repository => repository.GetValues(_run.PipelineId, "test", It.IsAny<IReadOnlyCollection<string>>(), _ct))
            .ReturnsAsync(new Dictionary<string, string>(StringComparer.Ordinal));

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Complete(_run.Id, "Failed", null,
            It.Is<string>(message => message.Contains("DB_PASSWORD", StringComparison.Ordinal)), "postgres", _ct), Times.Once);
        _files.Verify(files => files.Execute(It.IsAny<Guid>(), It.IsAny<DefinitionRecord>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(),
            It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<Func<CancellationToken, Task<bool>>>(),
            It.IsAny<Func<CancellationToken, Task<bool>>?>(), It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _stopSubscriptions.Verify(subscriptions => subscriptions.Open(It.IsAny<ClaimedRunRecord>(),
            It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenExecutionReturnsNoFile_ThenCompletesWithoutCatalogPublication()
    {
        var result = await _sut.Handle(new(), _ct);

        result.Value.Executed.ShouldBeTrue();
        _repository.Verify(repository => repository.Complete(_run.Id, "Succeeded", It.IsAny<ExecutionResultRecord>(), null, null, _ct), Times.Once);
        _catalog.Verify(catalog => catalog.PublishOutput(_run.Id, It.IsAny<FinalizedRunOutput>(), _ct), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenSuccessMatchesCompletionTrigger_ThenQueuesDownstreamWithParentRunId()
    {
        var targetId = ConfigureCompletionTrigger("Success", "Any");
        RunSnapshotRecord? queuedSnapshot = null;
        _repository.Setup(repository => repository.Enqueue(targetId, 1, It.IsAny<RunSnapshotRecord>(), _ct, _run.Id))
            .Callback<Guid, int, RunSnapshotRecord, CancellationToken, Guid?, RunOverlapPolicy>((_, _, snapshot, _, _, _) => queuedSnapshot = snapshot)
            .ReturnsAsync(new RunRecord(Guid.NewGuid(), targetId, 1, "test", "Queued", DateTimeOffset.UtcNow, null, null, 0, 0, null, null));

        await _sut.Handle(new(), _ct);

        queuedSnapshot!.Trigger.ShouldBe(RunTriggers.PipelineCompleted("completion", _run.Id, "Success"));
        _repository.Verify(repository => repository.Enqueue(targetId, 1, It.IsAny<RunSnapshotRecord>(), _ct, _run.Id), Times.Once);
    }

    [TestMethod]
    public async Task Handle_WhenErrorMatchesCompletionTrigger_ThenQueuesDownstreamAfterFailure()
    {
        var targetId = ConfigureCompletionTrigger("Error", "test");
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ThrowsAsync(new PipelineDataException("Input failed.", "input"));
        _repository.Setup(repository => repository.Enqueue(targetId, 1, It.IsAny<RunSnapshotRecord>(), _ct, _run.Id))
            .ReturnsAsync(new RunRecord(Guid.NewGuid(), targetId, 1, "test", "Queued", DateTimeOffset.UtcNow, null, null, 0, 0, null, null));

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Enqueue(targetId, 1,
            It.Is<RunSnapshotRecord>(snapshot => snapshot.Trigger == RunTriggers.PipelineCompleted("completion", _run.Id, "Error")),
            _ct, _run.Id), Times.Once);
    }

    [TestMethod]
    public async Task Handle_WhenCompletionTriggerEnvironmentDoesNotMatch_ThenDoesNotQueueDownstream()
    {
        var targetId = ConfigureCompletionTrigger("Success", "production");

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Enqueue(targetId, It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(),
            It.IsAny<CancellationToken>(), It.IsAny<Guid?>()), Times.Never);
    }

    private Guid ConfigureCompletionTrigger(string result, string sourceEnvironment)
    {
        var targetId = Guid.NewGuid();
        var target = new SavedPipelineRecord(targetId, 1, new DocumentRecord("Downstream",
            new(1, [TestSteps.CsvIn("input", "input.csv", [new("id", ColumnTypeRecord.Int64)]), TestSteps.CsvOut("output", "output.csv")]),
            System.Text.Json.JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() },
            [new PipelineCompletionTriggerRecord("completion", _run.PipelineId.ToString(),
                sourceEnvironment, result, ["test"])]));
        _queries.Setup(queries => queries.CountPipelines(_ct)).ReturnsAsync(1);
        _queries.Setup(queries => queries.GetPipelines(0, 100, _ct))
            .ReturnsAsync([new PipelineSummaryRecord(targetId, target.Document.Name, target.Revision, ["test"])]);
        _queries.Setup(queries => queries.GetPipeline(targetId, _ct)).ReturnsAsync(target);
        return targetId;
    }

    [TestMethod]
    public async Task Handle_WhenPipelineFails_ThenCommitsFailureAndAlertTogether()
    {
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ThrowsAsync(new PipelineDataException("Input failed.", "input"));
        var sequence = new MockSequence();
        _unitOfWork.InSequence(sequence).Setup(unit => unit.Begin(_ct)).ReturnsAsync(_transaction.Object);
        _repository.InSequence(sequence).Setup(repository => repository.LockRun(_run.Id, _ct)).Returns(Task.CompletedTask);
        _repository.InSequence(sequence).Setup(repository => repository.GetRunState(_run.Id, _ct))
            .ReturnsAsync(new RunExecutionState("Running", "None", false, null));
        _repository.InSequence(sequence).Setup(repository => repository.Complete(_run.Id, "Failed", null, "Input failed.", "input", _ct))
            .ReturnsAsync(true);
        _failureAlerts.InSequence(sequence).Setup(alerts => alerts.Queue(
                new RunFailureAlertRecord(_run.Id, _run.PipelineId, "Customers", _run.Revision, "test", RunTriggers.Manual,
                    "input", "Input failed."), _ct))
            .Returns(Task.CompletedTask);
        _transaction.InSequence(sequence).Setup(transaction => transaction.Commit(_ct)).Returns(Task.CompletedTask);

        await _sut.Handle(new(), _ct);

        _failureAlerts.Verify(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_WhenFinishingRun_ThenLocksBeforeReadingStopStateAndCompleting()
    {
        var sequence = new MockSequence();
        _repository.InSequence(sequence).Setup(repository => repository.LockRun(_run.Id, _ct)).Returns(Task.CompletedTask);
        _repository.InSequence(sequence).Setup(repository => repository.GetRunState(_run.Id, _ct))
            .ReturnsAsync(new RunExecutionState("Running", "None", false, null));
        _repository.InSequence(sequence).Setup(repository => repository.IsStopRequested(_run.Id, _ct)).ReturnsAsync(true);
        _repository.InSequence(sequence).Setup(repository => repository.Complete(_run.Id, "Stopped",
            It.IsAny<ExecutionResultRecord>(), null, null, _ct)).ReturnsAsync(true);

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.LockRun(_run.Id, _ct), Times.Once);
        _repository.Verify(repository => repository.Complete(_run.Id, "Stopped",
            It.IsAny<ExecutionResultRecord>(), null, null, _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_WhenStopDrainFails_ThenFailsAndQueuesErrorTrigger()
    {
        var targetId = ConfigureCompletionTrigger("Error", "test");
        _repository.Setup(repository => repository.IsStopRequested(_run.Id, _ct)).ReturnsAsync(true);
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>>(), It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ThrowsAsync(new PipelineDataException("Flush failed.", "output"));
        _repository.Setup(repository => repository.Enqueue(targetId, 1, It.IsAny<RunSnapshotRecord>(), _ct, _run.Id))
            .ReturnsAsync(new RunRecord(Guid.NewGuid(), targetId, 1, "test", "Queued", DateTimeOffset.UtcNow, null, null, 0, 0, null, null));

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Complete(_run.Id, "Failed", null, "Flush failed.", "output", _ct), Times.Once);
        _repository.Verify(repository => repository.Complete(_run.Id, "Stopped", It.IsAny<ExecutionResultRecord?>(),
            It.IsAny<string?>(), It.IsAny<string?>(), _ct), Times.Never);
        _repository.Verify(repository => repository.Enqueue(targetId, 1,
            It.Is<RunSnapshotRecord>(snapshot => snapshot.Trigger == RunTriggers.PipelineCompleted("completion", _run.Id, "Error")),
            _ct, _run.Id), Times.Once);
    }

    [TestMethod]
    public async Task Handle_WhenStopDrainsSuccessfully_ThenPublishesWithoutCompletionTrigger()
    {
        _repository.Setup(repository => repository.IsStopRequested(_run.Id, _ct)).ReturnsAsync(true);
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>>(), It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ReturnsAsync(new ExecutionResultRecord(4, 4) { Output = _output });

        await _sut.Handle(new(), _ct);

        _catalog.Verify(catalog => catalog.PublishOutput(_run.Id, _output, _ct), Times.Once);
        _repository.Verify(repository => repository.Complete(_run.Id, "Stopped", It.IsAny<ExecutionResultRecord>(),
            null, null, _ct), Times.Once);
        _repository.Verify(repository => repository.LockTriggerGraph(_ct), Times.Never);
        _failureAlerts.Verify(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenRunIsCancelled_ThenDoesNotQueueFailureAlert()
    {
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ThrowsAsync(new OperationCanceledException("Run cancelled."));

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Complete(_run.Id, "Cancelled", null, null, null, _ct), Times.Once);
        _catalog.Verify(catalog => catalog.PublishOutput(_run.Id, It.IsAny<FinalizedRunOutput>(), _ct), Times.Never);
        _failureAlerts.Verify(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenStopSubscriptionIsLost_ThenFinalizesInterruptionAfterExecutionExits()
    {
        _repository.Setup(repository => repository.GetRunState(_run.Id, _ct))
            .ReturnsAsync(new RunExecutionState("Running", "None", true, "The Stop subscription was lost."));
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(),
            It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ThrowsAsync(new OperationCanceledException("Run interrupted."));

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Complete(_run.Id, "Interrupted", null,
            "The Stop subscription was lost.", null, _ct), Times.Once);
        _repository.Verify(repository => repository.Complete(_run.Id, "Cancelled", null,
            It.IsAny<string?>(), It.IsAny<string?>(), _ct), Times.Never);
        _failureAlerts.Verify(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenInterruptionWinsBeforeOutputPublication_ThenDoesNotPublishOrTriggerSuccess()
    {
        _repository.Setup(repository => repository.GetRunState(_run.Id, _ct))
            .ReturnsAsync(new RunExecutionState("Running", "None", true, "The Stop subscription was lost."));
        _files.Setup(files => files.Execute(_run.Id, _run.Snapshot.Definition, It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<IReadOnlyList<EnvironmentExpressionRecord>>(), It.IsAny<IReadOnlyList<VariableRecord>>(), It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>?>(),
                It.IsAny<Func<StepExecutionLogRecord, CancellationToken, Task>?>(), _ct))
            .ReturnsAsync(new ExecutionResultRecord(4, 4) { Output = _output });

        await _sut.Handle(new(), _ct);

        _repository.Verify(repository => repository.Complete(_run.Id, "Interrupted", It.Is<ExecutionResultRecord>(result => result.RowsRead == 4),
            "The Stop subscription was lost.", null, _ct), Times.Once);
        _catalog.Verify(catalog => catalog.PublishOutput(_run.Id, _output, _ct), Times.Never);
        _repository.Verify(repository => repository.LockTriggerGraph(_ct), Times.Never);
    }
}
