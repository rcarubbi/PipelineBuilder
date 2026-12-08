using System.Globalization;
using ExcelReader.Core.Reader;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class ExcelInputReader
{
    public static async IAsyncEnumerable<Dictionary<string, object?>> Read(ExcelDataProvider input, string path,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var schema = input.Schema ?? [];
        await using var workbook = await Excel.OpenAsync(path, ct: ct);
        if (!workbook.TryGetSheet(input.Sheet, out var sheet)) throw new PipelineDataException("Excel sheet not found.", input.Id);
        using var reader = new SheetDataReader(sheet, new SheetDataReaderOptions { HeaderRow = input.HasHeader ? 1 : 0 });
        var indexes = Enumerable.Range(0, schema.Length).ToArray();
        if (input.HasHeader)
        {
            var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            InputColumns.ValidateNames(names, schema, input.Id);
            indexes = schema.Select(column => Array.IndexOf(names, column.Name)).ToArray();
        }
        long rowNumber = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            rowNumber++;
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < schema.Length; i++)
            {
                var column = schema[i];
                var value = indexes[i] < reader.FieldCount ? reader.GetValue(indexes[i]) : null;
                string? text = value is null or DBNull ? null : ValueConversion.Format(value);
                if (value is DateTime date)
                {
                    text = column.Type == ColumnType.Date ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : DateTime.SpecifyKind(date, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
                }
                row[column.Name] = RowConversion.Convert(text, column, null, rowNumber, input.Id);
            }
            yield return row;
        }
    }
}
