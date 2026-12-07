using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Validation;

internal static class DataProviderRecordRules
{
    private static readonly IReadOnlyDictionary<Type, Func<DataProviderRecord, bool>> SchemaRules =
        new Dictionary<Type, Func<DataProviderRecord, bool>>
        {
            [typeof(CsvProviderRecord)] = provider =>
            {
                var csv = (CsvProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(csv.Path) && ValidColumns(csv.Schema) && ValidDelimiter(csv.Delimiter);
            },
            [typeof(ExcelProviderRecord)] = provider =>
            {
                var excel = (ExcelProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(excel.Path) && !string.IsNullOrWhiteSpace(excel.Sheet) && ValidColumns(excel.Schema);
            },
            [typeof(ParquetProviderRecord)] = provider =>
            {
                var parquet = (ParquetProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(parquet.Path) && ValidColumns(parquet.Schema);
            },
            [typeof(ApiProviderRecord)] = provider =>
            {
                var http = (ApiProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(http.Url) && ValidColumns(http.Schema);
            },
            [typeof(PostgresProviderRecord)] = provider =>
            {
                var sql = (PostgresProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(sql.Host) && !string.IsNullOrWhiteSpace(sql.Query) && ValidColumns(sql.Schema);
            },
            [typeof(RabbitMqProviderRecord)] = provider =>
            {
                var message = (RabbitMqProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(message.Host) && !string.IsNullOrWhiteSpace(message.Queue) && ValidColumns(message.Schema);
            }
        };

    private static readonly IReadOnlyDictionary<Type, Func<DataProviderRecord, bool>> SettingsRules =
        new Dictionary<Type, Func<DataProviderRecord, bool>>
        {
            [typeof(CsvProviderRecord)] = provider =>
            {
                var csv = (CsvProviderRecord)provider;
                return ValidOutputPath(csv.Path) && ValidDelimiter(csv.Delimiter);
            },
            [typeof(ExcelProviderRecord)] = provider =>
            {
                var excel = (ExcelProviderRecord)provider;
                return ValidOutputPath(excel.Path) && !string.IsNullOrWhiteSpace(excel.Sheet);
            },
            [typeof(ParquetProviderRecord)] = provider => ValidOutputPath(((ParquetProviderRecord)provider).Path),
            [typeof(ApiProviderRecord)] = provider =>
            {
                var http = (ApiProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(http.Url) &&
                    (http.Method is ProviderSettings.HttpPost or ProviderSettings.HttpPut or ProviderSettings.HttpPatch) &&
                    http.BatchSize is >= 0 and <= 1024;
            },
            [typeof(PostgresProviderRecord)] = provider =>
            {
                var sql = (PostgresProviderRecord)provider;
                var writeMode = sql.WriteMode ?? ProviderSettings.SqlWriteInsert;
                return !string.IsNullOrWhiteSpace(sql.Host) && !string.IsNullOrWhiteSpace(sql.Database) &&
                    !string.IsNullOrWhiteSpace(sql.Username) &&
                    !string.IsNullOrWhiteSpace(sql.TargetSchema ?? ProviderSettings.SqlDefaultSchema) &&
                    !string.IsNullOrWhiteSpace(sql.TargetTable) &&
                    (writeMode is ProviderSettings.SqlWriteInsert or ProviderSettings.SqlWriteUpsert) &&
                    ((sql.Destination ?? ProviderSettings.SqlDestinationDirect) is ProviderSettings.SqlDestinationDirect or ProviderSettings.SqlDestinationStaging) &&
                    (writeMode != ProviderSettings.SqlWriteUpsert || sql.ConflictColumns is { Length: > 0 });
            },
            [typeof(RabbitMqProviderRecord)] = provider =>
            {
                var message = (RabbitMqProviderRecord)provider;
                return !string.IsNullOrWhiteSpace(message.Host) && !string.IsNullOrWhiteSpace(message.Exchange) &&
                    !string.IsNullOrWhiteSpace(message.RoutingKey) && ValidPort(message.Port);
            }
        };

    public static bool ValidProvider(DataProviderRecord? provider, params string[] allowed) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.Id) && allowed.Contains(provider.Kind, StringComparer.Ordinal);

    public static bool ValidSchema(DataProviderRecord provider) =>
        SchemaRules.TryGetValue(provider.GetType(), out var validate) && validate(provider);

    public static bool ValidSettings(DataProviderRecord provider) =>
        SettingsRules.TryGetValue(provider.GetType(), out var validate) && validate(provider);

    public static bool ValidColumns(ColumnRecord[]? columns) =>
        columns is { Length: >= 1 and <= 200 } && columns.All(column => column is not null && column.Name is not null && Enum.IsDefined(column.Type));

    public static bool ValidOutputPath(string? path) => !string.IsNullOrWhiteSpace(path) &&
        !path.StartsWith(PipelineValues.ManagedFilePrefix, StringComparison.Ordinal);

    public static bool ValidDelimiter(string? delimiter) => delimiter is { Length: 1 } && delimiter is not ("\r" or "\n" or "\"");
    public static bool HasVariable(string? value) => value?.Contains("${", StringComparison.Ordinal) == true;
    public static bool IsSecretReference(string? value) => value is not null &&
        value.StartsWith(PipelineValues.SecretReferencePrefix, StringComparison.Ordinal) && value.EndsWith('}') && value.Length > 10 &&
        value[9..^1].All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    public static bool ValidPort(string port) => int.TryParse(port, out var value) && value is >= 1 and <= 65535;
    public static bool ValidSslMode(string mode) => mode is ProviderSettings.SslDisable or ProviderSettings.SslPrefer or
        ProviderSettings.SslRequire or ProviderSettings.SslVerifyCA or ProviderSettings.SslVerifyFull;
}

internal static class PredicateRecordRules
{
    private static readonly IReadOnlyDictionary<Type, Func<PredicateRecord, int, bool>> Rules =
        new Dictionary<Type, Func<PredicateRecord, int, bool>>
        {
            [typeof(ComparisonRecord)] = (predicate, _) =>
            {
                var comparison = (ComparisonRecord)predicate;
                return comparison.Column is not null && comparison.Value is not null &&
                    new[] { PredicateOperators.Equal, PredicateOperators.NotEqual, PredicateOperators.Greater,
                        PredicateOperators.GreaterOrEqual, PredicateOperators.Less, PredicateOperators.LessOrEqual }
                    .Contains(comparison.Operator, StringComparer.OrdinalIgnoreCase);
            },
            [typeof(NullRecord)] = (predicate, _) => ((NullRecord)predicate).Column is not null,
            [typeof(LogicalRecord)] = (predicate, depth) =>
            {
                var logical = (LogicalRecord)predicate;
                if (logical.Children is null) return false;
                var correctShape = logical.Operator == PredicateOperators.Not && logical.Children.Length == 1 ||
                    logical.Operator is PredicateOperators.And or PredicateOperators.Or && logical.Children.Length == 2;
                return logical.Children is not null && correctShape && logical.Children.All(child => IsValid(child, depth + 1));
            }
        };

    public static bool IsValid(PredicateRecord? predicate, int depth) =>
        depth < 12 && predicate is not null && Rules.TryGetValue(predicate.GetType(), out var validate) && validate(predicate, depth);
}

internal static class ReadCriteriaRecordRules
{
    private static readonly IReadOnlyDictionary<Type, Func<ReadCriteriaRecord, int, bool>> Rules =
        new Dictionary<Type, Func<ReadCriteriaRecord, int, bool>>
        {
            [typeof(RowReadCriteriaRecord)] = (criteria, depth) => PredicateRecordRules.IsValid(((RowReadCriteriaRecord)criteria).Predicate, depth),
            [typeof(EndOfInputReadCriteriaRecord)] = (_, _) => true,
            [typeof(ManualStopReadCriteriaRecord)] = (_, _) => true,
            [typeof(LogicalReadCriteriaRecord)] = (criteria, depth) =>
            {
                var logical = (LogicalReadCriteriaRecord)criteria;
                if (logical.Children is null) return false;
                return logical.Children is { Length: 1 or 2 } &&
                    (logical.Operator is PredicateOperators.And or PredicateOperators.Or && logical.Children.Length == 2 ||
                     logical.Operator == PredicateOperators.Not && logical.Children.Length == 1) &&
                    logical.Children.All(child => IsValid(child, depth + 1));
            }
        };

    public static bool IsValid(ReadCriteriaRecord? criteria, int depth) =>
        depth < 12 && criteria is not null && Rules.TryGetValue(criteria.GetType(), out var validate) && validate(criteria, depth);
}
