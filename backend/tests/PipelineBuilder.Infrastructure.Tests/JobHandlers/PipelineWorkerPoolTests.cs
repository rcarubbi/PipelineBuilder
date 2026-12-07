using ErrorOr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.JobHandlers;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

[TestClass]
public sealed class PipelineWorkerPoolTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(65)]
    public void Settings_When_CapacityIsOutsideRange_Then_ValidationFails(int poolSize)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new PipelineWorkerSettings().Update(poolSize, 3));
    }

    [TestMethod]
    public async Task Execute_When_PoolIsFull_Then_UsesSeparateScopesAndClaimsNextAfterCompletion()
    {
        var work = new BlockingWork();
        var settings = new PipelineWorkerSettings();
        settings.Update(2, 2);
        await using var services = new ServiceCollection()
            .AddSingleton(work)
            .AddScoped<IUseCase<ExecuteNextRunInput, ExecuteNextRunOutput>, BlockingUseCase>()
            .BuildServiceProvider();
        var state = new PipelineWorkerState();
        var sut = new ExecutePipelineJob(services.GetRequiredService<IServiceScopeFactory>(), state,
            settings, NullLogger<ExecutePipelineJob>.Instance);
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var running = sut.Execute(ct.Token);
        try
        {
            await work.AllStarted.Task.WaitAsync(ct.Token);
            work.Started.ShouldBe(128);
            work.Instances.ShouldBe(128);
            await sut.Execute(ct.Token); // Duplicate ticker must not start another pool.
            work.Started.ShouldBe(128);
            settings.Update(1, 1);

            work.Release.Release();
            await work.NextStarted.Task.WaitAsync(ct.Token);
            work.Started.ShouldBeGreaterThanOrEqualTo(129);
            state.IsRunning.ShouldBeTrue();
        }
        finally
        {
            if (!running.IsCompleted)
            {
                await ct.CancelAsync();
            }
            await running;
        }
        state.IsRunning.ShouldBeFalse();
    }

    private sealed class BlockingWork
    {
        public int Started;
        public int Instances;
        public readonly SemaphoreSlim Release = new(0);
        public readonly TaskCompletionSource AllStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource NextStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Active;
        public int MaximumActive;
    }

    private sealed class BlockingUseCase : IUseCase<ExecuteNextRunInput, ExecuteNextRunOutput>
    {
        private readonly BlockingWork _work;

        public BlockingUseCase(BlockingWork work)
        {
            _work = work;
            Interlocked.Increment(ref _work.Instances);
        }

        public async Task<ErrorOr<ExecuteNextRunOutput>> Handle(ExecuteNextRunInput input, CancellationToken ct)
        {
            var active = Interlocked.Increment(ref _work.Active);
            int observed;
            while (active > (observed = Volatile.Read(ref _work.MaximumActive)) &&
                   Interlocked.CompareExchange(ref _work.MaximumActive, active, observed) != observed)
                Thread.Yield();
            var started = Interlocked.Increment(ref _work.Started);
            if (started == 128) _work.AllStarted.TrySetResult();
            if (started == 129) _work.NextStarted.TrySetResult();
            try
            {
                await _work.Release.WaitAsync(ct);
                return new ExecuteNextRunOutput(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new ExecuteNextRunOutput(false);
            }
            finally { Interlocked.Decrement(ref _work.Active); }
        }
    }
}
