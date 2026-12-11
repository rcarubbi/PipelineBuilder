using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PipelineBuilder.Application.Providers;

public sealed record PipelineSecretReference(string Name, string BlockId);

public static partial class PipelineSecretReferences
{
    public static IEnumerable<PipelineSecretReference> InProvider(DataProviderRecord provider)
    {
        IEnumerable<string?> values = provider switch
        {
            PostgresProviderRecord postgres => [postgres.Username, postgres.Password],
            SqlServerProviderRecord sqlServer => [sqlServer.Username, sqlServer.Password],
            OracleProviderRecord oracle => [oracle.Username, oracle.Password],
            MongoProviderRecord mongo => [mongo.ConnectionUri],
            RabbitMqProviderRecord rabbit => [rabbit.Password],
            KafkaProviderRecord kafka => [kafka.Password],
            PluginProviderRecord plugin => PluginSecrets(plugin.Config),
            ApiProviderRecord api => ActiveApiValues(api.Authentication, api.Username, api.Password, api.Token, api.ApiKey, api.OAuthTokenUrl,
                api.ClientId, api.ClientSecret, api.Scope, api.Headers),
            _ => []
        };

        return FromValues(provider.Id, values).Concat(ProviderExpressions(provider));
    }

    public static IEnumerable<PipelineSecretReference> InProvider(ApiDiscoveryRecord api) =>
        FromValues(api.Id, ActiveApiValues(api.Authentication, api.Username, api.Password, api.Token, api.ApiKey, api.OAuthTokenUrl,
            api.ClientId, api.ClientSecret, api.Scope, api.Headers));

    public static IEnumerable<PipelineSecretReference> InProvider(PostgresDiscoveryRecord postgres) =>
        FromValues(postgres.Id, [postgres.Username, postgres.Password]);

    public static IEnumerable<PipelineSecretReference> InProvider(SqlServerDiscoveryRecord sqlServer) =>
        FromValues(sqlServer.Id, [sqlServer.Username, sqlServer.Password]);

    public static IEnumerable<PipelineSecretReference> InProvider(OracleDiscoveryRecord oracle) =>
        FromValues(oracle.Id, [oracle.Username, oracle.Password]);

    public static IEnumerable<PipelineSecretReference> InProvider(MongoDiscoveryRecord mongo) =>
        FromValues(mongo.Id, [mongo.ConnectionUri]);

    private static IEnumerable<PipelineSecretReference> ProviderExpressions(DataProviderRecord provider) => provider switch
    {
        CsvProviderRecord csv => InExpression(csv.PathExpression, csv.Id).Concat(InExpression(csv.DelimiterExpression, csv.Id)),
        ExcelProviderRecord excel => InExpression(excel.PathExpression, excel.Id).Concat(InExpression(excel.SheetExpression, excel.Id)),
        ParquetProviderRecord parquet => InExpression(parquet.PathExpression, parquet.Id),
        _ => []
    };

    private static IEnumerable<PipelineSecretReference> FromValues(string blockId, IEnumerable<string?> values) =>
        values.SelectMany(value => value is null
            ? Enumerable.Empty<PipelineSecretReference>()
            : Regex.Matches(value, @"\$\{secret\.([A-Za-z0-9_]{1,128})\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                .Select(match => new PipelineSecretReference(match.Groups[1].Value, blockId)))
            .OfType<PipelineSecretReference>();

    private static IEnumerable<string?> PluginSecrets(JsonElement config, TextResolver? resolver = null)
    {
        if (config.ValueKind == JsonValueKind.Undefined) return [];
        using var document = JsonDocument.Parse(config.GetRawText());
        List<string?> values = [];
        Collect(document.RootElement);
        return values;

        void Collect(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    CollectText(property.Name);
                    Collect(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Collect(item);
            }
            else if (element.ValueKind == JsonValueKind.String)
            {
                CollectText(element.GetString() ?? "");
            }
        }

        void CollectText(string text)
        {
            if (resolver is not null)
            {
                var original = text;
                try { text = resolver.Text(text); }
                catch (PipelineDataException) { text = original; }
            }
            values.AddRange(Regex.Matches(text, @"\$\{secret\.[A-Za-z0-9_]{1,128}\}",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Select(match => match.Value));
        }
    }

    public static IEnumerable<PipelineSecretReference> InDocument(DocumentRecord document, string? environment = null)
    {
        var steps = document.Definition.Steps.Select(step => step.ConnectedProvider).OfType<DataProviderRecord>();
        var triggers = (document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>().Select(trigger => trigger.Provider)
            .Concat((document.Triggers ?? []).OfType<ReactiveStopTriggerRecord>().Select(trigger => trigger.Provider));
        if (environment is null)
        {
            var allProviders = steps.Concat(triggers).ToArray();
            var allDeclarations = VariableDeclarations(document.Definition);
            var allExpressions = document.Definition.EnvironmentExpressions ?? [];
            var allReferences = allProviders.SelectMany(InProviderDocument)
                .Concat(allExpressions.SelectMany(item =>
                    ReferencesInExpression(item.Value, $"Environment.{item.Environment}.{item.Name}",
                        new TextResolver(item.Environment, document.Environments.GetValueOrDefault(item.Environment) ?? new(),
                            allDeclarations, environmentExpressions: (document.Definition.EnvironmentExpressions ?? [])
                                .Where(candidate => candidate.Environment == item.Environment)
                                .GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
                                .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal)))))
                .Concat((document.Definition.Variables ?? []).SelectMany(variable =>
                    ReferencesInExpression(variable.Value, variable.Name,
                        new TextResolver("", new Dictionary<string, string>(), allDeclarations))))
                .Concat(document.Definition.Steps.SelectMany(step => PredicateOf(step) is { } predicate
                    ? InPredicateStatic(predicate) : []));
            return allReferences
                .Distinct();
        }
        if (!document.Environments.TryGetValue(environment, out var variables)) return [];

        var declarations = VariableDeclarations(document.Definition);
        var environmentExpressions = (document.Definition.EnvironmentExpressions ?? [])
            .Where(item => item.Environment == environment)
            .ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
        var scopedResolver = new TextResolver(environment, variables, declarations, environmentExpressions: environmentExpressions);
        var selectedTriggers = (document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>()
            .Where(trigger => trigger.Environments.Contains(environment, StringComparer.Ordinal)).Select(trigger => trigger.Provider)
            .Concat((document.Triggers ?? []).OfType<ReactiveStopTriggerRecord>()
                .Where(trigger => trigger.Environments.Contains(environment, StringComparer.Ordinal)).Select(trigger => trigger.Provider));
        return steps.Concat(selectedTriggers).SelectMany(provider => InProvider(provider, scopedResolver))
            .Concat(steps.Concat(selectedTriggers).SelectMany(provider => InExpressionSettings(provider, scopedResolver)))
            .Concat((document.Definition.Variables ?? []).SelectMany(variable =>
                ReferencesInExpression(variable.Value, variable.Name, scopedResolver)))
            .Concat(environmentExpressions.SelectMany(item =>
                ReferencesInExpression(item.Value, $"Environment.{environment}.{item.Key}", scopedResolver)))
            .Concat(document.Definition.Steps.SelectMany(step => PredicateOf(step) is { } predicate
                ? InPredicateRuntime(predicate, scopedResolver) : []))
            .Distinct();
    }

    public static IEnumerable<PipelineSecretReference> InExecution(DefinitionRecord definition,
        IEnumerable<ReactiveStopTriggerRecord>? stopTriggers,
        IEnumerable<EnvironmentExpressionRecord>? environmentExpressions = null,
        IEnumerable<VariableRecord>? variableExpressions = null)
    {
        var providers = definition.Steps.Select(step => step.ConnectedProvider).OfType<DataProviderRecord>()
            .Concat((stopTriggers ?? []).Select(trigger => trigger.Provider)).ToArray();
        var selectedVariables = (variableExpressions ?? definition.Variables ?? []).ToArray();
        var declarations = selectedVariables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.Name) && variable.Value is not null)
            .GroupBy(variable => variable.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
        var runtimeItems = (environmentExpressions ?? []).ToArray();
        var runtimeExpressions = runtimeItems.GroupBy(item => item.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
        var executionEnvironment = runtimeItems.Select(item => item.Environment).Distinct(StringComparer.Ordinal).SingleOrDefault() ?? "";
        var expressionResolver = new TextResolver(executionEnvironment, new Dictionary<string, string>(), declarations,
            environmentExpressions: runtimeExpressions);
        var runtimeVariableResolver = expressionResolver;
        return providers.SelectMany(provider => InProvider(provider, expressionResolver))
            .Concat(providers.SelectMany(provider => InExpressionSettings(provider, expressionResolver)))
            .Concat(selectedVariables.SelectMany(variable =>
                ReferencesInExpression(variable.Value, variable.Name, runtimeVariableResolver)))
            .Concat(runtimeItems.SelectMany(item =>
                ReferencesInExpression(item.Value, $"Environment.{item.Environment}.{item.Name}",
                    new TextResolver(item.Environment, new Dictionary<string, string>(), declarations,
                        environmentExpressions: runtimeExpressions))))
            .Concat(definition.Steps.SelectMany(step => PredicateOf(step) is { } predicate
                ? InPredicateRuntime(predicate, expressionResolver) : []))
            .Distinct();
    }

    private static PredicateRecord? PredicateOf(StepRecord step) => step switch
    {
        ReadRecord { Criteria: not null } read => PredicateFromCriteria(read.Criteria),
        FilterRecord filter => filter.Criteria,
        ValidateRowsRecord validate => new LogicalRecord(PredicateOperators.And,
            validate.Rules.Select(rule => rule.Criteria).ToArray()),
        _ => null
    };

    private static PredicateRecord? PredicateFromCriteria(ReadCriteriaRecord criteria) => criteria switch
    {
        RowReadCriteriaRecord row => row.Predicate,
        LogicalReadCriteriaRecord logical => new LogicalRecord(logical.Operator,
            logical.Children.Select(PredicateFromCriteria).OfType<PredicateRecord>().ToArray()),
        _ => null
    };

    public static IEnumerable<PipelineSecretReference> InExpression(TextExpressionRecord? expression, string blockId)
    {
        if (expression is null) return [];
        return expression switch
        {
            TextSecretRecord secret when secret.Name is not null && SecretNamePattern().IsMatch(secret.Name) =>
                [new PipelineSecretReference(secret.Name, blockId)],
            TextConcatRecord concat => InExpression(concat.Left, blockId).Concat(InExpression(concat.Right, blockId)),
            TextUtcRecord utc => InExpression(utc.FormatExpression, blockId),
            _ => []
        };
    }

    public static IEnumerable<PipelineSecretReference> InExpression(TextExpressionRecord? expression, string blockId,
        IReadOnlyDictionary<string, TextExpressionRecord> declarations)
    {
        if (expression is null) return [];
        return expression switch
        {
            TextSecretRecord secret when secret.Name is not null && SecretNamePattern().IsMatch(secret.Name) =>
                [new PipelineSecretReference(secret.Name, blockId)],
            TextConcatRecord concat => InExpression(concat.Left, blockId, declarations)
                .Concat(InExpression(concat.Right, blockId, declarations)),
            TextVariableRecord variable when declarations.TryGetValue(variable.Name, out var value) =>
                InExpression(value, blockId, declarations),
            TextUtcRecord utc => InExpression(utc.FormatExpression, blockId, declarations),
            _ => []
        };
    }

    private static IEnumerable<PipelineSecretReference> InProviderDocument(DataProviderRecord provider) =>
        provider is ApiProviderRecord api
            ? FromValues(api.Id, new[] { api.Username, api.Password, api.Token, api.ApiKey, api.OAuthTokenUrl,
                api.ClientId, api.ClientSecret, api.Scope }.Concat(api.Headers is null
                    ? Enumerable.Empty<string>() : api.Headers.Values))
                .Concat(ProviderExpressions(provider))
            : InProvider(provider);

    private static IEnumerable<PipelineSecretReference> InPredicateStatic(PredicateRecord? predicate) => predicate switch
    {
        ComparisonRecord comparison => InExpression(comparison.ColumnExpression, "Predicate")
            .Concat(InExpression(comparison.ValueExpression, "Predicate")),
        LogicalRecord logical => logical.Children.SelectMany(InPredicateStatic),
        _ => []
    };

    private static IEnumerable<PipelineSecretReference> ReferencesInExpression(TextExpressionRecord expression, string blockId,
        TextResolver resolver)
    {
        var direct = InExpression(expression, blockId, resolver.Declarations);
        try { return direct.Concat(FromValues(blockId, [RuntimeTextResolver.Resolve(expression, resolver)])); }
        catch (PipelineDataException) { return direct; }
    }

    private static IEnumerable<PipelineSecretReference> ReferencesInText(string? text, string blockId, TextResolver resolver)
    {
        if (text is null) return [];
        var direct = FromValues(blockId, [text]);
        try { return direct.Concat(FromValues(blockId, [resolver.Text(text)])); }
        catch (PipelineDataException) { return direct; }
    }

    private static IEnumerable<PipelineSecretReference> InExpressionSettings(DataProviderRecord provider, TextResolver resolver) =>
        provider switch
        {
            CsvProviderRecord { DelimiterExpression: not null } csv => ReferencesInExpression(csv.DelimiterExpression, csv.Id, resolver),
            ExcelProviderRecord { SheetExpression: not null } excel => ReferencesInExpression(excel.SheetExpression, excel.Id, resolver),
            _ => []
        };

    private static IEnumerable<PipelineSecretReference> InPredicateRuntime(PredicateRecord? predicate, TextResolver resolver) =>
        predicate switch
        {
            ComparisonRecord comparison => (comparison.ColumnExpression is null ? [] :
                    ReferencesInExpression(comparison.ColumnExpression, "Predicate", resolver))
                .Concat(comparison.ValueExpression is null ? [] :
                    ReferencesInExpression(comparison.ValueExpression, "Predicate", resolver)),
            LogicalRecord logical => logical.Children.SelectMany(child => InPredicateRuntime(child, resolver)),
            _ => []
        };

    public static bool TryParse(string? value, out string name)
    {
        name = "";
        if (value is null || !value.StartsWith(PipelineValues.SecretReferencePrefix, StringComparison.Ordinal) || !value.EndsWith('}'))
            return false;
        var candidate = value[PipelineValues.SecretReferencePrefix.Length..^1];
        if (candidate.Length is < 1 or > 128 || candidate.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_')) return false;
        name = candidate;
        return true;
    }

    private static IEnumerable<PipelineSecretReference> InProvider(DataProviderRecord provider, TextResolver resolver)
    {
        IEnumerable<PipelineSecretReference> references = provider switch
        {
            PostgresProviderRecord postgres => ReferencesInText(postgres.Username, provider.Id, resolver)
                .Concat(ReferencesInText(postgres.Password, provider.Id, resolver)),
            SqlServerProviderRecord sqlServer => ReferencesInText(sqlServer.Username, provider.Id, resolver)
                .Concat(ReferencesInText(sqlServer.Password, provider.Id, resolver)),
            OracleProviderRecord oracle => ReferencesInText(oracle.Username, provider.Id, resolver)
                .Concat(ReferencesInText(oracle.Password, provider.Id, resolver)),
            MongoProviderRecord mongo => ReferencesInText(mongo.ConnectionUri, provider.Id, resolver),
            RabbitMqProviderRecord rabbit => ReferencesInText(rabbit.Password, provider.Id, resolver),
            KafkaProviderRecord kafka => ReferencesInText(kafka.Password, provider.Id, resolver),
            PluginProviderRecord plugin => FromValues(provider.Id, PluginSecrets(plugin.Config, resolver)),
            ApiProviderRecord api => ReferencesInApiValues(api, provider.Id, resolver),
            _ => []
        };
        return references.Concat(provider switch
        {
            CsvProviderRecord { PathExpression: not null } csv => ReferencesInExpression(csv.PathExpression, provider.Id, resolver),
            CsvProviderRecord { DelimiterExpression: not null } csv =>
                ReferencesInExpression(csv.DelimiterExpression, provider.Id, resolver),
            ExcelProviderRecord { PathExpression: not null } excel => ReferencesInExpression(excel.PathExpression, provider.Id, resolver),
            ExcelProviderRecord { SheetExpression: not null } excel =>
                ReferencesInExpression(excel.SheetExpression, provider.Id, resolver),
            ParquetProviderRecord { PathExpression: not null } parquet =>
                ReferencesInExpression(parquet.PathExpression, provider.Id, resolver),
            _ => []
        });
    }

    private static IEnumerable<PipelineSecretReference> ReferencesInApiValues(ApiProviderRecord api, string blockId, TextResolver resolver)
    {
        var authentication = api.Authentication;
        try { authentication = resolver.Text(authentication); }
        catch (PipelineDataException) { authentication = api.Authentication; }
        authentication ??= "";
        var active = ActiveApiValues(authentication, api.Username, api.Password, api.Token, api.ApiKey, api.OAuthTokenUrl,
            api.ClientId, api.ClientSecret, api.Scope, api.Headers);
        return active.SelectMany(value => ReferencesInText(value, blockId, resolver));
    }

    private static Dictionary<string, TextExpressionRecord> VariableDeclarations(DefinitionRecord definition)
        => (definition.Variables ?? []).Where(variable => !string.IsNullOrWhiteSpace(variable.Name) && variable.Value is not null)
            .GroupBy(variable => variable.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);

    [GeneratedRegex("^[A-Za-z0-9_]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretNamePattern();

    private static IEnumerable<string?> ActiveApiValues(string authentication, string? username, string? password, string? token, string? apiKey,
        string? oauthTokenUrl, string? clientId, string? clientSecret, string? scope, Dictionary<string, string>? headers) =>
        (authentication switch
        {
            ProviderSettings.AuthenticationBasic => new string?[] { username, password },
            ProviderSettings.AuthenticationBearer => [token],
            ProviderSettings.AuthenticationApiKey => [apiKey],
            ProviderSettings.AuthenticationOAuth2 => [oauthTokenUrl, clientId, clientSecret, scope],
            _ => []
        }).Concat(headers is null ? Enumerable.Empty<string>() : headers.Values);

}
