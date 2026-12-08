using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;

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
}
