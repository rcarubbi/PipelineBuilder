using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PipelineBuilder.Application.Providers;

public sealed record PipelineSecretReference(string Name, string BlockId);

public static class PipelineSecretReferences
{
    public static IEnumerable<PipelineSecretReference> InProvider(DataProviderRecord provider)
    {
        IEnumerable<string?> values = provider switch
        {
            CsvProviderRecord csv => [csv.Path, csv.Delimiter],
            ExcelProviderRecord excel => [excel.Path, excel.Sheet],
            ParquetProviderRecord parquet => [parquet.Path],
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

        return FromValues(provider.Id, values);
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

    private static IEnumerable<PipelineSecretReference> FromValues(string blockId, IEnumerable<string?> values) =>
        values.Where(value => value is not null)
            .SelectMany(value => Regex.Matches(value!, @"\$\{secret\.[^{}]*\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                .Select(match => TryParse(match.Value, out var name) ? new PipelineSecretReference(name, blockId) : null))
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
                if (element.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String &&
                    kind.GetString() == "secret" && element.TryGetProperty("name", out _) &&
                    element.TryGetProperty("id", out _) &&
                    TryReadPluginTextExpression(element) is TextSecretRecord secret)
                {
                    values.AddRange(ExpressionReferences(secret, resolver)
                        .Select(reference => $"${{secret.{reference.Name}}}"));
                    return;
                }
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
        if (environment is null && document.Environments.Count > 0)
            return document.Environments.Keys.SelectMany(name => InDocument(document, name)).Distinct();
        var steps = document.Definition.Steps.Select(step => step.ConnectedProvider).OfType<DataProviderRecord>();
        var triggers = (document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>().Select(trigger => trigger.Provider)
            .Concat((document.Triggers ?? []).OfType<ReactiveStopTriggerRecord>().Select(trigger => trigger.Provider));
        if (environment is null)
            return steps.Concat(triggers).SelectMany(InProviderDocument)
                .Concat(steps.Concat(triggers).SelectMany(provider => ProviderExpressions(provider).SelectMany(expression => ExpressionReferences(expression))))
                .Concat(DefinitionExpressions(document.Definition).SelectMany(expression => ExpressionReferences(expression)))
                .Concat((document.Triggers ?? []).OfType<FileTriggerRecord>().SelectMany(trigger => ExpressionReferences(trigger.PathExpression)))
                .Distinct();
        if (!document.Environments.TryGetValue(environment, out var variables)) return [];

        var resolver = new TextResolver(environment, variables, VariableDeclarations(document.Definition));
        var selectedTriggers = (document.Triggers ?? []).OfType<ReactiveStartTriggerRecord>()
            .Where(trigger => trigger.Environments.Contains(environment, StringComparer.Ordinal)).Select(trigger => trigger.Provider)
            .Concat((document.Triggers ?? []).OfType<ReactiveStopTriggerRecord>()
                .Where(trigger => trigger.Environments.Contains(environment, StringComparer.Ordinal)).Select(trigger => trigger.Provider));
        return steps.Concat(selectedTriggers).SelectMany(provider => InProvider(provider, resolver))
            .Concat(steps.Concat(selectedTriggers).SelectMany(provider => ProviderExpressions(provider).SelectMany(expression => ExpressionReferences(expression, resolver))))
            .Concat(DefinitionExpressions(document.Definition).SelectMany(expression => ExpressionReferences(expression, resolver)))
            .Concat((document.Triggers ?? []).OfType<FileTriggerRecord>()
                .Where(trigger => trigger.Environments.Contains(environment, StringComparer.Ordinal))
                .SelectMany(trigger => ExpressionReferences(trigger.PathExpression, resolver)))
            .Distinct();
    }

    public static IEnumerable<PipelineSecretReference> InExecution(DefinitionRecord definition,
        IEnumerable<ReactiveStopTriggerRecord>? stopTriggers, string environment = "",
        IReadOnlyDictionary<string, string>? variables = null)
    {
        var resolver = new TextResolver(environment, variables ?? new Dictionary<string, string>(), VariableDeclarations(definition));
        var providers = definition.Steps.Select(step => step.ConnectedProvider).OfType<DataProviderRecord>()
            .Concat((stopTriggers ?? []).Select(trigger => trigger.Provider));
        return providers.SelectMany(InProvider)
            .Concat(DefinitionExpressions(definition).SelectMany(expression => ExpressionReferences(expression, resolver)))
            .Distinct();
    }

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

    private static IEnumerable<PipelineSecretReference> InProviderDocument(DataProviderRecord provider) =>
        provider is ApiProviderRecord api ? FromValues(api.Id, AllApiValues(api)) : InProvider(provider);

    private static IEnumerable<TextExpressionRecord?> ProviderExpressions(DataProviderRecord provider) => provider switch
    {
        CsvProviderRecord csv => [csv.PathExpression, csv.DelimiterExpression],
        ExcelProviderRecord excel => [excel.PathExpression, excel.SheetExpression],
        ParquetProviderRecord parquet => [parquet.PathExpression],
        _ => []
    };

    private static IEnumerable<PipelineSecretReference> ExpressionReferences(TextExpressionRecord? expression, TextResolver? resolver = null) => expression switch
    {
        TextSecretRecord secret => ExpressionReferences(secret.Name, resolver).Concat(SecretReference(secret, resolver)),
        TextEnvironmentRecord environment => ExpressionReferences(environment.Name, resolver),
        TextConcatRecord concat => ExpressionReferences(concat.Left, resolver).Concat(ExpressionReferences(concat.Right, resolver)),
        TextUtcRecord utc => ExpressionReferences(utc.Format, resolver),
        _ => []
    };

    private static IEnumerable<PipelineSecretReference> SecretReference(TextSecretRecord secret, TextResolver? resolver)
    {
        string? name = null;
        if (resolver is not null)
        {
            try { name = resolver.Expression(secret.Name, 0); }
            catch (PipelineDataException) { yield break; }
        }
        else name = StaticText(secret.Name);
        if (name is not null && Regex.IsMatch(name, @"^[A-Za-z0-9_]{1,128}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            yield return new PipelineSecretReference(name, secret.Id);
    }

    private static string? StaticText(TextExpressionRecord expression) => expression switch
    {
        TextLiteralRecord literal => literal.Value,
        TextConcatRecord concat when StaticText(concat.Left) is { } left && StaticText(concat.Right) is { } right => left + right,
        _ => null
    };

    private static IEnumerable<TextExpressionRecord?> DefinitionExpressions(DefinitionRecord definition)
    {
        foreach (var variable in definition.Variables ?? []) yield return variable.Value;
        foreach (var step in definition.Steps)
        {
            switch (step)
            {
                case ReadRecord { Criteria: not null } read:
                    foreach (var expression in CriteriaExpressions(read.Criteria)) yield return expression;
                    break;
                case FilterRecord filter:
                    foreach (var expression in PredicateExpressions(filter.Criteria)) yield return expression;
                    break;
                case ValidateRowsRecord validation:
                    foreach (var rule in validation.Rules)
                        foreach (var expression in PredicateExpressions(rule.Criteria)) yield return expression;
                    break;
            }
        }
    }

    private static TextExpressionRecord? TryReadPluginTextExpression(JsonElement element)
    {
        try
        {
            return JsonSerializer.Deserialize<TextExpressionRecord>(element.GetRawText(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IEnumerable<PipelineSecretReference> InExpression(TextExpressionRecord? expression) =>
        ExpressionReferences(expression);

    public static IEnumerable<PipelineSecretReference> InText(string? text, string blockId) =>
        FromValues(blockId, [text]);

    private static IEnumerable<TextExpressionRecord?> CriteriaExpressions(ReadCriteriaRecord criteria) => criteria switch
    {
        RowReadCriteriaRecord row => PredicateExpressions(row.Predicate),
        LogicalReadCriteriaRecord logical => logical.Children.SelectMany(CriteriaExpressions),
        _ => []
    };

    private static IEnumerable<TextExpressionRecord?> PredicateExpressions(PredicateRecord predicate) => predicate switch
    {
        ComparisonRecord comparison => [comparison.ColumnExpression, comparison.ValueExpression],
        NullRecord check => [check.ColumnExpression],
        LogicalRecord logical => logical.Children.SelectMany(PredicateExpressions),
        _ => []
    };

    private static IEnumerable<PipelineSecretReference> InProvider(DataProviderRecord provider, TextResolver resolver)
    {
        IEnumerable<string?> values = provider switch
        {
            PostgresProviderRecord postgres => [Resolve(postgres.Username, resolver), Resolve(postgres.Password, resolver)],
            SqlServerProviderRecord sqlServer => [Resolve(sqlServer.Username, resolver), Resolve(sqlServer.Password, resolver)],
            OracleProviderRecord oracle => [Resolve(oracle.Username, resolver), Resolve(oracle.Password, resolver)],
            MongoProviderRecord mongo => [Resolve(mongo.ConnectionUri, resolver)],
            RabbitMqProviderRecord rabbit => [Resolve(rabbit.Password, resolver)],
            KafkaProviderRecord kafka => [Resolve(kafka.Password, resolver)],
            PluginProviderRecord plugin => PluginSecrets(plugin.Config, resolver),
            ApiProviderRecord api => ResolvedApiValues(api, resolver),
            _ => []
        };
        return FromValues(provider.Id, values);
    }

    private static IEnumerable<string?> ResolvedApiValues(ApiProviderRecord api, TextResolver resolver)
    {
        var authentication = Resolve(api.Authentication, resolver) ?? "";
        return ActiveApiValues(authentication, api.Username, api.Password, api.Token, api.ApiKey, api.OAuthTokenUrl,
            api.ClientId, api.ClientSecret, api.Scope, api.Headers).Select(value => Resolve(value, resolver));
    }

    private static string? Resolve(string? value, TextResolver resolver)
    {
        if (value is null) return null;
        try { return resolver.Text(value); }
        catch (PipelineDataException) { return value; }
    }

    private static Dictionary<string, TextExpressionRecord> VariableDeclarations(DefinitionRecord definition)
        => (definition.Variables ?? []).Where(variable => !string.IsNullOrWhiteSpace(variable.Name) && variable.Value is not null)
            .GroupBy(variable => variable.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);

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

    private static IEnumerable<string?> AllApiValues(ApiProviderRecord api) =>
        new string?[] { api.Username, api.Password, api.Token, api.ApiKey, api.OAuthTokenUrl, api.ClientId, api.ClientSecret, api.Scope }
            .Concat(api.Headers is null ? Enumerable.Empty<string>() : api.Headers.Values);
}
