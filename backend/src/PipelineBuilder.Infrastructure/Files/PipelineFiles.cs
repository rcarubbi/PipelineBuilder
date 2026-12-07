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
    private readonly IManagedFileCatalog? catalog;
    private readonly ILogger<PipelineFiles>? logger;

    public PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient,
        IManagedFileCatalog? catalog = null, ILogger<PipelineFiles>? logger = null)
    {
        this.paths = paths;
        this.postgresResilience = postgresResilience;
        this.apiClient = apiClient;
        this.catalog = catalog;
        this.logger = logger;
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
        var inputProvider = input.ConnectedProvider;
        var inputProviderBlockId = inputProvider?.Id ?? input.Id;
        var output = pipeline.Steps[^1];
        var outputProvider = output.ConnectedProvider;
        var apiOutput = outputProvider as HttpDataProvider;
        var postgresOutput = outputProvider as SqlDataProvider;
        var rabbitOutput = outputProvider as MessageDataProvider;
        var fileOutput = outputProvider as IFilePath ?? output as IFilePath;
        var parquetOutput = outputProvider is ParquetDataProvider || output is ParquetStep;
        var csvOutputSettings = outputProvider as CsvDataProvider ?? (output is CsvOutputStep csvOutputLegacy
            ? new CsvDataProvider(csvOutputLegacy.Id, csvOutputLegacy.Path, [], csvOutputLegacy.Delimiter, csvOutputLegacy.HasHeader, csvOutputLegacy.HasHeaderVariable) : null);
        var excelOutputSettings = outputProvider as ExcelDataProvider ?? (output is ExcelOutputStep excelOutputLegacy
            ? new ExcelDataProvider(excelOutputLegacy.Id, excelOutputLegacy.Path, null, excelOutputLegacy.Sheet, excelOutputLegacy.HasHeader, excelOutputLegacy.HasHeaderVariable) : null);
        var batchSize = input is ReadStep readOptions ? readOptions.BatchSize : 0;
        RunOutputFile? outputFile = null;
        RabbitMqInputSession? rabbitInput = null;
        var activeBlock = input.Id;
        var activeErrorBlock = inputProviderBlockId;
        var stepLogs = new StepExecutionTracker(pipeline.Steps, definition.Steps, recordStepLog);
        try
        {
            var fileInput = inputProvider as IFilePath ?? input as IFilePath;
            var inputPath = fileInput is null ? null : paths.Input(fileInput.Path);
            var outputPath = "";
            if (fileOutput is not null)
            {
                try { outputPath = runId == Guid.Empty ? paths.Output(fileOutput.Path) : paths.ManagedOutput(runId, fileOutput.Path); }
                catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, outputProvider?.Id ?? output.Id, ex); }
            }
            if (inputProvider is MessageDataProvider rabbitProvider)
                rabbitInput = await RabbitMqInputReader.Open(rabbitProvider, input is ReadStep rabbitReadStep ? rabbitReadStep.BatchSize : 0, ct);
            var outputSchema = analysis.Schemas[^1].Input;
            long written = 0;
            FinalizedRunOutput? finalizedOutput = null;
            var state = new RunState();
            IAsyncEnumerable<PipelineRow> rows = TrackStep(ReadSource(input, inputPath, rabbitInput, state,
                () => (activeBlock, activeErrorBlock) = (input.Id, inputProviderBlockId), isCancelled, isStopRequested, ct), input, stepLogs, ct);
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
            activeErrorBlock = outputProvider?.Id ?? output.Id;
            await stepLogs.Start(output, ct);
            if (apiOutput is not null)
            {
                written = await ApiOutputWriter.Write(apiOutput,
                    rows, outputSchema, apiOutput.BatchSize, batchSize, apiClient, isCancelled, ct);
            }
            else if (postgresOutput is not null)
            {
                written = await PostgresOutputWriter.Write(postgresOutput, outputSchema,
                    rows, batchSize, isCancelled, ct);
            }
            else if (rabbitOutput is not null)
            {
                written = await RabbitMqOutputWriter.Write(rabbitOutput, outputSchema, rows, runId, isCancelled, ct);
            }
            else
            {
                if (fileOutput is null) throw new PipelineDataException("Unsupported output.", activeErrorBlock);
                if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                outputFile = new RunOutputFile(outputPath);
                if (batchSize == 0)
                {
                    List<Func<CancellationToken, Task>> finalSettlements = [];
                    await using (var stream = outputFile.OpenWrite())
                        written = await WriteFileOutput(stream, outputPath, output.Id, WithoutBoundaries(rows, finalSettlements, ct),
                            outputSchema, parquetOutput, csvOutputSettings, excelOutputSettings, ct);
                    finalizedOutput = outputFile.Finish(runId);
                    if (finalizedOutput is not null) outputFile.RecordPart(finalizedOutput.Name, finalizedOutput.Size);
                    if (finalizedOutput is not null) await CommitPart(runId, catalog, finalizedOutput, ct);
                    foreach (var settle in finalSettlements) await settle(ct);
                }
                else
                    written = await WriteBatchedFileOutput(outputFile, outputPath, output.Id, rows, outputSchema,
                        parquetOutput, csvOutputSettings, excelOutputSettings, batchSize,
                        part => CommitPart(runId, catalog, part, ct),
                        pipeline.Steps.Length >= 2 && pipeline.Steps[^2] is GroupAggregateStep { Mode: AggregateMode.Running }, ct);

            }
            await stepLogs.Finish(output, ct);
            if (runId != Guid.Empty && outputFile is not null)
            {
                var outputs = outputFile.Parts.ToArray();
                if (outputs.Length == 0 && finalizedOutput is not null) outputs = [finalizedOutput];
                finalizedOutput = outputs.Length == 0 ? null : outputs[0];
                return new(state.Read, written, state.Rejected)
                {
                    Output = finalizedOutput,
                    Outputs = outputs.Length > 0 ? outputs : null
                };
            }
            return new(state.Read, written, state.Rejected)
            {
                Output = finalizedOutput,
                Outputs = outputFile?.Parts.Count > 0 ? [.. outputFile.Parts] : null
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
            throw new PipelineDataException("API request failed. Check destination connectivity and retry later.", inputProviderBlockId, ex);
        }
        catch (OperationCanceledException ex) when ((input is HttpInputStep || inputProvider is HttpDataProvider) && !ct.IsCancellationRequested)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            if (await isCancelled(ct)) throw;
            throw new PipelineDataException("API request exceeded its timeout.", inputProviderBlockId, ex);
        }
        catch (OperationCanceledException ex)
        {
            await stepLogs.Fail(activeBlock, ex, ct);
            throw;
        }
        finally
        {
            outputFile?.Dispose();
            if (rabbitInput is not null) await rabbitInput.DisposeAsync();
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
