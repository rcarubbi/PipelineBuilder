using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Validation;

internal static class DataProviderRecordRules
{
    public static bool ValidProvider(DataProviderRecord? provider) => provider is not null &&
        !string.IsNullOrWhiteSpace(provider.Id) && DataProviderModules.Find(provider) is not null;

    public static bool ValidReferenceProvider(DataProviderRecord? provider) => ValidProvider(provider) &&
        DataProviderModules.Find(provider)!.CanBeReference;

    public static bool ValidSchema(DataProviderRecord provider) => DataProviderModules.Find(provider)?.IsValidSource(provider) == true;

    public static bool ValidSettings(DataProviderRecord provider) => DataProviderModules.Find(provider)?.IsValidDestination(provider) == true;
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
