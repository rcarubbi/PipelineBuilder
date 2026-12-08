using System.Text.Json;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class ApiOutputWriter
{
    private const int CancellationCheckInterval = 1024;
    private const int MaximumBatchSize = 1024;
    private const int MaximumRequestBytes = 1_048_576;

    public static async Task<long> Write(HttpDataProvider provider, IAsyncEnumerable<PipelineRow> rows,
        Column[] schema, int providerBatchSize, int inheritedBatchSize, IReadOnlyDictionary<string, string> secrets,
        PipelineApiClient client,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        if (providerBatchSize is < 0 or > MaximumBatchSize)
            throw new PipelineDataException("API batch size must be between 0 and 1024.", provider.Id);

        long written = 0;
        long processed = 0;
        List<byte[]> batch = [];
        var batchBytes = 2;
        long? batchNumber = null;
        var inheritedRows = 0;

        async Task Flush()
        {
            if (batch.Count == 0) return;
            ct.ThrowIfCancellationRequested();
            if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
            var body = providerBatchSize == 0 && inheritedBatchSize == 0
                ? batch[0]
                : BatchBody(batch, batchBytes);
            await client.Write(provider, body, secrets, ct);
            written += batch.Count;
            batch.Clear();
            batchBytes = 2;
            inheritedRows = 0;
        }

        await foreach (var entry in rows.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsBoundary)
            {
                await Flush();
                if (entry.Settlement is not null) await entry.Settlement(ct);
                continue;
            }
            if (batchNumber.HasValue && entry.BatchNumber != batchNumber.Value)
            {
                await Flush();
                inheritedRows = 0;
            }
            batchNumber = entry.BatchNumber;
            var row = Row(entry.Values, schema, provider.Id);
            byte[] json;
            try { json = JsonSerializer.SerializeToUtf8Bytes(row); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                throw new PipelineDataException("API output row could not be serialized as JSON.", provider.Id, ex);
            }
            if (json.Length + 2 > MaximumRequestBytes)
                throw new PipelineDataException("API row exceeds the 1 MiB request-body limit.", provider.Id);

            if (providerBatchSize == 0 && inheritedBatchSize == 0)
            {
                batch.Add(json);
                await Flush();
            }
            else
            {
                var nextLength = batchBytes + json.Length + (batch.Count == 0 ? 0 : 1);
                if (batch.Count > 0 && nextLength > MaximumRequestBytes)
                {
                    await Flush();
                    nextLength = batchBytes + json.Length;
                }
                batch.Add(json);
                batchBytes = nextLength;
                inheritedRows++;
                if (providerBatchSize > 0 && batch.Count >= providerBatchSize ||
                    inheritedBatchSize > 0 && inheritedRows >= inheritedBatchSize ||
                    inheritedBatchSize == 0 && providerBatchSize == 0 && batch.Count >= PipelineRow.BatchSize)
                    await Flush();
            }

            if (++processed % CancellationCheckInterval == 0 && await isCancelled(ct))
                throw new OperationCanceledException("Run cancelled.", ct);
        }

        await Flush();
        return written;
    }

    private static Dictionary<string, object?> Row(Dictionary<string, object?> values, Column[] schema, string blockId)
    {
        if (schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != schema.Length)
            throw new PipelineDataException("API output column names must be unique.", blockId);
        var missing = schema.Select(column => column.Name).FirstOrDefault(name => !values.ContainsKey(name));
        if (missing is not null) throw new PipelineDataException($"Output row is missing column '{missing}'.", blockId);
        return schema.ToDictionary(column => column.Name, column => values[column.Name], StringComparer.Ordinal);
    }

    private static byte[] BatchBody(IReadOnlyList<byte[]> rows, int length)
    {
        byte[] body = new byte[length];
        var index = 0;
        body[index++] = (byte)'[';
        for (var row = 0; row < rows.Count; row++)
        {
            if (row > 0) body[index++] = (byte)',';
            rows[row].CopyTo(body, index);
            index += rows[row].Length;
        }
        body[index] = (byte)']';
        return body;
    }
}
