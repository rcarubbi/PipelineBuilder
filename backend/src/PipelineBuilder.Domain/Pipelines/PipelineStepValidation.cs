namespace PipelineBuilder.Domain.Pipelines;

internal sealed class PipelineStepValidationContext(PipelineDefinition definition, PipelineStep step, int index,
    Column[] input, List<PipelineIssue> issues)
{
    public PipelineDefinition Definition { get; } = definition;
    public PipelineStep Step { get; } = step;
    public int Index { get; } = index;
    public Column[] Input { get; } = input;
    public Column[] Current { get; set; } = input;
    public List<PipelineIssue> Issues { get; } = issues;
    public bool IsFirst => Index == 0;
    public bool IsLast => Index == Definition.Steps.Length - 1;

    public void AddIssue(string message) => Issues.Add(new(Step.Id, message));
    public void AddIssue(string blockId, string message) => Issues.Add(new(blockId, message));
}

internal static class PipelineStepValidationRouter
{
    private static readonly IReadOnlyDictionary<Type, Action<PipelineStepValidationContext>> Validators =
        new Dictionary<Type, Action<PipelineStepValidationContext>>
        {
            [typeof(ReadStep)] = ReadStepRules.Validate,
            [typeof(WriteStep)] = WriteStepRules.Validate,
            [typeof(MapStep)] = TransformStepRules.ValidateMap,
            [typeof(FilterStep)] = TransformStepRules.ValidateFilter,
            [typeof(ValidateRowsStep)] = TransformStepRules.ValidateRows,
            [typeof(GroupAggregateStep)] = TransformStepRules.ValidateAggregate,
            [typeof(LookupStep)] = ReferenceStepRules.ValidateLookup,
            [typeof(JoinStep)] = ReferenceStepRules.ValidateJoin
        };

    public static void Validate(PipelineStepValidationContext context)
    {
        if (Validators.TryGetValue(context.Step.GetType(), out var validate))
        {
            validate(context);
            return;
        }
        context.AddIssue("Unsupported block.");
    }
}
