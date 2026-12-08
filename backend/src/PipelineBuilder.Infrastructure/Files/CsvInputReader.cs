using System.Globalization;
using System.Text;
using CsvHelper;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class CsvInputReader
{
    public static async IAsyncEnumerable<Dictionary<string, object?>> Read(CsvDataProvider input, string path,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(path, new UTF8Encoding(false, true));
        using var csv = new CsvReader(reader, SchemaDiscovery.Configuration(input.Delimiter, input.HasHeader));
        if (input.HasHeader)
        {
            if (!await csv.ReadAsync()) throw new PipelineDataException("CSV header is missing.", input.Id);
            csv.ReadHeader();
            InputColumns.ValidateNames(csv.HeaderRecord!, input.Schema, input.Id);
        }
        long rowNumber = 0;
        while (await csv.ReadAsync())
        {
            ct.ThrowIfCancellationRequested();
            rowNumber++;
            if (csv.Parser.Count != input.Schema.Length) throw new PipelineDataException($"CSV record {rowNumber} has an unexpected number of fields.", input.Id);
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < input.Schema.Length; i++)
            {
                var column = input.Schema[i];
                row[column.Name] = RowConversion.Convert(input.HasHeader ? csv.GetField(column.Name) : csv.GetField(i), column, null, rowNumber, input.Id);
            }
            yield return row;
        }
    }
}

internal static class InputColumns
{
    public static void ValidateNames(string[] names, Column[] schema, string id)
    {
        if (names.Length != schema.Length || names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
            !schema.All(column => names.Contains(column.Name, StringComparer.Ordinal)))
            throw new PipelineDataException("Input columns do not match the confirmed schema.", id);
    }
}
