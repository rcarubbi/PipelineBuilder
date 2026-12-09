using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.JobHandlers;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

[TestClass]
public sealed class KafkaStopSubscriptionsTests
{
    [TestMethod]
    public async Task Open_WhenEachTriggerHasMissingSecret_LogsEachFailureAndDoesNotInterrupt()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var logger = new RecordingLogger();
        var subscriptions = new KafkaStopSubscriptions(services.GetRequiredService<IServiceScopeFactory>(), logger);
        var run = Run("first", "second");

        await subscriptions.Open(run, new Dictionary<string, string>(), CancellationToken.None);
        await subscriptions.Close(run.Id);

        logger.Errors.Count.ShouldBe(2);
        logger.Errors[0].ShouldContain("first");
        logger.Errors[1].ShouldContain("second");
    }

    [TestMethod]
    public async Task Open_WhenCancelled_PropagatesCancellation()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var subscriptions = new KafkaStopSubscriptions(services.GetRequiredService<IServiceScopeFactory>(), new RecordingLogger());
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => subscriptions.Open(Run("stop"),
            new Dictionary<string, string>(), cancel.Token));
    }

    private static ClaimedRunRecord Run(params string[] ids)
    {
        var triggers = ids.Select(id => new ReactiveStopTriggerRecord(id,
            new KafkaProviderRecord(id, "broker:9092", "control", "", [], Password: "${secret.MISSING}"), ["test"])).ToArray();
        return new(Guid.NewGuid(), Guid.NewGuid(), 1,
            new RunSnapshotRecord(new DefinitionRecord(1, []), "test", new(), "1", StopTriggers: triggers));
    }

    private sealed class RecordingLogger : ILogger<KafkaStopSubscriptions>
    {
        public List<string> Errors { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Errors.Add(formatter(state, exception));
        }
    }
}
