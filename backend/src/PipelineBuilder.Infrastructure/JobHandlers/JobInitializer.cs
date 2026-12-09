using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.UseCases.Schedules;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Persistence;
using TickerQ.Utilities.Interfaces.Managers;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models.Ticker;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed partial class JobInitializer(IServiceScopeFactory scopeFactory, ILogger<JobInitializer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        await db.Initialize(cancellationToken);
        var workerSettings = await scope.ServiceProvider.GetRequiredService<IWorkerSettingsPersistence>().Load(cancellationToken);
        scope.ServiceProvider.GetRequiredService<PipelineWorkerSettings>()
            .Update(workerSettings.RegularCapacity, workerSettings.LongRunningCapacity);
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in PipelineRoles.All)
            if (!await roles.RoleExistsAsync(role) && !(await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded)
                throw new InvalidOperationException($"Could not initialize required role '{role}'.");
        await db.Runs.Where(r => r.Status == RunStatuses.Running).ExecuteUpdateAsync(set => set
            .SetProperty(r => r.Status, RunStatuses.Interrupted).SetProperty(r => r.FinishedAt, DateTimeOffset.UtcNow)
            .SetProperty(r => r.Error, "The process stopped during execution; check output before starting another run."), cancellationToken);
        await db.RunSteps.Where(step => step.Status == RunStatuses.Running &&
                db.Runs.Any(run => run.Id == step.RunId && run.Status == RunStatuses.Interrupted))
            .ExecuteUpdateAsync(set => set.SetProperty(step => step.Status, RunStatuses.Interrupted)
                .SetProperty(step => step.FinishedAt, DateTimeOffset.UtcNow)
                .SetProperty(step => step.Error, "The process stopped before this step completed."), cancellationToken);
        TickerQInstanceFactory.Initialize();
        var scheduled = await scope.ServiceProvider.GetRequiredService<ITimeTickerManager<TimeTicker>>().AddAsync(new TimeTicker
        {
            Function = "ExecutePipeline", ExecutionTime = DateTime.UtcNow.AddSeconds(1)
        }, cancellationToken);
        if (!scheduled.IsSucceded) throw new InvalidOperationException("Could not schedule the pipeline worker.", scheduled.Exception);
        scope.ServiceProvider.GetRequiredService<ITickerHost>().Start();
        await scope.ServiceProvider.GetRequiredService<PipelineWorkerState>().Started.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        // TickerQ storage is in-memory: rebuild cron registrations from persisted schedules. Missed occurrences are not replayed.
        var synced = await scope.ServiceProvider.GetRequiredService<IUseCase<SyncScheduleTriggersInput, SyncScheduleTriggersOutput>>().Handle(new(), cancellationToken);
        if (synced.IsError)
            Log.ScheduleSyncFailed(logger, synced.FirstError.Description);
        var scheduleQueries = scope.ServiceProvider.GetRequiredService<IScheduleQueries>();
        var triggerSchedule = scope.ServiceProvider.GetRequiredService<IUseCase<TriggerScheduledRunsInput, TriggerScheduledRunsOutput>>();
        var now = DateTimeOffset.UtcNow;
        ScheduleRecord[] schedules;
        try { schedules = await scheduleQueries.GetSchedules(cancellationToken); }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException)
        {
            Log.ScheduleLoadFailed(logger, exception);
            return;
        }
        foreach (var schedule in schedules)
            if (schedule.IsActive)
                await triggerSchedule.Handle(new(schedule.Id, now), cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITickerHost>().Stop();
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Could not restore schedule triggers: {Message}")]
        public static partial void ScheduleSyncFailed(ILogger logger, string message);

        [LoggerMessage(Level = LogLevel.Error, Message = "Could not load persisted schedules during startup; schedule processing is disabled until the next restart.")]
        public static partial void ScheduleLoadFailed(ILogger logger, Exception exception);
    }
}
