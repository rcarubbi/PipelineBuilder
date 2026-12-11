using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Infrastructure.Providers;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Files;

internal interface IRowSource : IAsyncDisposable
{
    Task Open(CancellationToken ct);
    IAsyncEnumerable<InputRow> Read(CancellationToken ct);
}

internal sealed record SinkRequest(DataProvider Provider, string StepId, Column[] Schema, Guid RunId, int ReadBatchSize,
    IReadOnlyDictionary<string, string> Secrets, bool ReplacesSnapshot, Func<CancellationToken, Task<bool>> IsCancelled,
    TextResolver? PluginTextResolver = null);

internal sealed record SinkResult(long Written, FinalizedRunOutput? Finalized = null, IReadOnlyList<FinalizedRunOutput>? Parts = null);

internal interface IRowSink : IDisposable
{
    Task<SinkResult> Write(IAsyncEnumerable<PipelineRow> rows, CancellationToken ct);
}

internal interface IRowEndpoints
{
    IRowSource CreateSource(DataProvider provider, ReadStep? read, IReadOnlyDictionary<string, string> secrets);
    IRowSink CreateSink(SinkRequest request);
}

/// <summary>Maps each provider type to its source and sink.</summary>
internal sealed class RowEndpoints : IRowEndpoints
{
    private sealed record Endpoint(Func<DataProvider, ReadStep?, IReadOnlyDictionary<string, string>, IRowSource> Source,
        Func<SinkRequest, IRowSink> Sink);

    private readonly IReadOnlyDictionary<Type, Endpoint> _endpoints;
    private readonly ProviderPluginRegistry? _plugins;
    private readonly IProviderPluginHttpClientFactory? _pluginHttpClientFactory;
    private readonly IProviderPluginEndpointPolicy? _pluginEndpointPolicy;

    public RowEndpoints(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IManagedFileCatalog? catalog, ILogger? logger, ProviderPluginRegistry? plugins = null,
        IProviderPluginHttpClientFactory? pluginHttpClientFactory = null, IProviderPluginEndpointPolicy? pluginEndpointPolicy = null)
    {
        _plugins = plugins;
        _pluginHttpClientFactory = pluginHttpClientFactory;
        _pluginEndpointPolicy = pluginEndpointPolicy;
        IRowSource Csv(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => CsvInputReader.Read((CsvDataProvider)provider, paths.Input(((IFilePath)provider).Path), ct));
        IRowSource Excel(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => ExcelInputReader.Read((ExcelDataProvider)provider, paths.Input(((IFilePath)provider).Path), ct));
        IRowSource Parquet(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => ParquetInputReader.Read((ParquetDataProvider)provider, paths.Input(((IFilePath)provider).Path), ct));
        IRowSource Http(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => apiClient.Read((HttpDataProvider)provider, secrets, ct, null));
        IRowSource Sql(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => PostgresInputReader.Read((SqlDataProvider)provider, postgresResilience, secrets, ct, null));
        IRowSource Relational(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => RelationalInputReader.Read(RelationalProvider.From(provider), secrets, paths, ct));
        static IRowSource Mongo(DataProvider provider, ReadStep? _, IReadOnlyDictionary<string, string> secrets) =>
            new ProviderRowSource(ct => MongoDatabaseProvider.Read((MongoDataProvider)provider, secrets, ct));
        IRowSink FileSink(SinkRequest request) => new FileRowSink(request, paths, catalog);
        _endpoints = new Dictionary<Type, Endpoint>
        {
            [typeof(CsvDataProvider)] = new(Csv, FileSink),
            [typeof(ExcelDataProvider)] = new(Excel, FileSink),
            [typeof(ParquetDataProvider)] = new(Parquet, FileSink),
            [typeof(HttpDataProvider)] = new(Http, request => new DelegateRowSink((rows, ct) =>
            {
                var api = (HttpDataProvider)request.Provider;
                return ApiOutputWriter.Write(api, rows, request.Schema, api.BatchSize, request.ReadBatchSize, request.Secrets,
                    apiClient, request.IsCancelled, ct);
            })),
            [typeof(SqlDataProvider)] = new(Sql, request => new DelegateRowSink((rows, ct) =>
                PostgresOutputWriter.Write((SqlDataProvider)request.Provider, request.Schema, rows, request.ReadBatchSize, request.Secrets,
                    request.IsCancelled, ct))),
            [typeof(SqlServerDataProvider)] = new(Relational, request => new DelegateRowSink((rows, ct) =>
                RelationalOutputWriter.Write(RelationalProvider.From(request.Provider), request.Schema, rows, request.ReadBatchSize,
                    request.Secrets, paths, request.IsCancelled, ct))),
            [typeof(SqliteDataProvider)] = new(Relational, request => new DelegateRowSink((rows, ct) =>
                RelationalOutputWriter.Write(RelationalProvider.From(request.Provider), request.Schema, rows, request.ReadBatchSize,
                    request.Secrets, paths, request.IsCancelled, ct))),
            [typeof(OracleDataProvider)] = new(Relational, request => new DelegateRowSink((rows, ct) =>
                RelationalOutputWriter.Write(RelationalProvider.From(request.Provider), request.Schema, rows, request.ReadBatchSize,
                    request.Secrets, paths, request.IsCancelled, ct))),
            [typeof(MongoDataProvider)] = new(Mongo, request => new DelegateRowSink((rows, ct) =>
                MongoDatabaseProvider.Write((MongoDataProvider)request.Provider, request.Schema, rows, request.ReadBatchSize,
                    request.Secrets, request.IsCancelled, ct))),
            [typeof(MessageDataProvider)] = new((provider, read, secrets) => new RabbitMqRowSource((MessageDataProvider)provider, read, secrets, logger),
                request => new DelegateRowSink((rows, ct) =>
                    RabbitMqOutputWriter.Write((MessageDataProvider)request.Provider, request.Schema, rows, request.RunId, request.Secrets,
                        request.IsCancelled, ct))),
            [typeof(KafkaDataProvider)] = new((provider, read, secrets) => new KafkaRowSource((KafkaDataProvider)provider, read, secrets, logger),
                request => new DelegateRowSink((rows, ct) =>
                    KafkaOutputWriter.Write((KafkaDataProvider)request.Provider, request.Schema, rows, request.RunId, request.Secrets,
                        request.IsCancelled, ct)))
        };
    }

    public IRowSource CreateSource(DataProvider provider, ReadStep? read, IReadOnlyDictionary<string, string> secrets)
    {
        if (provider is PluginDataProvider pluginProvider)
        {
            if (_plugins?.TryGetKind(pluginProvider.ModuleId, pluginProvider.KindId, out var kind) != true)
                throw new PipelineDataException($"Provider kind '{pluginProvider.ModuleId}/{pluginProvider.KindId}' is unavailable.", pluginProvider.Id);
            return new PluginRowSource(kind, pluginProvider, secrets, new TextResolver("", new Dictionary<string, string>()),
                _pluginHttpClientFactory ?? ProviderPluginHttpClientFactory.Unavailable,
                _pluginEndpointPolicy ?? ProviderPluginEndpointPolicy.Unavailable, _plugins.Dependencies(pluginProvider.ModuleId));
        }
        return EndpointOf(provider, "read").Source(provider, read, secrets);
    }



    public IRowSink CreateSink(SinkRequest request)
    {
        if (request.Provider is PluginDataProvider plugin)
        {
            throw new PipelineDataException($"Provider plugin kind '{plugin.ModuleId}/{plugin.KindId}' does not support writing.", plugin.Id);
        }
        return EndpointOf(request.Provider, "write").Sink(request);
    }

    private Endpoint EndpointOf(DataProvider provider, string direction) => _endpoints.TryGetValue(provider.GetType(), out var endpoint)
        ? endpoint : throw new PipelineDataException($"Unsupported {direction} provider.", provider.Id);

}

internal sealed class ProviderRowSource(Func<CancellationToken, IAsyncEnumerable<Dictionary<string, object?>>> read) : IRowSource
{
    public Task Open(CancellationToken ct) => Task.CompletedTask;

    public async IAsyncEnumerable<InputRow> Read([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var row in read(ct)) yield return new(row);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
internal sealed class RabbitMqRowSource(MessageDataProvider provider, ReadStep? read, IReadOnlyDictionary<string, string> secrets, ILogger? logger) : IRowSource
{
    private RabbitMqInputSession? _session;

    public async Task Open(CancellationToken ct) => _session = await RabbitMqInputReader.Open(provider, read?.BatchSize ?? 0, secrets, ct);

    public async IAsyncEnumerable<InputRow> Read([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var delivery in _session!.Read(read?.EffectiveCriteria.IsContinuous ?? false, ct, logger))
            yield return new(delivery.Values, delivery.Settle, delivery.Rejected);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
    }
}

internal sealed class DelegateRowSink(Func<IAsyncEnumerable<PipelineRow>, CancellationToken, Task<long>> write) : IRowSink
{
    public async Task<SinkResult> Write(IAsyncEnumerable<PipelineRow> rows, CancellationToken ct) =>
        new(await write(rows, ct));

    public void Dispose() { }
}
