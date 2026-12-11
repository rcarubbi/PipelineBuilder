using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed class StepExecutionTracker(PipelineStep[] steps, StepRecord[] records,
    Func<StepExecutionLogRecord, CancellationToken, Task>? record)
{
    public async IAsyncEnumerable<PipelineRow> Track(IAsyncEnumerable<PipelineRow> rows, PipelineStep step,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Start(step, ct);
        await using var enumerator = rows.GetAsyncEnumerator(ct);
        while (true)
        {
            bool moved;
            try { moved = await enumerator.MoveNextAsync(); }
            catch (Exception ex)
            {
                FailedStep ??= FindFailedStep(ex) ?? step;
                await Fail(step, ex, ct);
                throw;
            }
            if (!moved) break;
            yield return enumerator.Current;
        }
        await Finish(step, ct);
    }

    private readonly Dictionary<string, DateTimeOffset> _started = new(StringComparer.Ordinal);
    public PipelineStep? FailedStep { get; private set; }
    private string? _failedStepId;
    private readonly Dictionary<string, PipelineStep> _steps = steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
    private readonly Dictionary<string, string> _stepTypes = records.Where(step => step is ReadRecord or WriteRecord)
        .ToDictionary(step => step.Id, StepType, StringComparer.Ordinal);
    private readonly Dictionary<string, string> _providerActions = records.Select(record => (record.Id, ProviderId(record)))
        .Where(item => item.Item2 is not null).ToDictionary(item => item.Item2!, item => item.Id, StringComparer.Ordinal);

    private PipelineStep? FindFailedStep(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
            if (current is PipelineDataException { BlockId: { } blockId })
                return _steps.GetValueOrDefault(_providerActions.GetValueOrDefault(blockId) ?? blockId);
        return null;
    }

    public async Task Start(PipelineStep step, CancellationToken ct)
    {
        if (record is null || _started.ContainsKey(step.Id)) return;
        var startedAt = DateTimeOffset.UtcNow;
        _started.Add(step.Id, startedAt);
        await record(new StepExecutionLogRecord(step.Id, _stepTypes.GetValueOrDefault(step.Id) ?? step.GetType().Name, RunStatuses.Running, startedAt), ct);
    }

    public void MarkFailed(PipelineStep step) => FailedStep = step;

    public async Task Finish(PipelineStep step, CancellationToken ct)
    {
        if (record is null) return;
        if (!_started.TryGetValue(step.Id, out var startedAt))
        {
            await Start(step, ct);
            startedAt = _started[step.Id];
        }
        await record(new StepExecutionLogRecord(step.Id, _stepTypes.GetValueOrDefault(step.Id) ?? step.GetType().Name, RunStatuses.Succeeded, startedAt,
            DateTimeOffset.UtcNow), ct);
    }

    public async Task Fail(PipelineStep step, Exception exception, CancellationToken ct)
    {
        if (record is null) return;
        if (!_started.TryGetValue(step.Id, out var startedAt))
        {
            await Start(step, ct);
            startedAt = _started[step.Id];
        }

        var errorBlockId = (exception as PipelineDataException)?.BlockId;
        var errorActionId = errorBlockId is not null ? _providerActions.GetValueOrDefault(errorBlockId) ?? errorBlockId : null;
        var isFirstFailure = exception is not OperationCanceledException &&
            _failedStepId is null && (errorActionId is null || errorActionId == step.Id);
        if (isFirstFailure) _failedStepId = errorActionId ?? step.Id;
        var status = RunStatuses.Stopped;
        if (exception is OperationCanceledException) status = RunStatuses.Cancelled;
        else if (isFirstFailure || _failedStepId == step.Id) status = RunStatuses.Failed;
        var error = status == RunStatuses.Failed && exception is PipelineDataException dataException
            ? dataException.Message : null;
        await record(new StepExecutionLogRecord(step.Id, _stepTypes.GetValueOrDefault(step.Id) ?? step.GetType().Name, status, startedAt,
            DateTimeOffset.UtcNow, error), ct);
    }

    public Task Fail(string? blockId, Exception exception, CancellationToken ct)
    {
        if (blockId is null) return Task.CompletedTask;
        var stepId = _providerActions.GetValueOrDefault(blockId) ?? blockId;
        return _steps.TryGetValue(stepId, out var step) ? Fail(step, exception, ct) : Task.CompletedTask;
    }

    private static string StepType(StepRecord step) => step switch
    {
        ReadRecord read => $"Read ({ProviderName(read.Provider)})",
        WriteRecord write => $"Write ({ProviderName(write.Provider)})",
        _ => step.GetType().Name
    };

    private static string? ProviderId(StepRecord step) => step switch
    {
        ReadRecord read => read.Provider.Id,
        WriteRecord write => write.Provider.Id,
        LookupRecord { Provider: not null } lookup => lookup.Provider.Id,
        JoinRecord { Provider: not null } join => join.Provider.Id,
        _ => null
    };

    private static string ProviderName(DataProviderRecord provider) => provider switch
    {
        CsvProviderRecord => "CSV",
        ExcelProviderRecord => "Excel",
        ParquetProviderRecord => "Parquet",
        ApiProviderRecord => "API",
        PostgresProviderRecord => "PostgreSQL",
        SqlServerProviderRecord => "SQL Server",
        SqliteProviderRecord => "SQLite",
        OracleProviderRecord => "Oracle",
        MongoProviderRecord => "MongoDB",
        PluginProviderRecord plugin => $"plugin {plugin.ModuleId}/{plugin.KindId}",
        _ => "data provider"
    };
}
