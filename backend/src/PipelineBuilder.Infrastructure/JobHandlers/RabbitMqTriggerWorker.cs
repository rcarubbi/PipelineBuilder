using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Files;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PipelineBuilder.Infrastructure.JobHandlers;

/// <summary>
/// Consumes Start control messages per pipeline trigger and environment. A delivery is
/// acknowledged only after its run admission commits; the run row itself is the
/// deduplication record for its message ID.
/// </summary>
public sealed partial class RabbitMqTriggerWorker(IServiceScopeFactory scopeFactory, ILogger<RabbitMqTriggerWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, Subscription> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _failedAt = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await Reconcile(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception) { Log.PollFailed(logger, exception); }
            }
        }
        finally
        {
            foreach (var key in _subscriptions.Keys.ToArray()) await Remove(key);
        }
    }

    private async Task Reconcile(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
        var secrets = scope.ServiceProvider.GetRequiredService<IPipelineSecretRepository>();
        var desired = new Dictionary<string, Desired>(StringComparer.Ordinal);
        foreach (var pipeline in await queries.GetAllPipelines(ct))
            foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<RabbitMqStartTriggerRecord>())
                foreach (var environment in trigger.Environments)
                {
                    if (!pipeline.Document.Environments.TryGetValue(environment, out var variables)) continue;
                    try
                    {
                        if (trigger.Provider is not RabbitMqProviderRecord)
                        {
                            Log.InvalidSettings(logger, pipeline.Id, trigger.Id, environment, "Connect a RabbitMQ provider.");
                            continue;
                        }
                        var references = PipelineSecretReferences.InProvider(trigger.Provider).ToArray();
                        var values = await secrets.GetValues(pipeline.Id, environment,
                            references.Select(reference => reference.Name).Distinct(StringComparer.Ordinal).ToArray(), ct);
                        var missing = references.Where(reference => !values.ContainsKey(reference.Name)).ToArray();
                        if (missing.Length > 0)
                        {
                            Log.InvalidSettings(logger, pipeline.Id, trigger.Id, environment,
                                $"Missing pipeline secrets: {string.Join(", ", missing.Select(item => item.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}.");
                            continue;
                        }
                        var provider = (RabbitMqProviderRecord)DataProviderModules.Resolve(trigger.Provider, new TextResolver(environment, variables));
                        var password = PipelineSecretResolver.Resolve(provider.Password, values, trigger.Id) ?? "";
                        desired[$"{pipeline.Id:D}|{trigger.Id}|{environment}"] = new(pipeline.Id, trigger.Id, environment,
                            provider.Host, provider.Port, provider.Username, password, provider.VirtualHost, provider.Queue,
                            provider.SslEnabled);
                    }
                    catch (PipelineDataException exception)
                    {
                        Log.InvalidSettings(logger, pipeline.Id, trigger.Id, environment, exception.Message);
                    }
                }

        foreach (var key in _subscriptions.Keys.Where(key => !desired.ContainsKey(key)).ToArray())
            await Remove(key);

        foreach (var (key, settings) in desired)
        {
            if (_subscriptions.TryGetValue(key, out var existing))
            {
                if (existing.Settings == settings && existing.Channel.IsOpen && existing.Connection.IsOpen) continue;
                await Remove(key);
            }
            if (_failedAt.TryGetValue(key, out var failed) && DateTimeOffset.UtcNow - failed < RetryInterval) continue;
            try
            {
                _subscriptions[key] = await Subscribe(settings, ct);
                _failedAt.Remove(key);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _failedAt[key] = DateTimeOffset.UtcNow;
                Log.SubscribeFailed(logger, settings.PipelineId, settings.TriggerId, settings.Environment, exception);
            }
        }
    }

    private async Task<Subscription> Subscribe(Desired settings, CancellationToken ct)
    {
        await RabbitMqConnection.ValidateHost(settings.Host, settings.TriggerId, ct);
        var connection = await RabbitMqConnection.Create(settings.TriggerId, settings.Host, settings.Port, settings.Username,
            settings.Password, settings.VirtualHost, settings.SslEnabled).CreateConnectionAsync(ct);
        IChannel? channel = null;
        try
        {
            channel = await connection.CreateChannelAsync(cancellationToken: ct);
            await channel.BasicQosAsync(0, prefetchCount: 1, global: false, ct);
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += (_, delivery) => Handle(settings, channel, delivery);
            var tag = await channel.BasicConsumeAsync(settings.Queue, autoAck: false, consumer, ct);
            return new(settings, connection, channel, tag);
        }
        catch
        {
            if (channel is not null) await channel.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task Handle(Desired settings, IChannel channel, BasicDeliverEventArgs delivery)
    {
        var messageId = delivery.BasicProperties.MessageId;
        if (string.IsNullOrWhiteSpace(messageId))
        {
            // A message without an ID can never be deduplicated, so do not requeue it.
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false);
            Log.MissingMessageId(logger, settings.PipelineId, settings.TriggerId, settings.Environment);
            return;
        }
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
            var admission = scope.ServiceProvider.GetRequiredService<RunAdmission>();
            // Enqueue commits its own transaction before this method returns, so the
            // acknowledgement below always follows durable admission.
            var pipeline = await queries.GetPipeline(settings.PipelineId, CancellationToken.None);
            if (pipeline is null)
            {
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
                return;
            }
            var trigger = (pipeline.Document.Triggers ?? []).OfType<RabbitMqStartTriggerRecord>()
                .FirstOrDefault(item => item.Id == settings.TriggerId);
            if (trigger is null)
            {
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
                return;
            }
            var result = await admission.QueueRabbitMqStart(pipeline, settings.Environment, trigger, messageId, CancellationToken.None);
            if (result.IsError && result.FirstError.Code != RunErrorCodes.DuplicateTrigger)
                Log.AdmissionRejected(logger, settings.PipelineId, settings.TriggerId, settings.Environment,
                    string.Join(" ", result.Errors.Select(error => error.Description)));
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
        }
        catch (Exception exception)
        {
            Log.DeliveryFailed(logger, settings.PipelineId, settings.TriggerId, exception);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true);
        }
    }

    private async Task Remove(string key)
    {
        if (!_subscriptions.Remove(key, out var subscription)) return;
        try
        {
            if (subscription.Channel.IsOpen)
                await subscription.Channel.BasicCancelAsync(subscription.ConsumerTag, noWait: false, CancellationToken.None);
            await subscription.Channel.DisposeAsync();
            if (subscription.Connection.IsOpen) await subscription.Connection.CloseAsync();
            await subscription.Connection.DisposeAsync();
        }
        catch (Exception exception) { Log.UnsubscribeFailed(logger, key, exception); }
    }

    private sealed record Desired(Guid PipelineId, string TriggerId, string Environment, string Host, string Port,
        string Username, string Password, string VirtualHost, string Queue, bool SslEnabled);
    private sealed record Subscription(Desired Settings, IConnection Connection, IChannel Channel, string ConsumerTag);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "RabbitMQ trigger reconciliation failed.")]
        public static partial void PollFailed(ILogger logger, Exception exception);
        [LoggerMessage(Level = LogLevel.Error, Message = "RabbitMQ trigger {TriggerId} of pipeline {PipelineId} could not subscribe in {Environment}.")]
        public static partial void SubscribeFailed(ILogger logger, Guid pipelineId, string triggerId, string environment, Exception exception);
        [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ trigger {TriggerId} of pipeline {PipelineId} has invalid settings in {Environment}: {Reason}")]
        public static partial void InvalidSettings(ILogger logger, Guid pipelineId, string triggerId, string environment, string reason);
        [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ Start message without a message ID was rejected for {TriggerId} of pipeline {PipelineId} in {Environment}.")]
        public static partial void MissingMessageId(ILogger logger, Guid pipelineId, string triggerId, string environment);
        [LoggerMessage(Level = LogLevel.Error, Message = "RabbitMQ Start admission failed for {TriggerId} of pipeline {PipelineId} in {Environment}: {Reason}")]
        public static partial void AdmissionRejected(ILogger logger, Guid pipelineId, string triggerId, string environment, string reason);
        [LoggerMessage(Level = LogLevel.Error, Message = "RabbitMQ Start delivery failed for {TriggerId} of pipeline {PipelineId}; it will be redelivered.")]
        public static partial void DeliveryFailed(ILogger logger, Guid pipelineId, string triggerId, Exception exception);
        [LoggerMessage(Level = LogLevel.Error, Message = "Could not close RabbitMQ trigger subscription {Key}.")]
        public static partial void UnsubscribeFailed(ILogger logger, string key, Exception exception);
    }
}
