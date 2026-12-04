using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using ExcelReader.Core.Reader;
using Parquet;
using Parquet.Schema;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

public sealed class PipelineFiles(ServerPaths paths, ResiliencePipeline postgresResilience, PipelineApiClient apiClient) : IPipelineFiles
{
    private const int BatchSize = 1024;
    public Task<ExecutionResultRecord> Execute(DefinitionRecord definition, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct) =>
        Execute(Guid.Empty, definition, isCancelled, ct);
    public Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct) =>
        Execute(runId, definition, isCancelled, null, ct);

    public async Task<ColumnRecord[]> Discover(string path, string delimiter, bool hasHeader, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(paths.Input(path), new UTF8Encoding(false, true));
            using var csv = new CsvReader(reader, Configuration(delimiter, hasHeader));
            if (!await csv.ReadAsync()) throw new PipelineDataException("CSV is empty.");
            var names = hasHeader ? ReadHeader(csv) : Enumerable.Range(1, csv.Parser.Count).Select(i => $"column{i}").ToArray();
            if (names.Length is < 1 or > 200 || names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new PipelineDataException("CSV needs 1 to 200 nonempty, unique column names.");
            List<string?[]> sample = [];
            if (!hasHeader) sample.Add(ReadFields(csv, names.Length));
            while (sample.Count < 100 && await csv.ReadAsync())
            {
                ct.ThrowIfCancellationRequested();
                sample.Add(ReadFields(csv, names.Length));
            }
            return names.Select((name, index) => Infer(name, sample.Select(row => row[index]).ToArray())).ToArray();
        }
        catch (Exception ex) when (ex is CsvHelperException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new PipelineDataException("Cannot sample CSV. Check file access, UTF-8 encoding, delimiter and record structure.", inner: ex);
        }
    }

    public async Task<ColumnRecord[]> DiscoverParquet(string path, CancellationToken ct)
    {
        var file = paths.Input(path);
        try
        {
            await using var reader = await ParquetReader.CreateAsync(file, cancellationToken: ct);
            var fields = reader.Schema.DataFields;
            if (fields.Length is < 1 or > 200 || fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != fields.Length)
                throw new PipelineDataException("Parquet needs 1 to 200 uniquely named columns.");
            return fields.Select(field => new ColumnRecord(field.Name, field.ClrType switch
            {
                var type when type == typeof(bool) => ColumnTypeRecord.Boolean,
                var type when type == typeof(byte) || type == typeof(short) || type == typeof(int) || type == typeof(long) => ColumnTypeRecord.Int64,
                var type when type == typeof(decimal) => ColumnTypeRecord.Decimal,
                var type when type == typeof(float) || type == typeof(double) => ColumnTypeRecord.Double,
                var type when type == typeof(DateTime) => ColumnTypeRecord.Timestamp,
                _ => ColumnTypeRecord.String
            }, field.IsNullable)).ToArray();
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new PipelineDataException("Cannot discover Parquet schema. Check file access and format.", inner: ex);
        }
    }

    public async Task<ColumnRecord[]> DiscoverExcel(string path, string sheetName, bool hasHeader, CancellationToken ct)
    {
        try
        {
            await using var workbook = await Excel.OpenAsync(paths.Input(path), ct: ct);
            if (!workbook.TryGetSheet(sheetName, out var sheet)) throw new PipelineDataException("Excel sheet not found.");
            using var reader = new SheetDataReader(sheet, new SheetDataReaderOptions { HeaderRow = hasHeader ? 1 : 0 });
            var count = reader.FieldCount;
            if (count is < 1 or > 200) throw new PipelineDataException("Excel sheet needs 1 to 200 columns.");
            var names = Enumerable.Range(0, count).Select(i => hasHeader ? reader.GetName(i) : $"column{i + 1}").ToArray();
            if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new PipelineDataException("Excel needs nonempty, unique column names.");
            List<string?[]> sample = [];
            while (sample.Count < 100 && reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                sample.Add(Enumerable.Range(0, count).Select(i =>
                {
                    var value = reader.GetValue(i);
                    return value is null or DBNull ? null : ValueConversion.Format(value);
                }).ToArray());
            }
            if (sample.Count == 0) throw new PipelineDataException("Excel sheet has no data rows.");
            return names.Select((name, index) => Infer(name, sample.Select(row => row[index]).ToArray())).ToArray();
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new PipelineDataException("Cannot discover Excel schema. Check file access, format and sheet name.", inner: ex);
        }
    }

    public Task<ApiSchemaDiscoveryRecord> DiscoverApi(ApiInputStep api, CancellationToken ct) => apiClient.Discover(api, ct);

    public Task<ColumnRecord[]> DiscoverPostgres(PostgresInputStep postgres, CancellationToken ct) => PostgresInputReader.Discover(postgres, postgresResilience, ct);

    public async Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog,
        CancellationToken ct)
    {
        var pipeline = definition.MapTo();
        var analysis = PipelineValidation.Analyze(pipeline);
        if (analysis.Issues.Length > 0) throw new PipelineDataException("Run snapshot has an invalid definition.");
        var input = pipeline.Steps[0];
        var inputProvider = input is ReadStep read ? read.Provider : null;
        var inputProviderBlockId = inputProvider?.Id ?? input.Id;
        var inputPathExpression = inputProvider is not null ? ProviderPath(inputProvider) : input switch
        {
            CsvStep csv => csv.Path, ParquetInputStep parquet => parquet.Path, ExcelInputStep excelInput => excelInput.Path,
            ApiInputStep api => api.Url, PostgresInputStep => "", _ => throw new PipelineDataException("Unsupported input.")
        };
        var output = pipeline.Steps[^1];
        var outputProvider = output is WriteStep write ? write.Provider : null;
        var apiOutput = outputProvider as ApiDataProvider;
        var postgresOutput = outputProvider as PostgresDataProvider;
        var apiOrPostgresOutput = apiOutput is not null || postgresOutput is not null;
        var outputPathExpression = "";
        if (!apiOrPostgresOutput)
            outputPathExpression = outputProvider is not null ? ProviderPath(outputProvider) : output switch
            {
                ParquetStep parquet => parquet.Path, CsvOutputStep csvPath => csvPath.Path, ExcelOutputStep excelPath => excelPath.Path,
                _ => throw new PipelineDataException("Unsupported output.")
            };
        var parquetOutput = outputProvider is ParquetDataProvider || output is ParquetStep;
        var csvOutputSettings = outputProvider as CsvDataProvider ?? (output is CsvOutputStep csvOutputLegacy
            ? new CsvDataProvider(csvOutputLegacy.Id, csvOutputLegacy.Path, [], csvOutputLegacy.Delimiter, csvOutputLegacy.HasHeader, csvOutputLegacy.HasHeaderVariable) : null);
        var excelOutputSettings = outputProvider as ExcelDataProvider ?? (output is ExcelOutputStep excelOutputLegacy
            ? new ExcelDataProvider(excelOutputLegacy.Id, excelOutputLegacy.Path, null, excelOutputLegacy.Sheet, excelOutputLegacy.HasHeader, excelOutputLegacy.HasHeaderVariable) : null);
        string? temporary = null;
        var activeBlock = input.Id;
        var activeErrorBlock = inputProviderBlockId;
        var stepLogs = new StepExecutionTracker(pipeline.Steps, definition.Steps, recordStepLog);
        try
        {
            var inputPath = inputProvider is ApiDataProvider or PostgresDataProvider || input is ApiInputStep or PostgresInputStep
                ? inputPathExpression : paths.Input(inputPathExpression);
            var outputPath = "";
            if (!apiOrPostgresOutput)
            {
                try { outputPath = runId == Guid.Empty ? paths.Output(outputPathExpression) : paths.ManagedOutput(runId, outputPathExpression); }
                catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, outputProvider?.Id ?? output.Id, ex); }
            }
            var outputSchema = analysis.Schemas[^1].Input;
            long written = 0;
            var state = new RunState();
            async IAsyncEnumerable<PipelineRow> Source([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
            {
                activeBlock = input.Id;
                activeErrorBlock = inputProviderBlockId;
                var source = inputProvider is null
                    ? PipelineInputReader.Read(input, inputPath, apiClient, postgresResilience, token)
                    : PipelineInputReader.Read(inputProvider, inputPath, apiClient, postgresResilience, token);
                await foreach (var row in source)
                {
                    token.ThrowIfCancellationRequested();
                    state.Read++;
                    if (state.Read % BatchSize == 0 && await isCancelled(token)) throw new OperationCanceledException("Run cancelled.");
                    yield return new(row, state.Read);
                }
            }
            IAsyncEnumerable<PipelineRow> rows = TrackStep(Source(ct), input, stepLogs, ct);
            for (var i = 1; i < pipeline.Steps.Length - 1; i++)
            {
                var step = pipeline.Steps[i];
                activeBlock = step.Id;
                activeErrorBlock = step switch
                {
                    JoinStep { Provider: not null } joinStep => joinStep.Provider.Id,
                    LookupStep { Provider: not null } lookupStep => lookupStep.Provider.Id,
                    _ => step.Id
                };
                if (step is JoinStep join)
                {
                    await stepLogs.Start(step, ct);
                    var referencePath = join.Provider is null ? join.Path : ProviderPath(join.Provider);
                    var reference = await LoadJoin(join, paths.Input(referencePath), isCancelled, ct);
                    rows = ApplyJoin(rows, join, reference, isCancelled, ct);
                }
                else if (step is LookupStep lookup)
                {
                    await stepLogs.Start(step, ct);
                    var referencePath = lookup.Provider is null ? lookup.Path : ProviderPath(lookup.Provider);
                    var reference = await LoadLookup(lookup, paths.Input(referencePath), ct);
                    rows = ApplyLookup(rows, lookup, reference, isCancelled, ct);
                }
                else if (step is GroupAggregateStep aggregate)
                    rows = ApplyAggregate(rows, aggregate, isCancelled, ct);
                else
                    rows = ApplyRowTransform(rows, step, analysis.Schemas[i].Input, state, isCancelled, ct);
                rows = TrackStep(rows, step, stepLogs, ct);
            }
            activeBlock = output.Id;
            activeErrorBlock = outputProvider?.Id ?? output.Id;
            await stepLogs.Start(output, ct);
            if (apiOutput is not null)
                written = await ApiOutputWriter.Write(apiOutput, outputSchema,
                    rows.Select(entry => entry.Values), apiClient, isCancelled, ct);
            else if (postgresOutput is not null)
                written = await PostgresOutputWriter.Write(postgresOutput, outputSchema,
                    rows.Select(entry => entry.Values), isCancelled, ct);
            else
            {
                temporary = outputPath + $".{Guid.NewGuid():N}.tmp";
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    var parquetSchema = parquetOutput ? new ParquetSchema(outputSchema.Select(ParquetBatchWriter.CreateField)) : null;
                    await using var writer = parquetSchema is null ? null : await ParquetWriter.CreateAsync(parquetSchema, stream, cancellationToken: ct);
                    using var textWriter = csvOutputSettings is not null ? new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: true) : null;
                    using var csvOutput = csvOutputSettings is not null ? new CsvWriter(textWriter!, Configuration(csvOutputSettings.Delimiter, csvOutputSettings.HasHeader)) : null;
                    await using var excelWriter = excelOutputSettings is not null
                        ? new ExcelOutputWriter(stream, outputPath, excelOutputSettings.Sheet, output.Id) : null;
                    if (excelOutputSettings?.HasHeader is true)
                        excelWriter!.Write(outputSchema.Select(column => (object?)column.Name));
                    if (csvOutputSettings?.HasHeader is true)
                    {
                        foreach (var column in outputSchema) csvOutput!.WriteField(column.Name);
                        await csvOutput!.NextRecordAsync();
                    }
                    List<Dictionary<string, object?>> batch = [];
                    await foreach (var row in rows.Select(entry => entry.Values))
                    {
                        ct.ThrowIfCancellationRequested();
                        activeBlock = output.Id;
                        if (csvOutput is not null)
                        {
                            foreach (var column in outputSchema) csvOutput.WriteField(ValueConversion.Format(row[column.Name]));
                            await csvOutput.NextRecordAsync();
                        }
                        else if (excelWriter is not null) excelWriter.Write(outputSchema.Select(column => row[column.Name]));
                        else batch.Add(row);
                        written++;
                        if (batch.Count == BatchSize)
                        {
                            await ParquetBatchWriter.Write(writer!, parquetSchema!, outputSchema, batch, ct);
                            batch.Clear();
                        }
                    }
                    activeBlock = output.Id;
                    if (writer is not null && (batch.Count > 0 || written == 0)) await ParquetBatchWriter.Write(writer, parquetSchema!, outputSchema, batch, ct);
                    if (excelWriter is not null) await excelWriter.Complete(ct);
                }
                ct.ThrowIfCancellationRequested();
                if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
                File.Move(temporary, outputPath, overwrite: false);
                temporary = null;
            }
            await stepLogs.Finish(output, ct);
            return new(state.Read, written, state.Rejected);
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
        catch (OperationCanceledException ex) when ((input is ApiInputStep || inputProvider is ApiDataProvider) && !ct.IsCancellationRequested)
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
            if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static async IAsyncEnumerable<PipelineRow> TrackStep(IAsyncEnumerable<PipelineRow> rows, PipelineStep step,
        StepExecutionTracker tracker, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await tracker.Start(step, ct);
        await using var enumerator = rows.GetAsyncEnumerator(ct);
        while (true)
        {
            bool moved;
            try { moved = await enumerator.MoveNextAsync(); }
            catch (Exception ex)
            {
                await tracker.Fail(step, ex, ct);
                throw;
            }
            if (!moved) break;
            yield return enumerator.Current;
        }
        await tracker.Finish(step, ct);
    }

    private sealed class StepExecutionTracker(PipelineStep[] steps, StepRecord[] records,
        Func<StepExecutionLogRecord, CancellationToken, Task>? record)
    {
        private readonly Dictionary<string, DateTimeOffset> _started = new(StringComparer.Ordinal);
        private string? _failedStepId;
        private readonly Dictionary<string, PipelineStep> _steps = steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, string> _stepTypes = records.Where(step => step is ReadRecord or WriteRecord)
            .ToDictionary(step => step.Id, StepType, StringComparer.Ordinal);
        private readonly Dictionary<string, string> _providerActions = records.Select(record => (record.Id, ProviderId(record)))
            .Where(item => item.Item2 is not null).ToDictionary(item => item.Item2!, item => item.Id, StringComparer.Ordinal);

        public async Task Start(PipelineStep step, CancellationToken ct)
        {
            if (record is null || _started.ContainsKey(step.Id)) return;
            var startedAt = DateTimeOffset.UtcNow;
            _started.Add(step.Id, startedAt);
            await record(new StepExecutionLogRecord(step.Id, _stepTypes.GetValueOrDefault(step.Id) ?? step.GetType().Name, "Running", startedAt), ct);
        }

        public async Task Finish(PipelineStep step, CancellationToken ct)
        {
            if (record is null) return;
            if (!_started.TryGetValue(step.Id, out var startedAt))
            {
                await Start(step, ct);
                startedAt = _started[step.Id];
            }
            await record(new StepExecutionLogRecord(step.Id, _stepTypes.GetValueOrDefault(step.Id) ?? step.GetType().Name, "Succeeded", startedAt,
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
            var status = "Stopped";
            if (exception is OperationCanceledException) status = "Cancelled";
            else if (isFirstFailure || _failedStepId == step.Id) status = "Failed";
            var error = status == "Failed" && exception is PipelineDataException dataException
                ? dataException.Message : null;
            await record(new StepExecutionLogRecord(step.Id, _stepTypes.GetValueOrDefault(step.Id) ?? step.GetType().Name, status, startedAt,
                DateTimeOffset.UtcNow, error), ct);
        }

        public Task Fail(string? stepId, Exception exception, CancellationToken ct) =>
            stepId is not null && _steps.TryGetValue(stepId, out var step) ? Fail(step, exception, ct) : Task.CompletedTask;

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
            _ => "data provider"
        };
    }

    private sealed record PipelineRow(Dictionary<string, object?> Values, long RecordNumber);
    private sealed class RunState { public long Read; public long Rejected; }
    private static string ProviderPath(DataProvider provider) => provider switch
    {
        CsvDataProvider csv => csv.Path,
        ExcelDataProvider excel => excel.Path,
        ParquetDataProvider parquet => parquet.Path,
        ApiDataProvider api => api.Url,
        PostgresDataProvider => "",
        _ => throw new PipelineDataException("Unsupported data provider.", provider.Id)
    };
    private sealed class AggregateGroup(object?[] keys, long rows, object?[] values)
    {
        public object?[] Keys { get; } = keys;
        public long Rows { get; set; } = rows;
        public object?[] Values { get; } = values;
    }
    private sealed record LookupIndex(Dictionary<object, Dictionary<string, object?>> Rows);
    private sealed record JoinIndex(Dictionary<string, object?[]> Rows);
    private const long MaxLookupBytes = 50 * 1024 * 1024;
    private const int MaxLookupRows = 100_000;
    private const long MaxJoinReferenceBytes = 50 * 1024 * 1024;
    private const long MaxJoinIndexBytes = 50 * 1024 * 1024;
    private const int MaxJoinRows = 100_000;

    private async Task<JoinIndex> LoadJoin(JoinStep join, string path,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        var providerId = join.Provider?.Id ?? join.Id;
        var csvProvider = join.Provider as CsvDataProvider;
        var parquetProvider = join.Provider as ParquetDataProvider;
        var format = join.Provider switch
        {
            CsvDataProvider => "csv",
            ParquetDataProvider => "parquet",
            _ => join.Format
        };
        var schema = csvProvider?.Schema ?? parquetProvider?.Schema ?? join.RightSchema;
        var delimiter = csvProvider?.Delimiter ?? join.Delimiter;
        var hasHeader = csvProvider?.HasHeader ?? join.HasHeader;
        if (new FileInfo(path).Length > MaxJoinReferenceBytes)
            throw new PipelineDataException("Join reference exceeds the 50 MiB file limit.", providerId);
        if (format == "parquet") await ValidateParquetJoinSize(path, providerId, ct);

        PipelineStep referenceInput = format == "csv"
            ? new CsvStep(providerId, path, schema, delimiter, hasHeader)
            : new ParquetInputStep(providerId, path, schema);
        var rightKeyColumns = join.Keys.Select(key => key.RightColumn).ToArray();
        Dictionary<string, object?[]> index = new(StringComparer.Ordinal);
        long indexBytes = 0;
        var rowNumber = 0;
        await foreach (var row in PipelineInputReader.Read(referenceInput, path, apiClient, postgresResilience, ct))
        {
            rowNumber++;
            if (rowNumber % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            if (rowNumber > MaxJoinRows)
                throw new PipelineDataException($"Join reference exceeds the {MaxJoinRows} row limit.", providerId);
            var key = CreateJoinKey(row, rightKeyColumns);
            if (key is null) continue;

            var values = join.Columns.Select(column => row[column.Source]).ToArray();
            indexBytes += Encoding.Unicode.GetByteCount(key) + 128L + values.Length * 16L +
                values.Sum(value => (long)Encoding.Unicode.GetByteCount(ValueConversion.Format(value) ?? ""));
            if (indexBytes > MaxJoinIndexBytes)
                throw new PipelineDataException("Join reference index exceeds the 50 MiB memory budget.", providerId);
            if (!index.TryAdd(key, values))
                throw new PipelineDataException($"Join reference key is duplicated at row {rowNumber}.", providerId);
        }
        return new(index);
    }

    private static async Task ValidateParquetJoinSize(string path, string blockId, CancellationToken ct)
    {
        await using var reader = await ParquetReader.CreateAsync(path, cancellationToken: ct);
        var metadata = reader.Metadata ?? throw new PipelineDataException("Parquet join reference metadata is missing.", blockId);
        if (metadata.NumRows > MaxJoinRows ||
            metadata.RowGroups.Aggregate(0L, (total, group) => checked(total + group.TotalByteSize)) > MaxJoinIndexBytes)
            throw new PipelineDataException("Parquet join reference exceeds the row or decoded-size limit.", blockId);
    }

    private static async IAsyncEnumerable<PipelineRow> ApplyJoin(IAsyncEnumerable<PipelineRow> rows, JoinStep step,
        JoinIndex index, Func<CancellationToken, Task<bool>> isCancelled,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var leftKeyColumns = step.Keys.Select(key => key.LeftColumn).ToArray();
        long processed = 0;
        await foreach (var entry in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (++processed % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            var key = CreateJoinKey(entry.Values, leftKeyColumns);
            if (key is null || !index.Rows.TryGetValue(key, out var reference))
            {
                if (step.Type == JoinType.Inner) continue;
                reference = [];
            }

            var result = new Dictionary<string, object?>(entry.Values, StringComparer.Ordinal);
            for (var i = 0; i < step.Columns.Length; i++)
            {
                var mapping = step.Columns[i];
                var value = reference.Length == 0 ? null : reference[i];
                result[mapping.Target.Name] = ConvertValue(ValueConversion.Format(value), mapping.Target, null,
                    entry.RecordNumber, step.Id);
            }
            yield return new(result, entry.RecordNumber);
        }
    }

    private static string? CreateJoinKey(IReadOnlyDictionary<string, object?> row, string[] columns)
    {
        StringBuilder builder = new();
        foreach (var column in columns)
        {
            var value = row[column];
            if (value is null) return null;
            var formatted = ValueConversion.Format(value) ?? "";
            builder.Append(formatted.Length).Append(':').Append(formatted);
        }
        return builder.ToString();
    }

    private static async IAsyncEnumerable<PipelineRow> ApplyRowTransform(IAsyncEnumerable<PipelineRow> rows, PipelineStep step,
        Column[] schema, RunState state, Func<CancellationToken, Task<bool>> isCancelled,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        long processed = 0;
        await foreach (var entry in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (++processed % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            var row = entry.Values;
            switch (step)
            {
                case MapStep map:
                    row = map.Mappings.ToDictionary(m => m.Target.Name,
                        m => ConvertValue(ValueConversion.Format(row[m.Source]), m.Target, m.Format, entry.RecordNumber, map.Id),
                        StringComparer.Ordinal);
                    break;
                case FilterStep filter when !filter.Criteria.Evaluate(row, schema):
                    continue;
                case ValidateRowsStep validate:
                    var failed = validate.Rules.FirstOrDefault(rule => !rule.Criteria.Evaluate(row, schema));
                    if (failed is not null)
                    {
                        if (validate.OnInvalid == InvalidRowAction.Fail)
                            throw new PipelineDataException($"Validation rule '{failed.Name}' failed at source record {entry.RecordNumber}.", validate.Id);
                        state.Rejected++;
                        continue;
                    }
                    break;
            }
            yield return new(row, entry.RecordNumber);
        }
    }

    private async Task<LookupIndex> LoadLookup(LookupStep lookup, string path, CancellationToken ct)
    {
        var providerId = lookup.Provider?.Id ?? lookup.Id;
        var provider = lookup.Provider as CsvDataProvider;
        var schema = provider?.Schema ?? lookup.Schema;
        var delimiter = provider?.Delimiter ?? lookup.Delimiter;
        try
        {
            if (new FileInfo(path).Length > MaxLookupBytes)
                throw new PipelineDataException("Lookup CSV exceeds the 50 MiB limit.", providerId);
            var input = new CsvStep(providerId, path, schema, delimiter);
            var index = new Dictionary<object, Dictionary<string, object?>>();
            long rowNumber = 0;
            await foreach (var row in PipelineInputReader.Read(input, path, apiClient, postgresResilience, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (++rowNumber > MaxLookupRows) throw new PipelineDataException("Lookup CSV exceeds the 100000 record limit.", providerId);
                var key = row[lookup.LookupKey];
                if (key is null) throw new PipelineDataException($"Lookup key is null at reference record {rowNumber}.", providerId);
                if (!index.TryAdd(key, row)) throw new PipelineDataException($"Lookup key is not unique at reference record {rowNumber}.", providerId);
            }
            return new(index);
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (ex is CsvHelperException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new PipelineDataException("Lookup CSV could not be read. Check its UTF-8 encoding, access and field structure.", providerId, ex);
        }
    }

    private static async IAsyncEnumerable<PipelineRow> ApplyLookup(IAsyncEnumerable<PipelineRow> rows, LookupStep lookup,
        LookupIndex reference, Func<CancellationToken, Task<bool>> isCancelled,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        long processed = 0;
        await foreach (var entry in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (++processed % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            var key = entry.Values[lookup.Key];
            if (key is null || !reference.Rows.TryGetValue(key, out var found))
            {
                if (lookup.OnMissing == LookupMissingAction.Fail)
                    throw new PipelineDataException($"No lookup match at source record {entry.RecordNumber}.", lookup.Id);
                if (lookup.OnMissing == LookupMissingAction.Skip) continue;
                var missing = new Dictionary<string, object?>(entry.Values, StringComparer.Ordinal);
                foreach (var mapping in lookup.Columns) missing[mapping.Target.Name] = null;
                yield return new(missing, entry.RecordNumber);
                continue;
            }
            var enriched = new Dictionary<string, object?>(entry.Values, StringComparer.Ordinal);
            foreach (var mapping in lookup.Columns) enriched[mapping.Target.Name] = found[mapping.Source];
            yield return new(enriched, entry.RecordNumber);
        }
    }

    private static async IAsyncEnumerable<PipelineRow> ApplyAggregate(IAsyncEnumerable<PipelineRow> rows, GroupAggregateStep step,
        Func<CancellationToken, Task<bool>> isCancelled,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var groups = new Dictionary<string, AggregateGroup>(StringComparer.Ordinal);
        var ordered = new List<AggregateGroup>();
        long processed = 0;
        try
        {
            await foreach (var values in rows.Select(entry => entry.Values))
            {
                ct.ThrowIfCancellationRequested();
                if (++processed % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
                var keys = step.GroupBy.Select(name => values[name]).ToArray();
                var groupKey = string.Join("", step.GroupBy.Select(name =>
                {
                    var value = values[name];
                    if (value is null) return "-1:";
                    var formatted = ValueConversion.Format(value) ?? "";
                    return $"{formatted.Length}:{formatted}";
                }));
                if (!groups.TryGetValue(groupKey, out var group))
                {
                    if (groups.Count >= step.MaxGroups) throw new PipelineDataException($"Group count exceeds the configured limit of {step.MaxGroups}.", step.Id);
                    group = new(keys, 0, new object?[step.Aggregations.Length]);
                    groups.Add(groupKey, group);
                    ordered.Add(group);
                }
                group.Rows = checked(group.Rows + 1);
                for (var i = 0; i < step.Aggregations.Length; i++)
                {
                    var aggregate = step.Aggregations[i];
                    if (aggregate.Operation == AggregateOperation.Count) continue;
                    var value = values[aggregate.Source!];
                    if (value is null) continue;
                    var current = group.Values[i];
                    group.Values[i] = aggregate.Operation switch
                    {
                        AggregateOperation.Sum => Add(current, value),
                        AggregateOperation.Min => current is null || Compare(value, current) < 0 ? value : current,
                        AggregateOperation.Max => current is null || Compare(value, current) > 0 ? value : current,
                        _ => current,
                    };
                }
            }
            if (step.GroupBy.Length == 0 && ordered.Count == 0)
            {
                var empty = new AggregateGroup([], 0, new object?[step.Aggregations.Length]);
                ordered.Add(empty);
            }
        }
        catch (OverflowException ex) { throw new PipelineDataException("Aggregate value exceeded its output type range.", step.Id, ex); }

        long outputRecord = 0;
        foreach (var group in ordered)
        {
            ct.ThrowIfCancellationRequested();
            if (++outputRecord % BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < step.GroupBy.Length; i++) result[step.GroupBy[i]] = group.Keys[i];
            for (var i = 0; i < step.Aggregations.Length; i++)
            {
                var aggregate = step.Aggregations[i];
                var value = aggregate.Operation == AggregateOperation.Count ? group.Rows : group.Values[i];
                result[aggregate.Target.Name] = ConvertValue(ValueConversion.Format(value), aggregate.Target, null, outputRecord, step.Id);
            }
            yield return new(result, outputRecord);
        }
    }

    private static object Add(object? current, object value) => value switch
    {
        long number => checked((long)(current ?? 0L) + number),
        decimal number => checked((decimal)(current ?? 0m) + number),
        double number => (double)(current ?? 0d) + number,
        _ => throw new InvalidOperationException("Unsupported Sum type.")
    };

    private static int Compare(object left, object right) => (left, right) switch
    {
        (string a, string b) => StringComparer.Ordinal.Compare(a, b),
        (IComparable a, _) => a.CompareTo(right),
        _ => throw new InvalidOperationException("Unsupported Min/Max type.")
    };

    internal static object? ConvertValue(string? text, Column column, string? format, long row, string blockId)
    {
        try { return ValueConversion.Convert(text, column, format); }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new PipelineDataException($"Record {row}, column '{column.Name}' cannot be converted to {column.Type}; check nullability, format, precision and scale.", blockId);
        }
    }

    private static CsvConfiguration Configuration(string delimiter, bool hasHeader) => new(CultureInfo.InvariantCulture)
    {
        Delimiter = delimiter, HasHeaderRecord = hasHeader, MaxFieldSize = 1_048_576,
        ExceptionMessagesContainRawData = false, DetectColumnCountChanges = true
    };

    private static string[] ReadHeader(CsvReader csv) { csv.ReadHeader(); return csv.HeaderRecord!; }
    private static string?[] ReadFields(CsvReader csv, int count) => Enumerable.Range(0, count).Select(csv.GetField).ToArray();

    internal static ColumnRecord Infer(string name, string?[] values)
    {
        var present = values.Where(v => !string.IsNullOrEmpty(v)).ToArray();
        var nullable = present.Length != values.Length || present.Length == 0;
        foreach (var type in new[] { ColumnTypeRecord.Boolean, ColumnTypeRecord.Int64, ColumnTypeRecord.Decimal, ColumnTypeRecord.Double, ColumnTypeRecord.Date, ColumnTypeRecord.Timestamp })
        {
            if (present.Length == 0) break;
            var scale = type == ColumnTypeRecord.Decimal ? present.Select(v => decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? (decimal.GetBits(d)[3] >> 16) & 0x7f : 0).Max() : 2;
            var column = new ColumnRecord(name, type, nullable, 28, scale);
            try
            {
                foreach (var value in present) ValueConversion.Convert(value, column.MapTo());
                return column;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException) { /* Try the next conservative type. */ }
        }
        return new(name, ColumnTypeRecord.String, nullable);
    }
}
