using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Providers;

internal sealed class PluginRowSource(LoadedProviderKind kind, PluginDataProvider provider,
    IReadOnlyDictionary<string, string> secrets, TextResolver pluginTextResolver, IProviderPluginHttpClientFactory httpClientFactory,
    IProviderPluginEndpointPolicy endpointPolicy, IReadOnlyDictionary<string, IProviderPluginModule> dependencies) : IRowSource
{
    private ProviderPluginConfiguration? _configuration;

    public Task Open(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var metadataSchema = ProviderPluginSchema.ToDomain(kind.Manifest.Schema);
        if (!metadataSchema.SequenceEqual(provider.Schema))
            throw new PipelineDataException($"Provider plugin kind '{kind.ModuleManifest.Id}/{kind.Manifest.Id}' schema metadata does not match the saved provider.", provider.Id);
        _configuration = ProviderPluginConfigurationResolver.Prepare(kind, provider.ConfigVersion, provider.ConfigJson,
            secrets, provider.Id, pluginTextResolver);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<InputRow> Read([EnumeratorCancellation] CancellationToken ct)
    {
        var configuration = _configuration ?? throw new InvalidOperationException("Plugin source was not opened.");
        if (kind.Runtime is not IProviderRowSourcePlugin source)
            throw new PipelineDataException($"Provider plugin kind '{kind.ModuleManifest.Id}/{kind.Manifest.Id}' has no row source.", provider.Id);
        IAsyncEnumerator<IReadOnlyDictionary<string, object?>> rows;
        try
        {
            rows = source.Read(configuration, new ProviderPluginContext(provider.ModuleId, provider.KindId, provider.Id,
                secrets, httpClientFactory, endpointPolicy, dependencies), ct)
                .GetAsyncEnumerator(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new PipelineDataException("Provider plugin failed while opening its row source.", provider.Id, ex);
        }
        Exception? failure = null;
        Exception? closeFailure = null;
        string? failureMessage = null;
        try
        {
            while (true)
            {
                bool hasRow;
                InputRow input;
                IReadOnlyDictionary<string, object?>? row = null;
                try
                {
                    hasRow = await rows.MoveNextAsync();
                    if (hasRow) row = rows.Current;
                }
                catch (Exception ex)
                {
                    failure = ex;
                    failureMessage = ReadFailureMessage(ex);
                    break;
                }
                if (!hasRow) break;
                try { input = new(row!.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)); }
                catch (Exception ex)
                {
                    failure = ex;
                    failureMessage = "Provider plugin returned an invalid row.";
                    break;
                }
                yield return input;
            }
        }
        finally
        {
            try { await rows.DisposeAsync(); }
            catch (Exception ex) { closeFailure = ex; }
        }

        if (failure is OperationCanceledException && ct.IsCancellationRequested)
            ExceptionDispatchInfo.Capture(failure).Throw();
        if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
        if (failure is not null || closeFailure is not null)
            throw new PipelineDataException(failureMessage ?? "Provider plugin failed while closing its row source.", provider.Id,
                failure ?? closeFailure);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string ReadFailureMessage(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: { } status } => $"Provider plugin request failed with HTTP {(int)status} ({status}).",
        HttpRequestException => "Provider plugin HTTP request failed before receiving a response.",
        JsonException or InvalidDataException or FormatException or OverflowException => "Provider plugin response contained invalid row data.",
        _ => $"Provider plugin failed while reading rows ({exception.GetType().Name})."
    };
}
