using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Interfaces;

public interface IPipelineRepository
{
    Task LockTriggerGraph(CancellationToken ct);
    Task<ErrorOr<SavedPipelineRecord>> Save(Guid id, int expectedRevision, DocumentRecord document, CancellationToken ct);
    Task<ErrorOr<bool>> Delete(Guid id, int expectedRevision, CancellationToken ct);
    Task<ErrorOr<RunRecord>> Enqueue(Guid pipelineId, int revision, RunSnapshotRecord snapshot, CancellationToken ct,
        Guid? parentRunId = null, RunOverlapPolicy overlapPolicy = RunOverlapPolicy.Allow);
    Task<ErrorOr<RunRecord>> Retry(Guid runId, string? triggeredBy, CancellationToken ct);
    Task<RunRecord> RecordRejected(Guid pipelineId, int revision, string environment, string trigger, string error, CancellationToken ct);
    Task<ClaimedRunRecord?> ClaimNext(CancellationToken ct, int regularCapacity = int.MaxValue, int longRunningCapacity = int.MaxValue);
    Task<bool> Complete(Guid id, string status, ExecutionResultRecord? result, string? error, string? blockId, CancellationToken ct);
    Task RecordStepLog(Guid runId, StepExecutionLogRecord record, CancellationToken ct);
    Task<bool> IsExecutionAbortRequested(Guid id, CancellationToken ct);
    Task<bool> IsStopRequested(Guid id, CancellationToken ct);
    Task<bool> RequestInterruption(Guid id, string reason, CancellationToken ct);
    Task LockRun(Guid id, CancellationToken ct);
    Task<RunExecutionState?> GetRunState(Guid id, CancellationToken ct);
    Task<bool> Cancel(Guid id, CancellationToken ct);
    Task<bool> Stop(Guid id, CancellationToken ct);
}

public sealed record ClaimedRunRecord(Guid Id, Guid PipelineId, int Revision, RunSnapshotRecord Snapshot);
public enum RunOverlapPolicy { Allow, SkipIfActive }
public sealed record RunExecutionState(string Status, string StopState, bool InterruptionRequested, string? Error);

public interface IDesignerQueries
{
    Task<SavedPipelineRecord?> GetPipeline(Guid id, CancellationToken ct);
    Task<SavedPipelineRecord[]> GetAllPipelines(CancellationToken ct);
    Task<PipelineSummaryRecord[]> GetPipelines(int skip, int take, CancellationToken ct);
    Task<int> CountPipelines(CancellationToken ct);
    Task<RunRecord?> GetRun(Guid id, CancellationToken ct);
    Task<StepExecutionLogRecord[]> GetRunStepLogs(Guid id, CancellationToken ct);
    Task<string?> GetPipelineName(Guid id, CancellationToken ct);
    Task<RunRecord[]> GetRuns(int skip, int take, Guid? pipelineId, CancellationToken ct);
    Task<int> CountRuns(Guid? pipelineId, CancellationToken ct);
    Task<bool> HasActiveRun(Guid pipelineId, string environment, CancellationToken ct);
    /// <summary>Case-insensitive match against the names of pipelines that are not deleted.</summary>
    Task<bool> PipelineNameExists(string name, CancellationToken ct);
}

public interface IPipelineFiles
{
    Task<ColumnRecord[]> Discover(string path, string delimiter, bool hasHeader, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverParquet(string path, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverExcel(string path, string sheet, bool hasHeader, CancellationToken ct);
    Task<ApiSchemaDiscoveryRecord> DiscoverApi(HttpDataProvider api, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverPostgres(SqlDataProvider postgres, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverSqlServer(SqlServerDataProvider sqlServer, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverSqlite(SqliteDataProvider sqlite, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverOracle(OracleDataProvider oracle, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);
    Task<ColumnRecord[]> DiscoverMongo(MongoDataProvider mongo, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);
    Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition, string environment,
        IReadOnlyDictionary<string, string> variables, IReadOnlyList<EnvironmentExpressionRecord> environmentExpressions,
        IReadOnlyList<VariableRecord> variableExpressions,
        IReadOnlyDictionary<string, string> secrets,
        Func<CancellationToken, Task<bool>> isCancelled,
        Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct);
}

public sealed record ManagedInputRecord(Guid Id, string Name, Guid? PipelineId, long Size, DateTimeOffset CreatedAt, Guid? RunId);
public sealed record ManagedOutputRecord(Guid RunId, Guid PipelineId, string PipelineName, DateTimeOffset CreatedAt, string FileName, long Size);
public sealed record ManagedFileDownload(string Path, string FileName);
public interface IManagedFileCatalog
{
    Task<ManagedInputRecord[]> ListInputs(CancellationToken ct);
    Task<ManagedInputRecord> Upload(Stream content, string name, Guid? pipelineId, CancellationToken ct);
    Task<ManagedFileDownload?> GetInput(Guid id, CancellationToken ct);
    Task<bool> Delete(Guid id, CancellationToken ct);
    Task PublishOutput(Guid runId, FinalizedRunOutput output, CancellationToken ct);
    Task<ManagedOutputRecord[]> ListOutputs(CancellationToken ct);
    Task<ManagedFileDownload?> GetOutput(Guid runId, string fileName, CancellationToken ct);
}

public sealed record ProviderPluginFrontendKindRecord(string ModuleId, string KindId);
public sealed record ProviderPluginFrontendFileRecord(byte[] Content, string ContentType);

public interface IProviderPluginFrontendCatalog
{
    ProviderPluginFrontendKindRecord[] ListKinds();
    ProviderPluginFrontendFileRecord? GetFile(string moduleId, string path);
}

public sealed record RunFailureAlertRecord(Guid RunId, Guid PipelineId, string PipelineName, int Revision, string Environment,
    string Trigger, string? BlockId, string Error);

public interface IRunFailureAlerts
{
    Task Queue(RunFailureAlertRecord alert, CancellationToken ct);
}

/// <summary>Keeps a run's Stop subscription alive while it executes.</summary>
public interface IRunStopSubscriptions
{
    Task Open(ClaimedRunRecord run, IReadOnlyDictionary<string, string> secrets, CancellationToken ct);
    Task Close(Guid runId);
}

public sealed record ApiSchemaDiscoveryRecord(ColumnRecord[] Schema, string[] DataPaths);

public sealed class PipelineDataException(string message, string? blockId = null, Exception? inner = null) : Exception(message, inner)
{
    public string? BlockId { get; } = blockId;
}
