using System.Text.Json;

namespace PipelineBuilder.Domain.Pipelines;

internal static class PipelineProviderRules
{
    public static void ValidateCsvDestination(CsvDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Path)) issues.Add(new(provider.Id, "Output path is required."));
        if (!PipelineProviderValidation.HasVariable(provider.Delimiter) && !PipelineProviderValidation.IsValidDelimiter(provider.Delimiter))
            issues.Add(new(provider.Id, "Choose one valid output CSV delimiter."));
    }

    public static void ValidateExcelDestination(ExcelDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Path)) issues.Add(new(provider.Id, "Output path is required."));
        if (string.IsNullOrWhiteSpace(provider.Sheet)) issues.Add(new(provider.Id, "Excel output sheet name is required."));
    }

    public static void ValidateParquetDestination(ParquetDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Path)) issues.Add(new(provider.Id, "Output path is required."));
    }

    public static void ValidateCsvSource(CsvDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Path)) issues.Add(new(provider.Id, "Input path is required."));
        if (!PipelineProviderValidation.HasVariable(provider.Delimiter) && !PipelineProviderValidation.IsValidDelimiter(provider.Delimiter))
            issues.Add(new(provider.Id, "Choose one valid delimiter character."));
    }

    public static void ValidateExcelSource(ExcelDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Path) || string.IsNullOrWhiteSpace(provider.Sheet))
            issues.Add(new(provider.Id, "Excel input needs a path and sheet name."));
    }

    public static void ValidateParquetSource(ParquetDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Path)) issues.Add(new(provider.Id, "Parquet input path is required."));
    }

    public static void ValidateSqlSource(SqlDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Host) || string.IsNullOrWhiteSpace(provider.Database) ||
            string.IsNullOrWhiteSpace(provider.Username) || string.IsNullOrWhiteSpace(provider.Query))
            issues.Add(new(provider.Id, "SQL input needs a host, database, username and query."));
        if (!PipelineProviderValidation.HasVariable(provider.Port) && !PipelineProviderValidation.IsValidPort(provider.Port))
            issues.Add(new(provider.Id, "SQL port must be between 1 and 65535."));
        if (!PipelineProviderValidation.HasVariable(provider.SslMode) && provider.SslMode is not (ProviderSettings.SslDisable or
            ProviderSettings.SslPrefer or ProviderSettings.SslRequire or ProviderSettings.SslVerifyCA or ProviderSettings.SslVerifyFull))
            issues.Add(new(provider.Id, "Choose a supported SQL SSL mode."));
        if (provider.Query.Length > 65536) issues.Add(new(provider.Id, "SQL query is limited to 64 KiB."));
        if (!string.IsNullOrEmpty(provider.Password) && !PipelineProviderValidation.IsSecretReference(provider.Password))
            issues.Add(new(provider.Id, "SQL passwords must use a server-side ${secret.NAME} reference."));
    }

    public static void ValidateMessageDestination(MessageDataProvider provider, List<PipelineIssue> issues)
    {
        ValidateMessageConnection(provider, issues);
        if (string.IsNullOrWhiteSpace(provider.Exchange) || string.IsNullOrWhiteSpace(provider.RoutingKey))
            issues.Add(new(provider.Id, "Message output needs an exchange and routing key."));
    }

    public static void ValidateMessageSource(MessageDataProvider provider, List<PipelineIssue> issues)
    {
        ValidateMessageConnection(provider, issues);
        if (string.IsNullOrWhiteSpace(provider.Queue)) issues.Add(new(provider.Id, "Message input needs an existing queue."));
        if (provider.IdleTimeoutMilliseconds is < 1 or > 3600000)
            issues.Add(new(provider.Id, "Message idle timeout must be between 1 and 3600000 milliseconds."));
        if (provider.AcknowledgmentMode is not (ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit or ProviderSettings.MessageAcknowledgmentOnReceipt))
            issues.Add(new(provider.Id, "Choose After downstream commit or On receipt for message acknowledgments."));
        if (provider.InvalidMessageBehavior is not (ProviderSettings.MessageInvalidFail or ProviderSettings.MessageInvalidWarnAndSkip))
            issues.Add(new(provider.Id, "Choose Fail or Warn and skip for invalid messages."));
        if (provider.Schema.Length is < 1 or > 200) issues.Add(new(provider.Id, "Message input needs 1 to 200 schema columns."));
        if (provider.Exchange.Length > 255 || provider.RoutingKey.Length > 255 || provider.Queue.Length > 255 ||
            provider.Host.Length > 255 || provider.VirtualHost.Length > 255)
            issues.Add(new(provider.Id, "Message host, virtual host, queue, exchange and routing key must be at most 255 characters."));
        if (provider.Schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != provider.Schema.Length)
            issues.Add(new(provider.Id, "Message schema column names must be unique."));
    }

    private static void ValidateMessageConnection(MessageDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Host) || string.IsNullOrWhiteSpace(provider.Username) ||
            string.IsNullOrWhiteSpace(provider.VirtualHost))
            issues.Add(new(provider.Id, "Message provider needs a host, username and virtual host."));
        if (!PipelineProviderValidation.HasVariable(provider.Port) && !PipelineProviderValidation.IsValidPort(provider.Port))
            issues.Add(new(provider.Id, "Message provider port must be between 1 and 65535."));
        if (!string.IsNullOrEmpty(provider.Password) && !PipelineProviderValidation.IsSecretReference(provider.Password))
            issues.Add(new(provider.Id, "Message provider passwords must use a server-side ${secret.NAME} reference."));
    }

    public static void ValidateKafkaSource(KafkaDataProvider provider, List<PipelineIssue> issues)
    {
        ValidateKafkaConnection(provider, issues);
        if (string.IsNullOrWhiteSpace(provider.GroupId)) issues.Add(new(provider.Id, "Kafka input needs a consumer group."));
        if (provider.InitialOffset is not ("Earliest" or "Latest"))
            issues.Add(new(provider.Id, "Kafka initial offset must be Earliest or Latest."));
        if (provider.IdleTimeoutMilliseconds is < 1 or > 3600000)
            issues.Add(new(provider.Id, "Kafka idle timeout must be between 1 and 3600000 milliseconds."));
        if (provider.AcknowledgmentMode is not (ProviderSettings.MessageAcknowledgmentAfterDownstreamCommit or ProviderSettings.MessageAcknowledgmentOnReceipt))
            issues.Add(new(provider.Id, "Choose After downstream commit or On receipt for Kafka acknowledgments."));
        if (provider.InvalidMessageBehavior is not (ProviderSettings.MessageInvalidFail or ProviderSettings.MessageInvalidWarnAndSkip))
            issues.Add(new(provider.Id, "Choose Fail or Warn and skip for invalid Kafka messages."));
        if (provider.Schema.Length is < 1 or > 200 ||
            provider.Schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != provider.Schema.Length)
            issues.Add(new(provider.Id, "Kafka input needs 1 to 200 uniquely named schema columns."));
    }

    public static void ValidateKafkaDestination(KafkaDataProvider provider, Column[] columns, List<PipelineIssue> issues)
    {
        ValidateKafkaConnection(provider, issues);
        if (!string.IsNullOrEmpty(provider.KeyColumn) && !columns.Any(column => column.Name == provider.KeyColumn))
            issues.Add(new(provider.Id, "Kafka key column must be present in the output schema."));
    }

    private static void ValidateKafkaConnection(KafkaDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.BootstrapServers) || string.IsNullOrWhiteSpace(provider.Topic))
            issues.Add(new(provider.Id, "Kafka needs bootstrap servers and a topic."));
        if (provider.SecurityProtocol is not ("Plaintext" or "Ssl" or "SaslPlaintext" or "SaslSsl"))
            issues.Add(new(provider.Id, "Choose a supported Kafka security protocol."));
        if (!string.IsNullOrEmpty(provider.Password) && !PipelineProviderValidation.IsSecretReference(provider.Password))
            issues.Add(new(provider.Id, "Kafka passwords must use a server-side ${secret.NAME} reference."));
        if (provider.SecurityProtocol is "SaslPlaintext" or "SaslSsl")
        {
            if (provider.SaslMechanism is not ("Plain" or "ScramSha256" or "ScramSha512"))
                issues.Add(new(provider.Id, "Choose a supported Kafka SASL mechanism."));
            if (string.IsNullOrWhiteSpace(provider.Username) || !PipelineProviderValidation.IsSecretReference(provider.Password))
                issues.Add(new(provider.Id, "Kafka SASL needs a username and a server-side password secret."));
        }
    }

    public static void ValidateHttpDestination(HttpDataProvider provider, List<PipelineIssue> issues)
    {
        ValidateHttpCommon(provider, issues);
        if (provider.Method is not (ProviderSettings.HttpPost or ProviderSettings.HttpPut or ProviderSettings.HttpPatch))
            issues.Add(new(provider.Id, "HTTP write method must be POST, PUT or PATCH."));
        if (provider.BatchSize is < 0 or > 1024) issues.Add(new(provider.Id, "HTTP batch size must be between 0 and 1024."));
    }

    public static void ValidateHttpSource(HttpDataProvider provider, List<PipelineIssue> issues)
    {
        ValidateHttpCommon(provider, issues);
        if (provider.DataPath.Length > 512 || (provider.NextPath?.Length ?? 0) > 512)
            issues.Add(new(provider.Id, "HTTP response paths exceed their length limits."));
        if ((provider.Body?.Length ?? 0) > 1_048_576 || provider.Headers?.Count > 50)
            issues.Add(new(provider.Id, "HTTP request body is limited to 1 MiB and custom headers to 50."));
        if (!PipelineProviderValidation.HasVariable(provider.Method) && provider.Method is not (ProviderSettings.HttpGet or ProviderSettings.HttpPost))
            issues.Add(new(provider.Id, "HTTP method must be GET or POST."));
        if (!PipelineProviderValidation.HasVariable(provider.Format) && provider.Format is not
            (ProviderSettings.HttpFormatAuto or ProviderSettings.HttpFormatJson or ProviderSettings.HttpFormatXml))
            issues.Add(new(provider.Id, "HTTP format must be auto, json or xml."));
    }

    private static void ValidateHttpCommon(HttpDataProvider provider, List<PipelineIssue> issues)
    {
        if (!PipelineProviderValidation.HasVariable(provider.Url) && (!Uri.TryCreate(provider.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not (ProviderSettings.HttpScheme or ProviderSettings.HttpsScheme) || uri.UserInfo.Length > 0))
            issues.Add(new(provider.Id, "HTTP URL must be absolute and cannot contain embedded credentials."));
        if (provider.Url.Length > 4096) issues.Add(new(provider.Id, "HTTP URL exceeds its length limit."));
        if (provider.Headers?.Count > 50 || provider.Headers?.Any(header => header.Key.Length > 128 || header.Value.Length > 4096 ||
            (header.Key.Equals(HttpHeaderNames.Authorization, StringComparison.OrdinalIgnoreCase) ||
             header.Key.Contains(HttpHeaderNames.ApiKey, StringComparison.OrdinalIgnoreCase)) &&
            !PipelineProviderValidation.IsSecretReference(header.Value)) == true)
            issues.Add(new(provider.Id, "Sensitive HTTP headers must use ${secret.NAME}; values are limited to 4096 characters and 50 headers."));
        if (!PipelineProviderValidation.HasVariable(provider.Authentication) && provider.Authentication is not
            (ProviderSettings.AuthenticationNone or ProviderSettings.AuthenticationBasic or ProviderSettings.AuthenticationBearer or
             ProviderSettings.AuthenticationApiKey or ProviderSettings.AuthenticationOAuth2))
            issues.Add(new(provider.Id, "Unsupported HTTP authentication mode."));
        if (provider.Authentication == ProviderSettings.AuthenticationOAuth2 && (string.IsNullOrWhiteSpace(provider.OAuthTokenUrl) ||
            string.IsNullOrWhiteSpace(provider.ClientId) || string.IsNullOrWhiteSpace(provider.ClientSecret)))
            issues.Add(new(provider.Id, "OAuth 2.0 Client Credentials requires token URL, client ID and client secret."));
        if (provider.Authentication == ProviderSettings.AuthenticationBasic && !PipelineProviderValidation.IsSecretReference(provider.Password) ||
            provider.Authentication == ProviderSettings.AuthenticationBearer && !PipelineProviderValidation.IsSecretReference(provider.Token) ||
            provider.Authentication == ProviderSettings.AuthenticationApiKey && !PipelineProviderValidation.IsSecretReference(provider.ApiKey) ||
            provider.Authentication == ProviderSettings.AuthenticationOAuth2 && !PipelineProviderValidation.IsSecretReference(provider.ClientSecret))
            issues.Add(new(provider.Id, "Credentials must use a server-side ${secret.NAME} reference."));
    }

    public static void ValidateSqlDestination(SqlDataProvider provider, Column[] output, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.Host) || string.IsNullOrWhiteSpace(provider.Database) || string.IsNullOrWhiteSpace(provider.Username))
            issues.Add(new(provider.Id, "SQL destination needs a host, database and username."));
        if (!PipelineProviderValidation.HasVariable(provider.Port) && !PipelineProviderValidation.IsValidPort(provider.Port)) issues.Add(new(provider.Id, "SQL port must be between 1 and 65535."));
        if (!PipelineProviderValidation.HasVariable(provider.SslMode) && provider.SslMode is not (ProviderSettings.SslDisable or
            ProviderSettings.SslPrefer or ProviderSettings.SslRequire or ProviderSettings.SslVerifyCA or ProviderSettings.SslVerifyFull))
            issues.Add(new(provider.Id, "Choose a supported SQL SSL mode."));
        if (!string.IsNullOrEmpty(provider.Password) && !PipelineProviderValidation.IsSecretReference(provider.Password))
            issues.Add(new(provider.Id, "SQL passwords must use a server-side ${secret.NAME} reference."));
        if (string.IsNullOrWhiteSpace(provider.TargetSchema) || string.IsNullOrWhiteSpace(provider.TargetTable))
            issues.Add(new(provider.Id, "SQL destination schema and table are required."));
        if (provider.WriteMode is not (ProviderSettings.SqlWriteInsert or ProviderSettings.SqlWriteUpsert))
            issues.Add(new(provider.Id, "SQL write mode must be Insert or Upsert."));
        if (provider.Destination is not (ProviderSettings.SqlDestinationDirect or ProviderSettings.SqlDestinationStaging))
            issues.Add(new(provider.Id, "SQL destination must be Direct or Staging."));
        if (System.Text.Encoding.UTF8.GetByteCount(provider.TargetSchema) > 63 || System.Text.Encoding.UTF8.GetByteCount(provider.TargetTable) > 63 ||
            provider.TargetSchema.Contains('\0') || provider.TargetTable.Contains('\0'))
            issues.Add(new(provider.Id, "SQL schema and table names must be at most 63 UTF-8 bytes and cannot contain null characters."));
        if (output.Length is < 1 or > 200) issues.Add(new(provider.Id, "SQL writes require 1 to 200 output columns."));
        if (output.Any(column => string.IsNullOrWhiteSpace(column.Name) || column.Name.Contains('\0') ||
                System.Text.Encoding.UTF8.GetByteCount(column.Name) > 63) ||
            output.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != output.Length)
            issues.Add(new(provider.Id, "SQL output column names must be unique, nonempty and at most 63 UTF-8 bytes."));
        if (output.Any(column => column.Type == ColumnType.Decimal &&
                (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision)))
            issues.Add(new(provider.Id, "SQL decimal output columns need precision from 1 to 28 and a scale within that precision."));

        var keys = provider.ConflictColumns ?? [];
        if (provider.WriteMode == ProviderSettings.SqlWriteUpsert)
        {
            if (keys.Length is < 1 or > 200 || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
                keys.Any(key => string.IsNullOrWhiteSpace(key) || !output.Any(column => column.Name == key)))
                issues.Add(new(provider.Id, "Upsert requires unique conflict columns from the output schema."));
            else if (keys.Any(key => output.First(column => column.Name == key).Nullable))
                issues.Add(new(provider.Id, "Upsert conflict columns must be non-nullable in the output schema."));
        }
        else if (keys.Length > 0)
            issues.Add(new(provider.Id, "Conflict columns are only valid for Upsert."));
    }

    public static void ValidateSqlServerSource(SqlServerDataProvider provider, List<PipelineIssue> issues) =>
        ValidateNetworkSqlSource(provider.Id, "SQL Server", provider.Host, provider.Port, provider.Database,
            provider.Username, provider.Password, provider.Query, provider.Schema, issues);

    public static void ValidateSqlServerDestination(SqlServerDataProvider provider, Column[] output, List<PipelineIssue> issues) =>
        ValidateNetworkSqlDestination(provider.Id, "SQL Server", provider.Host, provider.Port, provider.Database,
            provider.Username, provider.Password, provider.TargetSchema, provider.TargetTable, provider.WriteMode,
            provider.Destination, provider.ConflictColumns, output, true, issues);

    public static void ValidateSqliteSource(SqliteDataProvider provider, List<PipelineIssue> issues)
    {
        if (!ValidRelativeDatabasePath(provider.Path)) issues.Add(new(provider.Id, "SQLite database path must be relative to the configured database root."));
        if (string.IsNullOrWhiteSpace(provider.Query)) issues.Add(new(provider.Id, "SQLite input query is required."));
        if (provider.Query.Length > 65536) issues.Add(new(provider.Id, "SQLite query is limited to 64 KiB."));
        ValidateSourceSchema(provider.Id, "SQLite", provider.Schema, issues);
    }

    public static void ValidateSqliteDestination(SqliteDataProvider provider, Column[] output, List<PipelineIssue> issues)
    {
        if (!ValidRelativeDatabasePath(provider.Path)) issues.Add(new(provider.Id, "SQLite database path must be relative to the configured database root."));
        if (string.IsNullOrWhiteSpace(provider.TargetTable)) issues.Add(new(provider.Id, "SQLite destination table is required."));
        ValidateWriteOptions(provider.Id, "SQLite", provider.WriteMode, provider.Destination, true, issues);
        ValidateSqlOutput(provider.Id, "SQLite", provider.TargetTable, null, provider.WriteMode, provider.ConflictColumns, output, issues);
    }

    public static void ValidateOracleSource(OracleDataProvider provider, List<PipelineIssue> issues) =>
        ValidateNetworkSqlSource(provider.Id, "Oracle", provider.Host, provider.Port, provider.ServiceName,
            provider.Username, provider.Password, provider.Query, provider.Schema, issues);

    public static void ValidateOracleDestination(OracleDataProvider provider, Column[] output, List<PipelineIssue> issues)
    {
        ValidateNetworkSqlDestination(provider.Id, "Oracle", provider.Host, provider.Port, provider.ServiceName,
            provider.Username, provider.Password, provider.TargetSchema, provider.TargetTable, provider.WriteMode,
            ProviderSettings.SqlDestinationDirect, provider.ConflictColumns, output, false, issues);
        if (string.IsNullOrWhiteSpace(provider.TargetSchema)) issues.Add(new(provider.Id, "Oracle destination schema is required."));
    }

    public static void ValidateMongoSource(MongoDataProvider provider, List<PipelineIssue> issues)
    {
        ValidateMongoConnection(provider, issues);
        ValidateMongoPipeline(provider.Id, provider.Query, issues);
        ValidateSourceSchema(provider.Id, "MongoDB", provider.Schema, issues);
    }

    public static void ValidateMongoDestination(MongoDataProvider provider, Column[] output, List<PipelineIssue> issues)
    {
        ValidateMongoConnection(provider, issues);
        if (string.IsNullOrWhiteSpace(provider.Collection)) issues.Add(new(provider.Id, "MongoDB destination collection is required."));
        if (provider.WriteMode is not (ProviderSettings.MongoWriteInsert or ProviderSettings.MongoWriteUpsert))
            issues.Add(new(provider.Id, "MongoDB write mode must be Insert or Upsert."));
        var keys = provider.KeyColumns ?? [];
        if (provider.WriteMode == ProviderSettings.MongoWriteUpsert)
        {
            if (keys.Length is < 1 or > 200 || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
                keys.Any(key => string.IsNullOrWhiteSpace(key) || !output.Any(column => column.Name == key)))
                issues.Add(new(provider.Id, "MongoDB upsert requires unique match fields from the output schema."));
            else if (keys.Any(key => output.First(column => column.Name == key).Nullable))
                issues.Add(new(provider.Id, "MongoDB upsert match fields must be non-nullable."));
        }
        else if (keys.Length > 0) issues.Add(new(provider.Id, "MongoDB match fields are only valid for Upsert."));
        if (output.Length is < 1 or > 200) issues.Add(new(provider.Id, "MongoDB writes require 1 to 200 output columns."));
        if (output.Any(column => string.IsNullOrWhiteSpace(column.Name) || column.Name.Contains('.') || column.Name.StartsWith('$')))
            issues.Add(new(provider.Id, "MongoDB output fields must be nonempty top-level field names."));
    }

    private static void ValidateNetworkSqlSource(string id, string label, string host, string port, string database,
        string username, string password, string query, Column[] schema, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(username))
            issues.Add(new(id, $"{label} input needs a host, database/service and username."));
        if (!PipelineProviderValidation.HasVariable(port) && !PipelineProviderValidation.IsValidPort(port))
            issues.Add(new(id, $"{label} port must be between 1 and 65535."));
        if (!string.IsNullOrEmpty(password) && !PipelineProviderValidation.IsSecretReference(password))
            issues.Add(new(id, $"{label} passwords must use a server-side ${{secret.NAME}} reference."));
        if (string.IsNullOrWhiteSpace(query)) issues.Add(new(id, $"{label} input query is required."));
        if (query.Length > 65536) issues.Add(new(id, $"{label} query is limited to 64 KiB."));
        ValidateSourceSchema(id, label, schema, issues);
    }

    private static void ValidateNetworkSqlDestination(string id, string label, string host, string port, string database,
        string username, string password, string targetSchema, string targetTable, string writeMode, string destination,
        string[]? conflictColumns, Column[] output, bool allowStaging, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(username))
            issues.Add(new(id, $"{label} destination needs a host, database/service and username."));
        if (!PipelineProviderValidation.HasVariable(port) && !PipelineProviderValidation.IsValidPort(port))
            issues.Add(new(id, $"{label} port must be between 1 and 65535."));
        if (!string.IsNullOrEmpty(password) && !PipelineProviderValidation.IsSecretReference(password))
            issues.Add(new(id, $"{label} passwords must use a server-side ${{secret.NAME}} reference."));
        if (string.IsNullOrWhiteSpace(targetSchema) || string.IsNullOrWhiteSpace(targetTable))
            issues.Add(new(id, $"{label} destination schema and table are required."));
        ValidateWriteOptions(id, label, writeMode, destination, allowStaging, issues);
        ValidateSqlOutput(id, label, targetTable, targetSchema, writeMode, conflictColumns, output, issues);
    }

    private static void ValidateWriteOptions(string id, string label, string writeMode, string destination, bool allowStaging,
        List<PipelineIssue> issues)
    {
        if (writeMode is not (ProviderSettings.SqlWriteInsert or ProviderSettings.SqlWriteUpsert))
            issues.Add(new(id, $"{label} write mode must be Insert or Upsert."));
        if (destination != ProviderSettings.SqlDestinationDirect &&
            (destination != ProviderSettings.SqlDestinationStaging || !allowStaging))
            issues.Add(new(id, $"{label} destination only supports Direct writes."));
    }

    private static void ValidateSqlOutput(string id, string label, string targetTable, string? targetSchema, string writeMode,
        string[]? conflictColumns, Column[] output, List<PipelineIssue> issues)
    {
        var identifiers = targetSchema is null ? new[] { targetTable } : new[] { targetSchema, targetTable };
        if (identifiers.Any(identifier => string.IsNullOrWhiteSpace(identifier) || identifier.Contains('\0') || identifier.Length > 128))
            issues.Add(new(id, $"{label} destination identifiers must be nonempty and at most 128 characters."));
        if (output.Length is < 1 or > 200) issues.Add(new(id, $"{label} writes require 1 to 200 output columns."));
        if (output.Any(column => string.IsNullOrWhiteSpace(column.Name) || column.Name.Contains('\0') || column.Name.Length > 128) ||
            output.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != output.Length)
            issues.Add(new(id, $"{label} output column names must be unique, nonempty and at most 128 characters."));
        if (output.Any(column => column.Type == ColumnType.Decimal &&
                (column.Precision is < 1 or > 28 || column.Scale < 0 || column.Scale > column.Precision)))
            issues.Add(new(id, $"{label} decimal columns need precision from 1 to 28 and a scale within that precision."));

        var keys = conflictColumns ?? [];
        if (writeMode == ProviderSettings.SqlWriteUpsert)
        {
            if (keys.Length is < 1 or > 200 || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
                keys.Any(key => string.IsNullOrWhiteSpace(key) || !output.Any(column => column.Name == key)))
                issues.Add(new(id, $"{label} upsert requires unique key columns from the output schema."));
            else if (keys.Any(key => output.First(column => column.Name == key).Nullable))
                issues.Add(new(id, $"{label} upsert keys must be non-nullable."));
        }
        else if (keys.Length > 0)
            issues.Add(new(id, $"{label} upsert keys are only valid for Upsert."));
    }

    private static void ValidateSourceSchema(string id, string label, Column[] schema, List<PipelineIssue> issues)
    {
        if (schema.Length is < 1 or > 200 ||
            schema.Select(column => column.Name).Any(string.IsNullOrWhiteSpace) ||
            schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != schema.Length)
            issues.Add(new(id, $"{label} input needs 1 to 200 uniquely named schema columns."));
    }

    private static void ValidateMongoConnection(MongoDataProvider provider, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(provider.ConnectionUri) || provider.ConnectionUri.Length > 65536 ||
            string.IsNullOrWhiteSpace(provider.Database))
            issues.Add(new(provider.Id, "MongoDB needs a connection URI and database."));
        if (provider.ConnectionUri.Contains('@') && !PipelineProviderValidation.IsSecretReference(provider.ConnectionUri))
            issues.Add(new(provider.Id, "MongoDB connection URIs containing credentials must be stored as a ${secret.NAME} reference."));
    }

    private static void ValidateMongoPipeline(string id, string query, List<PipelineIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 65536)
        {
            issues.Add(new(id, "MongoDB aggregation pipeline is required and limited to 64 KiB."));
            return;
        }
        try
        {
            using var document = JsonDocument.Parse(query);
            if (document.RootElement.ValueKind != JsonValueKind.Array ||
                document.RootElement.EnumerateArray().Any(stage => stage.ValueKind != JsonValueKind.Object))
                issues.Add(new(id, "MongoDB aggregation pipeline must be a JSON array of stage objects."));
        }
        catch (JsonException)
        {
            issues.Add(new(id, "MongoDB aggregation pipeline must be valid JSON."));
        }
    }

    private static bool ValidRelativeDatabasePath(string path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 4096 &&
        !Path.IsPathRooted(path) && !path.Replace('\\', '/').Split('/').Any(part => part is "." or ".." or "");

}
