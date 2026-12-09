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

}
