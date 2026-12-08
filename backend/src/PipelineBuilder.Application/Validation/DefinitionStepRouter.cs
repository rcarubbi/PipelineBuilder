using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Validation;

internal static class DefinitionStepRouter
{
    private static readonly IReadOnlyDictionary<Type, Action<StepRecord, Action<string>>> Rules =
        new Dictionary<Type, Action<StepRecord, Action<string>>>
        {
            [typeof(ReadRecord)] = (step, report) => DefinitionStepRules.ValidateRead((ReadRecord)step, report),
            [typeof(WriteRecord)] = (step, report) => DefinitionStepRules.ValidateWrite((WriteRecord)step, report),
            [typeof(MapRecord)] = (step, report) => DefinitionStepRules.ValidateMap((MapRecord)step, report),
            [typeof(FilterRecord)] = (step, report) => DefinitionStepRules.ValidateFilter((FilterRecord)step, report),
            [typeof(ValidateRowsRecord)] = (step, report) => DefinitionStepRules.ValidateRows((ValidateRowsRecord)step, report),
            [typeof(GroupAggregateRecord)] = (step, report) => DefinitionStepRules.ValidateAggregate((GroupAggregateRecord)step, report),
            [typeof(LookupRecord)] = (step, report) => DefinitionStepRules.ValidateLookup((LookupRecord)step, report),
            [typeof(JoinRecord)] = (step, report) => DefinitionStepRules.ValidateJoin((JoinRecord)step, report)
        };

    public static void Validate(StepRecord? step, Action<string> report)
    {
        if (step is null) { report("Steps cannot be null."); return; }
        if (string.IsNullOrWhiteSpace(step.Id)) report("Block ID is required.");
        if (Rules.TryGetValue(step.GetType(), out var validate)) validate(step, report);
        else report("Unsupported step type.");
    }
}
