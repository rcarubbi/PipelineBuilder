using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed class KafkaTriggerWorker(IServiceScopeFactory scopes, ILogger<KafkaTriggerWorker> logger) : BackgroundService
{
    private readonly Dictionary<string, Subscription> subscriptions = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await Reconcile(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogError(ex, "Kafka trigger reconciliation failed."); }
            }
        }
        finally
        {
            foreach (var sub in subscriptions.Values) await sub.Cancel.CancelAsync();
            await Task.WhenAll(subscriptions.Values.Select(sub => sub.Task));
            foreach (var sub in subscriptions.Values) sub.Cancel.Dispose();
        }
    }

    private async Task Reconcile(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
        var secrets = scope.ServiceProvider.GetRequiredService<IPipelineSecretRepository>();
        var desired = new Dictionary<string, Settings>(StringComparer.Ordinal);
        foreach (var pipeline in await queries.GetAllPipelines(ct))
        {
        foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>())
        {
            if (trigger.Provider is not KafkaProviderRecord) continue;
            foreach (var environment in trigger.Environments)
            {
                if (!pipeline.Document.Environments.TryGetValue(environment, out var variables)) continue;
                try
                {
                    var provider = (KafkaProviderRecord)DataProviderModules.Resolve(trigger.Provider, new TextResolver(environment, variables));
                    var references = PipelineSecretReferences.InProvider(provider).ToArray();
                    var values = await secrets.GetValues(pipeline.Id, environment,
                        references.Select(x => x.Name).Distinct(StringComparer.Ordinal).ToArray(), ct);
                    if (references.Any(x => !values.ContainsKey(x.Name))) throw new InvalidOperationException("Missing Kafka secret.");
                    var password = PipelineSecretResolver.ResolveExpression(provider.Password, values, trigger.Id);
                    desired[$"{pipeline.Id:D}|{trigger.Id}|{environment}"] = new(pipeline.Id, trigger.Id, environment, provider, password);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Invalid Kafka trigger {TriggerId} in {Environment}.", trigger.Id, environment);
                }
            }
        }
        }
        foreach (var key in subscriptions.Keys.ToArray())
        {
            var sub = subscriptions[key];
            if (desired.TryGetValue(key, out var settings) &&
                System.Text.Json.JsonSerializer.Serialize(sub.Settings) == System.Text.Json.JsonSerializer.Serialize(settings) &&
                !sub.Task.IsCompleted) continue;
            await sub.Cancel.CancelAsync();
            await sub.Task;
            sub.Cancel.Dispose();
            subscriptions.Remove(key);
        }
        foreach (var (key, settings) in desired)
        {
            if (subscriptions.ContainsKey(key)) continue;
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            subscriptions[key] = new(settings, cancel, Task.Run(() => Consume(settings, cancel.Token), CancellationToken.None));
        }
    }

    private async Task Consume(Settings settings, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var group = string.IsNullOrWhiteSpace(settings.Provider.GroupId)
                    ? KafkaTriggerSettings.StartGroup(settings.PipelineId, settings.TriggerId, settings.Environment)
                    : settings.Provider.GroupId;
                await KafkaConnection.ValidateHosts((KafkaDataProvider)settings.Provider.MapToDomain(), ct);
                using var consumer = new ConsumerBuilder<Ignore, byte[]>(KafkaTriggerSettings.Config(settings.Provider, settings.Password, group, false)).Build();
                consumer.Subscribe(settings.Provider.Topic);
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var message = consumer.Consume(ct);
                        await using var scope = scopes.CreateAsyncScope();
                        var pipeline = await scope.ServiceProvider.GetRequiredService<IDesignerQueries>().GetPipeline(settings.PipelineId, ct);
                        var trigger = (pipeline?.Document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>()
                            .FirstOrDefault(x => x.Id == settings.TriggerId && x.Provider is KafkaProviderRecord && x.Environments.Contains(settings.Environment));
                        if (pipeline is null || trigger is null) break;
                        var result = await scope.ServiceProvider.GetRequiredService<RunAdmission>().QueueKafkaStart(pipeline,
                            settings.Environment, trigger, message.Topic, message.Partition.Value, message.Offset.Value, ct);
                        if (result.IsError && result.FirstError.Code != RunErrorCodes.DuplicateTrigger)
                            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(x => x.Description)));
                        consumer.Commit(message);
                    }
                }
                finally { consumer.Close(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Kafka start trigger {TriggerId} failed; retrying without committing.", settings.TriggerId);
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
    }

    private sealed record Settings(Guid PipelineId, string TriggerId, string Environment, KafkaProviderRecord Provider, string Password);
    private sealed record Subscription(Settings Settings, CancellationTokenSource Cancel, Task Task);
}
