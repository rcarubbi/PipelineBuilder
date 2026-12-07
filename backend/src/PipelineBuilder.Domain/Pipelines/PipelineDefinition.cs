namespace PipelineBuilder.Domain.Pipelines;

public enum ColumnType { String, Boolean, Int64, Decimal, Double, Date, Timestamp }
public sealed record Column(string Name, ColumnType Type, bool Nullable = false, int Precision = 18, int Scale = 2);
public sealed record ColumnMapping(string Source, Column Target, string? Format = null);
public abstract record PipelineStep(string Id);
public enum ReadCriteriaKind { Row, EndOfInput, ManualStop, And, Or, Not }
public sealed record ReadCriteria(ReadCriteriaKind Kind, IRowPredicate? Row = null, ReadCriteria[]? Children = null)
{
    public static ReadCriteria EndOfInput => new(ReadCriteriaKind.EndOfInput);
    public static ReadCriteria ManualStop => new(ReadCriteriaKind.ManualStop);
    public static ReadCriteria Match(IRowPredicate row) => new(ReadCriteriaKind.Row, row);
    public bool Contains(ReadCriteriaKind kind) => Kind == kind || (Children?.Any(child => child.Contains(kind)) ?? false);
    /// <summary>A read that waits through idle periods because only a manual stop can end it.</summary>
    public bool IsContinuous => Contains(ReadCriteriaKind.ManualStop) && !Contains(ReadCriteriaKind.EndOfInput);
    /// <summary>Stop-on-first-match semantics: the row that satisfies the criteria is not emitted.</summary>
    public bool Stops(IReadOnlyDictionary<string, object?> row, Column[] schema, bool stopRequested) => Kind switch
    {
        ReadCriteriaKind.Row => Row!.Evaluate(row, schema),
        ReadCriteriaKind.ManualStop => stopRequested,
        ReadCriteriaKind.EndOfInput => false,
        ReadCriteriaKind.And => Children!.All(child => child.Stops(row, schema, stopRequested)),
        ReadCriteriaKind.Or => Children!.Any(child => child.Stops(row, schema, stopRequested)),
        ReadCriteriaKind.Not => !Children![0].Stops(row, schema, stopRequested),
        _ => false
    };
    public void Validate(Column[] schema, List<PipelineIssue> issues, string blockId, int depth)
    {
        if (depth >= 12) { issues.Add(new(blockId, "Read criteria cannot exceed 12 levels.")); return; }
        switch (Kind)
        {
            case ReadCriteriaKind.Row:
                if (Row is null) issues.Add(new(blockId, "Choose a row condition for this Read criterion."));
                else Row.Validate(schema, issues, blockId, depth);
                break;
            case ReadCriteriaKind.And or ReadCriteriaKind.Or:
                if (Children is not { Length: 2 }) issues.Add(new(blockId, "AND and OR criteria need two conditions."));
                foreach (var child in Children ?? []) child.Validate(schema, issues, blockId, depth + 1);
                break;
            case ReadCriteriaKind.Not:
                if (Children is not { Length: 1 }) issues.Add(new(blockId, "NOT needs one condition."));
                foreach (var child in Children ?? []) child.Validate(schema, issues, blockId, depth + 1);
                break;
        }
    }
}
public abstract record DataProvider(string Id);
public sealed record CsvDataProvider(string Id, string Path, Column[] Schema, string Delimiter = ",", bool HasHeader = true,
    string? HasHeaderVariable = null) : DataProvider(Id);
public sealed record ExcelDataProvider(string Id, string Path, Column[]? Schema, string Sheet, bool HasHeader = true,
    string? HasHeaderVariable = null) : DataProvider(Id);
public sealed record ParquetDataProvider(string Id, string Path, Column[]? Schema) : DataProvider(Id);
public sealed record ApiDataProvider(string Id, string Url, Column[] Schema, string DataPath = "", string Method = "GET",
    string Format = "auto", string Authentication = "none", string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null, string? NextPath = null,
    bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null, int BatchSize = 0) : DataProvider(Id);
public sealed record PostgresDataProvider(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, Column[] Schema, string WriteMode = "Insert", string Destination = "Direct",
    string TargetSchema = "public", string TargetTable = "", string[]? ConflictColumns = null) : DataProvider(Id);
public sealed record RabbitMqDataProvider(string Id, string Host, string Port, string Username, string Password, string VirtualHost,
    string Queue, string Exchange, string RoutingKey, Column[] Schema, int IdleTimeoutMilliseconds = 5000,
    string AcknowledgmentMode = "AfterDownstreamCommit", string InvalidMessageBehavior = "Fail", bool SslEnabled = false,
    bool PublishUpdateEvents = false) : DataProvider(Id);
public sealed record ReadStep(string Id, DataProvider Provider, ReadCriteria? Criteria = null,
    long? MaxRecords = null, int BatchSize = 0, int MaxBatchIntervalMilliseconds = 1000) : PipelineStep(Id)
{
    public ReadCriteria EffectiveCriteria => Criteria ?? ReadCriteria.EndOfInput;
}
public sealed record WriteStep(string Id, DataProvider Provider) : PipelineStep(Id);
public sealed record CsvStep(string Id, string Path, Column[] Schema, string Delimiter = ",", bool HasHeader = true, string? HasHeaderVariable = null) : PipelineStep(Id);
public sealed record ParquetInputStep(string Id, string Path, Column[] Schema) : PipelineStep(Id);
public sealed record ExcelInputStep(string Id, string Path, Column[] Schema, string Sheet, bool HasHeader = true, string? HasHeaderVariable = null) : PipelineStep(Id);
public sealed record ApiInputStep(string Id, string Url, Column[] Schema, string DataPath = "", string Method = "GET",
    string Format = "auto", string Authentication = "none", string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null,
    string? NextPath = null, bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null) : PipelineStep(Id);
public sealed record PostgresInputStep(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, Column[] Schema) : PipelineStep(Id);
public sealed record MapStep(string Id, ColumnMapping[] Mappings) : PipelineStep(Id);
public sealed record FilterStep(string Id, IRowPredicate Criteria) : PipelineStep(Id);
public sealed record ValidationRule(string Name, IRowPredicate Criteria);
public enum InvalidRowAction { Fail, Skip }
public sealed record ValidateRowsStep(string Id, ValidationRule[] Rules, InvalidRowAction OnInvalid = InvalidRowAction.Fail) : PipelineStep(Id);
public enum AggregateOperation { Count, Sum, Min, Max }
public enum AggregateMode { WholeRun, Running }
public sealed record AggregateColumn(string? Source, Column Target, AggregateOperation Operation);
public sealed record GroupAggregateStep(string Id, string[] GroupBy, AggregateColumn[] Aggregations, int MaxGroups = 10000,
    AggregateMode Mode = AggregateMode.WholeRun) : PipelineStep(Id);
public enum LookupMissingAction { Fail, Keep, Skip }
public sealed record LookupMapping(string Source, Column Target);
public sealed record LookupStep(string Id, string Path, Column[] Schema, string Key, string LookupKey, LookupMapping[] Columns,
    LookupMissingAction OnMissing = LookupMissingAction.Fail, string Delimiter = ",", DataProvider? Provider = null) : PipelineStep(Id);
public enum JoinType { Inner, Left }
public sealed record JoinKeyPair(string LeftColumn, string RightColumn);
public sealed record JoinColumnMapping(string Source, Column Target);
public sealed record JoinStep(string Id, string Path, string Format, Column[] RightSchema, JoinKeyPair[] Keys,
    JoinColumnMapping[] Columns, JoinType Type = JoinType.Left, string Delimiter = ",", bool HasHeader = true, DataProvider? Provider = null) : PipelineStep(Id);
public sealed record ParquetStep(string Id, string Path) : PipelineStep(Id);
public sealed record CsvOutputStep(string Id, string Path, string Delimiter = ",", bool HasHeader = true, string? HasHeaderVariable = null) : PipelineStep(Id);
public sealed record ExcelOutputStep(string Id, string Path, string Sheet, bool HasHeader = true, string? HasHeaderVariable = null) : PipelineStep(Id);
public sealed record PipelineDefinition(int FormatVersion, PipelineStep[] Steps);
public sealed record PipelineIssue(string BlockId, string Message);
public sealed record StepSchema(string BlockId, Column[] Input, Column[] Output);
public sealed record PipelineAnalysis(PipelineIssue[] Issues, StepSchema[] Schemas);

public static class PipelineValidation
{
    public static PipelineAnalysis Analyze(PipelineDefinition definition)
    {
        List<PipelineIssue> issues = [];
        List<StepSchema> schemas = [];
        if (definition.FormatVersion != 1) issues.Add(new("", "Unsupported definition format version."));
        if (definition.Steps.Length is < 2 or > 100) issues.Add(new("", "A pipeline needs 2 to 100 steps."));
        if (definition.Steps.FirstOrDefault() is not (ReadStep or CsvStep or ParquetInputStep or ExcelInputStep or ApiInputStep or PostgresInputStep) ||
            definition.Steps.LastOrDefault() is not (WriteStep or ParquetStep or CsvOutputStep or ExcelOutputStep))
            issues.Add(new("", "Connect one input to one final output."));
        HashSet<string> ids = [];
        Column[] current = [];
        for (var index = 0; index < definition.Steps.Length; index++)
        {
            var step = definition.Steps[index];
            var input = current;
            if (string.IsNullOrWhiteSpace(step.Id) || !ids.Add(step.Id)) issues.Add(new(step.Id, "Block IDs must be present and unique."));
            if (step is ReadStep or WriteStep || step is LookupStep { Provider: not null } || step is JoinStep { Provider: not null })
            {
                var provider = step switch
                {
                    ReadStep read => read.Provider,
                    WriteStep write => write.Provider,
                    LookupStep lookup => lookup.Provider,
                    JoinStep join => join.Provider,
                    _ => null
                };
                if (provider is not null && (string.IsNullOrWhiteSpace(provider.Id) || !ids.Add(provider.Id)))
                    issues.Add(new(provider.Id, "Provider block IDs must be present and unique."));
            }
            switch (step)
            {
                case ReadStep read:
                    if (index != 0) issues.Add(new(step.Id, "Read must be first and unique."));
                    if (read.EffectiveCriteria.Contains(ReadCriteriaKind.ManualStop) && read.Provider is not RabbitMqDataProvider)
                        issues.Add(new(step.Id, "Manual stop is valid only for messaging providers such as RabbitMQ."));
                    if (read.Provider is not (CsvDataProvider or ExcelDataProvider or ParquetDataProvider or ApiDataProvider or PostgresDataProvider or RabbitMqDataProvider))
                        issues.Add(new(read.Provider.Id, "Choose a supported read provider."));
                    ValidateSourceProvider(read.Provider, issues);
                    if (read.Provider is RabbitMqDataProvider { AcknowledgmentMode: "AfterDownstreamCommit" } && read.BatchSize == 0)
                        issues.Add(new(read.Provider.Id, "RabbitMQ After downstream commit requires a nonzero Read batch size."));
                    read.EffectiveCriteria.Validate(ProviderSchema(read.Provider), issues, step.Id, 0);
                    if (read.MaxRecords is <= 0) issues.Add(new(step.Id, "Read record limit must be greater than zero."));
                    if (read.BatchSize is < 0 or > 100000) issues.Add(new(step.Id, "Read batch size must be between 0 and 100000."));
                    if (read.BatchSize == 0 && read.MaxBatchIntervalMilliseconds != 1000)
                        issues.Add(new(step.Id, "Configure a nonzero batch size to enable timed batch commits."));
                    if (read.MaxBatchIntervalMilliseconds is < 1 or > 3600000)
                        issues.Add(new(step.Id, "Read maximum batch interval must be between 1 and 3600000 milliseconds."));
                    if (read.BatchSize > 1024 && definition.Steps.OfType<WriteStep>().Any(write => write.Provider is ApiDataProvider))
                        issues.Add(new(step.Id, "Read batch size cannot exceed 1024 when writing to an API."));
                    current = ProviderSchema(read.Provider);
                    if (current.Length == 0) issues.Add(new(read.Provider.Id, "Read provider needs a schema."));
                    break;
                case WriteStep write:
                    if (index != definition.Steps.Length - 1) issues.Add(new(step.Id, "Write must be last and unique."));
                    if (write.Provider is not (CsvDataProvider or ExcelDataProvider or ParquetDataProvider or ApiDataProvider or PostgresDataProvider or RabbitMqDataProvider))
                        issues.Add(new(write.Provider.Id, "Choose a supported write provider."));
                    if (write.Provider is ApiDataProvider apiWrite)
                        ValidateApiProvider(apiWrite, issues, output: true);
                    else if (write.Provider is PostgresDataProvider postgresWrite)
                        ValidatePostgresDestination(postgresWrite, current, issues);
                    else if (write.Provider is RabbitMqDataProvider rabbitWrite)
                    {
                        ValidateRabbitMqProvider(rabbitWrite, issues, output: true);
                        if (rabbitWrite.PublishUpdateEvents &&
                            (index == 0 || definition.Steps[index - 1] is not GroupAggregateStep { Mode: AggregateMode.Running }))
                            issues.Add(new(write.Provider.Id, "Publish update events requires a running Group aggregation directly before Write."));
                    }
                    else if (string.IsNullOrWhiteSpace(ProviderPath(write.Provider))) issues.Add(new(write.Provider.Id, "Output path is required."));
                    if (write.Provider is CsvDataProvider csvWrite && !HasVariable(csvWrite.Delimiter) &&
                        (csvWrite.Delimiter.Length != 1 || csvWrite.Delimiter is "\r" or "\n" or "\""))
                        issues.Add(new(write.Provider.Id, "Choose one valid output CSV delimiter."));
                    if (write.Provider is ExcelDataProvider excelWrite && string.IsNullOrWhiteSpace(excelWrite.Sheet))
                        issues.Add(new(write.Provider.Id, "Excel output sheet name is required."));
                    break;
                case CsvStep csv:
                    if (index != 0) issues.Add(new(step.Id, "CSV input must be first and unique."));
                    if (string.IsNullOrWhiteSpace(csv.Path)) issues.Add(new(step.Id, "Input path is required."));
                    if (!HasVariable(csv.Delimiter) && (csv.Delimiter.Length != 1 || csv.Delimiter is "\r" or "\n" or "\"")) issues.Add(new(step.Id, "Choose one valid delimiter character."));
                    current = csv.Schema;
                    break;
                case MapStep map:
                    foreach (var mapping in map.Mappings.Where(mapping => !current.Any(c => c.Name == mapping.Source)))
                        issues.Add(new(step.Id, $"Unknown source column '{mapping.Source}'."));
                    current = map.Mappings.Select(m => m.Target).ToArray();
                    break;
                case FilterStep filter:
                    filter.Criteria.Validate(current, issues, step.Id, 0);
                    break;
                case ValidateRowsStep validate:
                    if (validate.Rules is not { Length: > 0 }) issues.Add(new(step.Id, "Add at least one validation rule."));
                    var ruleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var rule in validate.Rules ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 100 || !ruleNames.Add(rule.Name))
                            issues.Add(new(step.Id, "Validation rule names must be present, unique and at most 100 characters."));
                        rule.Criteria.Validate(current, issues, step.Id, 0);
                    }
                    if (!Enum.IsDefined(validate.OnInvalid)) issues.Add(new(step.Id, "Choose Fail or Skip for invalid rows."));
                    break;
                case GroupAggregateStep aggregate:
                {
                    if (aggregate.GroupBy is null || aggregate.Aggregations is not { Length: > 0 } || aggregate.MaxGroups is < 1 or > 50000)
                        issues.Add(new(step.Id, "Add aggregations and set the group limit between 1 and 50000."));
                    if (!Enum.IsDefined(aggregate.Mode)) issues.Add(new(step.Id, "Choose Whole run or Running aggregation."));
                    var readInput = definition.Steps.FirstOrDefault() as ReadStep;
                    if (aggregate.Mode == AggregateMode.WholeRun)
                    {
                        if (readInput?.EffectiveCriteria.IsContinuous == true)
                            issues.Add(new(step.Id, "Whole-run aggregation cannot finish on a manual-stop-only read; choose Running aggregation."));
                        if (readInput?.Provider is RabbitMqDataProvider { AcknowledgmentMode: not "OnReceipt" })
                            issues.Add(new(step.Id, "Whole-run aggregation on RabbitMQ requires On receipt acknowledgments."));
                    }
                    if (definition.Steps.FirstOrDefault() is ReadStep { Provider: RabbitMqDataProvider } rabbitRead)
                    {
                        if (rabbitRead.MaxRecords is null) issues.Add(new(step.Id, "RabbitMQ grouping requires a hard source record limit."));
                        if (rabbitRead.EffectiveCriteria.IsContinuous) issues.Add(new(step.Id, "RabbitMQ grouping cannot use a manual-stop-only read."));
                    }
                    if (aggregate.Mode == AggregateMode.Running)
                    {
                        if (readInput is not { BatchSize: > 0 }) issues.Add(new(step.Id, "Running aggregation requires inherited Read batching."));
                        if (index != definition.Steps.Length - 2)
                            issues.Add(new(step.Id, "Running aggregation must feed Write directly."));
                        if (definition.Steps[^1] is WriteStep { Provider: ApiDataProvider })
                            issues.Add(new(step.Id, "Running aggregation does not support API output."));
                        if (definition.Steps[^1] is WriteStep { Provider: RabbitMqDataProvider { PublishUpdateEvents: false } })
                            issues.Add(new(step.Id, "RabbitMQ running aggregation requires Publish update events on the Write block."));
                        if (definition.Steps[^1] is WriteStep { Provider: PostgresDataProvider { WriteMode: not "Upsert" } })
                            issues.Add(new(step.Id, "PostgreSQL running aggregation requires Upsert output."));
                    }
                    var groupNames = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var name in aggregate.GroupBy ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(name) || !groupNames.Add(name))
                            issues.Add(new(step.Id, "Group columns must be present and unique."));
                        if (!current.Any(c => c.Name == name)) issues.Add(new(step.Id, $"Unknown group column '{name}'."));
                    }
                    var outputNames = new HashSet<string>(groupNames, StringComparer.Ordinal);
                    foreach (var item in aggregate.Aggregations ?? [])
                    {
                        if (item is null || !Enum.IsDefined(item.Operation)) { issues.Add(new(step.Id, "Choose a supported aggregate operation.")); continue; }
                        if (item.Operation == AggregateOperation.Count)
                        {
                            if (item.Source is not null || item.Target.Type != ColumnType.Int64 || item.Target.Nullable)
                                issues.Add(new(step.Id, "Count counts rows and must produce a non-null Int64 column."));
                        }
                        else
                        {
                            var source = current.FirstOrDefault(c => c.Name == item.Source);
                            if (source is null) issues.Add(new(step.Id, $"Unknown aggregate source column '{item.Source}'."));
                            else if (item.Operation == AggregateOperation.Sum && source.Type is not (ColumnType.Int64 or ColumnType.Decimal or ColumnType.Double))
                                issues.Add(new(step.Id, "Sum requires an Int64, Decimal or Double source."));
                            else if (item.Operation is AggregateOperation.Min or AggregateOperation.Max &&
                                source.Type is ColumnType.Boolean)
                                issues.Add(new(step.Id, "Min and Max do not support Boolean columns."));
                            else if (source.Type != item.Target.Type)
                                issues.Add(new(step.Id, "Aggregate output type must match its source column."));
                            if (source is not null && item.Target.Nullable != source.Nullable)
                                issues.Add(new(step.Id, "Aggregate output nullability must match its source column."));
                        }
                        if (!outputNames.Add(item.Target.Name)) issues.Add(new(step.Id, $"Duplicate aggregate output column '{item.Target.Name}'."));
                    }
                    current = [
                        ..(aggregate.GroupBy ?? []).Where(name => current.Any(c => c.Name == name)).Select(name => current.First(c => c.Name == name)),
                        ..(aggregate.Aggregations ?? []).Where(item => item is not null).Select(item => item.Target)
                    ];
                    break;
                }
                case LookupStep lookup:
                {
                    if (lookup.Provider is not null && lookup.Provider is not CsvDataProvider)
                        issues.Add(new(lookup.Provider.Id, "Lookup supports CSV reference providers."));
                    var csvProvider = lookup.Provider as CsvDataProvider;
                    var referenceSchema = csvProvider?.Schema ?? lookup.Schema ?? [];
                    var referencePath = csvProvider?.Path ?? lookup.Path;
                    var referenceDelimiter = csvProvider?.Delimiter ?? lookup.Delimiter;
                    var providerBlockId = lookup.Provider?.Id ?? step.Id;
                    if (string.IsNullOrWhiteSpace(referencePath)) issues.Add(new(providerBlockId, "Lookup reference CSV path is required."));
                    if (referenceDelimiter.Length != 1 || referenceDelimiter is "\r" or "\n" or "\"")
                        issues.Add(new(providerBlockId, "Choose one valid lookup CSV delimiter."));
                    if (!Enum.IsDefined(lookup.OnMissing)) issues.Add(new(step.Id, "Choose Fail, Keep or Skip for lookup misses."));
                    if (referenceSchema is not { Length: >= 1 and <= 200 } ||
                        referenceSchema.Any(column => column is null || string.IsNullOrWhiteSpace(column.Name)) ||
                        referenceSchema.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != referenceSchema.Length)
                        issues.Add(new(providerBlockId, "Lookup reference schema needs 1 to 200 uniquely named columns."));
                    foreach (var column in referenceSchema)
                    {
                        if (!Enum.IsDefined(column.Type)) issues.Add(new(step.Id, $"Unknown lookup column type for '{column.Name}'."));
                        if (column.Type == ColumnType.Decimal && (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision))
                            issues.Add(new(step.Id, $"Invalid decimal precision or scale for lookup column '{column.Name}'."));
                    }
                    var inputKey = current.FirstOrDefault(c => c.Name == lookup.Key);
                    var referenceKey = referenceSchema.FirstOrDefault(c => c.Name == lookup.LookupKey);
                    if (inputKey is null) issues.Add(new(step.Id, $"Unknown lookup key column '{lookup.Key}'."));
                    if (referenceKey is null) issues.Add(new(step.Id, $"Unknown reference key column '{lookup.LookupKey}'."));
                    else if (inputKey is not null && inputKey.Type != referenceKey.Type)
                        issues.Add(new(step.Id, "Lookup key columns must have the same type."));
                    var outputNames = new HashSet<string>(current.Select(c => c.Name), StringComparer.Ordinal);
                    foreach (var mapping in lookup.Columns ?? [])
                    {
                        var source = referenceSchema.FirstOrDefault(column => column.Name == mapping?.Source);
                        if (mapping is null || source is null)
                            issues.Add(new(step.Id, $"Unknown lookup source column '{mapping?.Source}'."));
                        if (mapping is not null && source is not null && source.Type != mapping.Target.Type)
                            issues.Add(new(step.Id, "Lookup output type must match its reference column."));
                        if (mapping is not null && (!mapping.Target.Nullable || !outputNames.Add(mapping.Target.Name)))
                            issues.Add(new(step.Id, "Lookup outputs must be nullable and have new, unique names."));
                    }
                    if (lookup.Columns is not { Length: > 0 }) issues.Add(new(step.Id, "Select at least one lookup output column."));
                    current = [..current, ..(lookup.Columns ?? []).Where(m => m is not null).Select(m => m.Target)];
                    break;
                }
                case JoinStep join:
                {
                    if (join.Provider is not null && join.Provider is not (CsvDataProvider or ParquetDataProvider))
                        issues.Add(new(join.Provider.Id, "Join supports CSV and Parquet reference providers."));
                    var csvProvider = join.Provider as CsvDataProvider;
                    var parquetProvider = join.Provider as ParquetDataProvider;
                    var referencePath = csvProvider?.Path ?? parquetProvider?.Path ?? join.Path;
                    var referenceFormat = join.Provider switch
                    {
                        CsvDataProvider => "csv",
                        ParquetDataProvider => "parquet",
                        _ => join.Format
                    };
                    var rightSchema = csvProvider?.Schema ?? parquetProvider?.Schema ?? join.RightSchema;
                    var delimiter = csvProvider?.Delimiter ?? join.Delimiter;
                    var providerBlockId = join.Provider?.Id ?? step.Id;
                    if (index == 0 || index == definition.Steps.Length - 1 || string.IsNullOrWhiteSpace(referencePath))
                        issues.Add(new(index == 0 || index == definition.Steps.Length - 1 ? step.Id : providerBlockId,
                            "Join requires an input path and must be between the main input and output."));
                    if (referenceFormat is not ("csv" or "parquet"))
                        issues.Add(new(providerBlockId, "Join reference format must be CSV or Parquet."));
                    if (referenceFormat == "csv" && (delimiter is null || delimiter.Length != 1 || delimiter is "\r" or "\n" or "\""))
                        issues.Add(new(providerBlockId, "Choose one valid join CSV delimiter."));
                    if (rightSchema is not { Length: >= 1 and <= 200 } ||
                        rightSchema.Any(column => column is null || string.IsNullOrWhiteSpace(column.Name)) ||
                        rightSchema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != rightSchema.Length)
                        issues.Add(new(providerBlockId, "Join reference schema needs 1 to 200 uniquely named columns."));
                    else
                        foreach (var column in rightSchema)
                        {
                            if (!Enum.IsDefined(column.Type)) issues.Add(new(providerBlockId, $"Unknown join reference column type for '{column.Name}'."));
                            if (column.Type == ColumnType.Decimal && (column.Precision is < 1 or > 28 ||
                                column.Scale < 0 || column.Scale > column.Precision))
                                issues.Add(new(providerBlockId, $"Invalid decimal precision or scale for join reference column '{column.Name}'."));
                        }
                    if (!Enum.IsDefined(join.Type)) issues.Add(new(step.Id, "Choose an Inner or Left join."));
                    var leftKeys = new HashSet<string>(StringComparer.Ordinal);
                    var rightKeys = new HashSet<string>(StringComparer.Ordinal);
                    if (join.Keys is not { Length: >= 1 and <= 200 })
                        issues.Add(new(step.Id, "Choose at least one pair of join keys."));
                    foreach (var key in join.Keys ?? [])
                    {
                        if (key is null || string.IsNullOrWhiteSpace(key.LeftColumn) || string.IsNullOrWhiteSpace(key.RightColumn) ||
                            !leftKeys.Add(key.LeftColumn) || !rightKeys.Add(key.RightColumn))
                        {
                            issues.Add(new(step.Id, "Join key columns must be present and unique on each side."));
                            continue;
                        }
                        var leftColumn = current.FirstOrDefault(column => column.Name == key.LeftColumn);
                        var rightColumn = rightSchema.FirstOrDefault(column => column.Name == key.RightColumn);
                        if (leftColumn is null) issues.Add(new(step.Id, $"Unknown left join key '{key.LeftColumn}'."));
                        if (rightColumn is null) issues.Add(new(step.Id, $"Unknown right join key '{key.RightColumn}'."));
                        else if (leftColumn is not null && leftColumn.Type != rightColumn.Type)
                            issues.Add(new(step.Id, "Join keys must have the same column type."));
                    }
                    var outputNames = new HashSet<string>(current.Select(column => column.Name), StringComparer.Ordinal);
                    foreach (var mapping in join.Columns ?? [])
                    {
                        var source = rightSchema.FirstOrDefault(column => column.Name == mapping?.Source);
                        if (mapping is null || source is null || string.IsNullOrWhiteSpace(mapping.Target?.Name))
                        {
                            issues.Add(new(step.Id, $"Unknown or invalid join output column '{mapping?.Source}'."));
                            continue;
                        }
                        if (source.Type != mapping.Target.Type)
                            issues.Add(new(step.Id, "Join output type must match its reference column."));
                        if (join.Type == JoinType.Left && !mapping.Target.Nullable ||
                            join.Type == JoinType.Inner && mapping.Target.Nullable != source.Nullable)
                            issues.Add(new(step.Id, "Join output nullability must match the selected join type."));
                        if (!outputNames.Add(mapping.Target.Name))
                            issues.Add(new(step.Id, $"Join output column '{mapping.Target.Name}' duplicates an existing column."));
                    }
                    if (join.Columns is not { Length: > 0 })
                        issues.Add(new(step.Id, "Select at least one right-side join output column."));
                    current = [..current, ..(join.Columns ?? []).Where(mapping => mapping is not null).Select(mapping => mapping.Target)];
                    break;
                }
                case ParquetStep parquet:
                    if (index != definition.Steps.Length - 1) issues.Add(new(step.Id, "Parquet output must be last and unique."));
                    if (string.IsNullOrWhiteSpace(parquet.Path)) issues.Add(new(step.Id, "Output path is required."));
                    break;
                case ParquetInputStep parquetInput:
                    if (index != 0 || string.IsNullOrWhiteSpace(parquetInput.Path)) issues.Add(new(step.Id, "Parquet input must be first and have a path."));
                    current = parquetInput.Schema;
                    break;
                case ExcelInputStep excelInput:
                    if (index != 0 || string.IsNullOrWhiteSpace(excelInput.Path) || string.IsNullOrWhiteSpace(excelInput.Sheet)) issues.Add(new(step.Id, "Excel input must be first and have a path and sheet name."));
                    current = excelInput.Schema;
                    break;
                case ApiInputStep api:
                    if (index != 0 || !HasVariable(api.Url) && (!Uri.TryCreate(api.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
                        issues.Add(new(step.Id, "API input needs an absolute HTTP or HTTPS URL."));
                    if (api.Url.Length > 4096 || api.DataPath.Length > 512 || (api.NextPath?.Length ?? 0) > 512)
                        issues.Add(new(step.Id, "API URL and response paths exceed their length limits."));
                    if ((api.Body?.Length ?? 0) > 1_048_576 || api.Headers?.Count > 50)
                        issues.Add(new(step.Id, "API request body is limited to 1 MiB and custom headers to 50."));
                    if (!HasVariable(api.Method) && api.Method is not ("GET" or "POST")) issues.Add(new(step.Id, "API method must be GET or POST."));
                    if (!HasVariable(api.Format) && api.Format is not ("auto" or "json" or "xml")) issues.Add(new(step.Id, "API format must be auto, json or xml."));
                    if (!HasVariable(api.Authentication) && api.Authentication is not ("none" or "basic" or "bearer" or "apiKey" or "oauth2"))
                        issues.Add(new(step.Id, "Unsupported API authentication mode."));
                    if (api.Authentication == "oauth2" && (string.IsNullOrWhiteSpace(api.OAuthTokenUrl) || string.IsNullOrWhiteSpace(api.ClientId) || string.IsNullOrWhiteSpace(api.ClientSecret)))
                        issues.Add(new(step.Id, "OAuth 2.0 Client Credentials requires token URL, client ID and client secret."));
                    if (api.Authentication == "basic" && !IsSecretReference(api.Password) ||
                        api.Authentication == "bearer" && !IsSecretReference(api.Token) ||
                        api.Authentication == "apiKey" && !IsSecretReference(api.ApiKey) ||
                        api.Authentication == "oauth2" && !IsSecretReference(api.ClientSecret))
                        issues.Add(new(step.Id, "Credentials must use a server-side ${secret.NAME} reference."));
                    if (api.Headers?.Any(header => header.Key.Length > 128 || header.Value.Length > 4096 ||
                        (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || header.Key.Contains("api-key", StringComparison.OrdinalIgnoreCase))
                        && !IsSecretReference(header.Value)) == true)
                        issues.Add(new(step.Id, "Sensitive custom headers must use ${secret.NAME}; header values are limited to 4096 characters."));
                    current = api.Schema;
                    break;
                case PostgresInputStep postgres:
                    if (index != 0 || string.IsNullOrWhiteSpace(postgres.Host) || string.IsNullOrWhiteSpace(postgres.Database) ||
                        string.IsNullOrWhiteSpace(postgres.Username) || string.IsNullOrWhiteSpace(postgres.Query))
                        issues.Add(new(step.Id, "PostgreSQL input needs a host, database, username and SQL query."));
                    if (!HasVariable(postgres.Port) && (!int.TryParse(postgres.Port, out var port) || port is < 1 or > 65535))
                        issues.Add(new(step.Id, "PostgreSQL port must be between 1 and 65535."));
                    if (!HasVariable(postgres.SslMode) && postgres.SslMode is not ("Disable" or "Prefer" or "Require" or "VerifyCA" or "VerifyFull"))
                        issues.Add(new(step.Id, "Choose a supported PostgreSQL SSL mode."));
                    if (postgres.Query.Length > 65536) issues.Add(new(step.Id, "PostgreSQL query is limited to 64 KiB."));
                    if (!string.IsNullOrEmpty(postgres.Password) && !IsSecretReference(postgres.Password))
                        issues.Add(new(step.Id, "PostgreSQL passwords must use a server-side ${secret.NAME} reference."));
                    current = postgres.Schema;
                    break;
                case CsvOutputStep csvOutput:
                    if (index != definition.Steps.Length - 1) issues.Add(new(step.Id, "CSV output must be last and unique."));
                    if (string.IsNullOrWhiteSpace(csvOutput.Path)) issues.Add(new(step.Id, "Output path is required."));
                    if (!HasVariable(csvOutput.Delimiter) && (csvOutput.Delimiter.Length != 1 || csvOutput.Delimiter is "\r" or "\n" or "\"")) issues.Add(new(step.Id, "Choose one valid delimiter character."));
                    break;
                case ExcelOutputStep excelOutput:
                    if (index != definition.Steps.Length - 1 || string.IsNullOrWhiteSpace(excelOutput.Path) || string.IsNullOrWhiteSpace(excelOutput.Sheet)) issues.Add(new(step.Id, "Excel output must be last and have a path and sheet name."));
                    break;
                default:
                    issues.Add(new(step.Id, "Unsupported block."));
                    break;
            }
            if ((current.Length is < 1 or > 200) && step is not (WriteStep or ParquetStep or CsvOutputStep or ExcelOutputStep)) issues.Add(new(step.Id, "Schemas need 1 to 200 columns."));
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var column in current)
            {
                if (string.IsNullOrWhiteSpace(column.Name) || !names.Add(column.Name)) issues.Add(new(step.Id, "Column names must be present and unique."));
                if (!Enum.IsDefined(column.Type)) issues.Add(new(step.Id, "Unknown column type."));
                if (column.Type == ColumnType.Decimal && (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision))
                    issues.Add(new(step.Id, "Decimal precision must be 1–28; scale must be between zero and precision."));
            }
            schemas.Add(new(step.Id, input, step is WriteStep or ParquetStep or CsvOutputStep or ExcelOutputStep ? [] : current));
        }
        return new(issues.ToArray(), schemas.ToArray());
    }

    private static bool IsSecretReference(string? value) =>
        value is not null && value.StartsWith("${secret.", StringComparison.Ordinal) && value.EndsWith('}') &&
        value.Length > 10 && value[9..^1].All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    private static bool HasVariable(string? value) => value?.Contains("${", StringComparison.Ordinal) == true;

    private static void ValidateSourceProvider(DataProvider provider, List<PipelineIssue> issues)
    {
        var id = provider.Id;
        switch (provider)
        {
            case CsvDataProvider csv:
                if (string.IsNullOrWhiteSpace(csv.Path)) issues.Add(new(id, "Input path is required."));
                if (!HasVariable(csv.Delimiter) && (csv.Delimiter.Length != 1 || csv.Delimiter is "\r" or "\n" or "\""))
                    issues.Add(new(id, "Choose one valid delimiter character."));
                break;
            case ExcelDataProvider excel:
                if (string.IsNullOrWhiteSpace(excel.Path) || string.IsNullOrWhiteSpace(excel.Sheet))
                    issues.Add(new(id, "Excel input needs a path and sheet name."));
                break;
            case ParquetDataProvider parquet when string.IsNullOrWhiteSpace(parquet.Path):
                issues.Add(new(id, "Parquet input path is required."));
                break;
            case ApiDataProvider api:
                ValidateApiProvider(api, issues, output: false);
                break;
            case PostgresDataProvider postgres:
                if (string.IsNullOrWhiteSpace(postgres.Host) || string.IsNullOrWhiteSpace(postgres.Database) ||
                    string.IsNullOrWhiteSpace(postgres.Username) || string.IsNullOrWhiteSpace(postgres.Query))
                    issues.Add(new(id, "PostgreSQL input needs a host, database, username and SQL query."));
                if (!HasVariable(postgres.Port) && (!int.TryParse(postgres.Port, out var port) || port is < 1 or > 65535))
                    issues.Add(new(id, "PostgreSQL port must be between 1 and 65535."));
                if (!HasVariable(postgres.SslMode) && postgres.SslMode is not ("Disable" or "Prefer" or "Require" or "VerifyCA" or "VerifyFull"))
                    issues.Add(new(id, "Choose a supported PostgreSQL SSL mode."));
                if (postgres.Query.Length > 65536) issues.Add(new(id, "PostgreSQL query is limited to 64 KiB."));
                if (!string.IsNullOrEmpty(postgres.Password) && !IsSecretReference(postgres.Password))
                    issues.Add(new(id, "PostgreSQL passwords must use a server-side ${secret.NAME} reference."));
                break;
            case RabbitMqDataProvider rabbit:
                ValidateRabbitMqProvider(rabbit, issues, output: false);
                break;
        }
    }

    private static void ValidateRabbitMqProvider(RabbitMqDataProvider rabbit, List<PipelineIssue> issues, bool output)
    {
        var id = rabbit.Id;
        if (string.IsNullOrWhiteSpace(rabbit.Host) || string.IsNullOrWhiteSpace(rabbit.Username) ||
            string.IsNullOrWhiteSpace(rabbit.VirtualHost))
            issues.Add(new(id, "RabbitMQ needs a host, username and virtual host."));
        if (!HasVariable(rabbit.Port) && (!int.TryParse(rabbit.Port, out var port) || port is < 1 or > 65535))
            issues.Add(new(id, "RabbitMQ port must be between 1 and 65535."));
        if (!string.IsNullOrEmpty(rabbit.Password) && !IsSecretReference(rabbit.Password))
            issues.Add(new(id, "RabbitMQ passwords must use a server-side ${secret.NAME} reference."));
        if (output)
        {
            if (string.IsNullOrWhiteSpace(rabbit.Exchange) || string.IsNullOrWhiteSpace(rabbit.RoutingKey))
                issues.Add(new(id, "RabbitMQ output needs an exchange and routing key."));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(rabbit.Queue))
                issues.Add(new(id, "RabbitMQ input needs an existing queue."));
            if (rabbit.IdleTimeoutMilliseconds is < 1 or > 3600000)
                issues.Add(new(id, "RabbitMQ idle timeout must be between 1 and 3600000 milliseconds."));
            if (rabbit.AcknowledgmentMode is not ("AfterDownstreamCommit" or "OnReceipt"))
                issues.Add(new(id, "Choose After downstream commit or On receipt for RabbitMQ acknowledgments."));
            if (rabbit.InvalidMessageBehavior is not ("Fail" or "WarnAndSkip"))
                issues.Add(new(id, "Choose Fail or Warn and skip for invalid RabbitMQ messages."));
            if (rabbit.Schema.Length is < 1 or > 200)
                issues.Add(new(id, "RabbitMQ input needs 1 to 200 schema columns."));
            if (rabbit.Exchange.Length > 255 || rabbit.RoutingKey.Length > 255 || rabbit.Queue.Length > 255 ||
                rabbit.Host.Length > 255 || rabbit.VirtualHost.Length > 255)
                issues.Add(new(id, "RabbitMQ host, virtual host, queue, exchange and routing key must be at most 255 characters."));
        }
        if (!output && rabbit.Schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != rabbit.Schema.Length)
            issues.Add(new(id, "RabbitMQ schema column names must be unique."));
    }

    private static void ValidateApiProvider(ApiDataProvider api, List<PipelineIssue> issues, bool output)
    {
        var id = api.Id;
        if (!HasVariable(api.Url) && (!Uri.TryCreate(api.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0))
            issues.Add(new(id, "API URL must be an absolute HTTP or HTTPS URL without embedded credentials."));
        if (api.Url.Length > 4096 || !output && (api.DataPath.Length > 512 || (api.NextPath?.Length ?? 0) > 512))
            issues.Add(new(id, "API URL and response paths exceed their length limits."));
        if (output)
        {
            if (api.Method is not ("POST" or "PUT" or "PATCH")) issues.Add(new(id, "API write method must be POST, PUT or PATCH."));
            if (api.BatchSize is < 0 or > 1024) issues.Add(new(id, "API batch size must be between 0 and 1024."));
        }
        else
        {
            if ((api.Body?.Length ?? 0) > 1_048_576 || api.Headers?.Count > 50)
                issues.Add(new(id, "API request body is limited to 1 MiB and custom headers to 50."));
            if (!HasVariable(api.Method) && api.Method is not ("GET" or "POST")) issues.Add(new(id, "API method must be GET or POST."));
            if (!HasVariable(api.Format) && api.Format is not ("auto" or "json" or "xml")) issues.Add(new(id, "API format must be auto, json or xml."));
        }
        if (api.Headers?.Count > 50 || api.Headers?.Any(header => header.Key.Length > 128 || header.Value.Length > 4096 ||
            (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || header.Key.Contains("api-key", StringComparison.OrdinalIgnoreCase)) &&
            !IsSecretReference(header.Value)) == true)
            issues.Add(new(id, "Sensitive custom headers must use ${secret.NAME}; header values are limited to 4096 characters and 50 headers."));
        if (!HasVariable(api.Authentication) && api.Authentication is not ("none" or "basic" or "bearer" or "apiKey" or "oauth2"))
            issues.Add(new(id, "Unsupported API authentication mode."));
        if (api.Authentication == "oauth2" && (string.IsNullOrWhiteSpace(api.OAuthTokenUrl) || string.IsNullOrWhiteSpace(api.ClientId) || string.IsNullOrWhiteSpace(api.ClientSecret)))
            issues.Add(new(id, "OAuth 2.0 Client Credentials requires token URL, client ID and client secret."));
        if (api.Authentication == "basic" && !IsSecretReference(api.Password) ||
            api.Authentication == "bearer" && !IsSecretReference(api.Token) ||
            api.Authentication == "apiKey" && !IsSecretReference(api.ApiKey) ||
            api.Authentication == "oauth2" && !IsSecretReference(api.ClientSecret))
            issues.Add(new(id, "Credentials must use a server-side ${secret.NAME} reference."));
    }

    private static void ValidatePostgresDestination(PostgresDataProvider postgres, Column[] output, List<PipelineIssue> issues)
    {
        var id = postgres.Id;
        if (string.IsNullOrWhiteSpace(postgres.Host) || string.IsNullOrWhiteSpace(postgres.Database) ||
            string.IsNullOrWhiteSpace(postgres.Username))
            issues.Add(new(id, "PostgreSQL destination needs a host, database and username."));
        if (!HasVariable(postgres.Port) && (!int.TryParse(postgres.Port, out var port) || port is < 1 or > 65535))
            issues.Add(new(id, "PostgreSQL port must be between 1 and 65535."));
        if (!HasVariable(postgres.SslMode) && postgres.SslMode is not ("Disable" or "Prefer" or "Require" or "VerifyCA" or "VerifyFull"))
            issues.Add(new(id, "Choose a supported PostgreSQL SSL mode."));
        if (!string.IsNullOrEmpty(postgres.Password) && !IsSecretReference(postgres.Password))
            issues.Add(new(id, "PostgreSQL passwords must use a server-side ${secret.NAME} reference."));
        if (string.IsNullOrWhiteSpace(postgres.TargetSchema) || string.IsNullOrWhiteSpace(postgres.TargetTable))
            issues.Add(new(id, "PostgreSQL destination schema and table are required."));
        if (postgres.WriteMode is not ("Insert" or "Upsert"))
            issues.Add(new(id, "PostgreSQL write mode must be Insert or Upsert."));
        if (postgres.Destination is not ("Direct" or "Staging"))
            issues.Add(new(id, "PostgreSQL destination must be Direct or Staging."));
        if (System.Text.Encoding.UTF8.GetByteCount(postgres.TargetSchema) > 63 || System.Text.Encoding.UTF8.GetByteCount(postgres.TargetTable) > 63 ||
            postgres.TargetSchema.Contains('\0') || postgres.TargetTable.Contains('\0'))
            issues.Add(new(id, "PostgreSQL schema and table names must be at most 63 UTF-8 bytes and cannot contain null characters."));
        if (output.Length is < 1 or > 200)
            issues.Add(new(id, "PostgreSQL writes require 1 to 200 output columns."));
        if (output.Any(column => string.IsNullOrWhiteSpace(column.Name) || column.Name.Contains('\0') ||
                System.Text.Encoding.UTF8.GetByteCount(column.Name) > 63) ||
            output.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != output.Length)
            issues.Add(new(id, "PostgreSQL output column names must be unique, nonempty and at most 63 UTF-8 bytes."));
        if (output.Any(column => column.Type == ColumnType.Decimal &&
                (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision)))
            issues.Add(new(id, "PostgreSQL decimal output columns need precision from 1 to 28 and a scale within that precision."));

        var keys = postgres.ConflictColumns ?? [];
        if (postgres.WriteMode == "Upsert")
        {
            if (keys.Length is < 1 or > 200 || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
                keys.Any(key => string.IsNullOrWhiteSpace(key) || !output.Any(column => column.Name == key)))
                issues.Add(new(id, "Upsert requires unique conflict columns from the output schema."));
            else if (keys.Any(key => output.First(column => column.Name == key).Nullable))
                issues.Add(new(id, "Upsert conflict columns must be non-nullable in the output schema."));
        }
        else if (keys.Length > 0)
            issues.Add(new(id, "Conflict columns are only valid for Upsert."));
    }

    private static Column[] ProviderSchema(DataProvider provider) => provider switch
    {
        CsvDataProvider csv => csv.Schema,
        ExcelDataProvider { Schema: not null } excel => excel.Schema,
        ParquetDataProvider { Schema: not null } parquet => parquet.Schema,
        ApiDataProvider api => api.Schema,
        PostgresDataProvider postgres => postgres.Schema,
        RabbitMqDataProvider rabbit => rabbit.Schema,
        _ => []
    };

    private static string ProviderPath(DataProvider provider) => provider switch
    {
        CsvDataProvider csv => csv.Path,
        ExcelDataProvider excel => excel.Path,
        ParquetDataProvider parquet => parquet.Path,
        _ => ""
    };
}
