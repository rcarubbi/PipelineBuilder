namespace PipelineBuilder.Domain.Pipelines;

internal static class PipelineProviderValidation
{
    private static readonly IReadOnlyDictionary<Type, Action<DataProvider, List<PipelineIssue>>> Sources =
        new Dictionary<Type, Action<DataProvider, List<PipelineIssue>>>
        {
            [typeof(CsvDataProvider)] = (provider, issues) => PipelineProviderRules.ValidateCsvSource((CsvDataProvider)provider, issues),
            [typeof(ExcelDataProvider)] = (provider, issues) => PipelineProviderRules.ValidateExcelSource((ExcelDataProvider)provider, issues),
            [typeof(ParquetDataProvider)] = (provider, issues) => PipelineProviderRules.ValidateParquetSource((ParquetDataProvider)provider, issues),
            [typeof(HttpDataProvider)] = (provider, issues) => PipelineProviderRules.ValidateHttpSource((HttpDataProvider)provider, issues),
            [typeof(SqlDataProvider)] = (provider, issues) => PipelineProviderRules.ValidateSqlSource((SqlDataProvider)provider, issues),
            [typeof(MessageDataProvider)] = (provider, issues) => PipelineProviderRules.ValidateMessageSource((MessageDataProvider)provider, issues)
        };

    private static readonly IReadOnlyDictionary<Type, Action<DataProvider, Column[], List<PipelineIssue>>> Destinations =
        new Dictionary<Type, Action<DataProvider, Column[], List<PipelineIssue>>>
        {
            [typeof(CsvDataProvider)] = (provider, _, issues) => PipelineProviderRules.ValidateCsvDestination((CsvDataProvider)provider, issues),
            [typeof(ExcelDataProvider)] = (provider, _, issues) => PipelineProviderRules.ValidateExcelDestination((ExcelDataProvider)provider, issues),
            [typeof(ParquetDataProvider)] = (provider, _, issues) => PipelineProviderRules.ValidateParquetDestination((ParquetDataProvider)provider, issues),
            [typeof(HttpDataProvider)] = (provider, _, issues) => PipelineProviderRules.ValidateHttpDestination((HttpDataProvider)provider, issues),
            [typeof(SqlDataProvider)] = (provider, columns, issues) => PipelineProviderRules.ValidateSqlDestination((SqlDataProvider)provider, columns, issues),
            [typeof(MessageDataProvider)] = (provider, _, issues) => PipelineProviderRules.ValidateMessageDestination((MessageDataProvider)provider, issues)
        };

    public static Column[] GetSchema(DataProvider provider) => (provider as IProviderSchema)?.Schema ?? [];

    public static void ValidateSource(DataProvider provider, List<PipelineIssue> issues)
    {
        if (Sources.TryGetValue(provider.GetType(), out var validate)) validate(provider, issues);
    }

    public static void ValidateDestination(DataProvider provider, Column[] output, List<PipelineIssue> issues)
    {
        if (Destinations.TryGetValue(provider.GetType(), out var validate)) validate(provider, output, issues);
    }

    public static bool HasVariable(string? value) => value?.Contains("${", StringComparison.Ordinal) == true;

    public static bool IsSecretReference(string? value) =>
        value is not null && value.StartsWith(PipelineValues.SecretReferencePrefix, StringComparison.Ordinal) && value.EndsWith('}') &&
        value.Length > 10 && value[9..^1].All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    public static bool IsValidDelimiter(string delimiter) => delimiter.Length == 1 && delimiter is not ("\r" or "\n" or "\"");
    public static bool IsValidPort(string port) => int.TryParse(port, out var parsed) && parsed is >= 1 and <= 65535;
}
