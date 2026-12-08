namespace PipelineBuilder.Domain.Pipelines;

internal static class ReadStepRules
{
    public static void Validate(PipelineStepValidationContext context)
    {
        var read = (ReadStep)context.Step;
        var provider = read.Provider;
        if (!context.IsFirst) context.AddIssue("Read must be first and unique.");
        if (read.EffectiveCriteria.IncludesManualStop && !provider.SupportsManualStop)
            context.AddIssue("Manual stop is valid only for message providers.");
        if (!provider.SupportsRead) context.AddIssue(provider.Id, "Choose a supported read provider.");
        PipelineProviderValidation.ValidateSource(provider, context.Issues);
        if (provider.RequiresBatchedAcknowledgment && read.BatchSize == 0)
            context.AddIssue(provider.Id, "Message acknowledgment after downstream commit requires nonzero Read batching.");
        read.EffectiveCriteria.Validate(PipelineProviderValidation.GetSchema(provider), context.Issues, read.Id, 0);
        if (read.MaxRecords is <= 0) context.AddIssue("Read record limit must be greater than zero.");
        if (read.BatchSize is < 0 or > 100000) context.AddIssue("Read batch size must be between 0 and 100000.");
        if (read.BatchSize == 0 && read.MaxBatchIntervalMilliseconds != 1000)
            context.AddIssue("Configure a nonzero batch size to enable timed batch commits.");
        if (read.MaxBatchIntervalMilliseconds is < 1 or > 3600000)
            context.AddIssue("Read maximum batch interval must be between 1 and 3600000 milliseconds.");
        var maximumWriteBatchSize = context.Definition.Steps.OfType<WriteStep>()
            .Select(write => write.Provider.MaximumWriteBatchSize).FirstOrDefault(limit => limit.HasValue);
        if (maximumWriteBatchSize is { } limit && read.BatchSize > limit)
            context.AddIssue($"Read batch size cannot exceed {limit} for the configured output.");
        context.Current = PipelineProviderValidation.GetSchema(provider);
        if (context.Current.Length == 0) context.AddIssue(provider.Id, "Read provider needs a schema.");
    }
}

internal static class WriteStepRules
{
    public static void Validate(PipelineStepValidationContext context)
    {
        var write = (WriteStep)context.Step;
        var provider = write.Provider;
        if (!context.IsLast) context.AddIssue("Write must be last and unique.");
        if (!provider.SupportsWrite) context.AddIssue(provider.Id, "Choose a supported write provider.");
        PipelineProviderValidation.ValidateDestination(provider, context.Current, context.Issues);
    }
}

internal static class TransformStepRules
{
    public static void ValidateMap(PipelineStepValidationContext context)
    {
        var map = (MapStep)context.Step;
        foreach (var mapping in map.Mappings.Where(mapping => !context.Current.Any(column => column.Name == mapping.Source)))
            context.AddIssue($"Unknown source column '{mapping.Source}'.");
        context.Current = map.Mappings.Select(mapping => mapping.Target).ToArray();
    }

    public static void ValidateFilter(PipelineStepValidationContext context) =>
        ((FilterStep)context.Step).Criteria.Validate(context.Current, context.Issues, context.Step.Id, 0);

    public static void ValidateRows(PipelineStepValidationContext context)
    {
        var validate = (ValidateRowsStep)context.Step;
        if (validate.Rules is not { Length: > 0 }) context.AddIssue("Add at least one validation rule.");
        var ruleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in validate.Rules ?? [])
        {
            if (string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 100 || !ruleNames.Add(rule.Name))
                context.AddIssue("Validation rule names must be present, unique and at most 100 characters.");
            rule.Criteria.Validate(context.Current, context.Issues, validate.Id, 0);
        }
        if (!Enum.IsDefined(validate.OnInvalid)) context.AddIssue("Choose Fail or Skip for invalid rows.");
    }

    public static void ValidateAggregate(PipelineStepValidationContext context)
    {
        var aggregate = (GroupAggregateStep)context.Step;
        var groupNames = ValidateGroupNames(aggregate, context);
        ValidateAggregateInputs(aggregate, context);
        ValidateAggregations(aggregate, groupNames, context);
        var current = context.Current;
        context.Current = [
            ..(aggregate.GroupBy ?? []).Where(name => current.Any(column => column.Name == name)).Select(name => current.First(column => column.Name == name)),
            ..(aggregate.Aggregations ?? []).Where(item => item is not null).Select(item => item.Target)
        ];
    }

    private static HashSet<string> ValidateGroupNames(GroupAggregateStep aggregate, PipelineStepValidationContext context)
    {
        if (aggregate.GroupBy is null || aggregate.Aggregations is not { Length: > 0 } || aggregate.MaxGroups is < 1 or > 50000)
            context.AddIssue("Add aggregations and set the group limit between 1 and 50000.");
        if (!Enum.IsDefined(aggregate.Mode)) context.AddIssue("Choose Whole run or Running aggregation.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in aggregate.GroupBy ?? [])
        {
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name)) context.AddIssue("Group columns must be present and unique.");
            if (!context.Current.Any(column => column.Name == name)) context.AddIssue($"Unknown group column '{name}'.");
        }
        return names;
    }

    private static void ValidateAggregateInputs(GroupAggregateStep aggregate, PipelineStepValidationContext context)
    {
        var read = context.Definition.Steps.FirstOrDefault() as ReadStep;
        if (aggregate.Mode == AggregateMode.WholeRun)
        {
            if (read?.EffectiveCriteria.IsContinuous == true)
                context.AddIssue("Whole-run aggregation cannot finish on a manual-stop-only read; choose Running aggregation.");
            if (read?.Provider.RequiresOnReceiptForWholeRun == true)
                context.AddIssue("Whole-run aggregation on a message source requires On receipt acknowledgments.");
        }
        if (read?.Provider.RequiresHardRecordLimitForGrouping == true)
        {
            if (read.MaxRecords is null) context.AddIssue("Message-source grouping requires a hard source record limit.");
            if (read.EffectiveCriteria.IsContinuous) context.AddIssue("Message-source grouping cannot use a manual-stop-only read.");
        }
        if (aggregate.Mode != AggregateMode.Running) return;
        if (read is not { BatchSize: > 0 }) context.AddIssue("Running aggregation requires inherited Read batching.");
        if (context.Index != context.Definition.Steps.Length - 2)
            context.AddIssue("Running aggregation must feed Write directly.");
        if (context.Definition.Steps[^1] is WriteStep write && !write.Provider.SupportsRunningAggregationOutput)
            context.AddIssue("The selected output provider does not support running aggregation.");
    }

    private static void ValidateAggregations(GroupAggregateStep aggregate, HashSet<string> groupNames,
        PipelineStepValidationContext context)
    {
        var outputNames = new HashSet<string>(groupNames, StringComparer.Ordinal);
        foreach (var item in aggregate.Aggregations ?? [])
        {
            if (item is null || !Enum.IsDefined(item.Operation)) { context.AddIssue("Choose a supported aggregate operation."); continue; }
            if (item.Operation == AggregateOperation.Count)
            {
                if (item.Source is not null || item.Target.Type != ColumnType.Int64 || item.Target.Nullable)
                    context.AddIssue("Count counts rows and must produce a non-null Int64 column.");
            }
            else ValidateSourceAggregation(item, context);
            if (!outputNames.Add(item.Target.Name)) context.AddIssue($"Duplicate aggregate output column '{item.Target.Name}'.");
        }
    }

    private static void ValidateSourceAggregation(AggregateColumn item, PipelineStepValidationContext context)
    {
        var source = context.Current.FirstOrDefault(column => column.Name == item.Source);
        if (source is null) context.AddIssue($"Unknown aggregate source column '{item.Source}'.");
        else if (item.Operation == AggregateOperation.Sum && source.Type is not (ColumnType.Int64 or ColumnType.Decimal or ColumnType.Double))
            context.AddIssue("Sum requires an Int64, Decimal or Double source.");
        else if (item.Operation is AggregateOperation.Min or AggregateOperation.Max && source.Type is ColumnType.Boolean)
            context.AddIssue("Min and Max do not support Boolean columns.");
        else if (source.Type != item.Target.Type) context.AddIssue("Aggregate output type must match its source column.");
        if (source is not null && item.Target.Nullable != source.Nullable)
            context.AddIssue("Aggregate output nullability must match its source column.");
    }
}
