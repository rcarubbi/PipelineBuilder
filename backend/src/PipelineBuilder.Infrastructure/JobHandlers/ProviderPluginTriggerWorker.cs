using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Providers;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed partial class ProviderPluginTriggerWorker(IServiceScopeFactory scopes, ProviderPluginRegistry plugins,
    IProviderPluginHttpClientFactory httpClientFactory, IProviderPluginEndpointPolicy endpointPolicy,
    ILogger<ProviderPluginTriggerWorker> logger) : BackgroundService
{
    private readonly Dictionary<string, Subscription> subscriptions = new(StringComparer.Ordinal);
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await Reconcile(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception) { Log.ReconciliationFailed(logger); }
            }
        }
        finally
        {
            foreach (var subscription in subscriptions.Values) await subscription.Cancel.CancelAsync();
            await Task.WhenAll(subscriptions.Values.Select(subscription => subscription.Task));
            foreach (var subscription in subscriptions.Values) subscription.Cancel.Dispose();
        }
    }

    private async Task Reconcile(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
        var secretRepository = scope.ServiceProvider.GetRequiredService<IPipelineSecretRepository>();
        Dictionary<string, StartSettings> desired = new(StringComparer.Ordinal);
        foreach (var pipeline in await queries.GetAllPipelines(ct))
        {
            var declarations = (pipeline.Document.Definition.Variables ?? []).Where(variable =>
                    !string.IsNullOrWhiteSpace(variable.Name) && variable.Value is not null)
                .GroupBy(variable => variable.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
            foreach (var trigger in (pipeline.Document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>())
            {
                if (trigger.Provider is not PluginProviderRecord providerRecord) continue;
                if (!plugins.TryGetModule(providerRecord.ModuleId, out _))
                {
                    WarnUnavailable(providerRecord.ModuleId, providerRecord.KindId, trigger.Id);
                    continue;
                }
                if (!plugins.TryGetKind(providerRecord.ModuleId, providerRecord.KindId, out var kind) ||
                    !kind.Manifest.Capabilities.Contains(ProviderPluginCapabilities.StartTrigger) ||
                    kind.Runtime is not IProviderStartTriggerPlugin starter)
                {
                    WarnUnavailable(providerRecord.ModuleId, providerRecord.KindId, trigger.Id);
                    continue;
                }
                foreach (var environment in trigger.Environments)
                {
                    if (!pipeline.Document.Environments.TryGetValue(environment, out var variables)) continue;
                    try
                    {
                        var resolver = new TextResolver(environment, variables, declarations);
                        var resolved = (PluginProviderRecord)DataProviderModules.Resolve(providerRecord, resolver);
                        var references = PipelineSecretReferences.InProvider(resolved).ToArray();
                        var values = await secretRepository.GetValues(pipeline.Id, environment,
                            references.Select(reference => reference.Name).Distinct(StringComparer.Ordinal).ToArray(), ct);
                        if (references.Any(reference => !values.ContainsKey(reference.Name)))
                        {
                            Log.MissingSecret(logger, trigger.Id, environment);
                            continue;
                        }
                        var configuration = ProviderPluginConfigurationResolver.Prepare(kind, resolved.ConfigVersion,
                            resolved.Config.GetRawText(), values, trigger.Id, resolver);
                        var key = $"{pipeline.Id:D}|{trigger.Id}|{environment}";
                        var signature = JsonSerializer.Serialize(new { resolved.Config, values });
                        desired[key] = new(pipeline.Id, trigger.Id, environment, resolved, kind, starter, configuration, values, signature);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Log.InvalidTrigger(logger, trigger.Id, environment);
                    }
                }
            }
        }

        foreach (var key in subscriptions.Keys.ToArray())
        {
            var subscription = subscriptions[key];
            if (desired.TryGetValue(key, out var settings) && subscription.Settings.Signature == settings.Signature && !subscription.Task.IsCompleted)
                continue;
            await subscription.Cancel.CancelAsync();
            await subscription.Task;
            subscription.Cancel.Dispose();
            subscriptions.Remove(key);
        }
        foreach (var (key, settings) in desired)
        {
            if (subscriptions.ContainsKey(key)) continue;
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            subscriptions[key] = new(settings, cancel, Task.Run(() => Consume(settings, cancel.Token), CancellationToken.None));
        }
    }

    private async Task Consume(StartSettings settings, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var context = new ProviderPluginTriggerContext(settings.PipelineId, settings.Kind.ModuleManifest.Id,
                    settings.Kind.Manifest.Id, settings.TriggerId, settings.Environment, settings.Provider.Id, settings.Secrets,
                    httpClientFactory, endpointPolicy, plugins.Dependencies(settings.Kind.ModuleManifest.Id));
                var events = await settings.Starter.SubscribeStart(settings.Configuration, context, ct);
                await foreach (var pluginEvent in events.WithCancellation(ct))
                {
                    if (string.IsNullOrWhiteSpace(pluginEvent.Identity) || pluginEvent.Identity.Length > 512)
                        throw new InvalidOperationException("Plugin trigger event identity must be 1 to 512 characters.");
                    await using var scope = scopes.CreateAsyncScope();
                    var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
                    var pipeline = await queries.GetPipeline(settings.PipelineId, ct);
                    var trigger = (pipeline?.Document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>()
                        .FirstOrDefault(item => item.Id == settings.TriggerId && item.Provider is PluginProviderRecord provider &&
                            provider.ModuleId == settings.Kind.ModuleManifest.Id && provider.KindId == settings.Kind.Manifest.Id &&
                            item.Environments.Contains(settings.Environment, StringComparer.Ordinal));
                    if (pipeline is null || trigger is null) break;
                    var result = await scope.ServiceProvider.GetRequiredService<RunAdmission>().QueuePluginStart(pipeline,
                        settings.Environment, settings.Kind.ModuleManifest.Id, settings.Kind.Manifest.Id, settings.TriggerId,
                        pluginEvent.Identity, ct);
                    if (result.IsError && result.FirstError.Code != RunErrorCodes.DuplicateTrigger)
                        throw new InvalidOperationException(string.Join(" ", result.Errors.Select(error => error.Description)));
                }
                throw new InvalidOperationException("Provider plugin Start subscription ended unexpectedly.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                Log.SubscriptionFailed(logger, settings.Kind.ModuleManifest.Id, settings.Kind.Manifest.Id, settings.TriggerId);
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
    }

    private void WarnUnavailable(string moduleId, string kindId, string triggerId)
    {
        if (unavailable.Add($"{moduleId}/{kindId}|{triggerId}")) Log.Unavailable(logger, moduleId, kindId, triggerId);
    }

    private sealed record StartSettings(Guid PipelineId, string TriggerId, string Environment, PluginProviderRecord Provider,
        LoadedProviderKind Kind, IProviderStartTriggerPlugin Starter, ProviderPluginConfiguration Configuration,
        IReadOnlyDictionary<string, string> Secrets, string Signature);
    private sealed record Subscription(StartSettings Settings, CancellationTokenSource Cancel, Task Task);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Provider plugin trigger reconciliation failed.")]
        public static partial void ReconciliationFailed(ILogger logger);
        [LoggerMessage(Level = LogLevel.Warning, Message = "Plugin Start trigger {TriggerId} is missing a pipeline secret in {Environment}.")]
        public static partial void MissingSecret(ILogger logger, string triggerId, string environment);
        [LoggerMessage(Level = LogLevel.Warning, Message = "Provider plugin Start trigger {TriggerId} is invalid in {Environment}.")]
        public static partial void InvalidTrigger(ILogger logger, string triggerId, string environment);
        [LoggerMessage(Level = LogLevel.Error, Message = "Provider plugin module {ModuleId}, kind {KindId}, Start trigger {TriggerId} failed; retrying.")]
        public static partial void SubscriptionFailed(ILogger logger, string moduleId, string kindId, string triggerId);
        [LoggerMessage(Level = LogLevel.Warning, Message = "Provider plugin module {ModuleId}, kind {KindId} is unavailable for Start trigger {TriggerId}.")]
        public static partial void Unavailable(ILogger logger, string moduleId, string kindId, string triggerId);
    }
}
