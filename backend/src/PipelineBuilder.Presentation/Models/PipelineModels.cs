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
public sealed record DefinitionModel([property: JsonRequired] int FormatVersion, StepModel[] Steps, VariableRecord[]? Variables = null)
{
    public DefinitionRecord MapTo() => new(FormatVersion, Steps?.Select(s => s?.MapTo()!).ToArray()!, Variables);
    public static DefinitionModel MapFrom(DefinitionRecord definition) => new(definition.FormatVersion, definition.Steps.Select(StepModel.MapFrom).ToArray(), definition.Variables);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ReadModel), "read")]
[JsonDerivedType(typeof(WriteModel), "write")]
[JsonDerivedType(typeof(CsvModel), "csv")]
[JsonDerivedType(typeof(MapModel), "map")]
[JsonDerivedType(typeof(FilterModel), "filter")]
[JsonDerivedType(typeof(ValidateRowsModel), "validateRows")]
[JsonDerivedType(typeof(GroupAggregateModel), "groupAggregate")]
[JsonDerivedType(typeof(LookupModel), "lookup")]
[JsonDerivedType(typeof(JoinModel), "join")]
[JsonDerivedType(typeof(ParquetModel), "parquet")]
[JsonDerivedType(typeof(CsvOutputModel), "csvOutput")]
[JsonDerivedType(typeof(ParquetInputModel), "parquetInput")]
[JsonDerivedType(typeof(ExcelInputModel), "excelInput")]
[JsonDerivedType(typeof(ExcelOutputModel), "excelOutput")]
[JsonDerivedType(typeof(ApiInputModel), "apiInput")]
[JsonDerivedType(typeof(PostgresInputModel), "postgresInput")]
public abstract record StepModel(string Id)
{
    public abstract StepRecord MapTo();
    public static StepModel MapFrom(StepRecord step) => step switch
    {
        ReadRecord read => new ReadModel(read.Id, read.Provider, read.Criteria, read.MaxRecords,
            read.BatchSize, read.MaxBatchIntervalMilliseconds),
        WriteRecord write => new WriteModel(write.Id, write.Provider),
        CsvRecord csv => new CsvModel(csv.Id, csv.Path, csv.Schema.Select(ColumnModel.MapFrom).ToArray(), csv.Delimiter, csv.HasHeader, csv.PathExpression, csv.HasHeaderVariable),
        MapRecord map => new MapModel(map.Id, map.Mappings.Select(m => new MappingModel(m.Source, ColumnModel.MapFrom(m.Target), m.Format)).ToArray()),
        FilterRecord filter => new FilterModel(filter.Id, PredicateModel.MapFrom(filter.Criteria)),
        ValidateRowsRecord validate => new ValidateRowsModel(validate.Id, validate.Rules.Select(r => new ValidationRuleModel(r.Name, PredicateModel.MapFrom(r.Criteria))).ToArray(), validate.OnInvalid),
        GroupAggregateRecord aggregate => new GroupAggregateModel(aggregate.Id, aggregate.GroupBy,
            aggregate.Aggregations.Select(item => new AggregationModel(item.Operation, ColumnModel.MapFrom(item.Target), item.Source)).ToArray(),
            aggregate.MaxGroups, aggregate.Mode),
        LookupRecord lookup => new LookupModel(lookup.Id, lookup.Path, lookup.Schema?.Select(ColumnModel.MapFrom).ToArray(), lookup.Key, lookup.LookupKey,
            lookup.Columns?.Select(mapping => new MappingModel(mapping.Source, ColumnModel.MapFrom(mapping.Target))).ToArray(),
            lookup.OnMissing, lookup.Delimiter, lookup.PathExpression, lookup.Provider),
        JoinRecord join => new JoinModel(join.Id, join.Path, join.Format, join.RightSchema?.Select(ColumnModel.MapFrom).ToArray(),
            join.Keys?.Select(key => new JoinKeyModel(key.LeftColumn, key.RightColumn)).ToArray(),
            join.Columns?.Select(column => new JoinColumnModel(column.Source, ColumnModel.MapFrom(column.Target))).ToArray(),
            join.JoinType, join.Delimiter, join.HasHeader, join.PathExpression, join.Provider),
        ParquetRecord parquet => new ParquetModel(parquet.Id, parquet.Path, parquet.PathExpression),
        CsvOutputRecord csv => new CsvOutputModel(csv.Id, csv.Path, csv.Delimiter, csv.HasHeader, csv.PathExpression, csv.HasHeaderVariable),
        ParquetInputRecord parquet => new ParquetInputModel(parquet.Id, parquet.Path, parquet.Schema.Select(ColumnModel.MapFrom).ToArray(), parquet.PathExpression),
        ExcelInputRecord excel => new ExcelInputModel(excel.Id, excel.Path, excel.Schema.Select(ColumnModel.MapFrom).ToArray(), excel.Sheet, excel.HasHeader, excel.PathExpression, excel.HasHeaderVariable),
        ExcelOutputRecord excel => new ExcelOutputModel(excel.Id, excel.Path, excel.Sheet, excel.HasHeader, excel.PathExpression, excel.HasHeaderVariable),
        ApiInputRecord api => new ApiInputModel(api.Id, api.Url, api.Schema.Select(ColumnModel.MapFrom).ToArray(), api.DataPath,
            api.Method, api.Format, api.Authentication, api.Username, api.Password, api.Token, api.ApiKeyName, api.ApiKey,
            api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope, api.NextPath, api.UseLinkHeader, api.Body, api.Headers, api.UseLinkHeaderVariable),
        PostgresInputRecord postgres => new PostgresInputModel(postgres.Id, postgres.Host, postgres.Port, postgres.Database,
            postgres.Username, postgres.Password, postgres.SslMode, postgres.Query, postgres.Schema.Select(ColumnModel.MapFrom).ToArray()),
        _ => throw new ArgumentException("Unsupported step.")
    };
}
public sealed record CsvModel(string Id, string Path, ColumnModel[] Schema, string Delimiter = ",", bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new CsvRecord(Id, Path, Schema?.Select(c => c?.MapTo()!).ToArray()!, Delimiter, HasHeader, PathExpression, HasHeaderVariable);
}
public sealed record MapModel(string Id, MappingModel[] Mappings) : StepModel(Id)
{
    public override StepRecord MapTo() => new MapRecord(Id, Mappings?.Select(m => m is null ? null! : new MappingRecord(m.Source, m.Target?.MapTo()!, m.Format)).ToArray()!);
}
public sealed record FilterModel(string Id, PredicateModel Criteria) : StepModel(Id)
{
    public override StepRecord MapTo() => new FilterRecord(Id, Criteria?.MapTo()!);
}
public sealed record ParquetModel(string Id, string Path, TextExpressionRecord? PathExpression = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new ParquetRecord(Id, Path, PathExpression);
}
public sealed record CsvOutputModel(string Id, string Path, string Delimiter = ",", bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new CsvOutputRecord(Id, Path, Delimiter, HasHeader, PathExpression, HasHeaderVariable);
}
public sealed record ParquetInputModel(string Id, string Path, ColumnModel[] Schema, TextExpressionRecord? PathExpression = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new ParquetInputRecord(Id, Path, Schema?.Select(c => c?.MapTo()!).ToArray()!, PathExpression);
}
public sealed record ExcelInputModel(string Id, string Path, ColumnModel[] Schema, string Sheet, bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new ExcelInputRecord(Id, Path, Schema?.Select(c => c?.MapTo()!).ToArray()!, Sheet, HasHeader, PathExpression, HasHeaderVariable);
}
public sealed record ExcelOutputModel(string Id, string Path, string Sheet, bool HasHeader = true, TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new ExcelOutputRecord(Id, Path, Sheet, HasHeader, PathExpression, HasHeaderVariable);
}
public sealed record ApiInputModel(string Id, string Url, ColumnModel[] Schema, string DataPath = "", string Method = "GET",
    string Format = "auto", string Authentication = "none", string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null,
    string? NextPath = null, bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new ApiInputRecord(Id, Url, Schema?.Select(c => c.MapTo()).ToArray()!, DataPath,
        Method, Format, Authentication, Username, Password, Token, ApiKeyName, ApiKey, OAuthTokenUrl, ClientId, ClientSecret, Scope, NextPath, UseLinkHeader, Body, Headers, UseLinkHeaderVariable);
}
public sealed record PostgresInputModel(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, ColumnModel[] Schema) : StepModel(Id)
{
    public override StepRecord MapTo() => new PostgresInputRecord(Id, Host, Port, Database, Username, Password, SslMode, Query,
        Schema?.Select(c => c?.MapTo()!).ToArray()!);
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
        NullRecord check => new NullModel(check.Column, check.IsNull, check.IsNullVariable),
        LogicalRecord logical => new LogicalModel(logical.Operator, logical.Children.Select(MapFrom).ToArray()),
        _ => throw new ArgumentException("Unsupported expression.")
    };
}
public sealed record ComparisonModel(string Column, string Operator, string Value, TextExpressionRecord? ColumnExpression = null,
    TextExpressionRecord? ValueExpression = null, string? OperatorVariable = null) : PredicateModel
{
    public override PredicateRecord MapTo() => new ComparisonRecord(Column, Operator, Value, ColumnExpression, ValueExpression, OperatorVariable);
}
public sealed record NullModel(string Column, [property: JsonRequired] bool IsNull, string? IsNullVariable = null) : PredicateModel
{
    public override PredicateRecord MapTo() => new NullRecord(Column, IsNull, IsNullVariable);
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

    public static PipelineTriggerRecord[] Deserialize(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Array) return [];
        var triggers = new List<PipelineTriggerRecord>();
        foreach (var item in payload.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("type", out var discriminator) ||
                discriminator.ValueKind != JsonValueKind.String)
                continue;
            try
            {
                switch (discriminator.GetString())
                {
                    case "schedule":
                        if (item.Deserialize<ScheduleTriggerRecord>(Options) is { } schedule &&
                            !string.IsNullOrWhiteSpace(schedule.Id) &&
                            !string.IsNullOrWhiteSpace(schedule.Schedule) &&
                            schedule.Environments is { Length: > 0 } &&
                            schedule.Environments.All(environment => !string.IsNullOrWhiteSpace(environment)))
                            triggers.Add(schedule);
                        break;
                    case "file":
                        if (item.Deserialize<FileTriggerRecord>(Options) is { } file &&
                            !string.IsNullOrWhiteSpace(file.Id) &&
                            !string.IsNullOrWhiteSpace(file.Path) &&
                            file.Change is "added" or "updated" &&
                            file.Environments is { Length: > 0 } &&
                            file.Environments.All(environment => !string.IsNullOrWhiteSpace(environment)))
                            triggers.Add(file);
                        break;
                    case "pipeline":
                        if (item.Deserialize<PipelineCompletionTriggerRecord>(Options) is { } pipeline &&
                            !string.IsNullOrWhiteSpace(pipeline.Id) &&
                            Guid.TryParse(pipeline.SourcePipelineId, out _) &&
                            !string.IsNullOrWhiteSpace(pipeline.SourceEnvironment) &&
                            pipeline.Result is "Success" or "Error" &&
                            pipeline.Environments is { Length: > 0 } &&
                            pipeline.Environments.All(environment => !string.IsNullOrWhiteSpace(environment)))
                            triggers.Add(pipeline);
                        break;
                    case "rabbitmqStart":
                        if (item.Deserialize<RabbitMqStartTriggerRecord>(Options) is { Provider: RabbitMqProviderRecord startProvider } start &&
                            !string.IsNullOrWhiteSpace(start.Id) && !string.IsNullOrWhiteSpace(startProvider.Host) &&
                            !string.IsNullOrWhiteSpace(startProvider.Queue) && start.Environments is { Length: > 0 } &&
                            start.Environments.All(environment => !string.IsNullOrWhiteSpace(environment)))
                            triggers.Add(start);
                        break;
                    case "rabbitmqStop":
                        if (item.Deserialize<RabbitMqStopTriggerRecord>(Options) is { Provider: RabbitMqProviderRecord stopProvider } stop &&
                            !string.IsNullOrWhiteSpace(stop.Id) && !string.IsNullOrWhiteSpace(stopProvider.Host) &&
                            !string.IsNullOrWhiteSpace(stopProvider.Exchange) && !string.IsNullOrWhiteSpace(stopProvider.RoutingKey) &&
                            stop.Environments is { Length: > 0 } &&
                            stop.Environments.All(environment => !string.IsNullOrWhiteSpace(environment)))
                            triggers.Add(stop);
                        break;
                }
            }
            catch (JsonException)
            {
                // Ignore this malformed trigger while retaining the rest of the request.
            }
        }
        return triggers.ToArray();
        }
    }
}
public sealed record SavePipelineRequest([property: JsonRequired] int ExpectedRevision, DocumentModel Document);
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
public sealed record LookupModel(string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ColumnModel[]? Schema = null,
    string Key = "", string LookupKey = "", MappingModel[]? Columns = null, string OnMissing = "Fail",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Delimiter = null,
    TextExpressionRecord? PathExpression = null, DataProviderRecord? Provider = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new LookupRecord(Id, Path, Schema?.Select(column => column.MapTo()).ToArray(), Key, LookupKey,
        Columns?.Select(mapping => new MappingRecord(mapping.Source, mapping.Target.MapTo())).ToArray(), OnMissing, Delimiter, PathExpression)
        { Provider = Provider };
}
public sealed record JoinKeyModel(string LeftColumn, string RightColumn);
public sealed record JoinColumnModel(string Source, ColumnModel Target);
public sealed record JoinModel(string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Format = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ColumnModel[]? RightSchema = null,
    JoinKeyModel[]? Keys = null, JoinColumnModel[]? Columns = null, string JoinType = "Left",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Delimiter = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HasHeader = null,
    TextExpressionRecord? PathExpression = null, DataProviderRecord? Provider = null) : StepModel(Id)
{
    public override StepRecord MapTo() => new JoinRecord(Id, Path, Format,
        RightSchema?.Select(column => column?.MapTo()!).ToArray(),
        Keys?.Select(key => new JoinKeyRecord(key.LeftColumn, key.RightColumn)).ToArray(),
        Columns?.Select(column => new JoinColumnRecord(column.Source, column.Target?.MapTo()!)).ToArray(),
        JoinType, Delimiter, HasHeader, PathExpression) { Provider = Provider };
}
public sealed record ReadModel(string Id, DataProviderRecord Provider, ReadCriteriaRecord? Criteria = null,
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
    ApiInputRecord? Api = null, PostgresInputRecord? Postgres = null);
public sealed record DiscoverSchemaResponse(ColumnModel[] Schema, int SampleLimit, string[]? DataPaths = null);
public sealed record StartRunRequest([property: JsonRequired] Guid PipelineId, [property: JsonRequired] int Revision, string Environment);
public sealed record RunHistoryResponse(RunResponse[] Runs, int Page, bool HasMore, int TotalCount, string? PipelineName = null);
public sealed record StepExecutionLogResponse(string StepId, string StepType, string Status, DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt, string? Error);
public sealed record RunResponse(Guid Id, Guid PipelineId, int Revision, string Environment, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long RowsRead, long RowsWritten, string? Error, string? BlockId, string Trigger,
    string? PipelineName = null, string? TriggeredBy = null, long RowsRejected = 0, StepExecutionLogResponse[]? StepLogs = null,
    Guid? ParentRunId = null, string StopState = "None")
{
    public static RunResponse MapFrom(RunRecord run) => new(run.Id, run.PipelineId, run.Revision, run.Environment, run.Status,
        run.CreatedAt, run.StartedAt, run.FinishedAt, run.RowsRead, run.RowsWritten, run.Error, run.BlockId, run.Trigger,
        run.PipelineName, run.TriggeredBy, run.RowsRejected, [], run.ParentRunId, run.StopState);

    public static RunResponse MapFrom(GetRunOutput output) =>
        MapFrom(output.Run) with { StepLogs = output.StepLogs.Select(step =>
            new StepExecutionLogResponse(step.StepId, step.StepType, step.Status, step.StartedAt, step.FinishedAt, step.Error)).ToArray() };
}
