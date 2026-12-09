using System.Runtime.CompilerServices;
using System.Text;
using CsvHelper;
using Parquet;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed class ReferenceLoader(ServerPaths paths, IRowEndpoints endpoints)
{
    private const long MaxReferenceBytes = 50 * 1024 * 1024;
    private const int MaxReferenceRows = 100_000;

    internal sealed record ReferenceMatching(string[] InputKeys, string[] ReferenceKeys, JoinColumnMapping[] Columns,
        Func<IReadOnlyDictionary<string, object?>, string[], object?> ReadKey)
    {
        public static ReferenceMatching Create(ReferenceStep step) => step switch
        {
            LookupStep lookup => new([lookup.Key], [lookup.LookupKey],
                lookup.Columns.Select(column => new JoinColumnMapping(column.Source, column.Target)).ToArray(),
                (row, keys) => row[keys[0]]),
            JoinStep join => new(join.Keys.Select(key => key.LeftColumn).ToArray(),
                join.Keys.Select(key => key.RightColumn).ToArray(), join.Columns, ReadCompositeKey),
            _ => throw new PipelineDataException("Unsupported reference step.", step.Id)
        };

        private static string? ReadCompositeKey(IReadOnlyDictionary<string, object?> row, string[] columns)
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
    }

    public async Task<Dictionary<object, object?[]>> Load(ReferenceStep step, ReferenceMatching matching,
        IReadOnlyDictionary<string, string> secrets, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        var provider = step.Reference.Provider;
        if (!provider.SupportsReferenceRead)
            throw new PipelineDataException("Provider cannot supply a bounded reference dataset.", provider.Id);

        var operation = step is LookupStep ? "Lookup" : "Join";
        var path = provider is IFilePath file ? paths.Input(file.Path) : null;
        if (path is not null && new FileInfo(path).Length > MaxReferenceBytes)
            throw new PipelineDataException($"{operation} reference exceeds the 50 MiB file limit.", provider.Id);
        if (provider is ParquetDataProvider && path is not null)
            await ValidateParquetReferenceSize(path, operation, provider.Id, ct);
        // Lookup has historically required a header for CSV, even on a connected provider.
        if (step is LookupStep && provider is CsvDataProvider csv) provider = csv with { HasHeader = true };

        var index = new Dictionary<object, object?[]>();
        long indexBytes = 0;
        var rowNumber = 0;
        try
        {
            await using var source = endpoints.CreateSource(provider, null, secrets);
            await source.Open(ct);
            await foreach (var input in source.Read(ct))
            {
                var row = input.Values!;
                ct.ThrowIfCancellationRequested();
                if (++rowNumber % PipelineRow.BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                if (rowNumber > MaxReferenceRows)
                    throw new PipelineDataException($"{operation} reference exceeds the {MaxReferenceRows} row limit.", provider.Id);
                var key = matching.ReadKey(row, matching.ReferenceKeys);
                if (key is null)
                {
                    if (step is LookupStep)
                        throw new PipelineDataException($"Lookup key is null at reference record {rowNumber}.", provider.Id);
                    continue;
                }

                var values = matching.Columns.Select(column => row[column.Source]).ToArray();
                indexBytes += SizeInBytes(key) + 128L + values.Length * 16L + values.Sum(SizeInBytes);
                if (indexBytes > MaxReferenceBytes)
                    throw new PipelineDataException($"{operation} reference index exceeds the 50 MiB memory budget.", provider.Id);
                if (!index.TryAdd(key, values))
                    throw new PipelineDataException(step is LookupStep
                        ? $"Lookup key is not unique at reference record {rowNumber}."
                        : $"Join reference key is duplicated at row {rowNumber}.", provider.Id);
            }
        }
        catch (Exception ex) when (step is LookupStep && provider is CsvDataProvider &&
            ex is CsvHelperException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new PipelineDataException("Lookup CSV could not be read. Check its UTF-8 encoding, access and field structure.", provider.Id, ex);
        }
        catch (HttpRequestException ex) when (provider is HttpDataProvider)
        {
            throw new PipelineDataException("API reference request failed. Check connectivity and retry later.", provider.Id, ex);
        }
        catch (OperationCanceledException ex) when (provider is HttpDataProvider && !ct.IsCancellationRequested)
        {
            if (await isCancelled(ct)) throw;
            throw new PipelineDataException("API reference request exceeded its timeout.", provider.Id, ex);
        }
        return index;
    }

    private static long SizeInBytes(object? value) => Encoding.Unicode.GetByteCount(ValueConversion.Format(value) ?? "");

    private static async Task ValidateParquetReferenceSize(string path, string operation, string blockId, CancellationToken ct)
    {
        await using var reader = await ParquetReader.CreateAsync(path, cancellationToken: ct);
        var metadata = reader.Metadata ?? throw new PipelineDataException($"Parquet {operation.ToLowerInvariant()} reference metadata is missing.", blockId);
        if (metadata.NumRows > MaxReferenceRows ||
            metadata.RowGroups.Aggregate(0L, (total, group) => checked(total + group.TotalByteSize)) > MaxReferenceBytes)
            throw new PipelineDataException($"Parquet {operation.ToLowerInvariant()} reference exceeds the row or decoded-size limit.", blockId);
    }

    public static async IAsyncEnumerable<PipelineRow> Apply(IAsyncEnumerable<PipelineRow> rows, ReferenceStep step,
        ReferenceMatching matching, Dictionary<object, object?[]> index, Func<CancellationToken, Task<bool>> isCancelled,
        [EnumeratorCancellation] CancellationToken ct)
    {
        long processed = 0;
        await foreach (var entry in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsBoundary) { yield return entry; continue; }
            if (++processed % PipelineRow.BatchSize == 0 && await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.");
            var key = matching.ReadKey(entry.Values, matching.InputKeys);
            object?[]? matched = null;
            if (key is null || !index.TryGetValue(key, out matched))
            {
                if (step.MissingMatch == LookupMissingAction.Skip) continue;
                if (step.MissingMatch == LookupMissingAction.Fail)
                    throw new PipelineDataException($"No lookup match at source record {entry.RecordNumber}.", step.Id);
            }

            var result = new Dictionary<string, object?>(entry.Values, StringComparer.Ordinal);
            for (var i = 0; i < matching.Columns.Length; i++)
            {
                var target = matching.Columns[i].Target;
                var value = matched?[i];
                result[target.Name] = step is LookupStep ? value :
                    RowConversion.Convert(ValueConversion.Format(value), target, null, entry.RecordNumber, step.Id);
            }
            yield return new(result, entry.RecordNumber, entry.BatchNumber);
        }
    }

}
