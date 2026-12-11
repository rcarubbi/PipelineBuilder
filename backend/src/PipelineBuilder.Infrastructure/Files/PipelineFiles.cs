using Microsoft.Extensions.Logging;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Providers;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Files;

public sealed partial class PipelineFiles : IPipelineFiles
{
    private readonly RunExecution execution;
    private readonly SchemaDiscovery discovery;

    public PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IManagedFileCatalog? catalog = null, ILogger<PipelineFiles>? logger = null, ProviderPluginRegistry? plugins = null,
        IProviderPluginHttpClientFactory? pluginHttpClientFactory = null, IProviderPluginEndpointPolicy? pluginEndpointPolicy = null)
        : this(paths, postgresResilience, apiClient, new RowEndpoints(paths, postgresResilience, apiClient, catalog, logger,
            plugins, pluginHttpClientFactory, pluginEndpointPolicy), plugins, pluginHttpClientFactory, pluginEndpointPolicy)
    {
    }

    internal PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IRowEndpoints endpoints, ProviderPluginRegistry? plugins = null,
        IProviderPluginHttpClientFactory? pluginHttpClientFactory = null, IProviderPluginEndpointPolicy? pluginEndpointPolicy = null)
    {
        discovery = new SchemaDiscovery(paths, apiClient, postgresResilience);
        execution = new RunExecution(endpoints, new ReferenceLoader(paths, endpoints), plugins,
            pluginHttpClientFactory, pluginEndpointPolicy);
    }

    public Task<ColumnRecord[]> Discover(string path, string delimiter, bool hasHeader, CancellationToken ct) =>
        discovery.Discover(path, delimiter, hasHeader, ct);

    public Task<ColumnRecord[]> DiscoverParquet(string path, CancellationToken ct) => discovery.DiscoverParquet(path, ct);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "S927:Parameter names should match base declaration",
        Justification = "Preserve the existing named-argument contract on the concrete method.")]
    public Task<ColumnRecord[]> DiscoverExcel(string path, string sheetName, bool hasHeader, CancellationToken ct) =>
        discovery.DiscoverExcel(path, sheetName, hasHeader, ct);

    public Task<ApiSchemaDiscoveryRecord> DiscoverApi(HttpDataProvider api, IReadOnlyDictionary<string, string> secrets, CancellationToken ct) =>
        discovery.DiscoverApi(api, secrets, ct);

    public Task<ColumnRecord[]> DiscoverPostgres(SqlDataProvider postgres, IReadOnlyDictionary<string, string> secrets, CancellationToken ct) =>
        discovery.DiscoverPostgres(postgres, secrets, ct);

    public Task<ColumnRecord[]> DiscoverSqlServer(SqlServerDataProvider sqlServer, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) => discovery.DiscoverSqlServer(sqlServer, secrets, ct);

    public Task<ColumnRecord[]> DiscoverSqlite(SqliteDataProvider sqlite, CancellationToken ct) =>
        discovery.DiscoverSqlite(sqlite, ct);

    public Task<ColumnRecord[]> DiscoverOracle(OracleDataProvider oracle, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) => discovery.DiscoverOracle(oracle, secrets, ct);

    public Task<ColumnRecord[]> DiscoverMongo(MongoDataProvider mongo, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) => SchemaDiscovery.DiscoverMongo(mongo, secrets, ct);

    public Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition, string environment,
        IReadOnlyDictionary<string, string> variables, IReadOnlyList<EnvironmentExpressionRecord> environmentExpressions,
        IReadOnlyList<VariableRecord> variableExpressions,
        IReadOnlyDictionary<string, string> secrets,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct) =>
        execution.Execute(runId, definition, environment, variables, environmentExpressions, variableExpressions,
            secrets, isCancelled, isStopRequested, recordStepLog, ct);
}
