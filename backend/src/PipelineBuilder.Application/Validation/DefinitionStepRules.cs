using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Validation;

internal static class DefinitionStepRules
{
    public static void ValidateRead(ReadRecord read, Action<string> report)
    {
        if (!DataProviderRecordRules.ValidProvider(read.Provider, ProviderTypes.Csv, ProviderTypes.Excel, ProviderTypes.Parquet,
                ProviderTypes.Http, ProviderTypes.Sql, ProviderTypes.Message) ||
            !DataProviderRecordRules.ValidSchema(read.Provider) ||
            read.Criteria is not null && !ReadCriteriaRecordRules.IsValid(read.Criteria, 0))
            report("Read needs a supported provider with a valid schema and criteria.");
    }

    public static void ValidateWrite(WriteRecord write, Action<string> report)
    {
        if (!DataProviderRecordRules.ValidProvider(write.Provider, ProviderTypes.Csv, ProviderTypes.Excel, ProviderTypes.Parquet,
                ProviderTypes.Http, ProviderTypes.Sql, ProviderTypes.Message) ||
            !DataProviderRecordRules.ValidSettings(write.Provider))
            report("Write needs a supported destination provider and valid settings.");
    }

    public static void ValidateCsv(CsvRecord csv, Action<string> report)
    {
        if (csv.Path is null || csv.Delimiter is null || !DataProviderRecordRules.ValidColumns(csv.Schema))
            report("CSV path, delimiter and a valid schema are required.");
    }

    public static void ValidateMap(MapRecord map, Action<string> report)
    {
        if (map.Mappings is null || map.Mappings.Any(mapping => mapping is null || mapping.Source is null || mapping.Target is null) ||
            !DataProviderRecordRules.ValidColumns(map.Mappings?.Select(mapping => mapping?.Target!).ToArray()))
            report("Valid column mappings are required.");
    }

    public static void ValidateFilter(FilterRecord filter, Action<string> report)
    {
        if (!PredicateRecordRules.IsValid(filter.Criteria, 0)) report("Use a valid typed filter expression (maximum depth 12).");
    }

    public static void ValidateRows(ValidateRowsRecord validate, Action<string> report)
    {
        if (validate.Rules is not { Length: > 0 } || validate.Rules.Any(rule =>
                rule is null || string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 100 ||
                !PredicateRecordRules.IsValid(rule.Criteria, 0)) ||
            validate.Rules.Select(rule => rule.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != validate.Rules.Length ||
            validate.OnInvalid is not (PipelineValues.InvalidRowFail or PipelineValues.InvalidRowSkip))
            report("Use named validation rules with valid predicates and choose Fail or Skip.");
    }

    public static void ValidateAggregate(GroupAggregateRecord aggregate, Action<string> report)
    {
        if (aggregate.GroupBy is null || aggregate.Aggregations is not { Length: > 0 } ||
            aggregate.GroupBy.Any(string.IsNullOrWhiteSpace) ||
            aggregate.GroupBy.Distinct(StringComparer.Ordinal).Count() != aggregate.GroupBy.Length ||
            aggregate.Aggregations.Any(item => item is null || item.Target is null ||
                item.Operation is not (PipelineValues.AggregateCount or PipelineValues.AggregateSum or PipelineValues.AggregateMin or PipelineValues.AggregateMax) ||
                item.Operation == PipelineValues.AggregateCount && item.Source is not null ||
                item.Operation != PipelineValues.AggregateCount && string.IsNullOrWhiteSpace(item.Source)) ||
            aggregate.MaxGroups is < 1 or > 50000 || aggregate.Mode is not (PipelineValues.AggregateWholeRun or PipelineValues.AggregateRunning) ||
            !DataProviderRecordRules.ValidColumns(aggregate.Aggregations?.Select(item => item?.Target!).ToArray()))
            report("Choose valid group columns and aggregations, with a maximum of 1 to 50000 groups and a Whole run or Running mode.");
    }

    public static void ValidateLookup(LookupRecord lookup, Action<string> report)
    {
        if (lookup.Provider is not null
                ? !ValidReference(lookup.Provider)
                : string.IsNullOrWhiteSpace(lookup.Path) || !DataProviderRecordRules.ValidColumns(lookup.Schema) ||
                  string.IsNullOrWhiteSpace(lookup.Key) || string.IsNullOrWhiteSpace(lookup.LookupKey) ||
                  lookup.Columns is not { Length: > 0 } || lookup.Columns.Any(mapping =>
                      mapping is null || mapping.Source is null || mapping.Target is null || !mapping.Target.Nullable) ||
                  lookup.Delimiter is null || !DataProviderRecordRules.ValidDelimiter(lookup.Delimiter) ||
                  lookup.OnMissing is not (PipelineValues.LookupFail or PipelineValues.LookupKeep or PipelineValues.LookupSkip))
            report("Configure a supported reference provider, matching keys, nullable output columns, and Fail, Keep or Skip behavior.");
        if (string.IsNullOrWhiteSpace(lookup.Key) || string.IsNullOrWhiteSpace(lookup.LookupKey) ||
            lookup.Columns is not { Length: > 0 } || lookup.Columns.Any(mapping =>
                mapping is null || mapping.Source is null || mapping.Target is null || !mapping.Target.Nullable) ||
            lookup.OnMissing is not (PipelineValues.LookupFail or PipelineValues.LookupKeep or PipelineValues.LookupSkip))
            report("Configure lookup keys, nullable output columns, and a valid missing-row behavior.");
    }

    public static void ValidateJoin(JoinRecord join, Action<string> report)
    {
        if (join.Provider is not null
                ? !ValidReference(join.Provider)
                : string.IsNullOrWhiteSpace(join.Path) || join.Format is not (ProviderSettings.CsvFormat or ProviderSettings.ParquetFormat) ||
                  !DataProviderRecordRules.ValidColumns(join.RightSchema) || join.Keys is not { Length: >= 1 } ||
                  join.Keys.Any(key => key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn)) ||
                  join.Columns is not { Length: > 0 } || join.Columns.Any(column =>
                      column is null || string.IsNullOrWhiteSpace(column.Source) || column.Target is null) ||
                  join.JoinType is not (PipelineValues.JoinInner or PipelineValues.JoinLeft) ||
                  join.Format == ProviderSettings.CsvFormat &&
                  (join.Delimiter is null || !DataProviderRecordRules.ValidDelimiter(join.Delimiter)))
            report("Configure a supported reference provider, key pairs, output columns and an Inner or Left join.");
        if (join.Keys is not { Length: >= 1 } || join.Keys.Any(key =>
                key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn)) ||
            join.Columns is not { Length: > 0 } || join.Columns.Any(column =>
                column is null || string.IsNullOrWhiteSpace(column.Source) || column.Target is null) ||
            join.JoinType is not (PipelineValues.JoinInner or PipelineValues.JoinLeft))
            report("Configure Join keys, output columns, and a supported join type.");
    }

    private static bool ValidReference(DataProviderRecord provider) =>
        DataProviderRecordRules.ValidProvider(provider, ProviderTypes.Csv, ProviderTypes.Excel, ProviderTypes.Parquet,
            ProviderTypes.Http, ProviderTypes.Sql) && DataProviderRecordRules.ValidSchema(provider);

    public static void ValidateParquet(ParquetRecord parquet, Action<string> report)
    {
        if (parquet.Path is null) report("Output path is required.");
    }

    public static void ValidateCsvOutput(CsvOutputRecord csv, Action<string> report)
    {
        if (csv.Path is null || csv.Delimiter is null) report("CSV output path and delimiter are required.");
    }

    public static void ValidateParquetInput(ParquetInputRecord parquet, Action<string> report)
    {
        if (parquet.Path is null || !DataProviderRecordRules.ValidColumns(parquet.Schema))
            report("Parquet input path and a valid schema are required.");
    }

    public static void ValidateExcelInput(ExcelInputRecord excel, Action<string> report)
    {
        if (excel.Path is null || excel.Sheet is null || !DataProviderRecordRules.ValidColumns(excel.Schema))
            report("Excel input path, sheet and a valid schema are required.");
    }

    public static void ValidateHttpInput(ApiInputRecord http, Action<string> report)
    {
        if (http.Url is null || !DataProviderRecordRules.ValidColumns(http.Schema))
        {
            report("HTTP input URL and a valid schema are required.");
            return;
        }
        if (!DataProviderRecordRules.HasVariable(http.Url) &&
            (!Uri.TryCreate(http.Url, UriKind.Absolute, out var uri) || uri.Scheme is not (ProviderSettings.HttpScheme or ProviderSettings.HttpsScheme)))
            report("HTTP input URL must be an absolute HTTP or HTTPS URL.");
        if (http.Url.Length > 4096 || (http.DataPath?.Length ?? 0) > 512 || (http.NextPath?.Length ?? 0) > 512 ||
            (http.Body?.Length ?? 0) > 1_048_576 || http.Headers?.Count > 50)
            report("HTTP input paths, body or headers exceed their limits.");
    }

    public static void ValidateSqlInput(PostgresInputRecord sql, Action<string> report)
    {
        if (sql.Host is null || sql.Port is null || sql.Database is null || sql.Username is null ||
            sql.Password is null || sql.SslMode is null || sql.Query is null || !DataProviderRecordRules.ValidColumns(sql.Schema))
        {
            report("SQL connection properties, query and a valid schema are required.");
            return;
        }
        if (string.IsNullOrWhiteSpace(sql.Host) || string.IsNullOrWhiteSpace(sql.Database) ||
            string.IsNullOrWhiteSpace(sql.Username) || string.IsNullOrWhiteSpace(sql.Query) || sql.Query.Length > 65536 ||
            !DataProviderRecordRules.HasVariable(sql.Port) && !DataProviderRecordRules.ValidPort(sql.Port) ||
            !DataProviderRecordRules.HasVariable(sql.SslMode) && !DataProviderRecordRules.ValidSslMode(sql.SslMode) ||
            !string.IsNullOrEmpty(sql.Password) && !DataProviderRecordRules.IsSecretReference(sql.Password))
            report("SQL connection values, query length, SSL mode, port and secret password are invalid.");
    }

    public static void ValidateExcelOutput(ExcelOutputRecord excel, Action<string> report)
    {
        if (excel.Path is null || excel.Sheet is null) report("Excel output path and sheet are required.");
    }
}
