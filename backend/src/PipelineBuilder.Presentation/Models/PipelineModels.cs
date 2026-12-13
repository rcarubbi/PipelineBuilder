using System.Text.Json;
using System.Text.Json.Serialization;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.UseCases.Runs;

namespace PipelineBuilder.Presentation.Models;

public sealed record ColumnModel(string Name, ColumnTypeRecord Type, bool Nullable = false, int Precision = 18, int Scale = 2,
    string? TypeVariable = null, string? NullableVariable = null, string? PrecisionVariable = null, string? ScaleVariable = null)
{
    public ColumnRecord MapTo() => new(Name, Type, Nullable, Precision, Scale, TypeVariable, NullableVariable, PrecisionVariable, ScaleVariable);
    public static ColumnModel MapFrom(ColumnRecord column) => new(column.Name, column.Type, column.Nullable, column.Precision, column.Scale,
        column.TypeVariable, column.NullableVariable, column.PrecisionVariable, column.ScaleVariable);
}
public sealed record MappingModel(string Source, ColumnModel Target, string? Format = null);
public sealed record DefinitionModel([property: JsonRequired] int FormatVersion, StepModel[] Steps, VariableRecord[]? Variables = null, string[]? SecretNames = null)
{
    public DefinitionRecord MapTo() => new(FormatVersion, Steps?.Select(s => s?.MapTo()!).ToArray()!, Variables, SecretNames);
    public static DefinitionModel MapFrom(DefinitionRecord definition) => new(definition.FormatVersion, definition.Steps.Select(StepModel.MapFrom).ToArray(), definition.Variables, definition.SecretNames);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ReadModel), "read")]
[JsonDerivedType(typeof(WriteModel), "write")]
[JsonDerivedType(typeof(MapModel), "map")]
[JsonDerivedType(typeof(FilterModel), "filter")]
[JsonDerivedType(typeof(ValidateRowsModel), "validateRows")]
[JsonDerivedType(typeof(GroupAggregateModel), "groupAggregate")]
[JsonDerivedType(typeof(LookupModel), "lookup")]
[JsonDerivedType(typeof(JoinModel), "join")]
public abstract record StepModel(string Id)
{
    public abstract StepRecord MapTo();
    public static StepModel MapFrom(StepRecord step) => step switch
    {
        ReadRecord read => new ReadModel(read.Id, read.Provider, read.Criteria, read.MaxRecords,
            read.BatchSize, read.MaxBatchIntervalMilliseconds),
        WriteRecord write => new WriteModel(write.Id, write.Provider),
        MapRecord map => new MapModel(map.Id, map.Mappings.Select(m => new MappingModel(m.Source, ColumnModel.MapFrom(m.Target), m.Format)).ToArray()),
        FilterRecord filter => new FilterModel(filter.Id, PredicateModel.MapFrom(filter.Criteria)),
        ValidateRowsRecord validate => new ValidateRowsModel(validate.Id, validate.Rules.Select(r => new ValidationRuleModel(r.Name, PredicateModel.MapFrom(r.Criteria))).ToArray(), validate.OnInvalid),
        GroupAggregateRecord aggregate => new GroupAggregateModel(aggregate.Id, aggregate.GroupBy,
            aggregate.Aggregations.Select(item => new AggregationModel(item.Operation, ColumnModel.MapFrom(item.Target), item.Source)).ToArray(),
            aggregate.MaxGroups, aggregate.Mode),
        LookupRecord lookup => new LookupModel(lookup.Id, lookup.Provider, lookup.Key, lookup.LookupKey,
            lookup.Columns?.Select(mapping => new MappingModel(mapping.Source, ColumnModel.MapFrom(mapping.Target))).ToArray(), lookup.OnMissing),
        JoinRecord join => new JoinModel(join.Id, join.Provider,
            join.Keys?.Select(key => new JoinKeyModel(key.LeftColumn, key.RightColumn)).ToArray(),
            join.Columns?.Select(column => new JoinColumnModel(column.Source, ColumnModel.MapFrom(column.Target))).ToArray(), join.JoinType),
        _ => throw new ArgumentException("Unsupported step.")
    };
}
public sealed record MapModel(string Id, MappingModel[] Mappings) : StepModel(Id)
{
    public override StepRecord MapTo() => new MapRecord(Id, Mappings?.Select(m => m is null ? null! : new MappingRecord(m.Source, m.Target?.MapTo()!, m.Format)).ToArray()!);
}
public sealed record FilterModel(string Id, PredicateModel Criteria) : StepModel(Id)
{
    public override StepRecord MapTo() => new FilterRecord(Id, Criteria?.MapTo()!);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ComparisonModel), "compare")]
[JsonDerivedType(typeof(NullModel), "null")]
[JsonDerivedType(typeof(LogicalModel), "logical")]
public abstract record PredicateModel
{
    public abstract PredicateRecord MapTo();
    public static PredicateModel MapFrom(PredicateRecord predicate) => predicate switch
    {
        ComparisonRecord compare => new ComparisonModel(compare.Column, compare.Operator, compare.Value, compare.ColumnExpression, compare.ValueExpression, compare.OperatorVariable),
        NullRecord check => new NullModel(check.Column, check.IsNull, check.IsNullVariable, check.ColumnExpression),
        LogicalRecord logical => new LogicalModel(logical.Operator, logical.Children.Select(MapFrom).ToArray()),
        _ => throw new ArgumentException("Unsupported expression.")
    };
}
public sealed record ComparisonModel(string Column, string Operator, string Value, TextExpressionRecord? ColumnExpression = null,
    TextExpressionRecord? ValueExpression = null, string? OperatorVariable = null) : PredicateModel
{
    public override PredicateRecord MapTo() => new ComparisonRecord(Column, Operator, Value, ColumnExpression, ValueExpression, OperatorVariable);
}
public sealed record NullModel(string Column, [property: JsonRequired] bool IsNull, string? IsNullVariable = null,
    TextExpressionRecord? ColumnExpression = null) : PredicateModel
{
    public override PredicateRecord MapTo() => new NullRecord(Column, IsNull, IsNullVariable, ColumnExpression);
}
public sealed record LogicalModel(string Operator, PredicateModel[] Children) : PredicateModel
{
    public override PredicateRecord MapTo() => new LogicalRecord(Operator, Children?.Select(c => c?.MapTo()!).ToArray()!);
}

public sealed record DocumentModel(string Name, DefinitionModel Definition, [property: JsonRequired] JsonElement Workspace, Dictionary<string, Dictionary<string, string>> Environments)
{
    [JsonPropertyName("triggers")]
    public JsonElement? TriggerPayload
    {
        get => Triggers is null ? null : JsonSerializer.SerializeToElement(Triggers, typeof(PipelineTriggerRecord[]), TriggerJson.Options);
        init
        {
            if (value is null) Triggers = null;
            else if (value.Value.ValueKind == JsonValueKind.Array) Triggers = TriggerJson.Deserialize(value.Value);
            else Triggers = [];
        }
    }

    [JsonIgnore]
    public PipelineTriggerRecord[]? Triggers { get; private init; }

    public DocumentRecord MapTo() => new(Name, Definition?.MapTo()!, Workspace, Environments, Triggers);
    public static DocumentModel MapFrom(DocumentRecord document) => new(document.Name, DefinitionModel.MapFrom(document.Definition), document.Workspace, document.Environments)
    {
        Triggers = document.Triggers
    };

    private static class TriggerJson
    {
        public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
        {
            AllowOutOfOrderMetadataProperties = true,
        };

        public static PipelineTriggerRecord[] Deserialize(JsonElement payload) =>
            payload.ValueKind != JsonValueKind.Array ? [] : payload.EnumerateArray().Select(Parse).ToArray();

        // Unreadable triggers are kept as UnsupportedTriggerRecord so the trigger validator reports them instead of dropping them.
        private static PipelineTriggerRecord Parse(JsonElement item)
        {
            try { return item.Deserialize<PipelineTriggerRecord>(Options) ?? new UnsupportedTriggerRecord(""); }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                var id = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var value) &&
                    value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                return new UnsupportedTriggerRecord(id);
            }
        }
    }
}public sealed record SavePipelineRequest([property: JsonRequired] int ExpectedRevision, DocumentModel Document);
public sealed record PipelineResponse(Guid Id, int Revision, DocumentModel Document)
{
    public static PipelineResponse MapFrom(SavedPipelineRecord pipeline) => new(pipeline.Id, pipeline.Revision, DocumentModel.MapFrom(pipeline.Document));
}
public sealed record PipelineSummaryResponse(Guid Id, string Name, int Revision, string[] Environments)
{
    public static PipelineSummaryResponse MapFrom(PipelineSummaryRecord pipeline) => new(pipeline.Id, pipeline.Name, pipeline.Revision, pipeline.Environments);
}
public sealed record PipelineListResponse(PipelineSummaryResponse[] Pipelines, int Page, bool HasMore, int TotalCount);
public sealed record DeletePipelineResponse(bool Deleted);
public sealed record IssueModel(string BlockId, string Message);
public sealed record SchemaModel(string BlockId, ColumnModel[] Input, ColumnModel[] Output);
public sealed record AnalysisResponse(IssueModel[] Issues, SchemaModel[] Schemas)
{
    public static AnalysisResponse MapFrom(AnalysisRecord analysis) => new(analysis.Issues.Select(i => new IssueModel(i.BlockId, i.Message)).ToArray(),
        analysis.Schemas.Select(s => new SchemaModel(s.BlockId, s.Input.Select(ColumnModel.MapFrom).ToArray(), s.Output.Select(ColumnModel.MapFrom).ToArray())).ToArray());
}
public sealed record AggregationModel(string Operation, ColumnModel Target, string? Source = null);
public sealed record GroupAggregateModel(string Id, string[] GroupBy, AggregationModel[] Aggregations, int MaxGroups = 10000,
    string Mode = "wholeRun") : StepModel(Id)
{
    public override StepRecord MapTo() => new GroupAggregateRecord(Id, GroupBy,
        Aggregations?.Select(item => new AggregationRecord(item.Operation, item.Source, item.Target.MapTo())).ToArray()!, MaxGroups, Mode);
}
public sealed record LookupModel(string Id, DataProviderRecord Provider, string Key = "", string LookupKey = "",
    MappingModel[]? Columns = null, string OnMissing = "Fail") : StepModel(Id)
{
    public override StepRecord MapTo() => new LookupRecord(Id, Provider, Key, LookupKey,
        Columns?.Select(mapping => new MappingRecord(mapping.Source, mapping.Target.MapTo())).ToArray(), OnMissing);
}
public sealed record JoinKeyModel(string LeftColumn, string RightColumn);
public sealed record JoinColumnModel(string Source, ColumnModel Target);
public sealed record JoinModel(string Id, DataProviderRecord Provider, JoinKeyModel[]? Keys = null, JoinColumnModel[]? Columns = null,
    string JoinType = "Left") : StepModel(Id)
{
    public override StepRecord MapTo() => new JoinRecord(Id, Provider,
        Keys?.Select(key => new JoinKeyRecord(key.LeftColumn, key.RightColumn)).ToArray(),
        Columns?.Select(column => new JoinColumnRecord(column.Source, column.Target?.MapTo()!)).ToArray(), JoinType);
}public sealed record ReadModel(string Id, DataProviderRecord Provider, ReadCriteriaRecord? Criteria = null,
    long? MaxRecords = null, int BatchSize = 0, int MaxBatchIntervalMilliseconds = 1000) : StepModel(Id)
{
    public override StepRecord MapTo() => new ReadRecord(Id, Provider, Criteria, MaxRecords, BatchSize,
        MaxBatchIntervalMilliseconds);
}
public sealed record WriteModel(string Id, DataProviderRecord Provider) : StepModel(Id)
{
    public override StepRecord MapTo() => new WriteRecord(Id, Provider);
}
public sealed record ValidationRuleModel(string Name, PredicateModel Criteria);
public sealed record ValidateRowsModel(string Id, ValidationRuleModel[] Rules, string OnInvalid = "Fail") : StepModel(Id)
{
    public override StepRecord MapTo() => new ValidateRowsRecord(Id, Rules.Select(r => new ValidationRuleRecord(r.Name, r.Criteria.MapTo())).ToArray(), OnInvalid);
}
public sealed record ValidateEnvironmentRequest(DocumentModel Document, string Environment);
public sealed record ValidateEnvironmentResponse(bool Valid);
public sealed record DiscoverSchemaRequest(string Path = "", string Delimiter = ",", bool HasHeader = true, string Format = "csv", string? Sheet = null,
    ApiDiscoveryRecord? Api = null, PostgresDiscoveryRecord? Postgres = null, Guid? PipelineId = null, string? Environment = null,
    SqlServerDiscoveryRecord? SqlServer = null, SqliteDiscoveryRecord? Sqlite = null,
    OracleDiscoveryRecord? Oracle = null, MongoDiscoveryRecord? Mongo = null);
public sealed record DiscoverSchemaResponse(ColumnModel[] Schema, int SampleLimit, string[]? DataPaths = null);
public sealed record SetPipelineSecretRequest([property: JsonRequired] string Value);
public sealed record SetPipelineSecretResponse(bool Saved);
public sealed record DeletePipelineSecretResponse(bool Deleted);
public sealed record PipelineSecretResponse(string Name, bool Configured, string[] ReferencedBy)
{
    public static PipelineSecretResponse MapFrom(PipelineSecretRecord secret) =>
        new(secret.Name, secret.Configured, secret.ReferencedBy);
}
public sealed record PipelineSecretListResponse(PipelineSecretResponse[] Secrets);
public sealed record StartRunRequest([property: JsonRequired] Guid PipelineId, [property: JsonRequired] int Revision, string Environment);
public sealed record RunHistoryResponse(RunResponse[] Runs, int Page, bool HasMore, int TotalCount, string? PipelineName = null);
public sealed record StepExecutionLogResponse(string StepId, string StepType, string Status, DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt, string? Error);
public sealed record RunResponse(Guid Id, Guid PipelineId, int Revision, string Environment, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long RowsRead, long RowsWritten, string? Error, string? BlockId, string Trigger,
    string? PipelineName = null, string? TriggeredBy = null, long RowsRejected = 0, StepExecutionLogResponse[]? StepLogs = null,
    Guid? ParentRunId = null, string StopState = RunStopStates.None)
{
    public static RunResponse MapFrom(RunRecord run) => new(run.Id, run.PipelineId, run.Revision, run.Environment, run.Status,
        run.CreatedAt, run.StartedAt, run.FinishedAt, run.RowsRead, run.RowsWritten, run.Error, run.BlockId, run.Trigger,
        run.PipelineName, run.TriggeredBy, run.RowsRejected, [], run.ParentRunId, run.StopState);

    public static RunResponse MapFrom(GetRunOutput output) =>
        MapFrom(output.Run) with { StepLogs = output.StepLogs.Select(step =>
            new StepExecutionLogResponse(step.StepId, step.StepType, step.Status, step.StartedAt, step.FinishedAt, step.Error)).ToArray() };
}
