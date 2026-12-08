using System.Text;
using CsvHelper;
using Microsoft.Extensions.Logging;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

public sealed partial class PipelineFiles : IPipelineFiles
{
    private readonly ServerPaths paths;
    private readonly ResiliencePipeline postgresResilience;
    private readonly PipelineApiClient apiClient;
    private readonly IRowEndpoints endpoints;

    public PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IManagedFileCatalog? catalog = null, ILogger<PipelineFiles>? logger = null)
        : this(paths, postgresResilience, apiClient, new RowEndpoints(paths, postgresResilience, apiClient, catalog, logger))
    {
    }

    internal PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IRowEndpoints endpoints)
    {
        this.paths = paths;
        this.postgresResilience = postgresResilience;
        this.apiClient = apiClient;
        this.endpoints = endpoints;
    }
    internal const int BatchSize = 1024;
    public Task<ExecutionResultRecord> Execute(DefinitionRecord definition, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct) =>
        ExecuteCore(Guid.Empty, definition, isCancelled, null, null, ct);
    public Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct) =>
        ExecuteCore(runId, definition, isCancelled, null, null, ct);

    public async Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog,
        CancellationToken ct)
        => await ExecuteCore(runId, definition, isCancelled, null, recordStepLog, ct);

    public async Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct)
        => await ExecuteCore(runId, definition, isCancelled, isStopRequested, recordStepLog, ct);

    private async Task<ExecutionResultRecord> ExecuteCore(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct)
    {
        var pipeline = definition.MapTo();
        var analysis = PipelineValidation.Analyze(pipeline);
        if (analysis.Issues.Length > 0) throw new PipelineDataException("Run snapshot has an invalid definition.");
        var input = pipeline.Steps[0];
        var inputProvider = LegacyStepProviders.Input(input);
        var output = pipeline.Steps[^1];
        var outputProvider = LegacyStepProviders.Output(output);
        var readStep = input as ReadStep;
        var batchSize = readStep?.BatchSize ?? 0;
        var activeBlock = input.Id;
        var activeErrorBlock = inputProvider.Id;
        var stepLogs = new StepExecutionTracker(pipeline.Steps, definition.Steps, recordStepLog);
        try
        {
            await using var source = endpoints.CreateSource(inputProvider, readStep);
            using var sink = endpoints.CreateSink(new SinkRequest(outputProvider, output.Id, analysis.Schemas[^1].Input, runId, batchSize,
                pipeline.Steps.Length >= 2 && pipeline.Steps[^2] is GroupAggregateStep { Mode: AggregateMode.Running }, isCancelled));
            await source.Open(ct);
            var state = new RunState();
            IAsyncEnumerable<PipelineRow> rows = TrackStep(ReadSource(source, readStep, (inputProvider as IProviderSchema)?.Schema ?? [], state,
                () => (activeBlock, activeErrorBlock) = (input.Id, inputProvider.Id), isCancelled, isStopRequested, ct), input, stepLogs, ct);
            for (var i = 1; i < pipeline.Steps.Length - 1; i++)
            {
                var step = pipeline.Steps[i];
                activeBlock = step.Id;
                activeErrorBlock = step.ConnectedProvider?.Id ?? step.Id;
                if (step is ReferenceStep referenceStep)
                {
                    await stepLogs.Start(step, ct);
                    var matching = ReferenceMatching.Create(referenceStep);
                    var reference = await LoadReference(referenceStep, matching, isCancelled, ct);
                    rows = ApplyReference(rows, referenceStep, matching, reference, isCancelled, ct);
                }
                else if (step is GroupAggregateStep aggregate)
                    rows = ApplyAggregate(rows, aggregate, isCancelled, ct, aggregate.Mode == AggregateMode.Running);
                else
                    rows = ApplyRowTransform(rows, step, analysis.Schemas[i].Input, state, isCancelled, ct);
                rows = TrackStep(rows, step, stepLogs, ct);
            }
            activeBlock = output.Id;
            activeErrorBlock = outputProvider.Id;
            await stepLogs.Start(output, ct);
            var result = await sink.Write(rows, ct);
            await stepLogs.Finish(output, ct);

            var parts = result.Parts?.ToArray() ?? [];
            if (runId != Guid.Empty && parts.Length == 0 && result.Finalized is not null) parts = [result.Finalized];
            return new(state.Read, result.Written, state.Rejected)
            {
                Output = runId != Guid.Empty ? parts.FirstOrDefault() : result.Finalized,
                Outputs = parts.Length > 0 ? parts : null
            };
        }
        catch (PipelineDataException ex) when (ex.BlockId is null)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            throw new PipelineDataException(ex.Message, activeErrorBlock, ex);
        }
        catch (PipelineDataException ex)
        {
            await stepLogs.Fail(ex.BlockId, ex, ct);
            throw;
        }
        catch (Exception ex) when (ex is CsvHelperException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            throw new PipelineDataException("File processing failed. Check access, CSV structure and whether the output already exists.", activeErrorBlock, ex);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            throw new PipelineDataException("File processing failed. Check the file format, schema, sheet name and supported value types.", activeErrorBlock, ex);
        }
        catch (HttpRequestException ex)
        {
            await stepLogs.Fail(input.Id, ex, ct);
            throw new PipelineDataException("API request failed. Check destination connectivity and retry later.", inputProvider.Id, ex);
        }
        catch (OperationCanceledException ex) when (inputProvider is HttpDataProvider && !ct.IsCancellationRequested)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            if (await isCancelled(ct)) throw;
            throw new PipelineDataException("API request exceeded its timeout.", inputProvider.Id, ex);
        }
        catch (OperationCanceledException ex)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            throw;
        }

    }

    internal sealed record PipelineRow(Dictionary<string, object?> Values, long RecordNumber, long BatchNumber = 0,
        bool IsBoundary = false, Func<CancellationToken, Task>? Settlement = null, string? GroupKey = null)
    {
        public static PipelineRow Boundary(long batchNumber, Func<CancellationToken, Task>? settlement = null) =>
            new([], 0, batchNumber, true, settlement);
    }
    private sealed class RunState { public long Read; public long Rejected; }
}
