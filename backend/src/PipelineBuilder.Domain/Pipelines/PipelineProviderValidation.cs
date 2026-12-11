namespace PipelineBuilder.Domain.Pipelines;

internal static class PipelineProviderValidation
{
    private sealed record Rules(Action<DataProvider, List<PipelineIssue>> Source, Action<DataProvider, Column[], List<PipelineIssue>> Destination);

    private static readonly IReadOnlyDictionary<Type, Rules> ByType = new Dictionary<Type, Rules>
    {
        [typeof(CsvDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateCsvSource((CsvDataProvider)provider, issues),
            (provider, _, issues) => PipelineProviderRules.ValidateCsvDestination((CsvDataProvider)provider, issues)),
        [typeof(ExcelDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateExcelSource((ExcelDataProvider)provider, issues),
            (provider, _, issues) => PipelineProviderRules.ValidateExcelDestination((ExcelDataProvider)provider, issues)),
        [typeof(ParquetDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateParquetSource((ParquetDataProvider)provider, issues),
            (provider, _, issues) => PipelineProviderRules.ValidateParquetDestination((ParquetDataProvider)provider, issues)),
        [typeof(HttpDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateHttpSource((HttpDataProvider)provider, issues),
            (provider, _, issues) => PipelineProviderRules.ValidateHttpDestination((HttpDataProvider)provider, issues)),
        [typeof(SqlDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateSqlSource((SqlDataProvider)provider, issues),
            (provider, columns, issues) => PipelineProviderRules.ValidateSqlDestination((SqlDataProvider)provider, columns, issues)),
        [typeof(SqlServerDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateSqlServerSource((SqlServerDataProvider)provider, issues),
            (provider, columns, issues) => PipelineProviderRules.ValidateSqlServerDestination((SqlServerDataProvider)provider, columns, issues)),
        [typeof(SqliteDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateSqliteSource((SqliteDataProvider)provider, issues),
            (provider, columns, issues) => PipelineProviderRules.ValidateSqliteDestination((SqliteDataProvider)provider, columns, issues)),
        [typeof(OracleDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateOracleSource((OracleDataProvider)provider, issues),
            (provider, columns, issues) => PipelineProviderRules.ValidateOracleDestination((OracleDataProvider)provider, columns, issues)),
        [typeof(MongoDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateMongoSource((MongoDataProvider)provider, issues),
            (provider, columns, issues) => PipelineProviderRules.ValidateMongoDestination((MongoDataProvider)provider, columns, issues)),
        [typeof(MessageDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateMessageSource((MessageDataProvider)provider, issues),
            (provider, _, issues) => PipelineProviderRules.ValidateMessageDestination((MessageDataProvider)provider, issues)),
        [typeof(KafkaDataProvider)] = new((provider, issues) => PipelineProviderRules.ValidateKafkaSource((KafkaDataProvider)provider, issues),
            (provider, columns, issues) => PipelineProviderRules.ValidateKafkaDestination((KafkaDataProvider)provider, columns, issues))
    };

    public static Column[] GetSchema(DataProvider provider) => (provider as IProviderSchema)?.Schema ?? [];

    public static void ValidateSource(DataProvider provider, List<PipelineIssue> issues)
    {
        if (provider is PluginDataProvider plugin)
        {
            if (string.IsNullOrWhiteSpace(plugin.ModuleId) || string.IsNullOrWhiteSpace(plugin.KindId) ||
                plugin.ConfigVersion < 1 || string.IsNullOrWhiteSpace(plugin.ConfigJson))
                issues.Add(new(plugin.Id, "Configure a valid plugin provider."));
            return;
        }
        RulesFor(provider).Source(provider, issues);
    }

    public static void ValidateDestination(DataProvider provider, Column[] output, List<PipelineIssue> issues)
    {
        if (provider is PluginDataProvider) return;
        RulesFor(provider).Destination(provider, output, issues);
    }

    private static Rules RulesFor(DataProvider provider) => ByType.TryGetValue(provider.GetType(), out var rules)
        ? rules : throw new InvalidOperationException($"No validation rules are registered for {provider.GetType().Name}.");
    public static bool HasVariable(string? value) => value?.Contains("${", StringComparison.Ordinal) == true;

    public static bool IsSecretReference(string? value) => ContainsSecretReference(value);

    public static bool ContainsSecretReference(string? value) =>
        value is not null && System.Text.RegularExpressions.Regex.IsMatch(value,
            @"\$\{secret\.[A-Za-z0-9_]{1,128}\}", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static bool IsValidDelimiter(string delimiter) => delimiter.Length == 1 && delimiter is not ("\r" or "\n" or "\"");
    public static bool IsValidPort(string port) => int.TryParse(port, out var parsed) && parsed is >= 1 and <= 65535;
}
