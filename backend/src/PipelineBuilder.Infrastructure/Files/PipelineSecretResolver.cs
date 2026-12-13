using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Domain.Pipelines;
using System.Text.RegularExpressions;

namespace PipelineBuilder.Infrastructure.Files;

internal static class PipelineSecretResolver
{
    public static string? Resolve(string? value, IReadOnlyDictionary<string, string> secrets, string? blockId = null)
    {
        if (value is null) return null;
        return Regex.Replace(value, @"\$\{secret\.([^{}]*)\}", match =>
        {
            if (!PipelineSecretReferences.TryParse(match.Value, out var name))
                throw new PipelineDataException("Pipeline secret reference is invalid.", blockId);
            return secrets.TryGetValue(name, out var secret)
                ? secret
                : throw new PipelineDataException($"Pipeline secret '{name}' is not configured for the selected environment.", blockId);
        }, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}
