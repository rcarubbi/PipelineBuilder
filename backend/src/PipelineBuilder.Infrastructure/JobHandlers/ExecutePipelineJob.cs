using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using TickerQ.Utilities.Base;
using TickerQ.Utilities.Enums;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed partial class ExecutePipelineJob(IServiceScopeFactory scopeFactory, PipelineWorkerState state,
    PipelineWorkerSettings settings, ILogger<ExecutePipelineJob> logger)
{
    private const int WorkerCount = 128;
    private const int PollIntervalMilliseconds = 1000;
    [TickerFunction("ExecutePipeline", TickerTaskPriority.LongRunning)]
    public async Task Execute(CancellationToken ct)
    {
        if (!state.TryStart()) return;
        try
        {
            var workers = Enumerable.Range(0, WorkerCount).Select(_ => Run(ct)).ToArray();
            try { await Task.WhenAll(workers); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
        finally { state.Stop(); }
    }

    private async Task Run(CancellationToken ct)
    {
        // Spread the workers across the poll interval so they do not queue on the claim lock holding a connection each.
        await Task.Delay(Random.Shared.Next(PollIntervalMilliseconds), ct);
        while (!ct.IsCancellationRequested)
        {
            var executed = false;
            try
            {
                var current = settings.Current;
                await using var scope = scopeFactory.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IUseCase<ExecuteNextRunInput, ExecuteNextRunOutput>>()
                    .Handle(new(current.RegularCapacity, current.LongRunningCapacity), ct);
                if (result.IsError) Log.Rejected(logger, string.Join("; ", result.Errors.Select(error => error.Description)));
                else executed = result.Value.Executed;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.Failed(logger, ex);
            }
            if (!executed && !ct.IsCancellationRequested)
            {
                // Keep the TickerQ job alive; idle runners poll without rescheduling tickers.
                await Task.Delay(PollIntervalMilliseconds, ct);
            }
        }
    }


    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Pipeline worker encountered an infrastructure failure.")]
        public static partial void Failed(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Error, Message = "Pipeline worker rejected execution: {Reason}")]
        public static partial void Rejected(ILogger logger, string reason);
    }
}
