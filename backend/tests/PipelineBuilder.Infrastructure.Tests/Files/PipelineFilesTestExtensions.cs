using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;

namespace PipelineBuilder.Infrastructure.Tests.Files;

internal static class PipelineFilesTestExtensions
{
    private static readonly IReadOnlyDictionary<string, string> NoSecrets = new Dictionary<string, string>(StringComparer.Ordinal);

    public static Task<ExecutionResultRecord> Execute(this PipelineFiles files, Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct) =>
        files.Execute(runId, definition, "", new Dictionary<string, string>(), [], [], NoSecrets, isCancelled, isStopRequested, recordStepLog, ct);

    public static Task<ExecutionResultRecord> Execute(this PipelineFiles files, Guid runId, DefinitionRecord definition,
        IReadOnlyDictionary<string, string> secrets, Func<CancellationToken, Task<bool>> isCancelled,
        Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct) =>
        files.Execute(runId, definition, "", new Dictionary<string, string>(), [], [], secrets, isCancelled, isStopRequested, recordStepLog, ct);

    public static Task<ApiSchemaDiscoveryRecord> DiscoverApi(this PipelineFiles files, HttpDataProvider api, CancellationToken ct) =>
        files.DiscoverApi(api, NoSecrets, ct);

    public static Task<ColumnRecord[]> DiscoverPostgres(this PipelineFiles files, SqlDataProvider postgres, CancellationToken ct) =>
        files.DiscoverPostgres(postgres, NoSecrets, ct);
}
