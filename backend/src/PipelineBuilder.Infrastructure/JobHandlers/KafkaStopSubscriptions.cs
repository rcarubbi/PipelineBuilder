using System.Collections.Concurrent;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed class KafkaStopSubscriptions(IServiceScopeFactory scopes, ILogger<KafkaStopSubscriptions> logger) : IRunStopSubscriptions
{
    private readonly ConcurrentDictionary<Guid, Subscription[]> active = new();

    public async Task Open(ClaimedRunRecord run, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        var triggers = (run.Snapshot.StopTriggers ?? []).Where(x => x.Provider is KafkaProviderRecord).ToArray();
        if (triggers.Length == 0) return;
        var subscriptions = new List<Subscription>();
        try
        {
            foreach (var trigger in triggers)
            {
                ct.ThrowIfCancellationRequested();
                var cancel = new CancellationTokenSource();
                Task? task = null;
                try
                {
                    var provider = (KafkaProviderRecord)DataProviderModules.Resolve(trigger.Provider,
                        new TextResolver(run.Snapshot.Environment, run.Snapshot.Variables));
                    var password = PipelineSecretResolver.ResolveExpression(provider.Password, secrets, trigger.Id);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    task = Task.Run(() => Consume(run.Id, provider, password, ready, cancel.Token), CancellationToken.None);
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                    subscriptions.Add(new(cancel, task));
                }
                catch (Exception ex)
                {
                    await cancel.CancelAsync();
                    if (task is not null) await task;
                    cancel.Dispose();
                    if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
                    logger.LogError(ex, "Could not open Kafka Stop subscription for run {RunId} (trigger {TriggerId}).", run.Id, trigger.Id);
                }
            }
            if (subscriptions.Count == 0) return;
            if (!active.TryAdd(run.Id, subscriptions.ToArray()))
                throw new InvalidOperationException("Kafka Stop subscriptions already exist for this run.");
        }
        catch
        {
            await CloseSubscriptions(subscriptions);
            throw;
        }
    }

    private async Task Consume(Guid runId, KafkaProviderRecord provider, string password, TaskCompletionSource ready, CancellationToken ct)
    {
        try
        {
            var group = $"pipelinebuilder-stop-{runId:N}-{Guid.NewGuid():N}";
            await KafkaConnection.ValidateHosts((KafkaDataProvider)provider.MapToDomain(), ct);
            var config = KafkaTriggerSettings.Config(provider, password, group, true);
            Error? failure = null;
            var revoked = false;
            var assigned = false;
            using var consumer = new ConsumerBuilder<Ignore, byte[]>(config)
                .SetPartitionsAssignedHandler((client, partitions) =>
                {
                    // Pin concrete end offsets before reporting readiness. Offset.End would
                    // otherwise be resolved asynchronously after the run has started.
                    var offsets = partitions.Select(partition => new TopicPartitionOffset(partition,
                        client.QueryWatermarkOffsets(partition, TimeSpan.FromSeconds(5)).High)).ToList();
                    assigned = true;
                    return offsets;
                })
                .SetPartitionsRevokedHandler((_, _) => { if (!ct.IsCancellationRequested) revoked = true; })
                .SetErrorHandler((_, error) =>
                {
                    if (error.IsFatal || error.Code == ErrorCode.Local_AllBrokersDown)
                    {
                        failure = error;
                    }
                }).Build();
            consumer.Subscribe(provider.Topic);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var message = consumer.Consume(TimeSpan.FromSeconds(1));
                    if (failure is not null) throw new KafkaException(failure);
                    if (revoked) throw new InvalidOperationException("Kafka Stop partitions were revoked.");
                    if (assigned) ready.TrySetResult();
                    if (message is null) continue;
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IPipelineRepository>().Stop(runId, CancellationToken.None);
                }
            }
            finally { consumer.Close(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { ready.TrySetCanceled(ct); }
        catch (Exception ex)
        {
            if (ready.TrySetException(ex) || ct.IsCancellationRequested) return;
            logger.LogError(ex, "Kafka Stop subscription lost for run {RunId}.", runId);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPipelineRepository>()
                    .RequestInterruption(runId, $"The Kafka Stop subscription was lost: {ex.Message}", CancellationToken.None);
            }
            catch (Exception interruption) { logger.LogError(interruption, "Could not interrupt run {RunId}.", runId); }
        }
    }

    public async Task Close(Guid runId)
    {
        if (!active.TryRemove(runId, out var subscriptions)) return;
        await CloseSubscriptions(subscriptions);
    }

    private static async Task CloseSubscriptions(IEnumerable<Subscription> subscriptions)
    {
        foreach (var subscription in subscriptions) await subscription.Cancel.CancelAsync();
        foreach (var subscription in subscriptions)
        {
            await subscription.Task;
            subscription.Cancel.Dispose();
        }
    }

    private sealed record Subscription(CancellationTokenSource Cancel, Task Task);
}
