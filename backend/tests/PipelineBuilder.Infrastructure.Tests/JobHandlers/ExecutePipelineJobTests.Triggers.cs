using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Application.UseCases.Schedules;
using PipelineBuilder.Infrastructure.JobHandlers;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using TickerQ.Utilities;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models.Ticker;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

public sealed partial class ExecutePipelineJobTests
{
    [TestMethod]
    public async Task Schedules_When_PipelineHasScheduleTrigger_Then_RegistersCronTickerQueuesScheduledRunsAndRestoresAfterRestart()
    {
        await StartApp("Development");
        var scheduleId = Guid.NewGuid();
        var alias = "every-minute-" + scheduleId.ToString("N")[..8];
        var definition = new DefinitionRecord(1, [TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "existing.parquet")]);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            (await services.GetRequiredService<IUseCase<SaveScheduleInput, SaveScheduleOutput>>().Handle(new(scheduleId, 0, alias, "* * * * *", true), _timeout.Token)).IsError.ShouldBeFalse();
            CronTickers(alias).ShouldHaveSingleItem(); // enabled schedules remain registered even without subscriptions
            var document = new DocumentRecord("Scheduled", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() },
                [new ScheduleTriggerRecord("schedule-block", alias.ToUpperInvariant(), ["test"])]);
            (await services.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>().Handle(new(_pipelineId, 0, document), _timeout.Token)).IsError.ShouldBeFalse();
        }
        var ticker = CronTickers(alias).ShouldHaveSingleItem();
        ticker.Function.ShouldBe(TriggerScheduleJob.FunctionName);
        ticker.Expression.ShouldBe("* * * * *");
        TickerHelper.ReadTickerRequest<Guid>(ticker.Request).ShouldBe(scheduleId);

        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<TriggerScheduledRunsInput, TriggerScheduledRunsOutput>>()
                .Handle(new(scheduleId, DateTimeOffset.UtcNow.AddMinutes(2)), _timeout.Token)).Value.Queued.ShouldBe(1);
        var run = (await WaitForRuns(1)).Single();
        run.Trigger.ShouldBe($"Scheduled: {alias}");
        run.Status.ShouldBe("Succeeded");
        run.Error.ShouldBeNull();
        File.Exists(Path.Combine(_root, "output", "runs", run.Id.ToString("N"), "existing.parquet")).ShouldBeTrue();

        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<SaveScheduleInput, SaveScheduleOutput>>().Handle(new(scheduleId, 1, alias, "*/5 * * * *", false), _timeout.Token)).IsError.ShouldBeFalse();
        CronTickers(alias).ShouldBeEmpty();
        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<SaveScheduleInput, SaveScheduleOutput>>().Handle(new(scheduleId, 2, alias, "*/5 * * * *", true), _timeout.Token)).IsError.ShouldBeFalse();
        CronTickers(alias).ShouldHaveSingleItem().Expression.ShouldBe("*/5 * * * *");

        // TickerQ storage is static in-process memory; clear it to simulate a real process restart.
        var storage = _app.Services.GetRequiredService<ITickerPersistenceProvider<TimeTicker, CronTicker>>();
        await storage.RemoveCronTickers(CronTickers(alias), cancellationToken: _timeout.Token);
        await _app.DisposeAsync();
        _client.Dispose();
        await StartApp("Development");

        CronTickers(alias).ShouldHaveSingleItem().Expression.ShouldBe("*/5 * * * *");
    }

    [TestMethod]
    public async Task FileTriggers_WhenWatchedFileIsAddedThenUpdated_ThenQueuesOnceAndRestoresObservationAfterRestart()
    {
        await StartApp("Development");
        var document = new DocumentRecord("File trigger test",
            new(1, [TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "existing.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() },
            [new FileTriggerRecord("added", "watched.csv", "added", ["test"]),
                new FileTriggerRecord("updated", "watched.csv", "updated", ["test"])]);
        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>()
                .Handle(new(_pipelineId, 0, document), _timeout.Token)).IsError.ShouldBeFalse();

        await WaitForFileTriggerBaselines();
        var watchedPath = Path.Combine(_root, "input", "watched.csv");
        var stagingPath = Path.Combine(_root, "input", "staging.tmp");
        await File.WriteAllTextAsync(stagingPath, "a", _timeout.Token);
        File.Move(stagingPath, watchedPath);
        var added = (await WaitForRuns(1)).ShouldHaveSingleItem();
        added.Trigger.ShouldStartWith("File: added:");
        added.TriggeredBy.ShouldBe("File added: watched.csv");

        await File.WriteAllTextAsync(watchedPath, "updated contents", _timeout.Token);
        var updatedRuns = await WaitForRuns(2);
        updatedRuns.Select(run => run.Trigger).ShouldContain(trigger => trigger.StartsWith("File: updated:", StringComparison.Ordinal));
        updatedRuns.Count(run => run.Trigger.StartsWith("File: added:", StringComparison.Ordinal)).ShouldBe(1);

        await _app.DisposeAsync();
        _client.Dispose();
        await File.WriteAllTextAsync(watchedPath, "updated while offline", _timeout.Token);
        await StartApp("Development");

        var recoveredRuns = await WaitForRuns(3);
        recoveredRuns.Count(run => run.Trigger.StartsWith("File: added:", StringComparison.Ordinal)).ShouldBe(1);
        recoveredRuns.Count(run => run.Trigger.StartsWith("File: updated:", StringComparison.Ordinal)).ShouldBe(2);
    }

    private async Task WaitForFileTriggerBaselines()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        while (await db.FileTriggerObservations.CountAsync(row => row.PipelineId == _pipelineId && row.Fingerprint == null, _timeout.Token) < 2)
            await Task.Delay(TimeSpan.FromMilliseconds(100), _timeout.Token);
    }

    private CronTicker[] CronTickers(string alias) => _app.Services.GetRequiredService<ITickerPersistenceProvider<TimeTicker, CronTicker>>()
        .GetAllCronTickers(cancellationToken: _timeout.Token).GetAwaiter().GetResult().Where(t => t.Description?.Contains($"'{alias}'") == true).ToArray();

}
