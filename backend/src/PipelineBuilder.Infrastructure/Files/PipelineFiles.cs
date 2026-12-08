using Microsoft.Extensions.Logging;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

public sealed partial class PipelineFiles : IPipelineFiles
{
    private readonly RunExecution execution;
    private readonly SchemaDiscovery discovery;

    public PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IManagedFileCatalog? catalog = null, ILogger<PipelineFiles>? logger = null)
        : this(paths, postgresResilience, apiClient, new RowEndpoints(paths, postgresResilience, apiClient, catalog, logger))
    {
    }

    internal PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IRowEndpoints endpoints)
    {
        discovery = new SchemaDiscovery(paths, apiClient, postgresResilience);
        execution = new RunExecution(endpoints, new ReferenceLoader(paths, endpoints));
    }

    public Task<ColumnRecord[]> Discover(string path, string delimiter, bool hasHeader, CancellationToken ct) =>
        discovery.Discover(path, delimiter, hasHeader, ct);

    public Task<ColumnRecord[]> DiscoverParquet(string path, CancellationToken ct) => discovery.DiscoverParquet(path, ct);

    public Task<ColumnRecord[]> DiscoverExcel(string path, string sheetName, bool hasHeader, CancellationToken ct) =>
        discovery.DiscoverExcel(path, sheetName, hasHeader, ct);

    public Task<ApiSchemaDiscoveryRecord> DiscoverApi(HttpDataProvider api, CancellationToken ct) => discovery.DiscoverApi(api, ct);

    public Task<ColumnRecord[]> DiscoverPostgres(SqlDataProvider postgres, CancellationToken ct) => discovery.DiscoverPostgres(postgres, ct);

    public Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct) =>
        execution.Execute(runId, definition, isCancelled, isStopRequested, recordStepLog, ct);
}
