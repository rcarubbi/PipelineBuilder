using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Infrastructure.Providers;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed partial class ProviderPluginStopSubscriptions(IServiceScopeFactory scopes, ProviderPluginRegistry plugins,
    IProviderPluginHttpClientFactory httpClientFactory, IProviderPluginEndpointPolicy endpointPolicy,
    ILogger<ProviderPluginStopSubscriptions> logger)
{
    private readonly ConcurrentDictionary<Guid, Subscription[]> subscriptions = new();

    public async Task Open(ClaimedRunRecord run, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        List<Subscription> opened = [];
        try
        {
            foreach (var trigger in run.Snapshot.StopTriggers ?? [])
            {
                if (trigger.Provider is not PluginProviderRecord provider) continue;
                if (!plugins.TryGetKind(provider.ModuleId, provider.KindId, out var kind) ||
                    !kind.Manifest.Capabilities.Contains(ProviderPluginCapabilities.StopTrigger) ||
                    kind.Runtime is not IProviderStopTriggerPlugin stopper)
                    throw new InvalidOperationException($"Provider kind '{provider.ModuleId}/{provider.KindId}' does not provide the required Stop trigger.");
                var resolver = new TextResolver(run.Snapshot.Environment, run.Snapshot.Variables);
                var resolved = (PluginProviderRecord)DataProviderModules.Resolve(provider, resolver);
                var configuration = ProviderPluginConfigurationResolver.Prepare(kind, resolved.ConfigVersion,
                    resolved.Config.GetRawText(), secrets, trigger.Id, resolver);
                var context = new ProviderPluginTriggerContext(run.PipelineId, kind.ModuleManifest.Id, kind.Manifest.Id,
                    trigger.Id, run.Snapshot.Environment,
                    resolved.Id, secrets, httpClientFactory, endpointPolicy, plugins.Dependencies(kind.ModuleManifest.Id));
                IAsyncEnumerable<ProviderPluginTriggerEvent> events;
                try { events = await stopper.SubscribeStop(configuration, context, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { throw new InvalidOperationException("Provider plugin Stop subscription could not be established."); }
                opened.Add(new(trigger.Id, CancellationTokenSource.CreateLinkedTokenSource(ct),
                    Task.CompletedTask));
                var subscription = opened[^1];
                opened[^1] = subscription with { Task = Task.Run(() => Consume(run.Id, subscription, events), CancellationToken.None) };
            }
            if (!subscriptions.TryAdd(run.Id, opened.ToArray()))
                throw new InvalidOperationException("Provider plugin Stop subscriptions already exist for this run.");
        }
        catch
        {
            await CloseSubscriptions(opened);
            throw;
        }
    }

    public async Task Close(Guid runId)
    {
        if (subscriptions.TryRemove(runId, out var opened)) await CloseSubscriptions(opened);
    }

    private async Task Consume(Guid runId, Subscription subscription, IAsyncEnumerable<ProviderPluginTriggerEvent> events)
    {
        try
        {
            await using var enumerator = events.GetAsyncEnumerator(subscription.Cancel.Token);
            if (await enumerator.MoveNextAsync())
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPipelineRepository>().Stop(runId, CancellationToken.None);
                return;
            }
            throw new InvalidOperationException("Provider Stop trigger subscription ended unexpectedly.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !subscription.Cancel.IsCancellationRequested)
        {
            Log.SubscriptionFailed(logger, subscription.TriggerId, runId);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPipelineRepository>()
                .RequestInterruption(runId, "The provider plugin Stop subscription was lost.", CancellationToken.None);
        }
    }

    private static async Task CloseSubscriptions(IEnumerable<Subscription> opened)
    {
        var all = opened.ToArray();
        foreach (var subscription in all) await subscription.Cancel.CancelAsync();
        try { await Task.WhenAll(all.Select(subscription => subscription.Task)); }
        finally { foreach (var subscription in all) subscription.Cancel.Dispose(); }
    }

    private sealed record Subscription(string TriggerId, CancellationTokenSource Cancel, Task Task);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Provider plugin Stop subscription {TriggerId} failed for run {RunId}.")]
        public static partial void SubscriptionFailed(ILogger logger, string triggerId, Guid runId);
    }
}
