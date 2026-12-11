using System.Text.Json;
using System.Text.Json.Serialization;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Application.Contracts;

public sealed record ColumnRecord(string Name, ColumnTypeRecord Type, bool Nullable = false, int Precision = 18, int Scale = 2,
    string? TypeVariable = null, string? NullableVariable = null, string? PrecisionVariable = null, string? ScaleVariable = null);
public enum ColumnTypeRecord { String, Boolean, Int64, Decimal, Double, Date, Timestamp }
public sealed record MappingRecord(string Source, ColumnRecord Target, string? Format = null);
public sealed record DefinitionRecord(int FormatVersion, StepRecord[] Steps, VariableRecord[]? Variables = null,
    EnvironmentExpressionRecord[]? EnvironmentExpressions = null);

public sealed record VariableRecord(string Name, TextExpressionRecord Value);
public sealed record EnvironmentExpressionRecord(string Environment, string Name, TextExpressionRecord Value);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TextLiteralRecord), "literal")]
[JsonDerivedType(typeof(TextConcatRecord), "concat")]
[JsonDerivedType(typeof(TextVariableRecord), "variable")]
[JsonDerivedType(typeof(TextEnvironmentRecord), "environment")]
[JsonDerivedType(typeof(TextUtcRecord), "utc")]
[JsonDerivedType(typeof(TextSecretRecord), "secret")]
public abstract record TextExpressionRecord(string Id);
public sealed record TextLiteralRecord(string Id, string Value) : TextExpressionRecord(Id);
public sealed record TextConcatRecord(string Id, TextExpressionRecord Left, TextExpressionRecord Right) : TextExpressionRecord(Id);
public sealed record TextVariableRecord(string Id, string Name) : TextExpressionRecord(Id);
public sealed record TextEnvironmentRecord(string Id, string Name) : TextExpressionRecord(Id);
public sealed record TextUtcRecord(string Id, string Format, TextExpressionRecord? FormatExpression = null) : TextExpressionRecord(Id);
public sealed record TextSecretRecord(string Id, string Name) : TextExpressionRecord(Id);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ReadRecord), StepTypes.Read)]
[JsonDerivedType(typeof(WriteRecord), StepTypes.Write)]
[JsonDerivedType(typeof(MapRecord), StepTypes.Map)]
[JsonDerivedType(typeof(FilterRecord), StepTypes.Filter)]
[JsonDerivedType(typeof(ValidateRowsRecord), StepTypes.ValidateRows)]
[JsonDerivedType(typeof(GroupAggregateRecord), StepTypes.GroupAggregate)]
[JsonDerivedType(typeof(LookupRecord), StepTypes.Lookup)]
[JsonDerivedType(typeof(JoinRecord), StepTypes.Join)]
public abstract record StepRecord(string Id)
{
    public virtual DataProviderRecord? ConnectedProvider => null;
}
public sealed record ReadRecord(string Id, DataProviderRecord Provider, ReadCriteriaRecord? Criteria = null,
    long? MaxRecords = null, int BatchSize = 0, int MaxBatchIntervalMilliseconds = 1000) : StepRecord(Id)
{
    public override DataProviderRecord? ConnectedProvider => Provider;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(RowReadCriteriaRecord), ReadCriteriaKinds.Row)]
[JsonDerivedType(typeof(EndOfInputReadCriteriaRecord), ReadCriteriaKinds.EndOfInput)]
[JsonDerivedType(typeof(ManualStopReadCriteriaRecord), ReadCriteriaKinds.ManualStop)]
[JsonDerivedType(typeof(LogicalReadCriteriaRecord), ReadCriteriaKinds.Logical)]
public abstract record ReadCriteriaRecord;
public sealed record RowReadCriteriaRecord(PredicateRecord Predicate) : ReadCriteriaRecord;
public sealed record EndOfInputReadCriteriaRecord : ReadCriteriaRecord;
public sealed record ManualStopReadCriteriaRecord : ReadCriteriaRecord;
public sealed record LogicalReadCriteriaRecord(string Operator, ReadCriteriaRecord[] Children) : ReadCriteriaRecord;
public sealed record WriteRecord(string Id, DataProviderRecord Provider) : StepRecord(Id)
{
    public override DataProviderRecord? ConnectedProvider => Provider;
}
public sealed record MapRecord(string Id, MappingRecord[] Mappings) : StepRecord(Id);
public sealed record FilterRecord(string Id, PredicateRecord Criteria) : StepRecord(Id);
public sealed record ValidationRuleRecord(string Name, PredicateRecord Criteria);
public sealed record ValidateRowsRecord(string Id, ValidationRuleRecord[] Rules, string OnInvalid = PipelineValues.InvalidRowFail) : StepRecord(Id);
public sealed record AggregationRecord(string Operation, string? Source, ColumnRecord Target);
public sealed record GroupAggregateRecord(string Id, string[] GroupBy, AggregationRecord[] Aggregations, int MaxGroups = 10000,
    string Mode = PipelineValues.AggregateWholeRun) : StepRecord(Id);
public sealed record LookupRecord(string Id, DataProviderRecord Provider, string Key = "", string LookupKey = "",
    MappingRecord[]? Columns = null, string OnMissing = PipelineValues.LookupFail) : StepRecord(Id)
{
    public override DataProviderRecord? ConnectedProvider => Provider;
}
public sealed record JoinKeyRecord(string LeftColumn, string RightColumn);
public sealed record JoinColumnRecord(string Source, ColumnRecord Target);
public sealed record JoinRecord(string Id, DataProviderRecord Provider, JoinKeyRecord[]? Keys = null, JoinColumnRecord[]? Columns = null,
    string JoinType = PipelineValues.JoinLeft) : StepRecord(Id)
{
    public override DataProviderRecord? ConnectedProvider => Provider;
}
public sealed record ApiDiscoveryRecord(string Id, string Url, ColumnRecord[] Schema, string DataPath = "", string Method = ProviderSettings.HttpGet,
    string Format = ProviderSettings.HttpFormatAuto, string Authentication = ProviderSettings.AuthenticationNone, string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null,
    string? NextPath = null, bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null)
{
    public HttpDataProvider MapToDomain() => new(Id, Url, Schema.Select(column => column.MapTo()).ToArray(), DataPath, Method,
        Format, Authentication, Username, Password, Token, ApiKeyName, ApiKey, OAuthTokenUrl, ClientId, ClientSecret, Scope,
        NextPath, UseLinkHeader, Body, Headers, UseLinkHeaderVariable);
}
public sealed record PostgresDiscoveryRecord(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, ColumnRecord[] Schema)
{
    public SqlDataProvider MapToDomain() => new(Id, Host, Port, Database, Username, Password, SslMode, Query,
        Schema.Select(column => column.MapTo()).ToArray());
}
public sealed record SqlServerDiscoveryRecord(string Id, string Host, string Port, string Database, string Username, string Password,
    string Query, ColumnRecord[] Schema, bool TrustServerCertificate = false)
{
    public SqlServerDataProvider MapToDomain() => new(Id, Host, Port, Database, Username, Password, Query,
        Schema.Select(column => column.MapTo()).ToArray(), TrustServerCertificate: TrustServerCertificate);
}
public sealed record SqliteDiscoveryRecord(string Id, string Path, string Query, ColumnRecord[] Schema)
{
    public SqliteDataProvider MapToDomain() => new(Id, Path, Query, Schema.Select(column => column.MapTo()).ToArray());
}
public sealed record OracleDiscoveryRecord(string Id, string Host, string Port, string ServiceName, string Username, string Password,
    string Query, ColumnRecord[] Schema, bool DisableTls = false)
{
    public OracleDataProvider MapToDomain() => new(Id, Host, Port, ServiceName, Username, Password, Query,
        Schema.Select(column => column.MapTo()).ToArray(), DisableTls: DisableTls);
}
public sealed record MongoDiscoveryRecord(string Id, string ConnectionUri, string Database, string Collection, string Query,
    ColumnRecord[] Schema, bool DisableTls = false)
{
    public MongoDataProvider MapToDomain() => new(Id, ConnectionUri, Database, Collection, Query,
        Schema.Select(column => column.MapTo()).ToArray(), DisableTls: DisableTls);
}
[JsonPolymorphic(TypeDiscriminatorPropertyName = "providerType")]
[JsonDerivedType(typeof(CsvProviderRecord), ProviderTypes.Csv)]
[JsonDerivedType(typeof(ExcelProviderRecord), ProviderTypes.Excel)]
[JsonDerivedType(typeof(ParquetProviderRecord), ProviderTypes.Parquet)]
[JsonDerivedType(typeof(ApiProviderRecord), ProviderTypes.Http)]
[JsonDerivedType(typeof(PostgresProviderRecord), ProviderTypes.Sql)]
[JsonDerivedType(typeof(SqlServerProviderRecord), ProviderTypes.SqlServer)]
[JsonDerivedType(typeof(SqliteProviderRecord), ProviderTypes.Sqlite)]
[JsonDerivedType(typeof(OracleProviderRecord), ProviderTypes.Oracle)]
[JsonDerivedType(typeof(MongoProviderRecord), ProviderTypes.Mongo)]
[JsonDerivedType(typeof(RabbitMqProviderRecord), ProviderTypes.Message)]
[JsonDerivedType(typeof(KafkaProviderRecord), ProviderTypes.Kafka)]
[JsonDerivedType(typeof(PluginProviderRecord), ProviderTypes.Plugin)]
public abstract record DataProviderRecord(string Id)
{
    [JsonIgnore]
    public abstract string Kind { get; }
    public abstract DataProvider MapToDomain();
}
public sealed record PluginProviderRecord(string Id, string ModuleId, string KindId, int ConfigVersion, JsonElement Config,
    ColumnRecord[] Schema) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Plugin;
    public override DataProvider MapToDomain() => new PluginDataProvider(Id, ModuleId, KindId, ConfigVersion,
        Config.ValueKind == JsonValueKind.Undefined ? "" : Config.GetRawText(), Schema.Select(column => column.MapTo()).ToArray());
}
public sealed record CsvProviderRecord(string Id, string Path, ColumnRecord[] Schema, string Delimiter = ",", bool HasHeader = true,
    TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null, TextExpressionRecord? DelimiterExpression = null) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Csv;
    public override DataProvider MapToDomain() => new CsvDataProvider(Id, Path, Schema.Select(column => column.MapTo()).ToArray(), Delimiter, HasHeader, HasHeaderVariable);
}
public sealed record ExcelProviderRecord(string Id, string Path, ColumnRecord[]? Schema = null, string Sheet = "Sheet1", bool HasHeader = true,
    TextExpressionRecord? PathExpression = null, string? HasHeaderVariable = null, TextExpressionRecord? SheetExpression = null) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Excel;
    public override DataProvider MapToDomain() => new ExcelDataProvider(Id, Path, Schema?.Select(column => column.MapTo()).ToArray(), Sheet, HasHeader, HasHeaderVariable);
}
public sealed record ParquetProviderRecord(string Id, string Path, ColumnRecord[]? Schema = null,
    TextExpressionRecord? PathExpression = null) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Parquet;
    public override DataProvider MapToDomain() => new ParquetDataProvider(Id, Path, Schema?.Select(column => column.MapTo()).ToArray());
}
public sealed record ApiProviderRecord(string Id, string Url, ColumnRecord[] Schema, string DataPath = "", string Method = ProviderSettings.HttpGet,
    string Format = ProviderSettings.HttpFormatAuto, string Authentication = ProviderSettings.AuthenticationNone, string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null, string? NextPath = null,
    bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null, int BatchSize = 0) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Http;
    public override DataProvider MapToDomain() => new HttpDataProvider(Id, Url, Schema.Select(column => column.MapTo()).ToArray(), DataPath, Method,
        Format, Authentication, Username, Password, Token, ApiKeyName, ApiKey, OAuthTokenUrl, ClientId, ClientSecret, Scope, NextPath,
        UseLinkHeader, Body, Headers, UseLinkHeaderVariable, BatchSize);
}
public sealed record PostgresProviderRecord(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, ColumnRecord[] Schema, string WriteMode = ProviderSettings.SqlWriteInsert,
    string Destination = ProviderSettings.SqlDestinationDirect,
    string? TargetSchema = null, string? TargetTable = null, string[]? ConflictColumns = null) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Sql;
    public override DataProvider MapToDomain() => new SqlDataProvider(Id, Host, Port, Database, Username, Password, SslMode, Query,
        Schema.Select(column => column.MapTo()).ToArray(), WriteMode, Destination, TargetSchema ?? ProviderSettings.SqlDefaultSchema,
        TargetTable ?? "", ConflictColumns ?? []);
}
public sealed record SqlServerProviderRecord(string Id, string Host, string Port, string Database, string Username, string Password,
    string Query, ColumnRecord[] Schema, string WriteMode = ProviderSettings.SqlWriteInsert,
    string Destination = ProviderSettings.SqlDestinationDirect, string TargetSchema = ProviderSettings.SqlServerDefaultSchema,
    string TargetTable = "", string[]? ConflictColumns = null, bool TrustServerCertificate = false) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.SqlServer;
    public override DataProvider MapToDomain() => new SqlServerDataProvider(Id, Host, Port, Database, Username, Password, Query,
        Schema.Select(column => column.MapTo()).ToArray(), WriteMode, Destination, TargetSchema, TargetTable, ConflictColumns ?? [], TrustServerCertificate);
}
public sealed record SqliteProviderRecord(string Id, string Path, string Query, ColumnRecord[] Schema,
    string WriteMode = ProviderSettings.SqlWriteInsert, string Destination = ProviderSettings.SqlDestinationDirect,
    string TargetTable = "", string[]? ConflictColumns = null) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Sqlite;
    public override DataProvider MapToDomain() => new SqliteDataProvider(Id, Path, Query,
        Schema.Select(column => column.MapTo()).ToArray(), WriteMode, Destination, TargetTable, ConflictColumns ?? []);
}
public sealed record OracleProviderRecord(string Id, string Host, string Port, string ServiceName, string Username, string Password,
    string Query, ColumnRecord[] Schema, string WriteMode = ProviderSettings.SqlWriteInsert,
    string TargetSchema = "", string TargetTable = "", string[]? ConflictColumns = null, bool DisableTls = false) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Oracle;
    public override DataProvider MapToDomain() => new OracleDataProvider(Id, Host, Port, ServiceName, Username, Password, Query,
        Schema.Select(column => column.MapTo()).ToArray(), WriteMode, TargetSchema, TargetTable, ConflictColumns ?? [], DisableTls);
}
public sealed record MongoProviderRecord(string Id, string ConnectionUri, string Database, string Collection, string Query,
    ColumnRecord[] Schema, string WriteMode = ProviderSettings.MongoWriteInsert, string[]? KeyColumns = null, bool DisableTls = false) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Mongo;
    public override DataProvider MapToDomain() => new MongoDataProvider(Id, ConnectionUri, Database, Collection, Query,
        Schema.Select(column => column.MapTo()).ToArray(), WriteMode, KeyColumns ?? [], DisableTls);
}
public sealed record RabbitMqProviderRecord(string Id, string Host, string Port, string Username, string Password,
    string VirtualHost, string Queue, string Exchange, string RoutingKey, ColumnRecord[] Schema,
    int IdleTimeoutMilliseconds = 5000, string AcknowledgmentMode = ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit,
    string InvalidMessageBehavior = ProviderSettings.MessageInvalidFail, bool SslEnabled = false, bool PublishUpdateEvents = false) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Message;
    public override DataProvider MapToDomain() => new MessageDataProvider(Id, Host, Port, Username, Password, VirtualHost, Queue, Exchange,
        RoutingKey, Schema.Select(column => column.MapTo()).ToArray(), IdleTimeoutMilliseconds, AcknowledgmentMode,
        InvalidMessageBehavior, SslEnabled, PublishUpdateEvents);
}
public sealed record KafkaProviderRecord(string Id, string BootstrapServers, string Topic, string GroupId, ColumnRecord[] Schema,
    string SecurityProtocol = "Plaintext", string SaslMechanism = "Plain", string Username = "", string Password = "",
    string InitialOffset = "Latest", int IdleTimeoutMilliseconds = 5000,
    string AcknowledgmentMode = ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit,
    string InvalidMessageBehavior = ProviderSettings.MessageInvalidFail, bool PublishUpdateEvents = false,
    string? KeyColumn = null) : DataProviderRecord(Id)
{
    public override string Kind => ProviderTypes.Kafka;
    public override DataProvider MapToDomain() => new KafkaDataProvider(Id, BootstrapServers, Topic, GroupId,
        Schema.Select(column => column.MapTo()).ToArray(), SecurityProtocol, SaslMechanism, Username, Password,
        InitialOffset, IdleTimeoutMilliseconds, AcknowledgmentMode, InvalidMessageBehavior, PublishUpdateEvents, KeyColumn);
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ComparisonRecord), PredicateKinds.Comparison)]
[JsonDerivedType(typeof(NullRecord), PredicateKinds.Null)]
[JsonDerivedType(typeof(LogicalRecord), PredicateKinds.Logical)]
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
[JsonDerivedType(typeof(ScheduleTriggerRecord), PipelineTriggerTypes.Schedule)]
[JsonDerivedType(typeof(FileTriggerRecord), PipelineTriggerTypes.File)]
[JsonDerivedType(typeof(PipelineCompletionTriggerRecord), PipelineTriggerTypes.Pipeline)]
[JsonDerivedType(typeof(ReactiveStartTriggerRecord), PipelineTriggerTypes.MessageStart)]
[JsonDerivedType(typeof(ReactiveStopTriggerRecord), PipelineTriggerTypes.MessageStop)]
public abstract record PipelineTriggerRecord(string Id);
public sealed record ScheduleTriggerRecord(string Id, string Schedule, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record FileTriggerRecord(string Id, string Path, string Change, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record PipelineCompletionTriggerRecord(string Id, string SourcePipelineId, string SourceEnvironment,
    string Result, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record ReactiveStartTriggerRecord(string Id, DataProviderRecord Provider, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record ReactiveStopTriggerRecord(string Id, DataProviderRecord Provider, string[] Environments) : PipelineTriggerRecord(Id);
public sealed record UnsupportedTriggerRecord(string Id) : PipelineTriggerRecord(Id);
public sealed record SavedPipelineRecord(Guid Id, int Revision, DocumentRecord Document);
public sealed record PipelineSummaryRecord(Guid Id, string Name, int Revision, string[] Environments);
public static class RunStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Stopped = "Stopped";
    public const string Interrupted = "Interrupted";
}

public static class RunStopStates
{
    public const string None = "None";
    public const string Requested = "Requested";
    public const string Completed = "Completed";
}

public sealed record RunRecord(Guid Id, Guid PipelineId, int Revision, string Environment, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, long RowsRead, long RowsWritten, string? Error, string? BlockId,
    string Trigger = RunTriggers.Manual, string? PipelineName = null, string? TriggeredBy = null, long RowsRejected = 0,
    Guid? ParentRunId = null, string StopState = RunStopStates.None);
public sealed record RunSnapshotRecord(DefinitionRecord Definition, string Environment, Dictionary<string, string> Variables,
    string EngineVersion, string Trigger = RunTriggers.Manual, string? TriggeredBy = null,
    ReactiveStopTriggerRecord[]? StopTriggers = null, bool IsContinuous = false,
    EnvironmentExpressionRecord[]? EnvironmentExpressions = null,
    VariableRecord[]? VariableExpressions = null);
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
    private const string KafkaPrefix = "Kafka:";
    private const string PluginPrefix = "Plugin:";

    public const string Manual = "Manual";
    public const string Retry = "Retry";
    public static string Scheduled(string alias) => $"{SchedulePrefix} {alias}";
    public static string PipelineCompleted(string triggerId, Guid runId, string result) => $"{CompletionPrefix} {triggerId}:{runId}:{result}";
    public static string FileChanged(string triggerId, string fingerprint) => $"{FilePrefix} {triggerId}:{fingerprint}";
    public static string RabbitMqStarted(string triggerId, string messageId) => $"{RabbitMqPrefix} {triggerId}:{messageId}";
    public static string KafkaStarted(string triggerId, string topic, int partition, long offset) =>
        $"{KafkaPrefix} {triggerId}:{topic}:{partition}:{offset}";
    public static string PluginStarted(string moduleId, string kindId, string triggerId, string environment, string eventIdentity) =>
        $"{PluginPrefix} {moduleId}/{kindId}:{triggerId}:{environment}:{eventIdentity}";

    public static RunTriggerKind KindOf(string trigger)
    {
        if (trigger.StartsWith(SchedulePrefix, StringComparison.Ordinal)) return RunTriggerKind.Schedule;
        if (trigger.StartsWith(CompletionPrefix, StringComparison.Ordinal)) return RunTriggerKind.Completion;
        if (trigger.StartsWith(FilePrefix, StringComparison.Ordinal)) return RunTriggerKind.FileChange;
        if (trigger.StartsWith(RabbitMqPrefix, StringComparison.Ordinal)) return RunTriggerKind.MessageBroker;
        if (trigger.StartsWith(KafkaPrefix, StringComparison.Ordinal)) return RunTriggerKind.MessageBroker;
        if (trigger.StartsWith(PluginPrefix, StringComparison.Ordinal)) return RunTriggerKind.MessageBroker;
        return RunTriggerKind.Other;
    }
}

public enum RunTriggerKind { Other, Schedule, Completion, FileChange, MessageBroker }
