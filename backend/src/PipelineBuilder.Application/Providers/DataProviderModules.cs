using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Validation;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Application.Providers;

/// <summary>Everything the application layer knows about one data provider type: its rules and how its environment text is resolved.</summary>
public sealed record DataProviderModule(string Kind, Type RecordType, bool CanBeReference,
    Func<DataProviderRecord, bool> IsValidSource, Func<DataProviderRecord, bool> IsValidDestination,
    Func<DataProviderRecord, TextResolver, DataProviderRecord> Resolve)
{
    public static DataProviderModule For<T>(string kind, bool canBeReference, Func<T, bool> isValidSource,
        Func<T, bool> isValidDestination, Func<T, TextResolver, T> resolve) where T : DataProviderRecord =>
        new(kind, typeof(T), canBeReference, provider => isValidSource((T)provider), provider => isValidDestination((T)provider),
            (provider, resolver) => resolve((T)provider, resolver));
}

public static class DataProviderModules
{
    public static IReadOnlyList<DataProviderModule> All { get; } =
    [
        DataProviderModule.For<CsvProviderRecord>(ProviderTypes.Csv, true,
            csv => !string.IsNullOrWhiteSpace(csv.Path) && DataProviderRecordRules.ValidColumns(csv.Schema) && DataProviderRecordRules.ValidDelimiter(csv.Delimiter),
            csv => DataProviderRecordRules.ValidOutputPath(csv.Path) && DataProviderRecordRules.ValidDelimiter(csv.Delimiter),
            (csv, r) => csv with
            {
                Path = r.Path(csv.Path, csv.PathExpression), PathExpression = null, Delimiter = r.Text(csv.Delimiter),
                HasHeader = r.Boolean(csv.HasHeader, csv.HasHeaderVariable), HasHeaderVariable = null, Schema = r.Columns(csv.Schema)
            }),
        DataProviderModule.For<ExcelProviderRecord>(ProviderTypes.Excel, true,
            excel => !string.IsNullOrWhiteSpace(excel.Path) && !string.IsNullOrWhiteSpace(excel.Sheet) && DataProviderRecordRules.ValidColumns(excel.Schema),
            excel => DataProviderRecordRules.ValidOutputPath(excel.Path) && !string.IsNullOrWhiteSpace(excel.Sheet),
            (excel, r) => excel with
            {
                Path = r.Path(excel.Path, excel.PathExpression), PathExpression = null, Sheet = r.Text(excel.Sheet),
                HasHeader = r.Boolean(excel.HasHeader, excel.HasHeaderVariable), HasHeaderVariable = null, Schema = excel.Schema?.Select(r.Column).ToArray()
            }),
        DataProviderModule.For<ParquetProviderRecord>(ProviderTypes.Parquet, true,
            parquet => !string.IsNullOrWhiteSpace(parquet.Path) && DataProviderRecordRules.ValidColumns(parquet.Schema),
            parquet => DataProviderRecordRules.ValidOutputPath(parquet.Path),
            (parquet, r) => parquet with
            {
                Path = r.Path(parquet.Path, parquet.PathExpression), PathExpression = null, Schema = parquet.Schema?.Select(r.Column).ToArray()
            }),
        DataProviderModule.For<ApiProviderRecord>(ProviderTypes.Http, true,
            http => !string.IsNullOrWhiteSpace(http.Url) && DataProviderRecordRules.ValidColumns(http.Schema),
            http => !string.IsNullOrWhiteSpace(http.Url) &&
                http.Method is ProviderSettings.HttpPost or ProviderSettings.HttpPut or ProviderSettings.HttpPatch &&
                http.BatchSize is >= 0 and <= 1024,
            (api, r) => api with
            {
                Url = r.Text(api.Url), Method = r.Text(api.Method), Format = r.Text(api.Format), Authentication = r.Text(api.Authentication),
                DataPath = r.Text(api.DataPath), Username = r.Text(api.Username ?? ""), Password = r.Text(api.Password ?? ""),
                Token = r.Text(api.Token ?? ""), ApiKeyName = r.Text(api.ApiKeyName ?? ""), ApiKey = r.Text(api.ApiKey ?? ""),
                OAuthTokenUrl = r.Text(api.OAuthTokenUrl ?? ""), ClientId = r.Text(api.ClientId ?? ""),
                ClientSecret = r.Text(api.ClientSecret ?? ""), Scope = r.Text(api.Scope ?? ""), NextPath = r.Text(api.NextPath ?? ""),
                UseLinkHeader = r.Boolean(api.UseLinkHeader, api.UseLinkHeaderVariable), UseLinkHeaderVariable = null,
                Body = r.Text(api.Body ?? ""),
                Headers = api.Headers?.ToDictionary(p => r.Text(p.Key), p => r.Text(p.Value), StringComparer.OrdinalIgnoreCase),
                Schema = r.Columns(api.Schema)
            }),
        DataProviderModule.For<PostgresProviderRecord>(ProviderTypes.Sql, true,
            sql => !string.IsNullOrWhiteSpace(sql.Host) && !string.IsNullOrWhiteSpace(sql.Query) && DataProviderRecordRules.ValidColumns(sql.Schema),
            sql => IsValidSqlDestination(sql),
            (postgres, r) => postgres with
            {
                Host = r.Text(postgres.Host), Port = r.Text(postgres.Port), Database = r.Text(postgres.Database),
                Username = r.Text(postgres.Username), Password = r.Text(postgres.Password), SslMode = r.Text(postgres.SslMode),
                Query = r.Text(postgres.Query), Schema = r.Columns(postgres.Schema),
                WriteMode = r.Text(postgres.WriteMode ?? ProviderSettings.SqlWriteInsert),
                Destination = r.Text(postgres.Destination ?? ProviderSettings.SqlDestinationDirect),
                TargetSchema = r.Text(postgres.TargetSchema ?? ProviderSettings.SqlDefaultSchema), TargetTable = r.Text(postgres.TargetTable ?? ""),
                ConflictColumns = postgres.ConflictColumns?.Select(r.Text).ToArray()
            }),
        DataProviderModule.For<RabbitMqProviderRecord>(ProviderTypes.Message, false,
            message => !string.IsNullOrWhiteSpace(message.Host) && !string.IsNullOrWhiteSpace(message.Queue) && DataProviderRecordRules.ValidColumns(message.Schema),
            message => !string.IsNullOrWhiteSpace(message.Host) && !string.IsNullOrWhiteSpace(message.Exchange) &&
                !string.IsNullOrWhiteSpace(message.RoutingKey) && DataProviderRecordRules.ValidPort(message.Port),
            (rabbit, r) => rabbit with
            {
                Host = r.Text(rabbit.Host), Port = r.Text(rabbit.Port), Username = r.Text(rabbit.Username),
                Password = r.Text(rabbit.Password), VirtualHost = r.Text(rabbit.VirtualHost),
                Queue = r.Text(rabbit.Queue), Exchange = r.Text(rabbit.Exchange), RoutingKey = r.Text(rabbit.RoutingKey),
                AcknowledgmentMode = r.Text(rabbit.AcknowledgmentMode), InvalidMessageBehavior = r.Text(rabbit.InvalidMessageBehavior),
                Schema = r.Columns(rabbit.Schema)
            }),
        DataProviderModule.For<KafkaProviderRecord>(ProviderTypes.Kafka, false,
            kafka => !string.IsNullOrWhiteSpace(kafka.BootstrapServers) && !string.IsNullOrWhiteSpace(kafka.Topic) &&
                !string.IsNullOrWhiteSpace(kafka.GroupId) && DataProviderRecordRules.ValidColumns(kafka.Schema),
            kafka => !string.IsNullOrWhiteSpace(kafka.BootstrapServers) && !string.IsNullOrWhiteSpace(kafka.Topic),
            (kafka, r) => kafka with
            {
                BootstrapServers = r.Text(kafka.BootstrapServers), Topic = r.Text(kafka.Topic), GroupId = r.Text(kafka.GroupId),
                SecurityProtocol = r.Text(kafka.SecurityProtocol), SaslMechanism = r.Text(kafka.SaslMechanism),
                Username = r.Text(kafka.Username), Password = r.Text(kafka.Password), InitialOffset = r.Text(kafka.InitialOffset),
                AcknowledgmentMode = r.Text(kafka.AcknowledgmentMode), InvalidMessageBehavior = r.Text(kafka.InvalidMessageBehavior),
                KeyColumn = kafka.KeyColumn is null ? null : r.Text(kafka.KeyColumn), Schema = r.Columns(kafka.Schema)
            })
    ];

    public static DataProviderModule? Find(DataProviderRecord? provider) =>
        provider is null ? null : All.FirstOrDefault(module => module.RecordType == provider.GetType());

    public static DataProviderRecord Resolve(DataProviderRecord provider, TextResolver resolver) =>
        (Find(provider) ?? throw new PipelineDataException("Unsupported data provider.", provider.Id)).Resolve(provider, resolver);

    private static bool IsValidSqlDestination(PostgresProviderRecord sql)
    {
        var writeMode = sql.WriteMode ?? ProviderSettings.SqlWriteInsert;
        return !string.IsNullOrWhiteSpace(sql.Host) && !string.IsNullOrWhiteSpace(sql.Database) &&
            !string.IsNullOrWhiteSpace(sql.Username) &&
            !string.IsNullOrWhiteSpace(sql.TargetSchema ?? ProviderSettings.SqlDefaultSchema) &&
            !string.IsNullOrWhiteSpace(sql.TargetTable) &&
            writeMode is ProviderSettings.SqlWriteInsert or ProviderSettings.SqlWriteUpsert &&
            (sql.Destination ?? ProviderSettings.SqlDestinationDirect) is ProviderSettings.SqlDestinationDirect or ProviderSettings.SqlDestinationStaging &&
            (writeMode != ProviderSettings.SqlWriteUpsert || sql.ConflictColumns is { Length: > 0 });
    }
}
