namespace PipelineBuilder.Domain.Pipelines;

internal static class ReferenceStepRules
{
    public static void ValidateLookup(PipelineStepValidationContext context)
    {
        var lookup = (LookupStep)context.Step;
        var provider = lookup.Reference.Provider;
        ValidateReferenceProvider(provider, context, "Lookup");
        var referenceSchema = lookup.Reference.Schema;
        var providerBlockId = provider.Id;
        if (!Enum.IsDefined(lookup.OnMissing)) context.AddIssue(lookup.Id, "Choose Fail, Keep or Skip for lookup misses.");
        if (referenceSchema is not { Length: >= 1 and <= 200 } ||
            referenceSchema.Any(column => column is null || string.IsNullOrWhiteSpace(column.Name)) ||
            referenceSchema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != referenceSchema.Length)
            context.AddIssue(providerBlockId, "Lookup reference schema needs 1 to 200 uniquely named columns.");
        foreach (var column in referenceSchema)
        {
            if (!Enum.IsDefined(column.Type)) context.AddIssue(lookup.Id, $"Unknown lookup column type for '{column.Name}'.");
            if (column.Type == ColumnType.Decimal &&
                (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision))
                context.AddIssue(lookup.Id, $"Invalid decimal precision or scale for lookup column '{column.Name}'.");
        }
        var inputKey = context.Current.FirstOrDefault(column => column.Name == lookup.Key);
        var referenceKey = referenceSchema.FirstOrDefault(column => column.Name == lookup.LookupKey);
        if (inputKey is null) context.AddIssue(lookup.Id, $"Unknown lookup key column '{lookup.Key}'.");
        if (referenceKey is null) context.AddIssue(lookup.Id, $"Unknown reference key column '{lookup.LookupKey}'.");
        else if (inputKey is not null && inputKey.Type != referenceKey.Type)
            context.AddIssue(lookup.Id, "Lookup key columns must have the same type.");
        var outputNames = new HashSet<string>(context.Current.Select(column => column.Name), StringComparer.Ordinal);
        foreach (var mapping in lookup.Columns ?? [])
        {
            var source = referenceSchema.FirstOrDefault(column => column.Name == mapping?.Source);
            if (mapping is null || source is null) context.AddIssue(lookup.Id, $"Unknown lookup source column '{mapping?.Source}'.");
            if (mapping is not null && source is not null && source.Type != mapping.Target.Type)
                context.AddIssue(lookup.Id, "Lookup output type must match its reference column.");
            if (mapping is not null && (!mapping.Target.Nullable || !outputNames.Add(mapping.Target.Name)))
                context.AddIssue(lookup.Id, "Lookup outputs must be nullable and have new, unique names.");
        }
        if (lookup.Columns is not { Length: > 0 }) context.AddIssue(lookup.Id, "Select at least one lookup output column.");
        context.Current = [..context.Current, ..(lookup.Columns ?? []).Where(mapping => mapping is not null).Select(mapping => mapping.Target)];
    }

    public static void ValidateJoin(PipelineStepValidationContext context)
    {
        var join = (JoinStep)context.Step;
        var provider = join.Reference.Provider;
        ValidateReferenceProvider(provider, context, "Join");
        var rightSchema = join.Reference.Schema;
        var providerBlockId = provider.Id;
        if (context.IsFirst || context.IsLast)
            context.AddIssue(join.Id, "Join must be between the main input and output.");
        if (rightSchema is not { Length: >= 1 and <= 200 } ||
            rightSchema.Any(column => column is null || string.IsNullOrWhiteSpace(column.Name)) ||
            rightSchema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != rightSchema.Length)
            context.AddIssue(providerBlockId, "Join reference schema needs 1 to 200 uniquely named columns.");
        else
        {
            foreach (var column in rightSchema)
            {
                if (!Enum.IsDefined(column.Type)) context.AddIssue(providerBlockId, $"Unknown join reference column type for '{column.Name}'.");
                if (column.Type == ColumnType.Decimal &&
                    (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision))
                    context.AddIssue(providerBlockId, $"Invalid decimal precision or scale for join reference column '{column.Name}'.");
            }
        }
        if (!Enum.IsDefined(join.Type)) context.AddIssue(join.Id, "Choose an Inner or Left join.");
        var leftKeys = new HashSet<string>(StringComparer.Ordinal);
        var rightKeys = new HashSet<string>(StringComparer.Ordinal);
        if (join.Keys is not { Length: >= 1 and <= 200 }) context.AddIssue(join.Id, "Choose at least one pair of join keys.");
        foreach (var key in join.Keys ?? [])
        {
            if (key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn) ||
                !leftKeys.Add(key.LeftColumn) || !rightKeys.Add(key.RightColumn))
            {
                context.AddIssue(join.Id, "Join key columns must be present and unique on each side.");
                continue;
            }
            var leftColumn = context.Current.FirstOrDefault(column => column.Name == key.LeftColumn);
            var rightColumn = rightSchema.FirstOrDefault(column => column.Name == key.RightColumn);
            if (leftColumn is null) context.AddIssue(join.Id, $"Unknown left join key '{key.LeftColumn}'.");
            if (rightColumn is null) context.AddIssue(join.Id, $"Unknown right join key '{key.RightColumn}'.");
            else if (leftColumn is not null && leftColumn.Type != rightColumn.Type)
                context.AddIssue(join.Id, "Join keys must have the same column type.");
        }
        var outputNames = new HashSet<string>(context.Current.Select(column => column.Name), StringComparer.Ordinal);
        foreach (var mapping in join.Columns ?? [])
        {
            var source = rightSchema.FirstOrDefault(column => column.Name == mapping?.Source);
            if (mapping is null || source is null || string.IsNullOrWhiteSpace(mapping.Target?.Name))
            {
                context.AddIssue(join.Id, $"Unknown or invalid join output column '{mapping?.Source}'.");
                continue;
            }
            if (source.Type != mapping.Target.Type) context.AddIssue(join.Id, "Join output type must match its reference column.");
            if (join.Type == JoinType.Left && !mapping.Target.Nullable ||
                join.Type == JoinType.Inner && mapping.Target.Nullable != source.Nullable)
                context.AddIssue(join.Id, "Join output nullability must match the selected join type.");
            if (!outputNames.Add(mapping.Target.Name)) context.AddIssue(join.Id, $"Join output column '{mapping.Target.Name}' duplicates an existing column.");
        }
        if (join.Columns is not { Length: > 0 }) context.AddIssue(join.Id, "Select at least one right-side join output column.");
        context.Current = [..context.Current, ..(join.Columns ?? []).Where(mapping => mapping is not null).Select(mapping => mapping.Target)];
    }

    private static void ValidateReferenceProvider(DataProvider provider, PipelineStepValidationContext context, string operation)
    {
        if (!provider.SupportsReferenceRead)
        {
            context.AddIssue(provider.Id, $"{operation} needs a provider that supplies a bounded reference dataset.");
            return;
        }
        PipelineProviderValidation.ValidateSource(provider, context.Issues);
    }
}
