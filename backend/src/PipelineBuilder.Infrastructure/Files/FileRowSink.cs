using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Parquet;
using Parquet.Schema;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

/// <summary>Writes CSV, Excel or Parquet output, either as one file or as one part per source batch.</summary>
internal sealed class FileRowSink : IRowSink
{
    private readonly SinkRequest _request;
    private readonly IManagedFileCatalog? _catalog;
    private readonly string _outputPath;
    private readonly CsvDataProvider? _csv;
    private readonly ExcelDataProvider? _excel;
    private readonly bool _parquet;
    private RunOutputFile? _file;

    public FileRowSink(SinkRequest request, ServerPaths paths, IManagedFileCatalog? catalog)
    {
        _request = request;
        _catalog = catalog;
        _csv = request.Provider as CsvDataProvider;
        _excel = request.Provider as ExcelDataProvider;
        _parquet = request.Provider is ParquetDataProvider;
        var path = ((IFilePath)request.Provider).Path;
        try { _outputPath = request.RunId == Guid.Empty ? paths.Output(path) : paths.ManagedOutput(request.RunId, path); }
        catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, request.Provider.Id, ex); }
    }

    public async Task<SinkResult> Write(IAsyncEnumerable<PipelineFiles.PipelineRow> rows, CancellationToken ct)
    {
        if (await _request.IsCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
        _file = new RunOutputFile(_outputPath);
        if (_request.ReadBatchSize != 0) return new(await WriteBatched(rows, ct), null, _file.Parts);

        List<Func<CancellationToken, Task>> finalSettlements = [];
        long written;
        await using (var stream = _file.OpenWrite())
            written = await WriteFile(stream, _outputPath, WithoutBoundaries(rows, finalSettlements, ct), ct);
        var finalized = _file.Finish(_request.RunId);
        if (finalized is not null)
        {
            _file.RecordPart(finalized.Name, finalized.Size);
            await CommitPart(finalized, ct);
        }
        foreach (var settle in finalSettlements) await settle(ct);
        return new(written, finalized, _file.Parts);
    }

    public void Dispose() => _file?.Dispose();

    private async Task<long> WriteBatched(IAsyncEnumerable<PipelineFiles.PipelineRow> rows, CancellationToken ct)
    {
        long written = 0;
        List<PipelineFiles.PipelineRow> inheritedBatch = [];
        long currentBatch = long.MinValue;
        var legacyPart = 1L;
        await foreach (var entry in rows.WithCancellation(ct))
        {
            if (entry.IsBoundary)
            {
                if (inheritedBatch.Count > 0) written += await Flush();
                if (entry.Settlement is not null) await entry.Settlement(ct);
                continue;
            }
            if (currentBatch != entry.BatchNumber)
            {
                if (inheritedBatch.Count > 0)
                    written += await Flush();
                currentBatch = entry.BatchNumber;
                if (entry.BatchNumber > 0) legacyPart = entry.BatchNumber + 1;
            }
            inheritedBatch.Add(entry);
            if (entry.BatchNumber == 0 && inheritedBatch.Count >= _request.ReadBatchSize)
            {
                written += await Flush();
            }
        }
        if (inheritedBatch.Count > 0) written += await Flush();
        return written;

        async Task<long> Flush()
        {
            var partNumber = currentBatch > 0 ? currentBatch : legacyPart++;
            var partPath = _request.ReplacesSnapshot ? _outputPath : RunOutputFile.PartPath(_outputPath, partNumber);
            using var partFile = new RunOutputFile(partPath);
            long count;
            await using (var stream = partFile.OpenWrite())
                count = await WriteFile(stream, partPath, ToAsyncRows(inheritedBatch.Select(entry => entry.Values)), ct);
            ct.ThrowIfCancellationRequested();
            partFile.Finish(Guid.Empty, overwrite: _request.ReplacesSnapshot);
            var part = new FinalizedRunOutput(Path.GetFileName(partPath), new FileInfo(partPath).Length);
            _file!.RecordPart(part.Name, part.Size);
            await CommitPart(part, ct);
            inheritedBatch.Clear();
            return count;
        }
    }

    private Task CommitPart(FinalizedRunOutput part, CancellationToken ct) =>
        _request.RunId == Guid.Empty || _catalog is null ? Task.CompletedTask : _catalog.PublishOutput(_request.RunId, part, ct);

    private static async IAsyncEnumerable<Dictionary<string, object?>> ToAsyncRows(
        IEnumerable<Dictionary<string, object?>> rows)
    {
        foreach (var row in rows) yield return row;
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<Dictionary<string, object?>> WithoutBoundaries(
        IAsyncEnumerable<PipelineFiles.PipelineRow> rows, List<Func<CancellationToken, Task>> settlements,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var row in rows.WithCancellation(ct))
        {
            if (row.IsBoundary)
            {
                if (row.Settlement is not null) settlements.Add(row.Settlement);
                continue;
            }
            yield return row.Values;
        }
    }

    private async Task<long> WriteFile(Stream stream, string outputPath,
        IAsyncEnumerable<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        var schema = _request.Schema;
        var parquetSchema = _parquet ? new ParquetSchema(schema.Select(ParquetBatchWriter.CreateField)) : null;
        await using var writer = parquetSchema is null ? null : await ParquetWriter.CreateAsync(parquetSchema, stream, cancellationToken: ct);
        using var textWriter = _csv is not null ? new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: true) : null;
        using var csvWriter = _csv is not null ? new CsvWriter(textWriter!, PipelineFiles.Configuration(_csv.Delimiter, _csv.HasHeader)) : null;
        await using var excelWriter = _excel is not null
            ? new ExcelOutputWriter(stream, outputPath, _excel.Sheet, _request.StepId) : null;
        if (_excel?.HasHeader is true) excelWriter!.Write(schema.Select(column => (object?)column.Name));
        if (_csv?.HasHeader is true)
        {
            foreach (var column in schema) csvWriter!.WriteField(column.Name);
            await csvWriter!.NextRecordAsync();
        }
        List<Dictionary<string, object?>> batch = [];
        long written = 0;
        await foreach (var row in rows.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (csvWriter is not null)
            {
                foreach (var column in schema) csvWriter.WriteField(ValueConversion.Format(row[column.Name]));
                await csvWriter.NextRecordAsync();
            }
            else if (excelWriter is not null) excelWriter.Write(schema.Select(column => row[column.Name]));
            else batch.Add(row);
            written++;
            if (batch.Count == PipelineFiles.BatchSize)
            {
                await ParquetBatchWriter.Write(writer!, parquetSchema!, schema, batch, ct);
                batch.Clear();
            }
        }
        if (writer is not null && batch.Count > 0)
            await ParquetBatchWriter.Write(writer, parquetSchema!, schema, batch, ct);
        if (excelWriter is not null) await excelWriter.Complete(ct);
        return written;
    }
}
