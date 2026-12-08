using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Validation;

internal static class DefinitionStepRules
{
    public static void Validate(StepRecord? step, Action<string> report)
    {
        if (step is null) { report("Steps cannot be null."); return; }
        if (string.IsNullOrWhiteSpace(step.Id)) report("Block ID is required.");
        switch (step)
        {
            case ReadRecord read: ValidateRead(read, report); break;
            case WriteRecord write: ValidateWrite(write, report); break;
            case MapRecord map: ValidateMap(map, report); break;
            case FilterRecord filter: ValidateFilter(filter, report); break;
            case ValidateRowsRecord rows: ValidateRows(rows, report); break;
            case GroupAggregateRecord aggregate: ValidateAggregate(aggregate, report); break;
            case LookupRecord lookup: ValidateLookup(lookup, report); break;
            case JoinRecord join: ValidateJoin(join, report); break;
            default: report("Unsupported step type."); break;
        }
    }
    private static void ValidateRead(ReadRecord read, Action<string> report)
    {
        if (!DataProviderRecordRules.ValidProvider(read.Provider) ||
            !DataProviderRecordRules.ValidSchema(read.Provider) ||
            read.Criteria is not null && !ReadCriteriaRecordRules.IsValid(read.Criteria, 0))
            report("Read needs a supported provider with a valid schema and criteria.");
    }

    private static void ValidateWrite(WriteRecord write, Action<string> report)
    {
        if (!DataProviderRecordRules.ValidProvider(write.Provider) ||
            !DataProviderRecordRules.ValidSettings(write.Provider))
            report("Write needs a supported destination provider and valid settings.");
    }

    private static void ValidateMap(MapRecord map, Action<string> report)
    {
        if (map.Mappings is null || map.Mappings.Any(mapping => mapping is null || mapping.Source is null || mapping.Target is null) ||
            !DataProviderRecordRules.ValidColumns(map.Mappings?.Select(mapping => mapping?.Target!).ToArray()))
            report("Valid column mappings are required.");
    }

    private static void ValidateFilter(FilterRecord filter, Action<string> report)
    {
        if (!PredicateRecordRules.IsValid(filter.Criteria, 0)) report("Use a valid typed filter expression (maximum depth 12).");
    }

    private static void ValidateRows(ValidateRowsRecord validate, Action<string> report)
    {
        if (validate.Rules is null || validate.Rules.Any(rule => rule is null || !PredicateRecordRules.IsValid(rule.Criteria, 0)) ||
            validate.OnInvalid is not (PipelineValues.InvalidRowFail or PipelineValues.InvalidRowSkip))
            report("Use valid rule predicates and choose Fail or Skip.");
    }

    private static void ValidateAggregate(GroupAggregateRecord aggregate, Action<string> report)
    {
        if (aggregate.Aggregations is null || aggregate.Aggregations.Any(item => item is null || item.Target is null ||
                item.Operation is not (PipelineValues.AggregateCount or PipelineValues.AggregateSum or PipelineValues.AggregateMin or PipelineValues.AggregateMax)) ||
            aggregate.Mode is not (PipelineValues.AggregateWholeRun or PipelineValues.AggregateRunning) ||
            !DataProviderRecordRules.ValidColumns(aggregate.Aggregations.Select(item => item.Target).ToArray()))
            report("Choose supported aggregations with valid output columns and a Whole run or Running mode.");
    }

    private static void ValidateLookup(LookupRecord lookup, Action<string> report)
    {
        if (!ValidReference(lookup.Provider))
            report("Configure a supported reference provider.");
        if (lookup.Columns?.Any(mapping => mapping is null || mapping.Source is null || mapping.Target is null) == true ||
            lookup.OnMissing is not (PipelineValues.LookupFail or PipelineValues.LookupKeep or PipelineValues.LookupSkip))
            report("Configure complete lookup output columns and a valid missing-row behavior.");
    }

    private static void ValidateJoin(JoinRecord join, Action<string> report)
    {
        if (!ValidReference(join.Provider))
            report("Configure a supported reference provider.");
        if (join.Keys?.Any(key => key is null) == true ||
            join.Columns?.Any(column => column is null || column.Target is null) == true ||
            join.JoinType is not (PipelineValues.JoinInner or PipelineValues.JoinLeft))
            report("Configure complete Join keys, output columns, and a supported join type.");
    }

    private static bool ValidReference(DataProviderRecord? provider) => provider is not null &&
        DataProviderRecordRules.ValidReferenceProvider(provider) && DataProviderRecordRules.ValidSchema(provider);
}
