using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PipelineBuilder.Infrastructure.JobHandlers;

/// <summary>
/// Each eligible run binds its own temporary Stop queue. A message on that queue can
/// therefore only target the run that created it, and a stale delivery from an earlier
/// run cannot affect a later one.
/// </summary>
public sealed partial class RabbitMqStopSubscriptions(IServiceScopeFactory scopeFactory, ILogger<RabbitMqStopSubscriptions> logger)
    : IRunStopSubscriptions
{
    private readonly Dictionary<Guid, Subscription[]> _active = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task Open(ClaimedRunRecord run, CancellationToken ct)
    {
        var triggers = run.Snapshot.StopTriggers;
        if (triggers is null)
        {
            // shortcut: legacy snapshots lack Stop wiring; remove this fallback after pre-upgrade queued runs have drained.
            await using var scope = scopeFactory.CreateAsyncScope();
            var pipeline = await scope.ServiceProvider.GetRequiredService<IDesignerQueries>()
                .GetPipeline(run.PipelineId, ct);
            triggers = pipeline?.Document.Triggers?.OfType<RabbitMqStopTriggerRecord>()
                .Where(trigger => trigger.Environments.Contains(run.Snapshot.Environment, StringComparer.Ordinal)).ToArray() ?? [];
        }
        if (triggers.Length == 0) return;

        var subscriptions = new List<Subscription>();
        foreach (var trigger in triggers)
        {
            try { subscriptions.Add(await Subscribe(run.Id, trigger, run.Snapshot.Variables, ct)); }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.SubscribeFailed(logger, run.Id, trigger.Id, exception);
            }
        }
        if (subscriptions.Count == 0) return;
        await _gate.WaitAsync(ct);
        try { _active[run.Id] = subscriptions.ToArray(); }
        finally { _gate.Release(); }
    }

    private async Task<Subscription> Subscribe(Guid runId, RabbitMqStopTriggerRecord trigger,
        Dictionary<string, string> variables, CancellationToken ct)
    {
        if (trigger.Provider.MapToDomain() is not MessageDataProvider provider)
            throw new PipelineDataException("Connect a RabbitMQ provider to the Stop trigger.", trigger.Id);
        var host = RabbitMqTriggerSettings.ResolveEnvironment(provider.Host, variables);
        var port = RabbitMqTriggerSettings.ResolveEnvironment(provider.Port, variables);
        var username = RabbitMqTriggerSettings.ResolveEnvironment(provider.Username, variables);
        var virtualHost = RabbitMqTriggerSettings.ResolveEnvironment(provider.VirtualHost, variables);
        var exchange = RabbitMqTriggerSettings.ResolveEnvironment(provider.Exchange, variables);
        var routingKey = RabbitMqTriggerSettings.ResolveEnvironment(provider.RoutingKey, variables);
        await RabbitMqConnection.ValidateHost(host, trigger.Id, ct);
        var connection = await RabbitMqConnection.Create(trigger.Id, host, port, username, provider.Password,
            virtualHost, provider.SslEnabled).CreateConnectionAsync(ct);
        IChannel? channel = null;
        try
        {
            channel = await connection.CreateChannelAsync(cancellationToken: ct);
            var declared = await channel.QueueDeclareAsync(queue: "", durable: false, exclusive: true, autoDelete: true,
                arguments: null, cancellationToken: ct);
            await channel.QueueBindAsync(declared.QueueName, exchange, routingKey, arguments: null, cancellationToken: ct);
            var subscription = new Subscription(connection, channel);
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, delivery) =>
            {
                try
                {
                    await using var messageScope = scopeFactory.CreateAsyncScope();
                    await messageScope.ServiceProvider.GetRequiredService<IPipelineRepository>()
                        .Stop(runId, CancellationToken.None);
                    await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    Log.StopFailed(logger, runId, exception);
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
                }
            };
            channel.ChannelShutdownAsync += async (_, reason) =>
            {
                if (subscription.IsClosed || reason.Initiator == ShutdownInitiator.Application) return;
                await Interrupt(runId, reason.ReplyText);
            };
            consumer.UnregisteredAsync += async (_, _) =>
            {
                // The broker can cancel the consumer (for example when its queue is deleted) without closing the channel.
                if (subscription.IsClosed) return;
                await Interrupt(runId, "the Stop consumer was cancelled");
            };
            subscription.ConsumerTag = await channel.BasicConsumeAsync(declared.QueueName, autoAck: false, consumer, ct);
            return subscription;
        }
        catch
        {
            if (channel is not null) await channel.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task Interrupt(Guid runId, string reason)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPipelineRepository>()
            .RequestInterruption(runId, $"The RabbitMQ Stop subscription was lost: {reason}", CancellationToken.None);
    }

    public async Task Close(Guid runId)
    {
        Subscription[] subscriptions;
        await _gate.WaitAsync();
        try
        {
            if (!_active.Remove(runId, out var removed)) return;
            subscriptions = removed;
        }
        finally { _gate.Release(); }
        foreach (var subscription in subscriptions)
        {
            subscription.IsClosed = true;
            try
            {
                if (subscription.Channel.IsOpen)
                    await subscription.Channel.BasicCancelAsync(subscription.ConsumerTag, noWait: false, CancellationToken.None);
                await subscription.Channel.DisposeAsync();
                if (subscription.Connection.IsOpen) await subscription.Connection.CloseAsync();
                await subscription.Connection.DisposeAsync();
            }
            catch (Exception exception) { Log.CloseFailed(logger, runId, exception); }
        }
    }

    private sealed class Subscription(IConnection connection, IChannel channel)
    {
        public IConnection Connection { get; } = connection;
        public IChannel Channel { get; } = channel;
        public string ConsumerTag { get; set; } = "";
        public bool IsClosed { get; set; }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Could not open the RabbitMQ Stop subscription for run {RunId} (trigger {TriggerId}).")]
        public static partial void SubscribeFailed(ILogger logger, Guid runId, string triggerId, Exception exception);
        [LoggerMessage(Level = LogLevel.Error, Message = "RabbitMQ Stop message could not be applied to run {RunId}; it will be redelivered.")]
        public static partial void StopFailed(ILogger logger, Guid runId, Exception exception);
        [LoggerMessage(Level = LogLevel.Error, Message = "Could not close the RabbitMQ Stop subscription for run {RunId}.")]
        public static partial void CloseFailed(ILogger logger, Guid runId, Exception exception);
    }
}

internal static partial class RabbitMqTriggerSettings
{
    public static string ResolveEnvironment(string value, Dictionary<string, string> variables) =>
        EnvironmentPattern().Replace(value, match => variables.TryGetValue(match.Groups[1].Value, out var resolved)
            ? resolved : throw new PipelineDataException($"Environment variable '{match.Groups[1].Value}' is not defined."));

    [GeneratedRegex(@"\$\{env\.([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentPattern();
}
