using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Validation;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.PluginSdk;
using System.Text.Json;
using System.Text.Json.Nodes;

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
            csv => (csv.PathExpression is not null || !string.IsNullOrWhiteSpace(csv.Path)) && DataProviderRecordRules.ValidColumns(csv.Schema) &&
                (csv.DelimiterExpression is not null || DataProviderRecordRules.ValidDelimiter(csv.Delimiter)),
            csv => (csv.PathExpression is not null || DataProviderRecordRules.ValidOutputPath(csv.Path)) &&
                (csv.DelimiterExpression is not null || DataProviderRecordRules.ValidDelimiter(csv.Delimiter)),
            (csv, r) => csv with
            {
                Path = r.Path(csv.Path, csv.PathExpression), PathExpression = null,
                Delimiter = csv.DelimiterExpression is null ? r.Text(csv.Delimiter) : r.Expression(csv.DelimiterExpression, 0),
                DelimiterExpression = null,
                HasHeader = r.Boolean(csv.HasHeader, csv.HasHeaderVariable), HasHeaderVariable = null, Schema = r.Columns(csv.Schema)
            }),
        DataProviderModule.For<ExcelProviderRecord>(ProviderTypes.Excel, true,
            excel => (excel.PathExpression is not null || !string.IsNullOrWhiteSpace(excel.Path)) &&
                (excel.SheetExpression is not null || !string.IsNullOrWhiteSpace(excel.Sheet)) && DataProviderRecordRules.ValidColumns(excel.Schema),
            excel => (excel.PathExpression is not null || DataProviderRecordRules.ValidOutputPath(excel.Path)) &&
                (excel.SheetExpression is not null || !string.IsNullOrWhiteSpace(excel.Sheet)),
            (excel, r) => excel with
            {
                Path = r.Path(excel.Path, excel.PathExpression), PathExpression = null,
                Sheet = excel.SheetExpression is null ? r.Text(excel.Sheet) : r.Expression(excel.SheetExpression, 0),
                SheetExpression = null,
                HasHeader = r.Boolean(excel.HasHeader, excel.HasHeaderVariable), HasHeaderVariable = null, Schema = excel.Schema?.Select(r.Column).ToArray()
            }),
        DataProviderModule.For<ParquetProviderRecord>(ProviderTypes.Parquet, true,
            parquet => (parquet.PathExpression is not null || !string.IsNullOrWhiteSpace(parquet.Path)) && DataProviderRecordRules.ValidColumns(parquet.Schema),
            parquet => parquet.PathExpression is not null || DataProviderRecordRules.ValidOutputPath(parquet.Path),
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
        DataProviderModule.For<SqlServerProviderRecord>(ProviderTypes.SqlServer, true,
            sql => ValidNetworkSqlSource(sql.Host, sql.Port, sql.Database, sql.Username, sql.Password, sql.Query, sql.Schema),
            sql => ValidNetworkSqlDestination(sql.Host, sql.Port, sql.Database, sql.Username, sql.Password, sql.TargetSchema,
                sql.TargetTable, sql.WriteMode, sql.Destination, sql.ConflictColumns),
            (sql, r) => sql with
            {
                Host = r.Text(sql.Host), Port = r.Text(sql.Port), Database = r.Text(sql.Database), Username = r.Text(sql.Username),
                Password = r.Text(sql.Password), Query = r.Text(sql.Query), Schema = r.Columns(sql.Schema),
                TargetSchema = r.Text(sql.TargetSchema), TargetTable = r.Text(sql.TargetTable),
                WriteMode = r.Text(sql.WriteMode), Destination = r.Text(sql.Destination),
                ConflictColumns = sql.ConflictColumns?.Select(r.Text).ToArray()
            }),
        DataProviderModule.For<SqliteProviderRecord>(ProviderTypes.Sqlite, true,
            sqlite => ValidSqliteSource(sqlite.Path, sqlite.Query, sqlite.Schema),
            sqlite => ValidSqliteDestination(sqlite.Path, sqlite.WriteMode, sqlite.Destination, sqlite.TargetTable, sqlite.ConflictColumns),
            (sqlite, r) => sqlite with
            {
                Path = r.Text(sqlite.Path), Query = r.Text(sqlite.Query), Schema = r.Columns(sqlite.Schema),
                TargetTable = r.Text(sqlite.TargetTable), WriteMode = r.Text(sqlite.WriteMode),
                Destination = r.Text(sqlite.Destination), ConflictColumns = sqlite.ConflictColumns?.Select(r.Text).ToArray()
            }),
        DataProviderModule.For<OracleProviderRecord>(ProviderTypes.Oracle, true,
            oracle => ValidNetworkSqlSource(oracle.Host, oracle.Port, oracle.ServiceName, oracle.Username, oracle.Password, oracle.Query, oracle.Schema),
            oracle => ValidNetworkSqlDestination(oracle.Host, oracle.Port, oracle.ServiceName, oracle.Username, oracle.Password,
                oracle.TargetSchema, oracle.TargetTable, oracle.WriteMode, ProviderSettings.SqlDestinationDirect, oracle.ConflictColumns),
            (oracle, r) => oracle with
            {
                Host = r.Text(oracle.Host), Port = r.Text(oracle.Port), ServiceName = r.Text(oracle.ServiceName),
                Username = r.Text(oracle.Username), Password = r.Text(oracle.Password), Query = r.Text(oracle.Query),
                Schema = r.Columns(oracle.Schema), TargetSchema = r.Text(oracle.TargetSchema), TargetTable = r.Text(oracle.TargetTable),
                WriteMode = r.Text(oracle.WriteMode), ConflictColumns = oracle.ConflictColumns?.Select(r.Text).ToArray()
            }),
        DataProviderModule.For<MongoProviderRecord>(ProviderTypes.Mongo, true,
            mongo => ValidMongoSource(mongo),
            ValidMongoDestination,
            (mongo, r) => mongo with
            {
                ConnectionUri = r.Text(mongo.ConnectionUri), Database = r.Text(mongo.Database), Collection = r.Text(mongo.Collection),
                Query = r.Text(mongo.Query), Schema = r.Columns(mongo.Schema), WriteMode = r.Text(mongo.WriteMode),
                KeyColumns = mongo.KeyColumns?.Select(r.Text).ToArray()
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
            }),
        DataProviderModule.For<PluginProviderRecord>(ProviderTypes.Plugin, false,
            plugin => ValidPluginProvider(plugin), _ => false,
            (plugin, resolver) => plugin with { Config = ResolvePluginConfiguration(plugin.Config, resolver) })
    ];

    public static DataProviderModule? Find(DataProviderRecord? provider) =>
        provider is null ? null : All.FirstOrDefault(module => module.RecordType == provider.GetType());

    public static DataProviderRecord Resolve(DataProviderRecord provider, TextResolver resolver) =>
        (Find(provider) ?? throw new PipelineDataException("Unsupported data provider.", provider.Id)).Resolve(provider, resolver);

    private static bool ValidPluginProvider(PluginProviderRecord provider)
    {
        if (!ValidPluginId(provider.ModuleId) || !ValidPluginId(provider.KindId) ||
            provider.ConfigVersion < 1 ||
            !DataProviderRecordRules.ValidColumns(provider.Schema) || provider.Config.ValueKind == JsonValueKind.Undefined)
            return false;
        try { return provider.Config.GetRawText().Length <= 65536; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool ValidPluginId(string? id) => System.Text.RegularExpressions.Regex.IsMatch(id ?? "", "^[a-z0-9][a-z0-9.-]{0,127}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static JsonElement ResolvePluginConfiguration(JsonElement config, TextResolver resolver)
    {
        var node = JsonNode.Parse(config.GetRawText());
        return JsonSerializer.SerializeToElement(ResolveNode(node, resolver));
    }

    private static JsonNode? ResolveNode(JsonNode? node, TextResolver resolver)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("id") && obj["kind"] is JsonValue kindValue && kindValue.TryGetValue<string>(out var kind) &&
                kind is "literal" or "concat" or "variable" or "environment" or "utc" or "secret")
            {
                var expression = System.Text.Json.JsonSerializer.Deserialize<TextExpressionRecord>(obj.ToJsonString(),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new PipelineDataException("Invalid plugin text expression.");
                return JsonValue.Create(resolver.Expression(expression, 0));
            }
            JsonObject resolved = new();
            foreach (var pair in obj)
            {
                var key = resolver.Text(pair.Key);
                if (resolved.ContainsKey(key)) throw new PipelineDataException("Plugin configuration keys collide after environment resolution.");
                resolved.Add(key, ResolveNode(pair.Value, resolver));
            }
            return resolved;
        }
        if (node is JsonArray array)
        {
            JsonArray resolved = new();
            foreach (var item in array) resolved.Add(ResolveNode(item, resolver));
            return resolved;
        }
        return node is JsonValue value && value.TryGetValue<string>(out var text)
            ? JsonValue.Create(resolver.Text(text)) : node?.DeepClone();
    }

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

    private static bool ValidNetworkSqlSource(string host, string port, string database, string username, string password,
        string query, ColumnRecord[] schema) =>
        !string.IsNullOrWhiteSpace(host) && (DataProviderRecordRules.ValidPort(port) || DataProviderRecordRules.HasVariable(port)) && !string.IsNullOrWhiteSpace(database) &&
        !string.IsNullOrWhiteSpace(username) && ValidPassword(password) && !string.IsNullOrWhiteSpace(query) &&
        query.Length <= 65536 && DataProviderRecordRules.ValidColumns(schema);

    private static bool ValidNetworkSqlDestination(string host, string port, string database, string username, string password,
        string targetSchema, string targetTable, string writeMode, string destination, string[]? conflictColumns) =>
        !string.IsNullOrWhiteSpace(host) && (DataProviderRecordRules.ValidPort(port) || DataProviderRecordRules.HasVariable(port)) && !string.IsNullOrWhiteSpace(database) &&
        !string.IsNullOrWhiteSpace(username) && ValidPassword(password) && !string.IsNullOrWhiteSpace(targetSchema) &&
        !string.IsNullOrWhiteSpace(targetTable) && ValidWriteOptions(writeMode, destination, conflictColumns);

    private static bool ValidSqliteSource(string path, string query, ColumnRecord[] schema) =>
        ValidSqlitePath(path) && !string.IsNullOrWhiteSpace(query) && query.Length <= 65536 && DataProviderRecordRules.ValidColumns(schema);

    private static bool ValidSqliteDestination(string path, string writeMode, string destination, string targetTable, string[]? conflictColumns) =>
        ValidSqlitePath(path) && !string.IsNullOrWhiteSpace(targetTable) &&
        ValidWriteOptions(writeMode, destination, conflictColumns);

    private static bool ValidMongoSource(MongoProviderRecord mongo) =>
        ValidMongoCommon(mongo) && DataProviderRecordRules.ValidColumns(mongo.Schema);

    private static bool ValidMongoDestination(MongoProviderRecord mongo) =>
        ValidMongoCommon(mongo) && mongo.WriteMode is ProviderSettings.MongoWriteInsert or ProviderSettings.MongoWriteUpsert &&
        (mongo.WriteMode != ProviderSettings.MongoWriteUpsert || mongo.KeyColumns is { Length: > 0 });

    private static bool ValidMongoCommon(MongoProviderRecord mongo) =>
        !string.IsNullOrWhiteSpace(mongo.ConnectionUri) && mongo.ConnectionUri.Length <= 65536 &&
        !string.IsNullOrWhiteSpace(mongo.Database) && !string.IsNullOrWhiteSpace(mongo.Collection) &&
        !string.IsNullOrWhiteSpace(mongo.Query) && mongo.Query.Length <= 65536 &&
        (PipelineSecretReferences.TryParse(mongo.ConnectionUri, out _) || !HasMongoCredentials(mongo.ConnectionUri));

    private static bool HasMongoCredentials(string connectionUri)
    {
        var scheme = connectionUri.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0) return false;
        var slash = connectionUri.IndexOf('/', scheme + 3);
        var question = connectionUri.IndexOf('?', scheme + 3);
        var end = connectionUri.Length;
        if (slash >= 0) end = slash;
        if (question >= 0 && question < end) end = question;
        return connectionUri.AsSpan(scheme + 3, end - scheme - 3).Contains('@');
    }

    private static bool ValidSqlitePath(string path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 4096 &&
        !Path.IsPathRooted(path) && !path.Replace('\\', '/').Split('/').Any(part => part is "." or ".." or "");

    private static bool ValidPassword(string password) =>
        string.IsNullOrEmpty(password) || PipelineSecretReferences.TryParse(password, out _);

    private static bool ValidWriteOptions(string writeMode, string destination, string[]? conflictColumns) =>
        writeMode is ProviderSettings.SqlWriteInsert or ProviderSettings.SqlWriteUpsert &&
        destination is ProviderSettings.SqlDestinationDirect or ProviderSettings.SqlDestinationStaging &&
        (writeMode != ProviderSettings.SqlWriteUpsert || conflictColumns is { Length: > 0 });
}
