using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

public sealed partial class PipelineRepositoryTests
{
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
        next.Snapshot.Definition.Steps[0].Provider<CsvProviderRecord>().Path.ShouldBe("in.csv");
    }

    [TestMethod]
    public async Task Retry_When_V2SnapshotContainsAttachedProviders_Then_PreservesActionProviderDefinitions()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", [new("id", ColumnTypeRecord.Int64)])),
            new JoinRecord("join", new ParquetProviderRecord("reference", "reference.parquet", [new("id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)]), Keys: [new("id", "id")], Columns: [new("name", new("name", ColumnTypeRecord.String, true))]),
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
    public async Task Enqueue_WhenScheduledRunOverlaps_ThenAtomicallySkipsOnlyThatEnvironment()
    {
        var pipeline = await CreatePipeline("Scheduled overlap");
        async Task<ErrorOr<RunRecord>> EnqueueDev()
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
            return await new PipelineRepository(db).Enqueue(pipeline.Id, pipeline.Revision,
                new(pipeline.Document.Definition, "dev", new(), "1.0.0", RunTriggers.Scheduled("nightly")), _ct,
                overlapPolicy: RunOverlapPolicy.SkipIfActive);
        }

        var concurrent = await Task.WhenAll(EnqueueDev(), EnqueueDev());
        var otherEnvironment = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0", RunTriggers.Scheduled("nightly")), _ct,
            overlapPolicy: RunOverlapPolicy.SkipIfActive);

        concurrent.Count(result => !result.IsError).ShouldBe(1);
        concurrent.Single(result => result.IsError).FirstError.Code.ShouldBe("Run.AlreadyActive");
        otherEnvironment.IsError.ShouldBeFalse();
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
    public async Task QueuePluginStart_When_ConcurrentSameEventIsAdmitted_Then_QueuesExactlyOneRun()
    {
        var pipeline = await CreatePipeline("Plugin event replay");
        var trigger = RunTriggers.PluginStarted("example.module", "source", "start", "test", "event-1");
        var snapshot = new RunSnapshotRecord(pipeline.Document.Definition, "test", new(), "1.0.0", trigger);

        async Task<ErrorOr<RunRecord>> Enqueue()
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>()
                .UseNpgsql(_postgres.GetConnectionString()).Options);
            return await new PipelineRepository(db).Enqueue(pipeline.Id, pipeline.Revision, snapshot, _ct);
        }

        var results = await Task.WhenAll(Enqueue(), Enqueue());

        results.Count(result => !result.IsError).ShouldBe(1);
        results.Single(result => result.IsError).FirstError.Code.ShouldBe("Run.DuplicateTrigger");
        (await new DesignerQueries(_db).GetRuns(0, 25, pipeline.Id, _ct)).Length.ShouldBe(1);
    }

    [TestMethod]
    public async Task QueuePluginStart_When_PipelineRevisionChangesBeforeEnqueue_Then_RejectsStaleSnapshot()
    {
        var pipeline = await CreatePipeline("Plugin revision race");
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            (await _sut.Save(pipeline.Id, pipeline.Revision, pipeline.Document with { Name = "Updated" }, _ct)).IsError.ShouldBeFalse();
            await transaction.Commit(_ct);
        }
        var trigger = RunTriggers.PluginStarted("example.module", "source", "start", "test", "event-1");
        var snapshot = new RunSnapshotRecord(pipeline.Document.Definition, "test", new(), "1.0.0", trigger);

        var result = await _sut.Enqueue(pipeline.Id, pipeline.Revision, snapshot, _ct);

        result.FirstError.Code.ShouldBe("Pipeline.Revision");
        (await new DesignerQueries(_db).GetRuns(0, 25, pipeline.Id, _ct)).ShouldBeEmpty();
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

}
