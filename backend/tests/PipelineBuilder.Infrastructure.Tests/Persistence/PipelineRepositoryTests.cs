using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Infrastructure.JobHandlers;
using Shouldly;
using Testcontainers.PostgreSql;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
[TestCategory("Docker")]
public sealed class PipelineRepositoryTests
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private PipelineRepository _sut = null!;
    private PipelineDbContext _db = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;

    [TestInitialize]
    public async Task Initialize()
    {
        await _postgres.StartAsync(_ct);
        _db = new(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
        await _db.Database.EnsureCreatedAsync(_ct);
        CreateSut();
    }
    private void CreateSut() => _sut = new(_db);

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_db is not null) await _db.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [TestMethod]
    public async Task Save_When_RevisionIsStale_Then_PreservesSavedDocument()
    {
        var id = Guid.NewGuid();
        var document = new DocumentRecord("Original", new(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "out.parquet")]), JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            (await _sut.Save(id, 0, document, _ct)).IsError.ShouldBeFalse();
            await transaction.Commit(_ct);
        }

        await using var rejectedTransaction = await new UnitOfWork(_db).Begin(_ct);
        var result = await _sut.Save(id, 0, document with { Name = "Overwrite" }, _ct);

        result.FirstError.Type.ShouldBe(ErrorOr.ErrorType.Conflict);
        (await new DesignerQueries(_db).GetPipeline(id, _ct))!.Document.Name.ShouldBe("Original");
    }

    [TestMethod]
    public async Task ClaimNext_When_RunWasQueued_Then_RestoresImmutableSnapshotAndClaimsOnlyOnce()
    {
        var id = Guid.NewGuid();
        var definition = new DefinitionRecord(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "out.parquet")]);
        var document = new DocumentRecord("Example", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Save(id, 0, document, _ct);
            await _sut.Enqueue(id, 1, new(definition, "test", new(), "1.0.0"), _ct);
            await transaction.Commit(_ct);
        }

        var claimed = await _sut.ClaimNext(_ct);

        claimed.ShouldNotBeNull();
        ((CsvRecord)claimed.Snapshot.Definition.Steps[0]).Path.ShouldBe("in.csv");
        (await _sut.ClaimNext(_ct)).ShouldBeNull();
        (await new DesignerQueries(_db).GetRun(claimed.Id, _ct))!.Status.ShouldBe("Running");
    }

    [TestMethod]
    public async Task Retry_When_RunFailed_Then_QueuesSameSnapshotAndLinksNewAttempt()
    {
        var pipeline = await CreatePipeline("Retry snapshot");
        var original = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new() { ["INPUT"] = "fixed.csv" }, "1.0.0"), _ct);
        var claimed = await _sut.ClaimNext(_ct);
        await _sut.Complete(claimed!.Id, "Failed", null, "Input unavailable.", "csv", _ct);

        var retried = await _sut.Retry(original.Value.Id, "operator@example.test", _ct);

        retried.IsError.ShouldBeFalse(retried.IsError ? $"{retried.FirstError.Code}: {retried.FirstError.Description}" : null);
        retried.Value.ParentRunId.ShouldBe(original.Value.Id);
        retried.Value.Status.ShouldBe("Queued");
        retried.Value.Trigger.ShouldBe(RunTriggers.Retry);
        retried.Value.TriggeredBy.ShouldBe("operator@example.test");
        var next = await _sut.ClaimNext(_ct);
        next!.Id.ShouldBe(retried.Value.Id);
        next.Snapshot.Environment.ShouldBe("test");
        next.Snapshot.Variables["INPUT"].ShouldBe("fixed.csv");
        ((CsvRecord)next.Snapshot.Definition.Steps[0]).Path.ShouldBe("in.csv");
    }

    [TestMethod]
    public async Task Retry_When_V2SnapshotContainsAttachedProviders_Then_PreservesActionProviderDefinitions()
    {
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", [new("id", ColumnTypeRecord.Int64)])),
            new JoinRecord("join", Keys: [new("id", "id")], Columns: [new("name", new("name", ColumnTypeRecord.String, true))])
            {
                Provider = new ParquetProviderRecord("reference", "reference.parquet", [new("id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)])
            },
            new WriteRecord("write", new ExcelProviderRecord("destination", "out.xlsx", Sheet: "Result"))
        ]);
        var document = new DocumentRecord("V2 pipeline", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        var pipelineId = Guid.NewGuid();
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Save(pipelineId, 0, document, _ct);
            await transaction.Commit(_ct);
        }
        var original = await _sut.Enqueue(pipelineId, 1, new(definition, "test", new(), "1.0.0"), _ct);
        var claimed = await _sut.ClaimNext(_ct);
        await _sut.Complete(claimed!.Id, "Failed", null, "Input unavailable.", "read", _ct);

        var retried = await _sut.Retry(original.Value.Id, null, _ct);
        var retry = await _sut.ClaimNext(_ct);

        retried.IsError.ShouldBeFalse();
        retry!.Snapshot.Definition.Steps[0].ShouldBeOfType<ReadRecord>().Provider.ShouldBeOfType<CsvProviderRecord>().Path.ShouldBe("in.csv");
        retry.Snapshot.Definition.Steps[1].ShouldBeOfType<JoinRecord>().Provider.ShouldBeOfType<ParquetProviderRecord>().Path.ShouldBe("reference.parquet");
        retry.Snapshot.Definition.Steps[2].ShouldBeOfType<WriteRecord>().Provider.ShouldBeOfType<ExcelProviderRecord>().Sheet.ShouldBe("Result");
    }

    [TestMethod]
    public async Task Retry_When_RunIsNotFailedOrInterrupted_Then_ReturnsConflict()
    {
        var pipeline = await CreatePipeline("Retry queued");
        var run = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);

        var retried = await _sut.Retry(run.Value.Id, null, _ct);

        retried.IsError.ShouldBeTrue();
        retried.FirstError.Code.ShouldBe("Run.NotRetryable");
    }

    [TestMethod]
    public async Task Enqueue_When_TriggeredByIsSet_Then_PreservesActorInRunHistory()
    {
        var pipeline = await CreatePipeline("Actor attribution");
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Enqueue(pipeline.Id, 1,
                new(pipeline.Document.Definition, "test", new(), "1.0.0", TriggeredBy: "operator@example.test"), _ct);
            await transaction.Commit(_ct);
        }

        (await new DesignerQueries(_db).GetRuns(0, 25, pipeline.Id, _ct)).Single().TriggeredBy
            .ShouldBe("operator@example.test");
    }

    [TestMethod]
    public async Task FailedRun_When_CompletedWithAlert_Then_CommitsStatusAndDeduplicatedOutboxRowsTogether()
    {
        var pipeline = await CreatePipeline("Alerted failure");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var run = await _sut.ClaimNext(_ct);
        var alerts = new RunFailureAlertService(_db, Options.Create(new PipelineAlertOptions
            { Recipients = "ops@example.test, OPS@example.test" }),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["Email:FrontendUrl"] = "https://designer.example.test"
            }).Build());
        var notice = new RunFailureAlertRecord(run!.Id, pipeline.Id, pipeline.Document.Name, pipeline.Revision,
            "test", "Manual", "csv", "The input file could not be read.");

        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Complete(run.Id, "Failed", null, notice.Error, notice.BlockId, _ct);
            await alerts.Queue(notice, _ct);
            await transaction.Commit(_ct);
        }

        (await new DesignerQueries(_db).GetRun(queued.Value.Id, _ct))!.Status.ShouldBe("Failed");
        var alert = await _db.EmailOutbox.SingleAsync(item => item.DedupeKey!.StartsWith($"run-failed:{run.Id:N}"), _ct);
        alert.Subject.ShouldContain("Alerted failure");
        alert.Body.ShouldContain("https://designer.example.test/designer?pipeline=");
        var html = AccountEmailLayout.ToHtml(alert.Subject, alert.Body);
        html.ShouldContain("Open pipeline");
        html.ShouldContain("href=\"https://designer.example.test/designer?pipeline=");
    }

    [TestMethod]
    public async Task RecordStepLog_When_StepCompletes_Then_UpdatesPersistedLifecycle()
    {
        var pipeline = await CreatePipeline("Step log");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var claimed = await _sut.ClaimNext(_ct);
        var startedAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await _sut.RecordStepLog(claimed!.Id, new("csv", "CsvStep", "Running", startedAt), _ct);
        await _sut.RecordStepLog(claimed.Id, new("csv", "CsvStep", "Succeeded", startedAt, startedAt.AddSeconds(1)), _ct);

        var logs = await new DesignerQueries(_db).GetRunStepLogs(queued.Value.Id, _ct);

        logs.ShouldBe([new StepExecutionLogRecord("csv", "CsvStep", "Succeeded", startedAt, startedAt.AddSeconds(1))]);
    }

    [TestMethod]
    public async Task ClaimNext_When_ConcurrentRunnersCompete_Then_EachRunIsClaimedOnce()
    {
        var pipeline = await CreatePipeline("Concurrent claims");
        var ids = new List<Guid>();
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            for (var i = 0; i < 4; i++)
                ids.Add((await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, $"test-{i}", new(), "1.0.0"), _ct)).Value.Id);
            await transaction.Commit(_ct);
        }

        async Task<Guid?> Claim()
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
            return (await new PipelineRepository(db).ClaimNext(_ct))?.Id;
        }

        var claimed = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Claim()));
        claimed.Where(id => id.HasValue).Select(id => id!.Value).Order().ShouldBe(ids.Order());
        claimed.Count(id => id is null).ShouldBe(4);
    }

    [TestMethod]
    public async Task ClaimNext_WhenSamePipelineHasMultipleRuns_Then_ClaimsInOrderAfterEachCompletion()
    {
        var pipeline = await CreatePipeline("FIFO executions");
        var first = await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var second = await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);

        var claimedFirst = await _sut.ClaimNext(_ct);
        var anotherClaimWhileActive = await _sut.ClaimNext(_ct);
        await _sut.Complete(claimedFirst!.Id, "Succeeded", null, null, null, _ct);
        var claimedSecond = await _sut.ClaimNext(_ct);

        claimedFirst.Id.ShouldBe(first.Value.Id);
        anotherClaimWhileActive.ShouldBeNull();
        claimedSecond!.Id.ShouldBe(second.Value.Id);
    }

    [TestMethod]
    public async Task ClaimNext_WhenOlderRunIsCancelled_Then_ClaimsNextQueuedRun()
    {
        var pipeline = await CreatePipeline("Cancelled queue head");
        var first = await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var second = await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        (await _sut.Cancel(first.Value.Id, _ct)).ShouldBeTrue();

        (await _sut.ClaimNext(_ct))!.Id.ShouldBe(second.Value.Id);
    }

    [TestMethod]
    public async Task ClaimNext_WhenDifferentEnvironmentsAreQueued_Then_AllowsIndependentRuns()
    {
        var pipeline = await CreatePipeline("Independent environment claims");
        var development = await _sut.Enqueue(pipeline.Id, 1,
            new(pipeline.Document.Definition, "development", new(), "1.0.0"), _ct);
        var production = await _sut.Enqueue(pipeline.Id, 1,
            new(pipeline.Document.Definition, "production", new(), "1.0.0"), _ct);

        var claims = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>()
                .UseNpgsql(_postgres.GetConnectionString()).Options);
            return (await new PipelineRepository(db).ClaimNext(_ct))?.Id;
        }));

        claims.ShouldBe([development.Value.Id, production.Value.Id]);
    }

    [TestMethod]
    public async Task ClaimNext_WhenPoolCapacityReached_Then_QueuesUntilAClassSlotOpens()
    {
        var pipeline = await CreatePipeline("Separate runner pools");
        var continuous = pipeline.Document.Definition with
        {
            Steps = [new ReadRecord("read", new CsvProviderRecord("source", "in.csv", [new("id", ColumnTypeRecord.Int64)]),
                Criteria: new ManualStopReadCriteriaRecord()), new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))]
        };
        await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(continuous, "test-a", new(), "1.0.0"), _ct);
        var second = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(continuous, "test-b", new(), "1.0.0"), _ct);
        await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test-c", new(), "1.0.0"), _ct);

        var first = await _sut.ClaimNext(_ct, regularCapacity: 1, longRunningCapacity: 1);
        var regular = await _sut.ClaimNext(_ct, regularCapacity: 1, longRunningCapacity: 1);
        var noSecondContinuous = await _sut.ClaimNext(_ct, regularCapacity: 1, longRunningCapacity: 1);

        first.ShouldNotBeNull();
        regular.ShouldNotBeNull();
        noSecondContinuous.ShouldBeNull();
        (await new DesignerQueries(_db).GetRun(second.Value.Id, _ct))!.Status.ShouldBe("Queued");
    }

    [TestMethod]
    public async Task Stop_When_RunningRunIsStopped_Then_RecordsStoppedAndRejectsRepeatedStop()
    {
        var pipeline = await CreatePipeline("Graceful stop");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var running = await _sut.ClaimNext(_ct);

        (await _sut.Stop(running!.Id, _ct)).ShouldBeTrue();
        (await _sut.Stop(running.Id, _ct)).ShouldBeFalse();
        await _sut.Complete(running.Id, "Stopped", new ExecutionResultRecord(4, 3), null, null, _ct);

        var result = (await new DesignerQueries(_db).GetRun(queued.Value.Id, _ct))!;
        result.Status.ShouldBe("Stopped");
        result.RowsRead.ShouldBe(4);
        result.RowsWritten.ShouldBe(3);
    }

    [TestMethod]
    public async Task WorkerSettings_WhenNoneAreSaved_ThenUsesDefaultsAndPersistsChanges()
    {
        var settings = new WorkerSettingsPersistence(_db);

        var initial = await settings.Load(_ct);
        initial.RegularCapacity.ShouldBe(2);
        initial.LongRunningCapacity.ShouldBe(3);
        await settings.Save(4, 5, _ct);

        await using var otherDb = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>()
            .UseNpgsql(_postgres.GetConnectionString()).Options);
        var restored = await new WorkerSettingsPersistence(otherDb).Load(_ct);
        restored.RegularCapacity.ShouldBe(4);
        restored.LongRunningCapacity.ShouldBe(5);
    }

    [TestMethod]
    public async Task Enqueue_WhenSameRabbitMqMessageIsRedelivered_ThenAdmitsOnlyOneRun()
    {
        var pipeline = await CreatePipeline("RabbitMQ dedupe");
        var snapshot = new RunSnapshotRecord(pipeline.Document.Definition, "test", new(), "1.0.0",
            RunTriggers.RabbitMqStarted("start-trigger", "message-1"));
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            (await _sut.Enqueue(pipeline.Id, pipeline.Revision, snapshot, _ct)).IsError.ShouldBeFalse();
            await transaction.Commit(_ct);
        }

        var replay = await _sut.Enqueue(pipeline.Id, pipeline.Revision, snapshot, _ct);

        replay.FirstError.Code.ShouldBe("Run.DuplicateTrigger");
        (await new DesignerQueries(_db).GetRuns(0, 25, pipeline.Id, _ct)).Length.ShouldBe(1);
    }

    [TestMethod]
    public async Task Stop_WhenCompletionHasLockedRun_ThenCannotStopCompletedRun()
    {
        var pipeline = await CreatePipeline("Completion race");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var running = (await _sut.ClaimNext(_ct))!;
        await using var otherDb = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>()
            .UseNpgsql(_postgres.GetConnectionString()).Options);
        await using var transaction = await _db.Database.BeginTransactionAsync(_ct);
        await _sut.LockRun(running.Id, _ct);

        var stop = new PipelineRepository(otherDb).Stop(running.Id, _ct);
        await _sut.Complete(running.Id, "Succeeded", new ExecutionResultRecord(1, 1), null, null, _ct);
        await transaction.CommitAsync(_ct);

        (await stop).ShouldBeFalse();
        (await new DesignerQueries(otherDb).GetRun(queued.Value.Id, _ct))!.Status.ShouldBe("Succeeded");
    }

    [TestMethod]
    public async Task Stop_When_RunIsQueued_Then_RejectsStopAndLeavesRunQueued()
    {
        var pipeline = await CreatePipeline("Queued stop");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);

        (await _sut.Stop(queued.Value.Id, _ct)).ShouldBeFalse();

        (await new DesignerQueries(_db).GetRun(queued.Value.Id, _ct))!.Status.ShouldBe("Queued");
    }

    [TestMethod]
    public async Task Enqueue_When_ConcurrentSameEnvironmentRunsRace_Then_QueuesBothInOrder()
    {
        var pipeline = await CreatePipeline("Single active environment");

        async Task<ErrorOr<RunRecord>> Enqueue()
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
            return await new PipelineRepository(db).Enqueue(pipeline.Id, 1,
                new(pipeline.Document.Definition, "test", new(), "1.0.0", "Scheduled: daily"), _ct);
        }

        var results = await Task.WhenAll(Enqueue(), Enqueue());

        results.Count(result => !result.IsError).ShouldBe(2);
        results.Select(result => result.Value.Id).Distinct().Count().ShouldBe(2);
        (await new DesignerQueries(_db).GetRuns(0, 25, pipeline.Id, _ct)).Length.ShouldBe(2);
    }

    [TestMethod]
    public async Task Enqueue_When_AnotherEnvironmentIsAlreadyActive_Then_AllowsIndependentRun()
    {
        var pipeline = await CreatePipeline("Independent environments");

        var first = await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "dev", new(), "1.0.0"), _ct);
        var second = await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);

        first.IsError.ShouldBeFalse();
        second.IsError.ShouldBeFalse();
    }

    [TestMethod]
    public async Task QueueFileChange_When_FileEventRepeats_Then_DeduplicatesOnlyThatEventAndEnvironment()
    {
        var pipeline = await CreatePipeline("File-triggered run");
        var admission = new RunAdmission(_sut);
        var trigger = new FileTriggerRecord("watch", "incoming/orders.csv", "updated", ["test", "development"]);

        var first = await admission.QueueFileChange(pipeline, "test", trigger, "1:fingerprint", _ct);
        var replay = await admission.QueueFileChange(pipeline, "test", trigger, "1:fingerprint", _ct);
        var otherEnvironment = await admission.QueueFileChange(pipeline, "development", trigger, "1:fingerprint", _ct);
        var nextEvent = await admission.QueueFileChange(pipeline, "test", trigger, "2:fingerprint", _ct);

        first.Value.Trigger.ShouldBe("File: watch:1:fingerprint");
        first.Value.TriggeredBy.ShouldBe("File updated: incoming/orders.csv");
        replay.FirstError.Code.ShouldBe("Run.DuplicateTrigger");
        otherEnvironment.Value.Environment.ShouldBe("development");
        nextEvent.Value.Trigger.ShouldBe("File: watch:2:fingerprint");
        (await new DesignerQueries(_db).GetRuns(0, 25, pipeline.Id, _ct)).Length.ShouldBe(3);
    }

    [TestMethod]
    public async Task QueueCompletion_When_SourceRunRepeats_Then_PreservesLineageAndAllowsAnotherSourceRun()
    {
        var source = await CreatePipeline("Upstream");
        var target = await CreatePipeline("Downstream");
        var admission = new RunAdmission(_sut);
        var firstSource = (await admission.QueueManual(source, "test", null, _ct)).Value;
        var secondSource = (await admission.QueueManual(source, "test", null, _ct)).Value;
        var trigger = new PipelineCompletionTriggerRecord("completion", source.Id.ToString(), "Any", "Success", ["test"]);

        var first = (await admission.QueueCompletion(target, "test", trigger, firstSource.Id, _ct)).ShouldNotBeNull();
        var replay = (await admission.QueueCompletion(target, "test", trigger, firstSource.Id, _ct)).ShouldNotBeNull();
        var next = (await admission.QueueCompletion(target, "test", trigger, secondSource.Id, _ct)).ShouldNotBeNull();

        first.Value.Trigger.ShouldBe($"Pipeline: completion:{firstSource.Id}:Success");
        first.Value.TriggeredBy.ShouldBe("Pipeline completion");
        first.Value.ParentRunId.ShouldBe(firstSource.Id);
        replay.FirstError.Code.ShouldBe("Run.DuplicateTrigger");
        next.Value.ParentRunId.ShouldBe(secondSource.Id);
        (await new DesignerQueries(_db).GetRuns(0, 25, target.Id, _ct)).Length.ShouldBe(2);
    }

    private async Task<SavedPipelineRecord> CreatePipeline(string name)
    {
        var document = new DocumentRecord(name, new(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "out.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() { ["PRIVATE"] = "not exposed in list" }, ["development"] = new() });
        await using var transaction = await new UnitOfWork(_db).Begin(_ct);
        var saved = await _sut.Save(Guid.NewGuid(), 0, document, _ct);
        await transaction.Commit(_ct);
        return saved.Value;
    }

    [TestMethod]
    public async Task Delete_When_ExecutionsFinished_Then_HidesPipelineAndPreservesHistory()
    {
        var pipeline = await CreatePipeline("Deleted pipeline");
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
            await transaction.Commit(_ct);
        }
        var claimed = (await _sut.ClaimNext(_ct))!;
        await _sut.Complete(claimed.Id, "Failed", null, "Output exists.", "out", _ct);

        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            (await _sut.Delete(pipeline.Id, 1, _ct)).Value.ShouldBeTrue();
            await transaction.Commit(_ct);
        }

        var queries = new DesignerQueries(_db);
        (await queries.GetPipeline(pipeline.Id, _ct)).ShouldBeNull();
        (await queries.GetPipelines(0, 25, _ct)).ShouldBeEmpty();
        (await queries.GetRuns(0, 25, pipeline.Id, _ct)).Single().Error.ShouldBe("Output exists.");
        await using var rejectedTransaction = await new UnitOfWork(_db).Begin(_ct);
        (await _sut.Save(pipeline.Id, 0, pipeline.Document, _ct)).FirstError.Type.ShouldBe(ErrorOr.ErrorType.NotFound);
        (await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct)).IsError.ShouldBeTrue();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Delete_When_RunIsQueuedOrRunning_Then_RejectsDeletion(bool running)
    {
        var pipeline = await CreatePipeline("Active pipeline");
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Enqueue(pipeline.Id, 1, new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
            await transaction.Commit(_ct);
        }
        if (running) await _sut.ClaimNext(_ct);
        await using var rejectedTransaction = await new UnitOfWork(_db).Begin(_ct);

        var result = await _sut.Delete(pipeline.Id, 1, _ct);

        result.FirstError.Code.ShouldBe("Pipeline.ActiveRuns");
        (await new DesignerQueries(_db).GetPipeline(pipeline.Id, _ct)).ShouldNotBeNull();
    }

    [TestMethod]
    public async Task Delete_When_RevisionIsStale_Then_RejectsDeletion()
    {
        var pipeline = await CreatePipeline("Unchanged pipeline");
        await using var transaction = await new UnitOfWork(_db).Begin(_ct);

        var result = await _sut.Delete(pipeline.Id, 2, _ct);

        result.FirstError.Code.ShouldBe("Pipeline.Revision");
        (await new DesignerQueries(_db).GetPipeline(pipeline.Id, _ct)).ShouldNotBeNull();
    }

    [TestMethod]
    public async Task GetPipelines_When_SavedPipelinesExist_Then_ReturnsPagedMetadataAndFilteredLogs()
    {
        var beta = await CreatePipeline("Beta");
        var alpha = await CreatePipeline("Alpha");
        var queries = new DesignerQueries(_db);
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Enqueue(alpha.Id, 1, new(alpha.Document.Definition, "test", new(), "1.0.0"), _ct);
            await _sut.Enqueue(beta.Id, 1, new(beta.Document.Definition, "test", new(), "1.0.0"), _ct);
            await transaction.Commit(_ct);
        }

        var firstPage = await queries.GetPipelines(0, 1, _ct);
        var secondPage = await queries.GetPipelines(1, 1, _ct);

        firstPage.Single().Name.ShouldBe("Alpha");
        firstPage[0].Environments.ShouldBe(["development", "test"]);
        secondPage.Single().Name.ShouldBe("Beta");
        (await queries.GetRuns(0, 25, alpha.Id, _ct)).Single().PipelineId.ShouldBe(alpha.Id);
    }

    [TestMethod]
    public async Task PipelineNameExists_When_NameDiffersByCaseOrPipelineDeleted_Then_MatchesOnlyLivePipelines()
    {
        var pipeline = await CreatePipeline("Customer Export");
        var queries = new DesignerQueries(_db);

        (await queries.PipelineNameExists("customer export", _ct)).ShouldBeTrue();
        (await queries.PipelineNameExists("Customer Export (imported)", _ct)).ShouldBeFalse();
        (await queries.PipelineNameExists("x' OR '1'='1", _ct)).ShouldBeFalse();
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Delete(pipeline.Id, 1, _ct);
            await transaction.Commit(_ct);
        }
        (await queries.PipelineNameExists("Customer Export", _ct)).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Initialize_When_UpgradingExistingDatabase_Then_KeepsSavedDataAndIsIdempotent()
    {
        var pipeline = await CreatePipeline("Existing pipeline");
        await _db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Pipelines\" DROP COLUMN \"IsDeleted\"", _ct);
        await _db.Database.ExecuteSqlRawAsync("""
            DROP TABLE "AspNetRoleClaims", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserRoles", "AspNetUserTokens", "AspNetRoles", "AspNetUsers";
            DROP TABLE "EmailOutbox", "AuditEvents";
            DROP TABLE "RunSteps";
            DROP TABLE "FileTriggerObservations";
            ALTER TABLE "Runs" DROP COLUMN "TriggeredBy";
            ALTER TABLE "Runs" DROP COLUMN "StopState";
            ALTER TABLE "Schedules" DROP COLUMN "LastFiredAt";
            ALTER TABLE "ManagedInputs" DROP COLUMN "RunId";
            DROP TABLE "RunnerSettings";
            """, _ct);

        await _db.Initialize(_ct);
        await _db.Initialize(_ct);

        (await new DesignerQueries(_db).GetPipeline(pipeline.Id, _ct))!.Document.Name.ShouldBe("Existing pipeline");
    }
}
