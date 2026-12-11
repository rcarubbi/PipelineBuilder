using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.PluginSdk;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PipelineBuilder.Infrastructure.Files;

internal static class PipelineSecretResolver
{
    public static string? Resolve(string? value, IReadOnlyDictionary<string, string> secrets, string? blockId = null)
    {
        if (value is null || !value.StartsWith(PipelineValues.SecretReferencePrefix, StringComparison.Ordinal)) return value;
        if (!PipelineSecretReferences.TryParse(value, out var name))
            throw new PipelineDataException("Pipeline secret reference is invalid.", blockId);
        return secrets.TryGetValue(name, out var secret)
            ? secret
            : throw new PipelineDataException($"Pipeline secret '{name}' is not configured for the selected environment.", blockId);
    }

    public static string ResolveExpression(string? value, IReadOnlyDictionary<string, string> secrets, string? blockId = null)
    {
        return Regex.Replace(value ?? "", @"\u0001secret:([A-Za-z0-9_]{1,128})\u0001", match =>
            secrets.TryGetValue(match.Groups[1].Value, out var secret)
                ? secret
                : throw new PipelineDataException($"Pipeline secret '{match.Groups[1].Value}' is not configured for the selected environment.", blockId),
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    public static DataProviderRecord ResolveProvider(DataProviderRecord provider, IReadOnlyDictionary<string, string> secrets) =>
        provider switch
        {
            PostgresProviderRecord value => value with
            {
                Host = Resolve(value.Host, secrets, value.Id)!, Port = Resolve(value.Port, secrets, value.Id)!,
                Database = Resolve(value.Database, secrets, value.Id)!, Username = Resolve(value.Username, secrets, value.Id)!,
                Password = Resolve(value.Password, secrets, value.Id)!, SslMode = Resolve(value.SslMode, secrets, value.Id)!,
                Query = Resolve(value.Query, secrets, value.Id)!, Schema = value.Schema.Select(ResolveColumn).ToArray(),
                WriteMode = Resolve(value.WriteMode, secrets, value.Id)!,
                Destination = Resolve(value.Destination, secrets, value.Id)!, TargetSchema = Resolve(value.TargetSchema, secrets, value.Id),
                TargetTable = Resolve(value.TargetTable, secrets, value.Id), ConflictColumns = value.ConflictColumns?.Select(item => Resolve(item, secrets, value.Id)!).ToArray()
            },
            SqlServerProviderRecord value => value with
            {
                Host = Resolve(value.Host, secrets, value.Id)!, Port = Resolve(value.Port, secrets, value.Id)!,
                Database = Resolve(value.Database, secrets, value.Id)!, Username = Resolve(value.Username, secrets, value.Id)!,
                Password = Resolve(value.Password, secrets, value.Id)!, Query = Resolve(value.Query, secrets, value.Id)!,
                Schema = value.Schema.Select(ResolveColumn).ToArray(),
                WriteMode = Resolve(value.WriteMode, secrets, value.Id)!, Destination = Resolve(value.Destination, secrets, value.Id)!,
                TargetSchema = Resolve(value.TargetSchema, secrets, value.Id)!, TargetTable = Resolve(value.TargetTable, secrets, value.Id)!,
                ConflictColumns = value.ConflictColumns?.Select(item => Resolve(item, secrets, value.Id)!).ToArray()
            },
            OracleProviderRecord value => value with
            {
                Host = Resolve(value.Host, secrets, value.Id)!, Port = Resolve(value.Port, secrets, value.Id)!,
                ServiceName = Resolve(value.ServiceName, secrets, value.Id)!, Username = Resolve(value.Username, secrets, value.Id)!,
                Password = Resolve(value.Password, secrets, value.Id)!, Query = Resolve(value.Query, secrets, value.Id)!,
                Schema = value.Schema.Select(ResolveColumn).ToArray(),
                WriteMode = Resolve(value.WriteMode, secrets, value.Id)!, TargetSchema = Resolve(value.TargetSchema, secrets, value.Id)!,
                TargetTable = Resolve(value.TargetTable, secrets, value.Id)!,
                ConflictColumns = value.ConflictColumns?.Select(item => Resolve(item, secrets, value.Id)!).ToArray()
            },
            MongoProviderRecord value => value with
            {
                ConnectionUri = Resolve(value.ConnectionUri, secrets, value.Id)!, Database = Resolve(value.Database, secrets, value.Id)!,
                Collection = Resolve(value.Collection, secrets, value.Id)!, Query = Resolve(value.Query, secrets, value.Id)!,
                Schema = value.Schema.Select(ResolveColumn).ToArray(),
                WriteMode = Resolve(value.WriteMode, secrets, value.Id)!, KeyColumns = value.KeyColumns?.Select(item => Resolve(item, secrets, value.Id)!).ToArray()
            },
            RabbitMqProviderRecord value => value with
            {
                Host = Resolve(value.Host, secrets, value.Id)!, Port = Resolve(value.Port, secrets, value.Id)!,
                Username = Resolve(value.Username, secrets, value.Id)!, Password = Resolve(value.Password, secrets, value.Id)!,
                VirtualHost = Resolve(value.VirtualHost, secrets, value.Id)!, Queue = Resolve(value.Queue, secrets, value.Id)!,
                Exchange = Resolve(value.Exchange, secrets, value.Id)!, RoutingKey = Resolve(value.RoutingKey, secrets, value.Id)!,
                AcknowledgmentMode = Resolve(value.AcknowledgmentMode, secrets, value.Id)!,
                InvalidMessageBehavior = Resolve(value.InvalidMessageBehavior, secrets, value.Id)!,
                Schema = value.Schema.Select(ResolveColumn).ToArray()
            },
            KafkaProviderRecord value => value with
            {
                BootstrapServers = Resolve(value.BootstrapServers, secrets, value.Id)!, Topic = Resolve(value.Topic, secrets, value.Id)!,
                GroupId = Resolve(value.GroupId, secrets, value.Id)!, SecurityProtocol = Resolve(value.SecurityProtocol, secrets, value.Id)!,
                SaslMechanism = Resolve(value.SaslMechanism, secrets, value.Id)!, Username = Resolve(value.Username, secrets, value.Id)!,
                Password = Resolve(value.Password, secrets, value.Id)!, InitialOffset = Resolve(value.InitialOffset, secrets, value.Id)!,
                AcknowledgmentMode = Resolve(value.AcknowledgmentMode, secrets, value.Id)!,
                InvalidMessageBehavior = Resolve(value.InvalidMessageBehavior, secrets, value.Id)!,
                KeyColumn = Resolve(value.KeyColumn, secrets, value.Id), Schema = value.Schema.Select(ResolveColumn).ToArray()
            },
            ApiProviderRecord value => value with
            {
                Url = Resolve(value.Url, secrets, value.Id)!, Method = Resolve(value.Method, secrets, value.Id)!,
                Format = Resolve(value.Format, secrets, value.Id)!, Authentication = Resolve(value.Authentication, secrets, value.Id)!,
                DataPath = Resolve(value.DataPath, secrets, value.Id)!, Username = Resolve(value.Username, secrets, value.Id),
                Password = Resolve(value.Password, secrets, value.Id), Token = Resolve(value.Token, secrets, value.Id),
                ApiKeyName = Resolve(value.ApiKeyName, secrets, value.Id), ApiKey = Resolve(value.ApiKey, secrets, value.Id),
                OAuthTokenUrl = Resolve(value.OAuthTokenUrl, secrets, value.Id), ClientId = Resolve(value.ClientId, secrets, value.Id),
                ClientSecret = Resolve(value.ClientSecret, secrets, value.Id), Scope = Resolve(value.Scope, secrets, value.Id),
                NextPath = Resolve(value.NextPath, secrets, value.Id), Body = Resolve(value.Body, secrets, value.Id),
                Headers = value.Headers?.ToDictionary(pair => Resolve(pair.Key, secrets, value.Id)!, pair => Resolve(pair.Value, secrets, value.Id)!, StringComparer.OrdinalIgnoreCase),
                Schema = value.Schema.Select(ResolveColumn).ToArray()
            },
            _ => provider
        };

    private static ColumnRecord ResolveColumn(ColumnRecord column) => column with { };

    public static string ResolvePluginTextProperties(JsonElement config, ProviderPluginKindManifest manifest,
        IReadOnlyDictionary<string, string> secrets, string blockId)
    {
        JsonNode? ResolveNode(JsonNode? node, string? path = null)
        {
            if (node is JsonObject obj)
            {
                var result = new JsonObject();
                foreach (var pair in obj)
                {
                    var childPath = path is null ? pair.Key : $"{path}.{pair.Key}";
                    result.Add(pair.Key, ResolveNode(pair.Value, childPath));
                }
                return result;
            }
            if (node is JsonArray array)
            {
                var result = new JsonArray();
                foreach (var item in array) result.Add(ResolveNode(item, path));
                return result;
            }
            if (node is JsonValue value && value.TryGetValue<string>(out var text) && path is not null &&
                manifest.TextProperties!.Contains(path, StringComparer.Ordinal))
                return JsonValue.Create(ResolveExpression(text, secrets, blockId));
            return node?.DeepClone();
        }

        using var source = JsonDocument.Parse(config.GetRawText());
        var result = ResolveNode(JsonNode.Parse(source.RootElement.GetRawText()));
        return JsonSerializer.Serialize(result);
    }
}
