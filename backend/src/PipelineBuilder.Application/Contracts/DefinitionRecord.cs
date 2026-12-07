using System.Text.Json;
using System.Text.Json.Serialization;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Contracts;

public sealed record ColumnRecord(string Name, ColumnTypeRecord Type, bool Nullable = false, int Precision = 18, int Scale = 2,
    string? TypeVariable = null, string? NullableVariable = null, string? PrecisionVariable = null, string? ScaleVariable = null);
public enum ColumnTypeRecord { String, Boolean, Int64, Decimal, Double, Date, Timestamp }
public sealed record MappingRecord(string Source, ColumnRecord Target, string? Format = null);
public sealed record DefinitionRecord(int FormatVersion, StepRecord[] Steps, VariableRecord[]? Variables = null);

public sealed record VariableRecord(string Name, TextExpressionRecord Value);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TextLiteralRecord), "literal")]
[JsonDerivedType(typeof(TextConcatRecord), "concat")]
[JsonDerivedType(typeof(TextVariableRecord), "variable")]
[JsonDerivedType(typeof(TextEnvironmentRecord), "environment")]
[JsonDerivedType(typeof(TextUtcRecord), "utc")]
public abstract record TextExpressionRecord(string Id);
public sealed record TextLiteralRecord(string Id, string Value) : TextExpressionRecord(Id);
public sealed record TextConcatRecord(string Id, TextExpressionRecord Left, TextExpressionRecord Right) : TextExpressionRecord(Id);
public sealed record TextVariableRecord(string Id, string Name) : TextExpressionRecord(Id);
public sealed record TextEnvironmentRecord(string Id, string Name) : TextExpressionRecord(Id);
public sealed record TextUtcRecord(string Id, string Format, TextExpressionRecord? FormatExpression = null) : TextExpressionRecord(Id);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ReadRecord), "read")]
[JsonDerivedType(typeof(WriteRecord), "write")]
[JsonDerivedType(typeof(CsvRecord), "csv")]
[JsonDerivedType(typeof(MapRecord), "map")]
[JsonDerivedType(typeof(FilterRecord), "filter")]
[JsonDerivedType(typeof(ValidateRowsRecord), "validateRows")]
[JsonDerivedType(typeof(GroupAggregateRecord), "groupAggregate")]
[JsonDerivedType(typeof(LookupRecord), "lookup")]
[JsonDerivedType(typeof(JoinRecord), "join")]
[JsonDerivedType(typeof(ParquetRecord), "parquet")]
[JsonDerivedType(typeof(CsvOutputRecord), "csvOutput")]
[JsonDerivedType(typeof(ParquetInputRecord), "parquetInput")]
[JsonDerivedType(typeof(ExcelInputRecord), "excelInput")]
[JsonDerivedType(typeof(ExcelOutputRecord), "excelOutput")]
[JsonDerivedType(typeof(ApiInputRecord), "apiInput")]
[JsonDerivedType(typeof(PostgresInputRecord), "postgresInput")]
public abstract record StepRecord(string Id);
public sealed record ReadRecord(string Id, DataProviderRecord Provider, ReadCriteriaRecord? Criteria = null,
    long? MaxRecords = null, int BatchSize = 0, int MaxBatchIntervalMilliseconds = 1000) : StepRecord(Id)
{
    /// <summary>Derived for pool claiming: a read that only a manual stop can end is long-running.</summary>
    public bool Continuous => Criteria?.IsContinuous ?? false;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(RowReadCriteriaRecord), "row")]
[JsonDerivedType(typeof(EndOfInputReadCriteriaRecord), "endOfInput")]
[JsonDerivedType(typeof(ManualStopReadCriteriaRecord), "manualStop")]
[JsonDerivedType(typeof(LogicalReadCriteriaRecord), "logical")]
public abstract record ReadCriteriaRecord
{
    [JsonIgnore] public bool IsContinuous => ContainsManualStop && !ContainsEndOfInput;
    [JsonIgnore] public abstract bool ContainsManualStop { get; }
    [JsonIgnore] public abstract bool ContainsEndOfInput { get; }
}
public sealed record RowReadCriteriaRecord(PredicateRecord Predicate) : ReadCriteriaRecord
{
    public override bool ContainsManualStop => false;
    public override bool ContainsEndOfInput => false;
}
public sealed record EndOfInputReadCriteriaRecord : ReadCriteriaRecord
{
    public override bool ContainsManualStop => false;
    public override bool ContainsEndOfInput => true;
}
public sealed record ManualStopReadCriteriaRecord : ReadCriteriaRecord
{
    public override bool ContainsManualStop => true;
    public override bool ContainsEndOfInput => false;
}
public sealed record LogicalReadCriteriaRecord(string Operator, ReadCriteriaRecord[] Children) : ReadCriteriaRecord
{
    public override bool ContainsManualStop => Children.Any(child => child.ContainsManualStop);
    public override bool ContainsEndOfInput => Children.Any(child => child.ContainsEndOfInput);
}
public sealed record WriteRecord(string Id, DataProviderRecord Provider) : StepRecord(Id);
public sealed record CsvRecord(string Id, string Path, ColumnRecord[] Schema, string Delimiter = ",", bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepRecord(Id);
public sealed record MapRecord(string Id, MappingRecord[] Mappings) : StepRecord(Id);
public sealed record FilterRecord(string Id, PredicateRecord Criteria) : StepRecord(Id);
public sealed record ValidationRuleRecord(string Name, PredicateRecord Criteria);
public sealed record ValidateRowsRecord(string Id, ValidationRuleRecord[] Rules, string OnInvalid = "Fail") : StepRecord(Id);
public sealed record AggregationRecord(string Operation, string? Source, ColumnRecord Target);
public sealed record GroupAggregateRecord(string Id, string[] GroupBy, AggregationRecord[] Aggregations, int MaxGroups = 10000,
    string Mode = "wholeRun") : StepRecord(Id);
public sealed record LookupRecord(string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ColumnRecord[]? Schema = null,
    string Key = "", string LookupKey = "", MappingRecord[]? Columns = null, string OnMissing = "Fail",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Delimiter = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextExpressionRecord? PathExpression = null) : StepRecord(Id)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DataProviderRecord? Provider { get; init; }
}
public sealed record JoinKeyRecord(string LeftColumn, string RightColumn);
public sealed record JoinColumnRecord(string Source, ColumnRecord Target);
public sealed record JoinRecord(string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Format = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ColumnRecord[]? RightSchema = null,
    JoinKeyRecord[]? Keys = null, JoinColumnRecord[]? Columns = null, string JoinType = "Left",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Delimiter = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HasHeader = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextExpressionRecord? PathExpression = null) : StepRecord(Id)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DataProviderRecord? Provider { get; init; }
}
public sealed record ParquetRecord(string Id, string Path, TextExpressionRecord? PathExpression = null) : StepRecord(Id);
public sealed record CsvOutputRecord(string Id, string Path, string Delimiter = ",", bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepRecord(Id);
public sealed record ParquetInputRecord(string Id, string Path, ColumnRecord[] Schema, TextExpressionRecord? PathExpression = null) : StepRecord(Id);
public sealed record ExcelInputRecord(string Id, string Path, ColumnRecord[] Schema, string Sheet, bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepRecord(Id);
public sealed record ExcelOutputRecord(string Id, string Path, string Sheet, bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepRecord(Id);
public sealed record ApiInputRecord(string Id, string Url, ColumnRecord[] Schema, string DataPath = "", string Method = "GET",
    string Format = "auto", string Authentication = "none", string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null,
    string? NextPath = null, bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null) : StepRecord(Id);
public sealed record PostgresInputRecord(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, ColumnRecord[] Schema) : StepRecord(Id);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "providerType")]
[JsonDerivedType(typeof(CsvProviderRecord), "csv")]
[JsonDerivedType(typeof(ExcelProviderRecord), "excel")]
[JsonDerivedType(typeof(ParquetProviderRecord), "parquet")]
[JsonDerivedType(typeof(ApiProviderRecord), "api")]
[JsonDerivedType(typeof(PostgresProviderRecord), "postgres")]
[JsonDerivedType(typeof(RabbitMqProviderRecord), "rabbitmq")]
public abstract record DataProviderRecord(string Id);
public sealed record CsvProviderRecord(string Id, string Path, ColumnRecord[] Schema, string Delimiter = ",", bool HasHeader = true,
    TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : DataProviderRecord(Id);
public sealed record ExcelProviderRecord(string Id, string Path, ColumnRecord[]? Schema = null, string Sheet = "Sheet1", bool HasHeader = true,
    TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : DataProviderRecord(Id);
public sealed record ParquetProviderRecord(string Id, string Path, ColumnRecord[]? Schema = null,
    TextExpressionRecord? PathExpression = null) : DataProviderRecord(Id);
public sealed record ApiProviderRecord(string Id, string Url, ColumnRecord[] Schema, string DataPath = "", string Method = "GET",
    string Format = "auto", string Authentication = "none", string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null, string? NextPath = null,
    bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null, int BatchSize = 0) : DataProviderRecord(Id);
public sealed record PostgresProviderRecord(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, ColumnRecord[] Schema, string WriteMode = "Insert", string Destination = "Direct",
    string? TargetSchema = null, string? TargetTable = null, string[]? ConflictColumns = null) : DataProviderRecord(Id);
public sealed record RabbitMqProviderRecord(string Id, string Host, string Port, string Username, string Password,
    string VirtualHost, string Queue, string Exchange, string RoutingKey, ColumnRecord[] Schema,
    int IdleTimeoutMilliseconds = 5000, string AcknowledgmentMode = "AfterDownstreamCommit",
    string InvalidMessageBehavior = "Fail", bool SslEnabled = false, bool PublishUpdateEvents = false) : DataProviderRecord(Id);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ComparisonRecord), "compare")]
[JsonDerivedType(typeof(NullRecord), "null")]
[JsonDerivedType(typeof(LogicalRecord), "logical")]
public abstract record PredicateRecord;
public sealed record ComparisonRecord(string Column, string Operator, string Value, TextExpressionRecord? ColumnExpression = null,
    TextExpressionRecord? ValueExpression = null, string? OperatorVariable = null) : PredicateRecord;
public sealed record NullRecord(string Column, bool IsNull, string? IsNullVariable = null) : PredicateRecord;
public sealed record LogicalRecord(string Operator, PredicateRecord[] Children) : PredicateRecord;
public sealed record IssueRecord(string BlockId, string Message);
public sealed record SchemaRecord(string BlockId, ColumnRecord[] Input, ColumnRecord[] Output);
public sealed record AnalysisRecord(IssueRecord[] Issues, SchemaRecord[] Schemas);
public sealed record DocumentRecord(string Name, DefinitionRecord Definition, JsonElement Workspace, Dictionary<string, Dictionary<string, string>> Environments,
    PipelineTriggerRecord[]? Triggers = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ScheduleTriggerRecord), "schedule")]
[JsonDerivedType(typeof(FileTriggerRecord), "file")]
[JsonDerivedType(typeof(PipelineCompletionTriggerRecord), "pipeline")]
[JsonDerivedType(typeof(RabbitMqStartTriggerRecord), "rabbitmqStart")]
[JsonDerivedType(typeof(RabbitMqStopTriggerRecord), "rabbitmqStop")]
public abstract record PipelineTriggerRecord(string Id);
public sealed record ScheduleTriggerRecord(string Id, string Schedule, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record FileTriggerRecord(string Id, string Path, string Change, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record PipelineCompletionTriggerRecord(string Id, string SourcePipelineId, string SourceEnvironment,
    string Result, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record RabbitMqStartTriggerRecord(string Id, DataProviderRecord Provider, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record RabbitMqStopTriggerRecord(string Id, DataProviderRecord Provider, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record SavedPipelineRecord(Guid Id, int Revision, DocumentRecord Document);
public sealed record PipelineSummaryRecord(Guid Id, string Name, int Revision, string[] Environments);
public sealed record RunRecord(Guid Id, Guid PipelineId, int Revision, string Environment, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long RowsRead, long RowsWritten, string? Error, string? BlockId,
    string Trigger = RunTriggers.Manual, string? PipelineName = null, string? TriggeredBy = null, long RowsRejected = 0,
    Guid? ParentRunId = null, string StopState = "None");
public sealed record RunSnapshotRecord(DefinitionRecord Definition, string Environment, Dictionary<string, string> Variables,
    string EngineVersion, string Trigger = RunTriggers.Manual, string? TriggeredBy = null);
public sealed record FinalizedRunOutput(string Name, long Size);
public sealed record ExecutionResultRecord(long RowsRead, long RowsWritten, long RowsRejected = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public FinalizedRunOutput? Output { get; init; }
    public FinalizedRunOutput[]? Outputs { get; init; }
}
public sealed record StepExecutionLogRecord(string StepId, string StepType, string Status, DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt = null, string? Error = null);

public static class RunTriggers
{
    private const string SchedulePrefix = "Scheduled:";
    private const string CompletionPrefix = "Pipeline:";
    private const string FilePrefix = "File:";
    private const string RabbitMqPrefix = "RabbitMQ:";

    public const string Manual = "Manual";
    public const string Retry = "Retry";
    public static string Scheduled(string alias) => $"{SchedulePrefix} {alias}";
    public static string PipelineCompleted(string triggerId, Guid runId, string result) => $"{CompletionPrefix} {triggerId}:{runId}:{result}";
    public static string FileChanged(string triggerId, string fingerprint) => $"{FilePrefix} {triggerId}:{fingerprint}";
    public static string RabbitMqStarted(string triggerId, string messageId) => $"{RabbitMqPrefix} {triggerId}:{messageId}";

    public static RunTriggerKind KindOf(string trigger)
    {
        if (trigger.StartsWith(SchedulePrefix, StringComparison.Ordinal)) return RunTriggerKind.Schedule;
        if (trigger.StartsWith(CompletionPrefix, StringComparison.Ordinal)) return RunTriggerKind.Completion;
        if (trigger.StartsWith(FilePrefix, StringComparison.Ordinal)) return RunTriggerKind.FileChange;
        if (trigger.StartsWith(RabbitMqPrefix, StringComparison.Ordinal)) return RunTriggerKind.MessageBroker;
        return RunTriggerKind.Other;
    }
}

public enum RunTriggerKind { Other, Schedule, Completion, FileChange, MessageBroker }

public static class DefinitionMapping
{
    public static Column MapTo(this ColumnRecord column) => new(column.Name, (ColumnType)column.Type, column.Nullable, column.Precision, column.Scale);
    public static ColumnRecord MapTo(this Column column) => new(column.Name, (ColumnTypeRecord)column.Type, column.Nullable, column.Precision, column.Scale);
    public static PipelineDefinition MapTo(this DefinitionRecord definition) => new(1, definition.Steps.Select(MapTo).ToArray());
    public static PipelineStep MapTo(this StepRecord step) => step switch
    {
        ReadRecord read => new ReadStep(read.Id, MapProvider(read.Provider),
            read.Criteria is null ? null : read.Criteria.MapTo(), read.MaxRecords,
            read.BatchSize, read.MaxBatchIntervalMilliseconds),
        WriteRecord write => new WriteStep(write.Id, MapProvider(write.Provider)),
        CsvRecord csv => new CsvStep(csv.Id, csv.Path, csv.Schema.Select(MapTo).ToArray(), csv.Delimiter, csv.HasHeader, csv.HasHeaderVariable),
        MapRecord map => new MapStep(map.Id, map.Mappings.Select(m => new ColumnMapping(m.Source, m.Target.MapTo(), m.Format)).ToArray()),
        FilterRecord filter => new FilterStep(filter.Id, filter.Criteria.MapTo()),
        ValidateRowsRecord validate => new ValidateRowsStep(validate.Id, validate.Rules.Select(r => new ValidationRule(r.Name, r.Criteria.MapTo())).ToArray(),
            Enum.Parse<InvalidRowAction>(validate.OnInvalid, true)),
        GroupAggregateRecord aggregate => new GroupAggregateStep(aggregate.Id, aggregate.GroupBy,
            aggregate.Aggregations.Select(a => new AggregateColumn(a.Source, a.Target.MapTo(), Enum.Parse<AggregateOperation>(a.Operation, true))).ToArray(),
            aggregate.MaxGroups, Enum.TryParse<AggregateMode>(aggregate.Mode, true, out var aggregateMode) ? aggregateMode : AggregateMode.WholeRun),
        LookupRecord lookup => new LookupStep(lookup.Id, lookup.Provider is not null ? "" : lookup.Path ?? "",
            (lookup.Provider is not null ? [] : lookup.Schema ?? []).Select(MapTo).ToArray(),
            lookup.Key, lookup.LookupKey, (lookup.Columns ?? []).Select(m => new LookupMapping(m.Source, m.Target.MapTo())).ToArray(),
            Enum.Parse<LookupMissingAction>(lookup.OnMissing, true), lookup.Provider is not null ? "," : lookup.Delimiter ?? ",",
            lookup.Provider is null ? null : MapProvider(lookup.Provider)),
        JoinRecord join => new JoinStep(join.Id, join.Provider is not null ? "" : join.Path ?? "",
            join.Provider is not null ? "" : join.Format ?? "csv",
            (join.Provider is not null ? [] : join.RightSchema ?? []).Select(MapTo).ToArray(),
            (join.Keys ?? []).Select(key => new JoinKeyPair(key.LeftColumn, key.RightColumn)).ToArray(),
            (join.Columns ?? []).Select(column => new JoinColumnMapping(column.Source, column.Target.MapTo())).ToArray(),
            Enum.Parse<JoinType>(join.JoinType, true), join.Provider is not null ? "," : join.Delimiter ?? ",",
            (join.Provider is not null) || (join.HasHeader ?? true),
            join.Provider is null ? null : MapProvider(join.Provider)),
        ParquetRecord parquet => new ParquetStep(parquet.Id, parquet.Path),
        CsvOutputRecord csv => new CsvOutputStep(csv.Id, csv.Path, csv.Delimiter, csv.HasHeader, csv.HasHeaderVariable),
        ParquetInputRecord parquet => new ParquetInputStep(parquet.Id, parquet.Path, parquet.Schema.Select(MapTo).ToArray()),
        ExcelInputRecord excel => new ExcelInputStep(excel.Id, excel.Path, excel.Schema.Select(MapTo).ToArray(), excel.Sheet, excel.HasHeader, excel.HasHeaderVariable),
        ExcelOutputRecord excel => new ExcelOutputStep(excel.Id, excel.Path, excel.Sheet, excel.HasHeader, excel.HasHeaderVariable),
        ApiInputRecord api => MapApi(api.Id, api),
        PostgresInputRecord postgres => new PostgresInputStep(postgres.Id, postgres.Host, postgres.Port, postgres.Database, postgres.Username,
            postgres.Password, postgres.SslMode, postgres.Query, postgres.Schema.Select(MapTo).ToArray()),
        _ => throw new ArgumentException("Unsupported step.")
    };

    public static IRowPredicate MapTo(this PredicateRecord predicate) => predicate switch
    {
        ComparisonRecord compare when compare.ColumnExpression is not null || compare.ValueExpression is not null => new DeferredComparisonPredicate(),
        ComparisonRecord compare => new ComparisonPredicate(compare.Column, Enum.Parse<ComparisonOperator>(compare.Operator, true), compare.Value),
        NullRecord check => new NullPredicate(check.Column, check.IsNull),
        LogicalRecord logical => new LogicalPredicate(Enum.Parse<LogicalOperator>(logical.Operator, true), logical.Children.Select(MapTo).ToArray()),
        _ => throw new ArgumentException("Unsupported expression.")
    };
    public static AnalysisRecord MapTo(this PipelineAnalysis analysis) => new(
        analysis.Issues.Select(i => new IssueRecord(i.BlockId, i.Message)).ToArray(),
        analysis.Schemas.Select(s => new SchemaRecord(s.BlockId, s.Input.Select(MapTo).ToArray(), s.Output.Select(MapTo).ToArray())).ToArray());

    private static DataProvider MapProvider(DataProviderRecord provider) => provider switch
    {
        CsvProviderRecord csv => new CsvDataProvider(csv.Id, csv.Path, csv.Schema.Select(MapTo).ToArray(), csv.Delimiter, csv.HasHeader, csv.HasHeaderVariable),
        ExcelProviderRecord excel => new ExcelDataProvider(excel.Id, excel.Path, excel.Schema?.Select(MapTo).ToArray(), excel.Sheet, excel.HasHeader, excel.HasHeaderVariable),
        ParquetProviderRecord parquet => new ParquetDataProvider(parquet.Id, parquet.Path, parquet.Schema?.Select(MapTo).ToArray()),
        ApiProviderRecord api => new ApiDataProvider(api.Id, api.Url, api.Schema.Select(MapTo).ToArray(), api.DataPath, api.Method,
            api.Format, api.Authentication, api.Username, api.Password, api.Token, api.ApiKeyName, api.ApiKey,
            api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope, api.NextPath, api.UseLinkHeader, api.Body, api.Headers,
            api.UseLinkHeaderVariable, api.BatchSize),
        PostgresProviderRecord postgres => new PostgresDataProvider(postgres.Id, postgres.Host, postgres.Port, postgres.Database, postgres.Username,
            postgres.Password, postgres.SslMode, postgres.Query, postgres.Schema.Select(MapTo).ToArray(), postgres.WriteMode ?? "Insert", postgres.Destination ?? "Direct",
            postgres.TargetSchema ?? "public", postgres.TargetTable ?? "", postgres.ConflictColumns ?? []),
        RabbitMqProviderRecord rabbit => new RabbitMqDataProvider(rabbit.Id, rabbit.Host, rabbit.Port, rabbit.Username, rabbit.Password,
            rabbit.VirtualHost, rabbit.Queue, rabbit.Exchange, rabbit.RoutingKey, rabbit.Schema.Select(MapTo).ToArray(),
            rabbit.IdleTimeoutMilliseconds, rabbit.AcknowledgmentMode, rabbit.InvalidMessageBehavior, rabbit.SslEnabled,
            rabbit.PublishUpdateEvents),
        _ => throw new ArgumentException("Unsupported data provider.")
    };

    public static ReadCriteria MapTo(this ReadCriteriaRecord criteria) => criteria switch
    {
        RowReadCriteriaRecord row => ReadCriteria.Match(row.Predicate.MapTo()),
        EndOfInputReadCriteriaRecord => ReadCriteria.EndOfInput,
        ManualStopReadCriteriaRecord => ReadCriteria.ManualStop,
        LogicalReadCriteriaRecord logical => new(
            Enum.Parse<ReadCriteriaKind>(logical.Operator, true), Children: logical.Children.Select(MapTo).ToArray()),
        _ => throw new ArgumentException("Unsupported Read criterion.")
    };

    private static ApiInputStep MapApi(string id, ApiInputRecord api) => new(id, api.Url, api.Schema.Select(MapTo).ToArray(), api.DataPath, api.Method,
        api.Format, api.Authentication, api.Username, api.Password, api.Token, api.ApiKeyName, api.ApiKey,
        api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope, api.NextPath, api.UseLinkHeader, api.Body, api.Headers, api.UseLinkHeaderVariable);

}

internal sealed class DeferredComparisonPredicate : IRowPredicate
{
    public bool Evaluate(IReadOnlyDictionary<string, object?> row, Column[] schema) =>
        throw new InvalidOperationException("Resolve comparison expressions before execution.");
    public void Validate(Column[] schema, List<PipelineIssue> issues, string blockId, int depth) { }
}
