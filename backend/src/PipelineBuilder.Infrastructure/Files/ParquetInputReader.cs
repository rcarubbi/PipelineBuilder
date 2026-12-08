using System.Globalization;
using Parquet;
using Parquet.Schema;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class ParquetInputReader
{
    public static async IAsyncEnumerable<Dictionary<string, object?>> Read(ParquetDataProvider input, string path,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var schema = input.Schema ?? [];
        await using var reader = await ParquetReader.CreateAsync(path, cancellationToken: ct);
        var fields = reader.Schema.DataFields;
        InputColumns.ValidateNames(fields.Select(field => field.Name).ToArray(), schema, input.Id);
        for (var groupIndex = 0; groupIndex < reader.RowGroupCount; groupIndex++)
        {
            using var group = reader.OpenRowGroupReader(groupIndex);
            var count = checked((int)group.RowCount);
            var columns = new Dictionary<string, object?[]>(StringComparer.Ordinal);
            foreach (var column in schema)
                columns[column.Name] = await ReadColumn(group, fields.Single(f => f.Name == column.Name), column, count, ct);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var column in schema)
                {
                    var value = columns[column.Name][i];
                    var text = ValueConversion.Format(value);
                    if (value is DateTime date && column.Type == ColumnType.Date)
                        text = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    else if (value is DateTime timestamp && column.Type == ColumnType.Timestamp)
                        text = DateTime.SpecifyKind(timestamp, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
                    row[column.Name] = RowConversion.Convert(text, column, null, i + 1, input.Id);
                }
                yield return row;
            }
        }
    }

    private static async Task<object?[]> ReadColumn(ParquetRowGroupReader group, DataField field, Column column, int count, CancellationToken ct)
    {
        if (column.Type == ColumnType.String)
        {
            var values = new string?[count];
            await group.ReadAsync(field, values, cancellationToken: ct);
            return values;
        }
        return column.Type switch
        {
            ColumnType.Boolean => await ReadValues<bool>(group, field, count, ct),
            ColumnType.Int64 => await ReadValues<long>(group, field, count, ct),
            ColumnType.Decimal => await ReadValues<decimal>(group, field, count, ct),
            ColumnType.Double => await ReadValues<double>(group, field, count, ct),
            ColumnType.Date or ColumnType.Timestamp => await ReadValues<DateTime>(group, field, count, ct),
            _ => throw new PipelineDataException("Unsupported Parquet column type.")
        };
    }

    private static async Task<object?[]> ReadValues<T>(ParquetRowGroupReader group, DataField field, int count, CancellationToken ct) where T : struct
    {
        var values = new T?[count];
        await group.ReadAsync<T>(field, values, cancellationToken: ct);
        return values.Select(value => (object?)value).ToArray();
    }
}
