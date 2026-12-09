using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

public sealed partial class PipelineRepositoryTests
{
    [TestMethod]
    public async Task ClaimNext_When_RunWasQueued_Then_RestoresImmutableSnapshotAndClaimsOnlyOnce()
    {
        var id = Guid.NewGuid();
        var definition = new DefinitionRecord(1, [TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "out.parquet")]);
        var document = new DocumentRecord("Example", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        var stopTrigger = new ReactiveStopTriggerRecord("stop", new RabbitMqProviderRecord("control", "broker", "5672",
            "pipeline", "${secret.PASSWORD}", "/", "", "control", "stop", []), ["test"]);
        var snapshot = new RunSnapshotRecord(definition, "test", new(), "1.0.0", StopTriggers: [stopTrigger]);
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await _sut.Save(id, 0, document, _ct);
            await _sut.Enqueue(id, 1, snapshot, _ct);
            await transaction.Commit(_ct);
        }

        var claimed = await _sut.ClaimNext(_ct);

        claimed.ShouldNotBeNull();
        claimed.Snapshot.Definition.Steps[0].Provider<CsvProviderRecord>().Path.ShouldBe("in.csv");
        claimed.Snapshot.StopTriggers!.Single().Id.ShouldBe("stop");
        (await _sut.ClaimNext(_ct)).ShouldBeNull();
        (await new DesignerQueries(_db).GetRun(claimed.Id, _ct))!.Status.ShouldBe("Running");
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
            new(continuous, "test-a", new(), "1.0.0", IsContinuous: true), _ct);
        var second = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(continuous, "test-b", new(), "1.0.0", IsContinuous: true), _ct);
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

}
