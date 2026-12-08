using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Validation;

internal static class DefinitionStepRules
{
    public static void ValidateRead(ReadRecord read, Action<string> report)
    {
        if (!DataProviderRecordRules.ValidProvider(read.Provider) ||
            !DataProviderRecordRules.ValidSchema(read.Provider) ||
            read.Criteria is not null && !ReadCriteriaRecordRules.IsValid(read.Criteria, 0))
            report("Read needs a supported provider with a valid schema and criteria.");
    }

    public static void ValidateWrite(WriteRecord write, Action<string> report)
    {
        if (!DataProviderRecordRules.ValidProvider(write.Provider) ||
            !DataProviderRecordRules.ValidSettings(write.Provider))
            report("Write needs a supported destination provider and valid settings.");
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
        if (!ValidReference(lookup.Provider))
            report("Configure a supported reference provider.");
        if (string.IsNullOrWhiteSpace(lookup.Key) || string.IsNullOrWhiteSpace(lookup.LookupKey) ||
            lookup.Columns is not { Length: > 0 } || lookup.Columns.Any(mapping =>
                mapping is null || mapping.Source is null || mapping.Target is null || !mapping.Target.Nullable) ||
            lookup.OnMissing is not (PipelineValues.LookupFail or PipelineValues.LookupKeep or PipelineValues.LookupSkip))
            report("Configure lookup keys, nullable output columns, and a valid missing-row behavior.");
    }

    public static void ValidateJoin(JoinRecord join, Action<string> report)
    {
        if (!ValidReference(join.Provider))
            report("Configure a supported reference provider.");
        if (join.Keys is not { Length: >= 1 } || join.Keys.Any(key =>
                key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn)) ||
            join.Columns is not { Length: > 0 } || join.Columns.Any(column =>
                column is null || string.IsNullOrWhiteSpace(column.Source) || column.Target is null) ||
            join.JoinType is not (PipelineValues.JoinInner or PipelineValues.JoinLeft))
            report("Configure Join keys, output columns, and a supported join type.");
    }

    private static bool ValidReference(DataProviderRecord? provider) => provider is not null &&
        DataProviderRecordRules.ValidReferenceProvider(provider) && DataProviderRecordRules.ValidSchema(provider);
}
