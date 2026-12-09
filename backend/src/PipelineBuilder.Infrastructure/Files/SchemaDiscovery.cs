using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using ExcelReader.Core.Reader;
using Parquet;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed class SchemaDiscovery(ServerPaths paths, PipelineApiClient apiClient, ResiliencePipeline postgresResilience)
{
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

    public Task<ApiSchemaDiscoveryRecord> DiscoverApi(HttpDataProvider api, IReadOnlyDictionary<string, string> secrets, CancellationToken ct) =>
        apiClient.Discover(api, secrets, ct);

    public Task<ColumnRecord[]> DiscoverPostgres(SqlDataProvider postgres, IReadOnlyDictionary<string, string> secrets, CancellationToken ct) =>
        PostgresInputReader.Discover(postgres, postgresResilience, secrets, ct);

    public Task<ColumnRecord[]> DiscoverSqlServer(SqlServerDataProvider sqlServer, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) => RelationalInputReader.Discover(RelationalProvider.From(sqlServer), secrets, paths, ct);

    public Task<ColumnRecord[]> DiscoverSqlite(SqliteDataProvider sqlite, CancellationToken ct) =>
        RelationalInputReader.Discover(RelationalProvider.From(sqlite), new Dictionary<string, string>(StringComparer.Ordinal), paths, ct);

    public Task<ColumnRecord[]> DiscoverOracle(OracleDataProvider oracle, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) => RelationalInputReader.Discover(RelationalProvider.From(oracle), secrets, paths, ct);

    public static Task<ColumnRecord[]> DiscoverMongo(MongoDataProvider mongo, IReadOnlyDictionary<string, string> secrets,
        CancellationToken ct) => MongoDatabaseProvider.Discover(mongo, secrets, ct);

    internal static CsvConfiguration Configuration(string delimiter, bool hasHeader) => new(CultureInfo.InvariantCulture)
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
