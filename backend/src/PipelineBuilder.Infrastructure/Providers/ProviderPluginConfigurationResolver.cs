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
            var originalReferences = SecretReferences(json, kind.Manifest, textResolver, blockId);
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
            if (!originalReferences.SetEquals(SecretReferences(migrated.Json, kind.Manifest, textResolver, blockId)))
                throw new PipelineDataException(
                    $"Provider plugin kind '{kind.ModuleManifest.Id}/{kind.Manifest.Id}' migration changed its secret references.", blockId);
            var node = JsonNode.Parse(migrated.Json) ?? throw new JsonException();
            ValidateDeclaredProperties(node, kind.Manifest, textResolver, blockId);
            var resolved = JsonSerializer.Serialize(ResolveNode(node, kind.Manifest, secrets, textResolver, blockId));
            if (resolved.Length > 65536) throw new PipelineDataException("Resolved plugin configuration exceeds 65536 characters.", blockId);
            return new(migrated.Version, resolved);
        }
        catch (JsonException ex) { throw new PipelineDataException("Plugin configuration is invalid JSON.", blockId, ex); }
    }

    private static HashSet<string> SecretReferences(string json, ProviderPluginKindManifest manifest, TextResolver resolver, string blockId)
    {
        using var document = JsonDocument.Parse(json);
        HashSet<string> references = new(StringComparer.Ordinal);
        Collect(document.RootElement);
        return references;

        void Collect(JsonElement element, string? path = null)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    var propertyPath = path is null ? property.Name : $"{path}.{property.Name}";
                    Collect(property.Value, propertyPath);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Collect(item, path);
            }
            else if (element.ValueKind == JsonValueKind.String && path is not null &&
                     manifest.TextProperties!.Contains(path, StringComparer.Ordinal))
                CollectText(element.GetString() ?? "", path);
        }

        void CollectText(string text, string property)
        {
            if (!manifest.TextProperties!.Contains(property, StringComparer.Ordinal)) return;
            string resolved;
            try
            {
                resolved = resolver.Text(text);
                resolved = resolved.Replace("\u0001secret:", "${secret.", StringComparison.Ordinal)
                    .Replace("\u0001", "}", StringComparison.Ordinal);
            }
            catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, blockId, ex); }
            AddReferences(resolved);
        }

        void AddReferences(string text)
        {
            foreach (Match match in SecretReference().Matches(text))
                references.Add(match.Groups[1].Value);
        }
    }

    private static JsonNode? ResolveNode(JsonNode? node, ProviderPluginKindManifest manifest,
        IReadOnlyDictionary<string, string> secrets, TextResolver resolver, string blockId, string? path = null)
    {
        if (node is JsonObject obj)
        {
            JsonObject resolved = new();
            foreach (var pair in obj)
            {
                var key = pair.Key;
                if (resolved.ContainsKey(key)) throw new PipelineDataException("Plugin configuration keys collide after resolving secrets.", blockId);
                var propertyPath = path is null ? pair.Key : $"{path}.{pair.Key}";
                resolved.Add(key, ResolveNode(pair.Value, manifest, secrets, resolver, blockId, propertyPath));
            }
            return resolved;
        }
        if (node is JsonArray array)
        {
            JsonArray resolved = new();
            foreach (var item in array) resolved.Add(ResolveNode(item, manifest, secrets, resolver, blockId, path));
            return resolved;
        }
        if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || path is null ||
            !manifest.TextProperties!.Contains(path, StringComparer.Ordinal)) return node?.DeepClone();
        try { text = resolver.Text(text); }
        catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, blockId, ex); }
        text = text.Replace("\u0001secret:", "${secret.", StringComparison.Ordinal)
            .Replace("\u0001", "}", StringComparison.Ordinal);
        if (manifest.SensitiveProperties!.Contains(path, StringComparer.Ordinal) &&
            !SecretReference().IsMatch(text))
            throw new PipelineDataException($"Plugin sensitive property '{path}' must contain a secret reference.", blockId);
        return JsonValue.Create(manifest.SensitiveProperties!.Contains(path, StringComparer.Ordinal)
            ? ResolveSecrets(text, secrets, blockId)
            : text);
    }

    private static void ValidateDeclaredProperties(JsonNode? node, ProviderPluginKindManifest manifest,
        TextResolver resolver, string blockId)
    {
        HashSet<string> found = new(StringComparer.Ordinal);
        Walk(node);
        void Walk(JsonNode? current, string? path = null)
        {
            if (current is JsonObject obj)
                foreach (var pair in obj)
                {
                    var propertyPath = path is null ? pair.Key : $"{path}.{pair.Key}";
                    if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text) &&
                        (manifest.TextProperties!.Contains(propertyPath, StringComparer.Ordinal) ||
                         manifest.SensitiveProperties!.Contains(propertyPath, StringComparer.Ordinal)))
                    {
                        found.Add(propertyPath);
                        if (manifest.SensitiveProperties!.Contains(propertyPath, StringComparer.Ordinal))
                        {
                            try { text = resolver.Text(text); }
                            catch (PipelineDataException ex) { throw new PipelineDataException(ex.Message, blockId, ex); }
                            if (!SecretReference().IsMatch(text))
                                throw new PipelineDataException($"Plugin sensitive property '{propertyPath}' must contain a secret reference.", blockId);
                        }
                    }
                    Walk(pair.Value, propertyPath);
                }
            else if (current is JsonArray array)
                foreach (var item in array) Walk(item, path);
        }

        foreach (var property in manifest.SensitiveProperties!)
            if (!manifest.TextProperties!.Contains(property, StringComparer.Ordinal))
                throw new PipelineDataException($"Plugin sensitive property '{property}' must also be declared as text.", blockId);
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
