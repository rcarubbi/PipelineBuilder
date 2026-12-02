using FluentValidation;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Validation;

public sealed class DefinitionValidator : AbstractValidator<DefinitionRecord>
{
    public DefinitionValidator()
    {
        RuleFor(x => x.FormatVersion).Equal(1);
        RuleFor(x => x.Steps).NotNull().Must(s => s is { Length: >= 2 and <= 100 }).WithMessage("Use 2 to 100 steps.");
        RuleForEach(x => x.Steps).Custom((step, context) =>
        {
            if (step is null) { context.AddFailure("Steps cannot be null."); return; }
            if (string.IsNullOrWhiteSpace(step.Id)) context.AddFailure("Block ID is required.");
            switch (step)
            {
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
                        !ValidColumns(aggregate.Aggregations?.Select(a => a?.Target!).ToArray()))
                        context.AddFailure("Choose valid group columns and aggregations, with a maximum of 1 to 50000 groups.");
                    break;
                case LookupRecord lookup:
                    if (string.IsNullOrWhiteSpace(lookup.Path) || !ValidColumns(lookup.Schema) ||
                        string.IsNullOrWhiteSpace(lookup.Key) || string.IsNullOrWhiteSpace(lookup.LookupKey) ||
                        lookup.Columns is not { Length: > 0 } || lookup.Columns.Any(mapping =>
                            mapping is null || mapping.Source is null || mapping.Target is null || !mapping.Target.Nullable) ||
                        lookup.Delimiter is null || lookup.Delimiter.Length != 1 || lookup.Delimiter is "\r" or "\n" or "\"" ||
                        lookup.OnMissing is not ("Fail" or "Keep" or "Skip"))
                        context.AddFailure("Configure a reference CSV, matching keys, nullable output columns, and Fail, Keep or Skip behavior.");
                    break;
                case JoinRecord join:
                    if (string.IsNullOrWhiteSpace(join.Path) || join.Format is not ("csv" or "parquet") ||
                        !ValidColumns(join.RightSchema) || join.Keys is not { Length: >= 1 } ||
                        join.Keys.Any(key => key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn)) ||
                        join.Columns is not { Length: > 0 } ||
                        join.Columns.Any(column => column is null || string.IsNullOrWhiteSpace(column.Source) || column.Target is null) ||
                        join.JoinType is not ("Inner" or "Left") ||
                        join.Format == "csv" && (join.Delimiter is null || join.Delimiter.Length != 1 || join.Delimiter is "\r" or "\n" or "\""))
                        context.AddFailure("Configure a CSV or Parquet right input, key pairs, output columns and an Inner or Left join.");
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

    private static bool ValidColumns(ColumnRecord[]? columns) => columns is { Length: >= 1 and <= 200 } && columns.All(c => c is not null && c.Name is not null && Enum.IsDefined(c.Type));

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
