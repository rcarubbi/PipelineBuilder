namespace PipelineBuilder.Domain.Pipelines;

public enum ColumnType { String, Boolean, Int64, Decimal, Double, Date, Timestamp }
public sealed record Column(string Name, ColumnType Type, bool Nullable = false, int Precision = 18, int Scale = 2);
public sealed record ColumnMapping(string Source, Column Target, string? Format = null);
public abstract record PipelineStep(string Id)
{
    public virtual DataProvider? ConnectedProvider => null;
    public virtual bool IsInput => false;
    public virtual bool IsOutput => false;
}
public abstract record DataProvider(string Id)
{
    public virtual bool SupportsRead => false;
    public virtual bool SupportsWrite => false;
    public virtual bool SupportsReferenceRead => SupportsRead;
    public virtual bool SupportsManualStop => false;
    public virtual bool RequiresBatchedAcknowledgment => false;
    public virtual bool RequiresOnReceiptForWholeRun => false;
    public virtual bool RequiresHardRecordLimitForGrouping => false;
    public virtual int? MaximumWriteBatchSize => null;
    public virtual bool SupportsRunningAggregationOutput => true;
}
public sealed record PluginDataProvider(string Id, string ModuleId, string KindId, int ConfigVersion, string ConfigJson, Column[] Schema)
    : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => false;
    public override bool SupportsReferenceRead => false;
}
public sealed record CsvDataProvider(string Id, string Path, Column[] Schema, string Delimiter = ",", bool HasHeader = true,
    string? HasHeaderVariable = null) : DataProvider(Id), IFilePath, IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
}
public sealed record ExcelDataProvider(string Id, string Path, Column[]? Schema, string Sheet, bool HasHeader = true,
    string? HasHeaderVariable = null) : DataProvider(Id), IFilePath, IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
}
public sealed record ParquetDataProvider(string Id, string Path, Column[]? Schema) : DataProvider(Id), IFilePath, IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
}
public sealed record HttpDataProvider(string Id, string Url, Column[] Schema, string DataPath = "", string Method = ProviderSettings.HttpGet,
    string Format = ProviderSettings.HttpFormatAuto, string Authentication = ProviderSettings.AuthenticationNone, string? Username = null, string? Password = null,
    string? Token = null, string? ApiKeyName = null, string? ApiKey = null, string? OAuthTokenUrl = null,
    string? ClientId = null, string? ClientSecret = null, string? Scope = null, string? NextPath = null,
    bool UseLinkHeader = false, string? Body = null, Dictionary<string, string>? Headers = null,
    string? UseLinkHeaderVariable = null, int BatchSize = 0) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override int? MaximumWriteBatchSize => 1024;
    public override bool SupportsRunningAggregationOutput => false;
}
public sealed record SqlDataProvider(string Id, string Host, string Port, string Database, string Username, string Password,
    string SslMode, string Query, Column[] Schema, string WriteMode = ProviderSettings.SqlWriteInsert,
    string Destination = ProviderSettings.SqlDestinationDirect, string TargetSchema = ProviderSettings.SqlDefaultSchema,
    string TargetTable = "", string[]? ConflictColumns = null) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsRunningAggregationOutput => WriteMode == ProviderSettings.SqlWriteUpsert;
}
public sealed record SqlServerDataProvider(string Id, string Host, string Port, string Database, string Username, string Password,
    string Query, Column[] Schema, string WriteMode = ProviderSettings.SqlWriteInsert,
    string Destination = ProviderSettings.SqlDestinationDirect, string TargetSchema = ProviderSettings.SqlServerDefaultSchema,
    string TargetTable = "", string[]? ConflictColumns = null, bool TrustServerCertificate = false) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsRunningAggregationOutput => WriteMode == ProviderSettings.SqlWriteUpsert;
}
public sealed record SqliteDataProvider(string Id, string Path, string Query, Column[] Schema,
    string WriteMode = ProviderSettings.SqlWriteInsert, string Destination = ProviderSettings.SqlDestinationDirect,
    string TargetTable = "", string[]? ConflictColumns = null) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsRunningAggregationOutput => WriteMode == ProviderSettings.SqlWriteUpsert;
}
public sealed record OracleDataProvider(string Id, string Host, string Port, string ServiceName, string Username, string Password,
    string Query, Column[] Schema, string WriteMode = ProviderSettings.SqlWriteInsert,
    string TargetSchema = "", string TargetTable = "", string[]? ConflictColumns = null, bool DisableTls = false) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsRunningAggregationOutput => WriteMode == ProviderSettings.SqlWriteUpsert;
}
public sealed record MongoDataProvider(string Id, string ConnectionUri, string Database, string Collection, string Query,
    Column[] Schema, string WriteMode = ProviderSettings.MongoWriteInsert, string[]? KeyColumns = null, bool DisableTls = false) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsRunningAggregationOutput => WriteMode == ProviderSettings.MongoWriteUpsert;
}
public sealed record MessageDataProvider(string Id, string Host, string Port, string Username, string Password, string VirtualHost,
    string Queue, string Exchange, string RoutingKey, Column[] Schema, int IdleTimeoutMilliseconds = 5000,
    string AcknowledgmentMode = ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit,
    string InvalidMessageBehavior = ProviderSettings.MessageInvalidFail, bool SslEnabled = false,
    bool PublishUpdateEvents = false) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsManualStop => true;
    public override bool SupportsReferenceRead => false;
    public override bool RequiresBatchedAcknowledgment => AcknowledgmentMode == ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit;
    public override bool RequiresOnReceiptForWholeRun => AcknowledgmentMode != ProviderSettings.MessageAcknowledgmentOnReceipt;
    public override bool RequiresHardRecordLimitForGrouping => true;
    public override bool SupportsRunningAggregationOutput => PublishUpdateEvents;
}
public sealed record KafkaDataProvider(string Id, string BootstrapServers, string Topic, string GroupId, Column[] Schema,
    string SecurityProtocol = "Plaintext", string SaslMechanism = "Plain", string Username = "", string Password = "",
    string InitialOffset = "Latest", int IdleTimeoutMilliseconds = 5000,
    string AcknowledgmentMode = ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit,
    string InvalidMessageBehavior = ProviderSettings.MessageInvalidFail, bool PublishUpdateEvents = false,
    string? KeyColumn = null) : DataProvider(Id), IProviderSchema
{
    public override bool SupportsRead => true;
    public override bool SupportsWrite => true;
    public override bool SupportsManualStop => true;
    public override bool SupportsReferenceRead => false;
    public override bool RequiresBatchedAcknowledgment => AcknowledgmentMode == ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit;
    public override bool RequiresOnReceiptForWholeRun => AcknowledgmentMode != ProviderSettings.MessageAcknowledgmentOnReceipt;
    public override bool RequiresHardRecordLimitForGrouping => true;
    public override bool SupportsRunningAggregationOutput => PublishUpdateEvents;
}
public sealed record ReadStep(string Id, DataProvider Provider, ReadCriteria? Criteria = null,
    long? MaxRecords = null, int BatchSize = 0, int MaxBatchIntervalMilliseconds = 1000) : PipelineStep(Id)
{
    public override DataProvider? ConnectedProvider => Provider;
    public override bool IsInput => true;
    public ReadCriteria EffectiveCriteria => Criteria ?? ReadCriteria.EndOfInput;
}
public sealed record WriteStep(string Id, DataProvider Provider) : PipelineStep(Id)
{
    public override DataProvider? ConnectedProvider => Provider;
    public override bool IsOutput => true;
}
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
public enum JoinType { Inner, Left }
public sealed record JoinKeyPair(string LeftColumn, string RightColumn);
public sealed record JoinColumnMapping(string Source, Column Target);
public sealed record PipelineDefinition(int FormatVersion, PipelineStep[] Steps);
public sealed record PipelineExpressionValidationContext(string BlockId, List<PipelineIssue> Issues);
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
        if (definition.Steps is null)
        {
            issues.Add(new("", "A pipeline needs 2 to 100 steps."));
            return new(issues.ToArray(), []);
        }
        if (definition.Steps.Length is < 2 or > 100) issues.Add(new("", "A pipeline needs 2 to 100 steps."));
        if (definition.Steps.FirstOrDefault()?.IsInput != true || definition.Steps.LastOrDefault()?.IsOutput != true)
            issues.Add(new("", "Connect one input to one final output."));

        HashSet<string> ids = [];
        Column[] current = [];
        for (var index = 0; index < definition.Steps.Length; index++)
        {
            var step = definition.Steps[index];
            if (step is null)
            {
                issues.Add(new("", "Pipeline steps cannot be null."));
                continue;
            }
            var input = current;
            if (string.IsNullOrWhiteSpace(step.Id) || !ids.Add(step.Id))
                issues.Add(new(step.Id, "Block IDs must be present and unique."));
            if (step.ConnectedProvider is { } provider &&
                (string.IsNullOrWhiteSpace(provider.Id) || !ids.Add(provider.Id)))
                issues.Add(new(provider.Id, "Provider block IDs must be present and unique."));

            var context = new PipelineStepValidationContext(definition, step, index, input, issues);
            PipelineStepValidationRouter.Validate(context);
            current = context.Current;
            if ((current.Length is < 1 or > 200) && !step.IsOutput)
                issues.Add(new(step.Id, "Schemas need 1 to 200 columns."));
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var column in current)
            {
                if (column is null) { issues.Add(new(step.Id, "Columns cannot be null.")); continue; }
                if (string.IsNullOrWhiteSpace(column.Name) || !names.Add(column.Name))
                    issues.Add(new(step.Id, "Column names must be present and unique."));
                if (!Enum.IsDefined(column.Type)) issues.Add(new(step.Id, "Unknown column type."));
                if (column.Type == ColumnType.Decimal && (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision))
                    issues.Add(new(step.Id, "Decimal precision must be 1–28; scale must be between zero and precision."));
            }
            schemas.Add(new(step.Id, input, step.IsOutput ? [] : current));
        }
        return new(issues.ToArray(), schemas.ToArray());
    }
}
