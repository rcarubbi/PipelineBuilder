using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.Email;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Infrastructure.Settings;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

public sealed partial class PipelineRepositoryTests
{
    [TestMethod]
    public async Task FailedRun_When_CompletedWithAlert_Then_CommitsStatusAndDeduplicatedOutboxRowsTogether()
    {
        var pipeline = await CreatePipeline("Alerted failure");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var run = await _sut.ClaimNext(_ct);
        var alerts = new RunFailureAlertPublisher(_db, Options.Create(new PipelineAlertOptions
            { Recipients = "ops@example.test, OPS@example.test" }),
            Options.Create(new EmailOptions { FrontendUrl = "https://designer.example.test" }), new FluidEmailRenderer());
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
        var html = alert.HtmlBody!;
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
    public async Task RequestInterruption_WhenRunIsActive_ThenRetainsItsSlotUntilExecutionExits()
    {
        var pipeline = await CreatePipeline("Interruption owns its slot");
        await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var running = (await _sut.ClaimNext(_ct))!;

        (await _sut.RequestInterruption(running.Id, "Stop subscription was lost.", _ct)).ShouldBeTrue();
        (await _sut.IsExecutionAbortRequested(running.Id, _ct)).ShouldBeTrue();
        (await _sut.Stop(running.Id, _ct)).ShouldBeFalse();
        (await _sut.ClaimNext(_ct)).ShouldBeNull();
        (await _sut.GetRunState(running.Id, _ct))!.InterruptionRequested.ShouldBeTrue();

        (await _sut.Complete(running.Id, "Interrupted", null, "Stop subscription was lost.", null, _ct)).ShouldBeTrue();
        (await _sut.ClaimNext(_ct)).ShouldNotBeNull();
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
    public async Task Cancel_WhenRunIsAlreadyClaimed_Then_LeavesExecutionUntouched()
    {
        var pipeline = await CreatePipeline("Cancel claimed run");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);
        var running = await _sut.ClaimNext(_ct);

        (await _sut.Cancel(running!.Id, _ct)).ShouldBeFalse();

        var run = (await new DesignerQueries(_db).GetRun(queued.Value.Id, _ct))!;
        run.Status.ShouldBe("Running");
        (await _db.Runs.Where(item => item.Id == running.Id).Select(item => item.CancellationRequested).SingleAsync(_ct)).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Cancel_WhenClaimRaces_ThenEitherCancelsBeforeStartOrRejectsAfterStart()
    {
        var pipeline = await CreatePipeline("Cancel claim race");
        var queued = await _sut.Enqueue(pipeline.Id, pipeline.Revision,
            new(pipeline.Document.Definition, "test", new(), "1.0.0"), _ct);

        async Task<bool> Cancel()
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
            return await new PipelineRepository(db).Cancel(queued.Value.Id, _ct);
        }
        async Task<ClaimedRunRecord?> Claim()
        {
            await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
            return await new PipelineRepository(db).ClaimNext(_ct);
        }

        var cancellationTask = Cancel();
        var claimTask = Claim();
        await Task.WhenAll(cancellationTask, claimTask);
        var cancelled = await cancellationTask;
        var claimed = await claimTask;
        var state = (await new DesignerQueries(_db).GetRun(queued.Value.Id, _ct))!;

        if (state.Status == "Cancelled")
        {
            cancelled.ShouldBeTrue();
            claimed.ShouldBeNull();
        }
        else
        {
            state.Status.ShouldBe("Running");
            cancelled.ShouldBeFalse();
            claimed!.Id.ShouldBe(queued.Value.Id);
        }
    }

}
