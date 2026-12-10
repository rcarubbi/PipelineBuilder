using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Providers;

internal static partial class ProviderPluginConfigurationResolver
{
    public static ProviderPluginConfiguration Prepare(LoadedProviderKind kind, int version, string json,
        IReadOnlyDictionary<string, string> secrets, string blockId, TextResolver textResolver)
    {
        if (json.Length > 65536) throw new PipelineDataException("Plugin configuration exceeds 65536 characters.", blockId);
        try
        {
            var originalReferences = SecretReferences(json, textResolver);
            ProviderPluginConfiguration migrated;
            try
            {
                migrated = kind.Runtime.MigrateConfiguration(version, json);
                kind.Runtime.ValidateConfiguration(migrated.Json);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw new PipelineDataException("Provider plugin configuration is invalid.", blockId, ex); }
            if (migrated.Version != kind.Manifest.ConfigVersion)
                throw new PipelineDataException($"Plugin kind '{kind.ModuleManifest.Id}/{kind.Manifest.Id}' did not migrate configuration to version {kind.Manifest.ConfigVersion}.", blockId);
            if (migrated.Json.Length > 65536) throw new PipelineDataException("Plugin configuration exceeds 65536 characters.", blockId);
            if (!originalReferences.SetEquals(SecretReferences(migrated.Json, textResolver)))
                throw new PipelineDataException(
                    $"Provider plugin kind '{kind.ModuleManifest.Id}/{kind.Manifest.Id}' migration changed its secret references.", blockId);
            var node = JsonNode.Parse(migrated.Json) ?? throw new JsonException();
            var resolved = JsonSerializer.Serialize(ResolveNode(node, secrets, blockId));
            if (resolved.Length > 65536) throw new PipelineDataException("Resolved plugin configuration exceeds 65536 characters.", blockId);
            return new(migrated.Version, resolved);
        }
        catch (JsonException ex) { throw new PipelineDataException("Plugin configuration is invalid JSON.", blockId, ex); }
    }

    private static HashSet<string> SecretReferences(string json, TextResolver resolver)
    {
        using var document = JsonDocument.Parse(json);
        HashSet<string> references = new(StringComparer.Ordinal);
        Collect(document.RootElement);
        return references;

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
                CollectText(element.GetString() ?? "");
        }

        void CollectText(string text)
        {
            try { AddReferences(resolver.Text(text)); }
            catch (PipelineDataException) { AddReferences(text); }
        }

        void AddReferences(string text)
        {
            foreach (Match match in SecretReference().Matches(text))
                references.Add(match.Groups[1].Value);
        }
    }

    private static JsonNode? ResolveNode(JsonNode? node, IReadOnlyDictionary<string, string> secrets, string blockId)
    {
        if (node is JsonObject obj)
        {
            JsonObject resolved = new();
            foreach (var pair in obj)
            {
                var key = ResolveSecrets(pair.Key, secrets, blockId);
                if (resolved.ContainsKey(key)) throw new PipelineDataException("Plugin configuration keys collide after resolving secrets.", blockId);
                resolved.Add(key, ResolveNode(pair.Value, secrets, blockId));
            }
            return resolved;
        }
        if (node is JsonArray array)
        {
            JsonArray resolved = new();
            foreach (var item in array) resolved.Add(ResolveNode(item, secrets, blockId));
            return resolved;
        }
        return node is JsonValue value && value.TryGetValue<string>(out var text)
            ? JsonValue.Create(ResolveSecrets(text, secrets, blockId)) : node?.DeepClone();
    }

    private static string ResolveSecrets(string text, IReadOnlyDictionary<string, string> secrets, string blockId) =>
        SecretReference().Replace(text, match =>
        {
            if (!secrets.TryGetValue(match.Groups[1].Value, out var secret))
                throw new PipelineDataException($"Pipeline secret '{match.Groups[1].Value}' is not configured for the selected environment.", blockId);
            return secret;
        });

    [GeneratedRegex(@"\$\{secret\.([A-Za-z0-9_]{1,128})\}", RegexOptions.CultureInvariant)]
    private static partial Regex SecretReference();
}
