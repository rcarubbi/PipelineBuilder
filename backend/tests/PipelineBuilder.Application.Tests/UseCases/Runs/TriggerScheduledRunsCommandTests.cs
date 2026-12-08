using System.Text.Json;
using ErrorOr;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Runs;

[TestClass]
public sealed class TriggerScheduledRunsCommandTests
{
    private readonly Mock<IScheduleQueries> _schedules = new();
    private readonly Mock<IScheduleRepository> _scheduleRepository = new();
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineRepository> _repository = new();
    private readonly Mock<ICronExpressions> _cron = new();
    private readonly Mock<IRunFailureAlerts> _failureAlerts = new();
    private TriggerScheduledRunsCommand _sut = null!;
    private SavedPipelineRecord _pipeline = null!;
    private ScheduleRecord _schedule = null!;
    private DateTimeOffset _firedAt;
    private DateTimeOffset _occurrence;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    public TriggerScheduledRunsCommandTests() => CreateSut();

    private void CreateSut()
    {
        _schedules.Reset(); _scheduleRepository.Reset(); _queries.Reset(); _repository.Reset(); _cron.Reset(); _failureAlerts.Reset();
        _pipeline = new(Guid.NewGuid(), 4, new("Customers", new(1, [TestSteps.CsvIn("csv", "${INPUT}", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "out.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() { ["INPUT"] = "in.csv" }, ["broken"] = new() }));
        _occurrence = new(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);
        _firedAt = _occurrence.AddMinutes(1);
        _schedule = new(Guid.NewGuid(), "nightly", "0 2 * * *", true, 1,
            [new(_pipeline.Id, "Customers", "test", _occurrence.AddDays(-10))], _occurrence.AddDays(-1));
        _schedules.Setup(s => s.GetSchedule(_schedule.Id, _ct)).ReturnsAsync(() => _schedule);
        _scheduleRepository.Setup(r => r.LockForTrigger(_schedule.Id, _ct)).Returns(Task.CompletedTask);
        _scheduleRepository.Setup(r => r.SetLastFiredAt(_schedule.Id, _occurrence, _ct)).Returns(Task.CompletedTask);
        _cron.Setup(c => c.GetLatestOccurrence(_schedule.CronExpression, _schedule.LastFiredAt, _firedAt)).Returns(_occurrence);
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);
        _repository.Setup(r => r.Enqueue(_pipeline.Id, 4, It.IsAny<RunSnapshotRecord>(), _ct, null, RunOverlapPolicy.SkipIfActive))
            .ReturnsAsync(new RunRecord(Guid.NewGuid(), _pipeline.Id, 4, "test", "Queued", DateTimeOffset.UtcNow, null, null, 0, 0, null, null));
        _repository.Setup(r => r.RecordRejected(_pipeline.Id, 4, It.IsAny<string>(), "Scheduled: nightly",
                It.IsAny<string>(), _ct))
            .ReturnsAsync((Guid pipelineId, int revision, string environment, string trigger, string error, CancellationToken _) =>
                new RunRecord(Guid.NewGuid(), pipelineId, revision, environment, "Failed", DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0, 0, error, null, trigger));
        _failureAlerts.Setup(alerts => alerts.Queue(It.IsAny<RunFailureAlertRecord>(), _ct)).Returns(Task.CompletedTask);
        _sut = new(_schedules.Object, _scheduleRepository.Object, _queries.Object, _repository.Object, new RunAdmission(_repository.Object), _cron.Object,
            _failureAlerts.Object, NullLogger<TriggerScheduledRunsCommand>.Instance);
    }

    [TestMethod]
    public async Task Handle_When_ScheduleFires_Then_QueuesCurrentRevisionWithScheduledTrigger()
    {
        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.ShouldBe(new TriggerScheduledRunsOutput(1, 0, 0));
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 4, It.Is<RunSnapshotRecord>(s =>
            s.Trigger == "Scheduled: nightly" && s.TriggeredBy == "Scheduler" &&
            s.Environment == "test" && s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "in.csv"), _ct, null, RunOverlapPolicy.SkipIfActive), Times.Once);
        _scheduleRepository.Verify(r => r.SetLastFiredAt(_schedule.Id, _occurrence, _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_SameOccurrenceHasAlreadyBeenProcessed_Then_DoesNotQueueAnotherRun()
    {
        _cron.Setup(c => c.GetLatestOccurrence(_schedule.CronExpression, _schedule.LastFiredAt, _firedAt)).Returns((DateTimeOffset?)null);

        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 0, 0));
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
        _scheduleRepository.Verify(r => r.SetLastFiredAt(It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenPipelineWasAttachedAfterMissedOccurrence_Then_SkipsItAndAdvancesCursor()
    {
        _schedule = _schedule with
        {
            Pipelines = [new(_pipeline.Id, "Customers", "test", _occurrence.AddSeconds(1))]
        };

        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 0, 0));
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
        _scheduleRepository.Verify(r => r.SetLastFiredAt(_schedule.Id, _occurrence, _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_PipelineAlreadyActive_Then_SkipsBeforeBuildingSnapshot()
    {
        _queries.Setup(queries => queries.HasActiveRun(_pipeline.Id, "test", _ct)).ReturnsAsync(true);

        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 1, 0));
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(),
            It.IsAny<CancellationToken>(), It.IsAny<Guid?>(), It.IsAny<RunOverlapPolicy>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_WhenRunBecomesActiveDuringEnqueue_ThenSkipsWithoutQueueing()
    {
        _repository.Setup(r => r.Enqueue(_pipeline.Id, 4, It.IsAny<RunSnapshotRecord>(), _ct, null, RunOverlapPolicy.SkipIfActive))
            .ReturnsAsync(Error.Conflict("Run.AlreadyActive", "Already queued."));

        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 1, 0));
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 4, It.IsAny<RunSnapshotRecord>(), _ct, null, RunOverlapPolicy.SkipIfActive), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_PipelineScheduledInTwoEnvironments_Then_QueuesBothAndSkipsOnlyTheActiveOne()
    {
        _pipeline.Document.Environments["dev"] = new() { ["INPUT"] = "dev.csv" };
        _schedule = _schedule with { Pipelines = [new(_pipeline.Id, "Customers", "dev"), new(_pipeline.Id, "Customers", "test")] };

        var both = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);
        _repository.Setup(r => r.Enqueue(_pipeline.Id, 4,
                It.Is<RunSnapshotRecord>(snapshot => snapshot.Environment == "dev"), _ct, null, RunOverlapPolicy.SkipIfActive))
            .ReturnsAsync(Error.Conflict("Run.AlreadyActive", "Already queued."));
        var devBusy = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        both.Value.ShouldBe(new TriggerScheduledRunsOutput(2, 0, 0));
        devBusy.Value.ShouldBe(new TriggerScheduledRunsOutput(1, 1, 0));
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 4, It.Is<RunSnapshotRecord>(s => s.Environment == "dev" && s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "dev.csv"), _ct, null, RunOverlapPolicy.SkipIfActive), Times.Exactly(2));
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 4, It.Is<RunSnapshotRecord>(s => s.Environment == "test" && s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "in.csv"), _ct, null, RunOverlapPolicy.SkipIfActive), Times.Exactly(2));
    }

    [TestMethod]
    public async Task Handle_When_EnvironmentVariableMissing_Then_RecordsVisibleFailure()
    {
        _schedule = _schedule with { Pipelines = [new(_pipeline.Id, "Customers", "broken")] };

        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 0, 1));
        _repository.Verify(r => r.RecordRejected(_pipeline.Id, 4, "broken", "Scheduled: nightly", "Missing environment variable 'INPUT'.", _ct), Times.Once);
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
        _failureAlerts.Verify(alerts => alerts.Queue(It.Is<RunFailureAlertRecord>(alert =>
            alert.PipelineId == _pipeline.Id && alert.Environment == "broken" && alert.Error.Contains("Missing environment")), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_EnqueueConflicts_Then_RecordsVisibleFailure()
    {
        _repository.Setup(r => r.Enqueue(_pipeline.Id, 4, It.IsAny<RunSnapshotRecord>(), _ct, null, RunOverlapPolicy.SkipIfActive)).ReturnsAsync(Error.Conflict("Pipeline.Revision", "Pipeline changed."));

        var result = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);

        result.Value.Rejected.ShouldBe(1);
        _repository.Verify(r => r.RecordRejected(_pipeline.Id, 4, "test", "Scheduled: nightly", "Pipeline changed.", _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_ScheduleDisabledOrMissing_Then_DoesNothing()
    {
        _schedule = _schedule with { IsEnabled = false };

        var disabled = await _sut.Handle(new(_schedule.Id, _firedAt), _ct);
        var missing = await _sut.Handle(new(Guid.NewGuid(), _firedAt), _ct);

        disabled.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 0, 0));
        missing.Value.ShouldBe(new TriggerScheduledRunsOutput(0, 0, 0));
        _queries.Verify(q => q.GetPipeline(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
