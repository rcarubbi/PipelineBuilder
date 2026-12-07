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

public sealed partial class PipelineFiles
{
    private async Task<long> WriteBatchedFileOutput(RunOutputFile outputFile, string outputPath, string blockId,
        IAsyncEnumerable<PipelineRow> rows, Column[] schema, bool parquet, CsvDataProvider? csv, ExcelDataProvider? excel,
        int batchSize, Func<FinalizedRunOutput, Task>? commitPart, bool replaceSnapshot, CancellationToken ct)
    {
        long written = 0;
        List<PipelineRow> inheritedBatch = [];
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
            if (entry.BatchNumber == 0 && inheritedBatch.Count >= batchSize)
            {
                written += await Flush();
            }
        }
        if (inheritedBatch.Count > 0) written += await Flush();
        return written;

        async Task<long> Flush()
        {
            var partNumber = currentBatch > 0 ? currentBatch : legacyPart++;
            var partPath = replaceSnapshot ? outputPath : RunOutputFile.PartPath(outputPath, partNumber);
            using var partFile = new RunOutputFile(partPath);
            long count;
            await using (var stream = partFile.OpenWrite())
                count = await WriteFileOutput(stream, partPath, blockId, ToAsyncRows(inheritedBatch.Select(entry => entry.Values)), schema, parquet, csv, excel, ct);
            ct.ThrowIfCancellationRequested();
            partFile.Finish(Guid.Empty, overwrite: replaceSnapshot);
            var part = new FinalizedRunOutput(Path.GetFileName(partPath), new FileInfo(partPath).Length);
            outputFile.RecordPart(part.Name, part.Size);
            if (commitPart is not null) await commitPart(part);
            inheritedBatch.Clear();
            return count;
        }
    }

    private static Task CommitPart(Guid runId, IManagedFileCatalog? catalog, FinalizedRunOutput part, CancellationToken ct) =>
        runId == Guid.Empty || catalog is null ? Task.CompletedTask : catalog.PublishOutput(runId, part, ct);

    private static async IAsyncEnumerable<Dictionary<string, object?>> ToAsyncRows(
        IEnumerable<Dictionary<string, object?>> rows)
    {
        foreach (var row in rows) yield return row;
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<Dictionary<string, object?>> WithoutBoundaries(
        IAsyncEnumerable<PipelineRow> rows, List<Func<CancellationToken, Task>> settlements,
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

    private static async Task<long> WriteFileOutput(Stream stream, string outputPath, string blockId,
        IAsyncEnumerable<Dictionary<string, object?>> rows, Column[] schema, bool parquet,
        CsvDataProvider? csvSettings, ExcelDataProvider? excelSettings, CancellationToken ct)
    {
        var parquetSchema = parquet ? new ParquetSchema(schema.Select(ParquetBatchWriter.CreateField)) : null;
        await using var writer = parquetSchema is null ? null : await ParquetWriter.CreateAsync(parquetSchema, stream, cancellationToken: ct);
        using var textWriter = csvSettings is not null ? new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: true) : null;
        using var csvWriter = csvSettings is not null ? new CsvWriter(textWriter!, Configuration(csvSettings.Delimiter, csvSettings.HasHeader)) : null;
        await using var excelWriter = excelSettings is not null
            ? new ExcelOutputWriter(stream, outputPath, excelSettings.Sheet, blockId) : null;
        if (excelSettings?.HasHeader is true) excelWriter!.Write(schema.Select(column => (object?)column.Name));
        if (csvSettings?.HasHeader is true)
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
            if (batch.Count == BatchSize)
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
