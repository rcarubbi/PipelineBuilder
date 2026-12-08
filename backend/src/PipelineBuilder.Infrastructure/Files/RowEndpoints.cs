using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal interface IRowSource : IAsyncDisposable
{
    Task Open(CancellationToken ct);
    IAsyncEnumerable<InputRow> Read(CancellationToken ct);
}

internal sealed record SinkRequest(DataProvider Provider, string StepId, Column[] Schema, Guid RunId, int ReadBatchSize,
    bool ReplacesSnapshot, Func<CancellationToken, Task<bool>> IsCancelled);

internal sealed record SinkResult(long Written, FinalizedRunOutput? Finalized = null, IReadOnlyList<FinalizedRunOutput>? Parts = null);

internal interface IRowSink : IDisposable
{
    Task<SinkResult> Write(IAsyncEnumerable<PipelineFiles.PipelineRow> rows, CancellationToken ct);
}

internal interface IRowEndpoints
{
    IRowSource CreateSource(DataProvider provider, ReadStep? read);
    IRowSink CreateSink(SinkRequest request);
}

/// <summary>Maps each provider type to its source and sink. Legacy single-purpose steps are upgraded to providers here, once.</summary>
internal sealed class RowEndpoints : IRowEndpoints
{
    private sealed record Endpoint(Func<DataProvider, ReadStep?, IRowSource> Source, Func<SinkRequest, IRowSink> Sink);

    private readonly IReadOnlyDictionary<Type, Endpoint> _endpoints;

    public RowEndpoints(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IManagedFileCatalog? catalog, ILogger? logger)
    {
        IRowSource Plain(DataProvider provider, ReadStep? _) =>
            new ProviderRowSource(provider, provider is IFilePath file ? paths.Input(file.Path) : null, apiClient, postgresResilience);
        IRowSink FileSink(SinkRequest request) => new FileRowSink(request, paths, catalog);
        _endpoints = new Dictionary<Type, Endpoint>
        {
            [typeof(CsvDataProvider)] = new(Plain, FileSink),
            [typeof(ExcelDataProvider)] = new(Plain, FileSink),
            [typeof(ParquetDataProvider)] = new(Plain, FileSink),
            [typeof(HttpDataProvider)] = new(Plain, request => new DelegateRowSink((rows, ct) =>
            {
                var api = (HttpDataProvider)request.Provider;
                return ApiOutputWriter.Write(api, rows, request.Schema, api.BatchSize, request.ReadBatchSize, apiClient, request.IsCancelled, ct);
            })),
            [typeof(SqlDataProvider)] = new(Plain, request => new DelegateRowSink((rows, ct) =>
                PostgresOutputWriter.Write((SqlDataProvider)request.Provider, request.Schema, rows, request.ReadBatchSize, request.IsCancelled, ct))),
            [typeof(MessageDataProvider)] = new((provider, read) => new RabbitMqRowSource((MessageDataProvider)provider, read, logger),
                request => new DelegateRowSink((rows, ct) =>
                    RabbitMqOutputWriter.Write((MessageDataProvider)request.Provider, request.Schema, rows, request.RunId, request.IsCancelled, ct)))
        };
    }

    public bool Supports(Type providerType) => _endpoints.ContainsKey(providerType);

    public IRowSource CreateSource(DataProvider provider, ReadStep? read) => EndpointOf(provider, "read").Source(provider, read);

    public IRowSink CreateSink(SinkRequest request) => EndpointOf(request.Provider, "write").Sink(request);

    private Endpoint EndpointOf(DataProvider provider, string direction) => _endpoints.TryGetValue(provider.GetType(), out var endpoint)
        ? endpoint : throw new PipelineDataException($"Unsupported {direction} provider.", provider.Id);

}

internal static class LegacyStepProviders
{
    public static DataProvider Input(PipelineStep input) => input.ConnectedProvider ?? input switch
    {
        CsvStep csv => new CsvDataProvider(csv.Id, csv.Path, csv.Schema, csv.Delimiter, csv.HasHeader, csv.HasHeaderVariable),
        ExcelInputStep excel => new ExcelDataProvider(excel.Id, excel.Path, excel.Schema, excel.Sheet, excel.HasHeader, excel.HasHeaderVariable),
        ParquetInputStep parquet => new ParquetDataProvider(parquet.Id, parquet.Path, parquet.Schema),
        HttpInputStep api => new HttpDataProvider(api.Id, api.Url, api.Schema, api.DataPath, api.Method, api.Format, api.Authentication,
            api.Username, api.Password, api.Token, api.ApiKeyName, api.ApiKey, api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope,
            api.NextPath, api.UseLinkHeader, api.Body, api.Headers, api.UseLinkHeaderVariable),
        SqlInputStep sql => new SqlDataProvider(sql.Id, sql.Host, sql.Port, sql.Database, sql.Username, sql.Password, sql.SslMode, sql.Query, sql.Schema),
        _ => throw new PipelineDataException("Unsupported input.", input.Id)
    };

    public static DataProvider Output(PipelineStep output) => output.ConnectedProvider ?? output switch
    {
        CsvOutputStep csv => new CsvDataProvider(csv.Id, csv.Path, [], csv.Delimiter, csv.HasHeader, csv.HasHeaderVariable),
        ExcelOutputStep excel => new ExcelDataProvider(excel.Id, excel.Path, null, excel.Sheet, excel.HasHeader, excel.HasHeaderVariable),
        ParquetStep parquet => new ParquetDataProvider(parquet.Id, parquet.Path, null),
        _ => throw new PipelineDataException("Unsupported output.", output.Id)
    };
}

internal sealed class ProviderRowSource(DataProvider provider, string? path, PipelineApiClient apiClient,
    ResiliencePipeline postgresResilience) : IRowSource
{
    public Task Open(CancellationToken ct) => Task.CompletedTask;

    public async IAsyncEnumerable<InputRow> Read([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var row in PipelineInputReader.Read(provider, path, apiClient, postgresResilience, ct)) yield return new(row);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class RabbitMqRowSource(MessageDataProvider provider, ReadStep? read, ILogger? logger) : IRowSource
{
    private RabbitMqInputSession? _session;

    public async Task Open(CancellationToken ct) => _session = await RabbitMqInputReader.Open(provider, read?.BatchSize ?? 0, ct);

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

internal sealed class DelegateRowSink(Func<IAsyncEnumerable<PipelineFiles.PipelineRow>, CancellationToken, Task<long>> write) : IRowSink
{
    public async Task<SinkResult> Write(IAsyncEnumerable<PipelineFiles.PipelineRow> rows, CancellationToken ct) =>
        new(await write(rows, ct));

    public void Dispose() { }
}
