using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Providers;

public sealed class ProviderPluginFrontendCatalog(ProviderPluginRegistry plugins) : IProviderPluginFrontendCatalog
{
    public ProviderPluginFrontendKindRecord[] ListKinds() => plugins.All
        .SelectMany(module => module.Kinds.Keys
            .Where(kindId => module.FrontendFiles.ContainsKey($"{kindId}.kind.js"))
            .Select(kindId => new ProviderPluginFrontendKindRecord(module.Manifest.Id, kindId)))
        .ToArray();

    public ProviderPluginFrontendFileRecord? GetFile(string moduleId, string path)
    {
        if (string.IsNullOrEmpty(moduleId) || string.IsNullOrEmpty(path) || !plugins.TryGetModule(moduleId, out var module) ||
            !module.FrontendFiles.TryGetValue(path, out var content) ||
            !ProviderPluginRegistry.TryGetFrontendContentType(Path.GetExtension(path), out var contentType))
            return null;

        return new(content, contentType);
    }
}
