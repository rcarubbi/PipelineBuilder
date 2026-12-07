using FluentValidation;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Validation;

public sealed class DefinitionValidator : AbstractValidator<DefinitionRecord>
{
    public DefinitionValidator()
    {
        RuleFor(x => x.FormatVersion).Must(version => version is 1 or 2).WithMessage("Use a supported pipeline definition version.");
        RuleFor(x => x.Steps).NotNull().Must(s => s is { Length: >= 2 and <= 100 }).WithMessage("Use 2 to 100 steps.");
        RuleFor(x => x).Custom((definition, context) =>
        {
            if (definition.Steps is null || definition.Steps.Any(step => step is null)) return;
            if (definition.FormatVersion == 1)
            {
                if (definition.Steps.Any(step => step is ReadRecord or WriteRecord ||
                    step is LookupRecord { Provider: not null } or JoinRecord { Provider: not null }))
                    context.AddFailure("Version 1 definitions must use provider-specific step records.");
                return;
            }
            if (definition.FormatVersion != 2) return;
            if (definition.Steps.Any(step => step is CsvRecord or ParquetRecord or CsvOutputRecord or ParquetInputRecord or
                ExcelInputRecord or ExcelOutputRecord or ApiInputRecord or PostgresInputRecord ||
                step is LookupRecord { Provider: null } or JoinRecord { Provider: null }))
                context.AddFailure("Version 2 definitions must keep I/O settings on connected provider blocks.");
            var ids = definition.Steps.SelectMany(step => step switch
            {
                ReadRecord read => new[] { step.Id, read.Provider?.Id },
                WriteRecord write => new[] { step.Id, write.Provider?.Id },
                LookupRecord { Provider: not null } lookup => new[] { step.Id, lookup.Provider.Id },
                JoinRecord { Provider: not null } join => new[] { step.Id, join.Provider.Id },
                _ => new[] { step.Id }
            }).Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                context.AddFailure("Action and provider block IDs must be unique.");
        });
        RuleForEach(x => x.Steps).Custom((step, context) =>
        {
            if (step is null) { context.AddFailure("Steps cannot be null."); return; }
            if (string.IsNullOrWhiteSpace(step.Id)) context.AddFailure("Block ID is required.");
            switch (step)
            {
                case ReadRecord read:
                    if (!ValidProvider(read.Provider, "csv", "excel", "parquet", "api", "postgres", "rabbitmq") ||
                        !ValidProviderSchema(read.Provider) || read.Criteria is not null && !ValidReadCriteria(read.Criteria, 0))
                        context.AddFailure("Read needs a supported provider with a valid schema and criteria.");
                    break;
                case WriteRecord write:
                    if (!ValidProvider(write.Provider, "csv", "excel", "parquet", "api", "postgres", "rabbitmq") || !ValidProviderSettings(write.Provider))
                        context.AddFailure("Write needs a supported destination provider and valid settings.");
                    break;
                case CsvRecord csv:
                    if (csv.Path is null || csv.Delimiter is null || !ValidColumns(csv.Schema)) context.AddFailure("CSV path, delimiter and a valid schema are required.");
                    break;
                case MapRecord map:
                    if (map.Mappings is null || map.Mappings.Any(m => m is null || m.Source is null || m.Target is null) ||
                        !ValidColumns(map.Mappings?.Select(m => m?.Target!).ToArray())) context.AddFailure("Valid column mappings are required.");
                    break;
                case FilterRecord filter:
                    if (!ValidPredicate(filter.Criteria, 0)) context.AddFailure("Use a valid typed filter expression (maximum depth 12).");
                    break;
                case ValidateRowsRecord validate:
                    if (validate.Rules is not { Length: > 0 } || validate.Rules.Any(rule =>
                        rule is null || string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 100 || !ValidPredicate(rule.Criteria, 0)) ||
                        validate.Rules.Select(rule => rule.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != validate.Rules.Length ||
                        validate.OnInvalid is not ("Fail" or "Skip"))
                        context.AddFailure("Use named validation rules with valid predicates and choose Fail or Skip.");
                    break;
                case GroupAggregateRecord aggregate:
                    if (aggregate.GroupBy is null || aggregate.Aggregations is not { Length: > 0 } ||
                        aggregate.GroupBy.Any(string.IsNullOrWhiteSpace) || aggregate.GroupBy.Distinct(StringComparer.Ordinal).Count() != aggregate.GroupBy.Length ||
                        aggregate.Aggregations.Any(a => a is null || a.Target is null ||
                            a.Operation is not ("Count" or "Sum" or "Min" or "Max") ||
                            a.Operation == "Count" && a.Source is not null ||
                            a.Operation != "Count" && string.IsNullOrWhiteSpace(a.Source)) ||
                        aggregate.MaxGroups is < 1 or > 50000 ||
                        aggregate.Mode is not ("wholeRun" or "running") ||
                        !ValidColumns(aggregate.Aggregations?.Select(a => a?.Target!).ToArray()))
                        context.AddFailure("Choose valid group columns and aggregations, with a maximum of 1 to 50000 groups and a Whole run or Running mode.");
                    break;
                case LookupRecord lookup:
                    if (lookup.Provider is not null
                        ? !ValidProvider(lookup.Provider, "csv") || !ValidProviderSchema(lookup.Provider)
                        : string.IsNullOrWhiteSpace(lookup.Path) || !ValidColumns(lookup.Schema) ||
                        string.IsNullOrWhiteSpace(lookup.Key) || string.IsNullOrWhiteSpace(lookup.LookupKey) ||
                        lookup.Columns is not { Length: > 0 } || lookup.Columns.Any(mapping =>
                            mapping is null || mapping.Source is null || mapping.Target is null || !mapping.Target.Nullable) ||
                        lookup.Delimiter is null || lookup.Delimiter.Length != 1 || lookup.Delimiter is "\r" or "\n" or "\"" ||
                        lookup.OnMissing is not ("Fail" or "Keep" or "Skip"))
                        context.AddFailure("Configure a reference CSV, matching keys, nullable output columns, and Fail, Keep or Skip behavior.");
                    if (string.IsNullOrWhiteSpace(lookup.Key) || string.IsNullOrWhiteSpace(lookup.LookupKey) ||
                        lookup.Columns is not { Length: > 0 } || lookup.Columns.Any(mapping => mapping is null || mapping.Source is null || mapping.Target is null || !mapping.Target.Nullable) ||
                        lookup.OnMissing is not ("Fail" or "Keep" or "Skip"))
                        context.AddFailure("Configure lookup keys, nullable output columns, and a valid missing-row behavior.");
                    break;
                case JoinRecord join:
                    if (join.Provider is not null
                        ? !ValidProvider(join.Provider, "csv", "parquet") || !ValidProviderSchema(join.Provider)
                        : string.IsNullOrWhiteSpace(join.Path) || join.Format is not ("csv" or "parquet") || !ValidColumns(join.RightSchema) ||
                        join.Keys is not { Length: >= 1 } ||
                        join.Keys.Any(key => key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn)) ||
                        join.Columns is not { Length: > 0 } ||
                        join.Columns.Any(column => column is null || string.IsNullOrWhiteSpace(column.Source) || column.Target is null) ||
                        join.JoinType is not ("Inner" or "Left") ||
                        join.Format == "csv" && (join.Delimiter is null || join.Delimiter.Length != 1 || join.Delimiter is "\r" or "\n" or "\""))
                        context.AddFailure("Configure a CSV or Parquet right input, key pairs, output columns and an Inner or Left join.");
                    if (join.Keys is not { Length: >= 1 } || join.Keys.Any(key => key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn)) ||
                        join.Columns is not { Length: > 0 } || join.Columns.Any(column => column is null || string.IsNullOrWhiteSpace(column.Source) || column.Target is null) ||
                        join.JoinType is not ("Inner" or "Left"))
                        context.AddFailure("Configure Join keys, output columns, and a supported join type.");
                    break;
                case ParquetRecord parquet:
                    if (parquet.Path is null) context.AddFailure("Output path is required.");
                    break;
                case CsvOutputRecord csv:
                    if (csv.Path is null || csv.Delimiter is null) context.AddFailure("CSV output path and delimiter are required.");
                    break;
                case ParquetInputRecord parquet:
                    if (parquet.Path is null || !ValidColumns(parquet.Schema)) context.AddFailure("Parquet input path and a valid schema are required.");
                    break;
                case ExcelInputRecord excel:
                    if (excel.Path is null || excel.Sheet is null || !ValidColumns(excel.Schema)) context.AddFailure("Excel input path, sheet and a valid schema are required.");
                    break;
                case PostgresInputRecord postgres:
                    if (postgres.Host is null || postgres.Port is null || postgres.Database is null || postgres.Username is null ||
                        postgres.Password is null || postgres.SslMode is null || postgres.Query is null || !ValidColumns(postgres.Schema))
                        context.AddFailure("PostgreSQL connection properties, query and a valid schema are required.");
                    else if (string.IsNullOrWhiteSpace(postgres.Host) || string.IsNullOrWhiteSpace(postgres.Database) ||
                        string.IsNullOrWhiteSpace(postgres.Username) || string.IsNullOrWhiteSpace(postgres.Query) || postgres.Query.Length > 65536 ||
                        !HasVariable(postgres.Port) && (!int.TryParse(postgres.Port, out var port) || port is < 1 or > 65535) ||
                        !HasVariable(postgres.SslMode) && postgres.SslMode is not ("Disable" or "Prefer" or "Require" or "VerifyCA" or "VerifyFull") ||
                        !string.IsNullOrEmpty(postgres.Password) && !IsSecretReference(postgres.Password))
                        context.AddFailure("PostgreSQL connection values, SQL length, SSL mode, port and secret password are invalid.");
                    break;
                case ExcelOutputRecord excel:
                    if (excel.Path is null || excel.Sheet is null) context.AddFailure("Excel output path and sheet are required.");
                    break;
            }
        });
    }

    private static bool ValidReadCriteria(ReadCriteriaRecord criteria, int depth) => depth < 12 && criteria switch
    {
        RowReadCriteriaRecord row => ValidPredicate(row.Predicate, depth),
        EndOfInputReadCriteriaRecord or ManualStopReadCriteriaRecord => true,
        LogicalReadCriteriaRecord logical => logical.Children is { Length: 1 or 2 } &&
            (logical.Operator is "and" or "or" && logical.Children.Length == 2 || logical.Operator == "not" && logical.Children.Length == 1) &&
            logical.Children.All(child => ValidReadCriteria(child, depth + 1)),
        _ => false
    };

    private static bool ValidColumns(ColumnRecord[]? columns) => columns is { Length: >= 1 and <= 200 } && columns.All(c => c is not null && c.Name is not null && Enum.IsDefined(c.Type));

    private static bool ValidProvider(DataProviderRecord? provider, params string[] allowed) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.Id) && allowed.Contains(provider switch
        {
            CsvProviderRecord => "csv",
            ExcelProviderRecord => "excel",
            ParquetProviderRecord => "parquet",
            ApiProviderRecord => "api",
            PostgresProviderRecord => "postgres",
            RabbitMqProviderRecord => "rabbitmq",
            _ => ""
        }, StringComparer.Ordinal);

    private static bool ValidProviderSchema(DataProviderRecord provider) => provider switch
    {
        CsvProviderRecord csv => !string.IsNullOrWhiteSpace(csv.Path) && ValidColumns(csv.Schema) && ValidDelimiter(csv.Delimiter),
        ExcelProviderRecord excel => !string.IsNullOrWhiteSpace(excel.Path) && !string.IsNullOrWhiteSpace(excel.Sheet) && ValidColumns(excel.Schema),
        ParquetProviderRecord parquet => !string.IsNullOrWhiteSpace(parquet.Path) && ValidColumns(parquet.Schema),
        ApiProviderRecord api => !string.IsNullOrWhiteSpace(api.Url) && ValidColumns(api.Schema),
        PostgresProviderRecord postgres => !string.IsNullOrWhiteSpace(postgres.Host) && !string.IsNullOrWhiteSpace(postgres.Query) && ValidColumns(postgres.Schema),
        RabbitMqProviderRecord rabbit => !string.IsNullOrWhiteSpace(rabbit.Host) && !string.IsNullOrWhiteSpace(rabbit.Queue) &&
            ValidColumns(rabbit.Schema),
        _ => false
    };

    private static bool ValidProviderSettings(DataProviderRecord provider) => provider switch
    {
        CsvProviderRecord csv => ValidOutputPath(csv.Path) && ValidDelimiter(csv.Delimiter),
        ExcelProviderRecord excel => ValidOutputPath(excel.Path) && !string.IsNullOrWhiteSpace(excel.Sheet),
        ParquetProviderRecord parquet => ValidOutputPath(parquet.Path),
        ApiProviderRecord api => !string.IsNullOrWhiteSpace(api.Url) &&
            (api.Method is "POST" or "PUT" or "PATCH") && api.BatchSize is >= 0 and <= 1024,
        PostgresProviderRecord postgres => !string.IsNullOrWhiteSpace(postgres.Host) &&
            !string.IsNullOrWhiteSpace(postgres.Database) && !string.IsNullOrWhiteSpace(postgres.Username) &&
            !string.IsNullOrWhiteSpace(postgres.TargetSchema ?? "public") && !string.IsNullOrWhiteSpace(postgres.TargetTable) &&
            ((postgres.WriteMode ?? "Insert") is "Insert" or "Upsert") && ((postgres.Destination ?? "Direct") is "Direct" or "Staging") &&
            ((postgres.WriteMode ?? "Insert") != "Upsert" || postgres.ConflictColumns is { Length: > 0 }),
        RabbitMqProviderRecord rabbit => !string.IsNullOrWhiteSpace(rabbit.Host) && !string.IsNullOrWhiteSpace(rabbit.Exchange) &&
            !string.IsNullOrWhiteSpace(rabbit.RoutingKey) && int.TryParse(rabbit.Port, out var port) && port is >= 1 and <= 65535,
        _ => false
    };

    private static bool ValidOutputPath(string? path) => !string.IsNullOrWhiteSpace(path) &&
        !path.StartsWith("managed:", StringComparison.Ordinal);

    private static bool ValidDelimiter(string? delimiter) => delimiter is { Length: 1 } && delimiter is not ("\r" or "\n" or "\"");

    private static bool HasVariable(string? value) => value?.Contains("${", StringComparison.Ordinal) == true;

    private static bool IsSecretReference(string value) => value.StartsWith("${secret.", StringComparison.Ordinal) && value.EndsWith('}') &&
        value.Length > 10 && value[9..^1].All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private static bool ValidPredicate(PredicateRecord? predicate, int depth)
    {
        if (depth >= 12) return false;
        return predicate switch
        {
            ComparisonRecord compare => compare.Column is not null && compare.Value is not null &&
                new[] { "equal", "notEqual", "greater", "greaterOrEqual", "less", "lessOrEqual" }.Contains(compare.Operator, StringComparer.OrdinalIgnoreCase),
            NullRecord check => check.Column is not null,
            LogicalRecord logical => logical.Children is not null &&
                ((logical.Operator == "not" && logical.Children.Length == 1) || (logical.Operator is "and" or "or" && logical.Children.Length == 2)) &&
                logical.Children.All(child => ValidPredicate(child, depth + 1)),
            _ => false
        };
    }
}
