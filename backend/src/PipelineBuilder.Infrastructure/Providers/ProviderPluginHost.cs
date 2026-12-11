using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Providers;

public sealed record LoadedProviderKind(ProviderPluginManifest ModuleManifest, IProviderPluginModule ModuleRuntime,
    ProviderPluginKindManifest Manifest, IProviderPluginKind Runtime);
public sealed record LoadedProviderModule(ProviderPluginManifest Manifest, IProviderPluginModule Runtime,
    IReadOnlyDictionary<string, LoadedProviderKind> Kinds, IReadOnlyDictionary<string, byte[]> FrontendFiles);

public sealed class ProviderPluginRegistry(IReadOnlyDictionary<string, LoadedProviderModule> modules)
{
    public const string HttpClientName = "provider-plugin";
    public IEnumerable<LoadedProviderModule> All => modules.Values;

    public bool TryGetModule(string moduleId, out LoadedProviderModule module) => modules.TryGetValue(moduleId, out module!);

    public bool TryGetKind(string moduleId, string kindId, out LoadedProviderKind kind)
    {
        kind = null!;
        return modules.TryGetValue(moduleId, out var module) && module.Kinds.TryGetValue(kindId, out kind!);
    }

    public IReadOnlyDictionary<string, IProviderPluginModule> Dependencies(string moduleId) =>
        modules.TryGetValue(moduleId, out var module)
            ? module.Manifest.Dependencies.ToDictionary(dependency => dependency.Id, dependency => modules[dependency.Id].Runtime,
                StringComparer.Ordinal)
            : new Dictionary<string, IProviderPluginModule>(StringComparer.Ordinal);

    public static ProviderPluginRegistry Load(string directory)
    {
        if (!Directory.Exists(directory)) return new(new Dictionary<string, LoadedProviderModule>(StringComparer.Ordinal));
        var packages = Directory.GetFiles(directory, "*.zip", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.OrdinalIgnoreCase).Select(ReadPackage).ToArray();
        var ordered = ProviderPluginGraph.Order(packages.Select(package => package.Manifest).ToArray());
        var byId = packages.ToDictionary(package => package.Manifest.Id, StringComparer.Ordinal);
        Dictionary<string, LoadedProviderModule> modules = new(StringComparer.Ordinal);
        foreach (var manifest in ordered)
        {
            var package = byId[manifest.Id];
            using var assemblyStream = new MemoryStream(package.AssemblyBytes);
            var assembly = AssemblyLoadContext.Default.LoadFromStream(assemblyStream);
            var type = assembly.GetType(package.EntryType, throwOnError: true, ignoreCase: false)!;
            if (Activator.CreateInstance(type) is not IProviderPluginModule runtime ||
                runtime.Id != manifest.Id || runtime.Version != manifest.Version)
                throw new InvalidOperationException($"Provider plugin module '{manifest.Id}' does not implement its declared module identity.");
            var dependencies = manifest.Dependencies.ToDictionary(dependency => dependency.Id,
                dependency => modules[dependency.Id].Runtime, StringComparer.Ordinal);
            runtime.Initialize(new(manifest.Id, dependencies));
            var runtimeKinds = runtime.Kinds;
            if (runtimeKinds is null || runtimeKinds.Count != manifest.Kinds.Length ||
                runtimeKinds.Select(kind => kind.Id).Distinct(StringComparer.Ordinal).Count() != runtimeKinds.Count)
                throw new InvalidOperationException($"Provider plugin module '{manifest.Id}' kinds do not match its manifest.");
            Dictionary<string, LoadedProviderKind> kinds = new(StringComparer.Ordinal);
            foreach (var kindManifest in manifest.Kinds)
            {
                var kind = runtimeKinds.SingleOrDefault(candidate => candidate.Id == kindManifest.Id);
                if (kind is null || kind.ConfigVersion != kindManifest.ConfigVersion ||
                    !kind.Schema.SequenceEqual(kindManifest.Schema) ||
                    kindManifest.Capabilities.Contains(ProviderPluginCapabilities.RowSource) != (kind is IProviderRowSourcePlugin) ||
                    kindManifest.Capabilities.Contains(ProviderPluginCapabilities.StartTrigger) != (kind is IProviderStartTriggerPlugin) ||
                    kindManifest.Capabilities.Contains(ProviderPluginCapabilities.StopTrigger) != (kind is IProviderStopTriggerPlugin))
                    throw new InvalidOperationException($"Provider plugin kind '{manifest.Id}/{kindManifest.Id}' does not match its manifest.");
                kinds.Add(kindManifest.Id, new(manifest, runtime, kindManifest, kind));
            }
            modules.Add(manifest.Id, new(manifest, runtime, kinds, package.FrontendFiles));
        }
        return new(modules);
    }

    private static ProviderPluginPackageFile ReadPackage(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var manifestEntry = archive.GetEntry("plugin.json") ?? throw new InvalidOperationException($"Provider plugin package '{Path.GetFileName(path)}' has no plugin.json.");
        if (manifestEntry.Length > 1024 * 1024) throw new InvalidOperationException($"Provider plugin package '{Path.GetFileName(path)}' has an oversized manifest.");
        ProviderPluginPackage package;
        using (var stream = manifestEntry.Open())
            package = JsonSerializer.Deserialize<ProviderPluginPackage>(stream, ProviderPluginPackageJson.CreateOptions())
                ?? throw new InvalidOperationException($"Provider plugin package '{Path.GetFileName(path)}' has an invalid manifest.");
        ProviderPluginGraph.ValidateManifest(package.Manifest);
        var expectedFile = $"{package.Manifest.Id}-{package.Manifest.Version}.zip";
        if (!string.Equals(Path.GetFileName(path), expectedFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Provider plugin package must be named '{expectedFile}'.");
        if (string.IsNullOrWhiteSpace(package.EntryAssembly) || string.IsNullOrWhiteSpace(package.EntryType))
            throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' must declare an entry assembly and type.");
        var assemblyName = Path.GetFileName(package.EntryAssembly);
        if (!string.Equals(assemblyName, package.EntryAssembly, StringComparison.Ordinal) || !assemblyName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' has an invalid entry assembly path.");
        var assemblyEntry = archive.GetEntry(assemblyName) ?? throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' is missing '{assemblyName}'.");
        if (assemblyEntry.Length is 0 or > 128 * 1024 * 1024)
            throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' has an invalid entry assembly size.");
        using var assemblyStream = assemblyEntry.Open();
        using MemoryStream bytes = new();
        assemblyStream.CopyTo(bytes);
        Dictionary<string, byte[]> frontendFiles = new(StringComparer.Ordinal);
        long frontendBytes = 0;
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("frontend/", StringComparison.Ordinal) &&
                     !entry.FullName.EndsWith("/", StringComparison.Ordinal)))
        {
            var relativePath = entry.FullName["frontend/".Length..];
            if (!ValidFrontendPath(relativePath))
                throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' has an invalid frontend asset path.");
            if (!TryGetFrontendContentType(Path.GetExtension(relativePath), out _)) continue;
            if (entry.Length is 0 or > 16 * 1024 * 1024 || frontendBytes + entry.Length > 32 * 1024 * 1024)
                throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' has oversized frontend assets.");
            using var frontendStream = entry.Open();
            using MemoryStream frontendContent = new();
            frontendStream.CopyTo(frontendContent);
            var content = frontendContent.ToArray();
            if (content.LongLength != entry.Length || !frontendFiles.TryAdd(relativePath, content))
                throw new InvalidOperationException($"Provider plugin module '{package.Manifest.Id}' has invalid or duplicate frontend assets.");
            frontendBytes += content.LongLength;
        }
        return new(package.EntryType, package.Manifest, bytes.ToArray(), frontendFiles);
    }

    private static bool ValidFrontendPath(string path) => path.Length is > 0 and <= 512 && !path.Contains('\\') &&
        !path.Contains(':') && !Path.IsPathRooted(path) && !path.Split('/').Any(part => part is "" or "." or "..");

    internal static bool TryGetFrontendContentType(string extension, out string contentType) =>
        FrontendContentTypes.TryGetValue(extension, out contentType!);

    private static readonly IReadOnlyDictionary<string, string> FrontendContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".gif"] = "image/gif",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
    };

    private sealed record ProviderPluginPackageFile(string EntryType, ProviderPluginManifest Manifest, byte[] AssemblyBytes,
        IReadOnlyDictionary<string, byte[]> FrontendFiles);
}

public static class ProviderPluginGraph
{
    public const string HostVersion = "1.0.0";
    public const int ApiVersion = 1;

    public static IReadOnlyList<ProviderPluginManifest> Order(IReadOnlyList<ProviderPluginManifest> manifests)
    {
        var byId = new Dictionary<string, ProviderPluginManifest>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            ValidateManifest(manifest);
            if (!VersionRange.Contains(manifest.HostVersionRange, HostVersion))
                throw new InvalidOperationException($"Provider plugin module '{manifest.Id}' is incompatible with host {HostVersion}.");
            if (!byId.TryAdd(manifest.Id, manifest)) throw new InvalidOperationException($"Provider plugin module '{manifest.Id}' is installed more than once.");
        }
        List<ProviderPluginManifest> ordered = [];
        HashSet<string> visiting = new(StringComparer.Ordinal);
        HashSet<string> visited = new(StringComparer.Ordinal);
        foreach (var manifest in manifests.OrderBy(item => item.Id, StringComparer.Ordinal)) Visit(manifest);
        return ordered;

        void Visit(ProviderPluginManifest manifest)
        {
            if (visited.Contains(manifest.Id)) return;
            if (!visiting.Add(manifest.Id)) throw new InvalidOperationException($"Provider plugin dependency cycle includes '{manifest.Id}'.");
            foreach (var dependency in manifest.Dependencies.OrderBy(item => item.Id, StringComparer.Ordinal))
            {
                if (!byId.TryGetValue(dependency.Id, out var required))
                    throw new InvalidOperationException($"Provider plugin module '{manifest.Id}' requires missing module '{dependency.Id}'.");
                if (!VersionRange.Contains(dependency.VersionRange, required.Version))
                    throw new InvalidOperationException($"Provider plugin module '{manifest.Id}' requires '{dependency.Id}' in version range '{dependency.VersionRange}', but {required.Version} is installed.");
                Visit(required);
            }
            visiting.Remove(manifest.Id);
            visited.Add(manifest.Id);
            ordered.Add(manifest);
        }
    }

    public static void ValidateManifest(ProviderPluginManifest manifest)
    {
        if (manifest is null || !IsPluginId(manifest.Id) || !VersionRange.IsVersion(manifest.Version) ||
            !VersionRange.IsRange(manifest.HostVersionRange) || manifest.ApiVersion != ApiVersion ||
            manifest.Dependencies is null || manifest.Dependencies.Any(dependency => dependency is null ||
                !IsPluginId(dependency.Id) || !VersionRange.IsRange(dependency.VersionRange)) ||
            manifest.Dependencies.Select(dependency => dependency.Id).Distinct(StringComparer.Ordinal).Count() != manifest.Dependencies.Length ||
         manifest.Kinds is null || manifest.Kinds.Any(kind => !ValidKind(kind)) ||
         manifest.Kinds.Select(kind => kind.Id).Distinct(StringComparer.Ordinal).Count() != manifest.Kinds.Length)
            throw new InvalidOperationException("Provider plugin module manifest is invalid or uses an unsupported plugin API.");
    }

    private static bool ValidKind(ProviderPluginKindManifest? kind) => kind is not null && IsPluginId(kind.Id) &&
        !string.IsNullOrWhiteSpace(kind.Label) && kind.Label.Length <= 128 && kind.ConfigVersion > 0 &&
        kind.Capabilities is not null &&
        (kind.Capabilities.Length == 0 || kind.Capabilities.Contains(ProviderPluginCapabilities.RowSource) ||
         kind.Capabilities.Contains(ProviderPluginCapabilities.StartTrigger) ||
         kind.Capabilities.Contains(ProviderPluginCapabilities.StopTrigger)) &&
        (kind.Capabilities.Length == 0 || !kind.Capabilities.Except([ProviderPluginCapabilities.RowSource, ProviderPluginCapabilities.StartTrigger,
             ProviderPluginCapabilities.StopTrigger], StringComparer.Ordinal).Any()) &&
        kind.Capabilities.Distinct(StringComparer.Ordinal).Count() == kind.Capabilities.Length &&
        (kind.Capabilities.Length == 0 ? kind.Schema is { Length: 0 } : ValidSchema(kind)) &&
        ValidProperties(kind.TextProperties ?? []) && ValidProperties(kind.SensitiveProperties ?? []) &&
        (kind.TextProperties is null || kind.TextProperties.All(property => property.Split('.').All(part => part != "*" && part != "[*]"))) &&
        (kind.SensitiveProperties is null or { Length: 0 } ||
         kind.SensitiveProperties.All(property => kind.TextProperties?.Contains(property, StringComparer.Ordinal) == true));

    private static bool ValidSchema(ProviderPluginKindManifest kind)
    {
        if (kind.Capabilities.Length == 0) return kind.Schema is { Length: 0 };
        if (!kind.Capabilities.Contains(ProviderPluginCapabilities.RowSource)) return kind.Schema is { Length: 0 };
        return kind.Schema is { Length: >= 1 and <= 200 } &&
            kind.Schema.All(column => column is not null && !string.IsNullOrWhiteSpace(column.Name) &&
                column.Name.Length <= 256 && Enum.IsDefined(column.Type)) &&
            kind.Schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() == kind.Schema.Length;
    }

    private static bool ValidProperties(string[]? properties) => properties is not null &&
        properties.All(property => System.Text.RegularExpressions.Regex.IsMatch(property,
            "^[A-Za-z][A-Za-z0-9_.-]{0,127}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) &&
        properties.Distinct(StringComparer.Ordinal).Count() == properties.Length;

    private static bool IsPluginId(string? id) => System.Text.RegularExpressions.Regex.IsMatch(id ?? "",
        "^[a-z0-9][a-z0-9.-]{0,127}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}

internal static class VersionRange
{
    public static bool IsVersion(string value) => Version.TryParse(value, out _);

    public static bool IsRange(string value)
    {
        if (value is null || value.Length < 3 || value[0] is not ('[' or '(') || value[^1] is not (']' or ')')) return false;
        var parts = value[1..^1].Split(',', StringSplitOptions.None);
        return parts.Length == 1 && value[0] == '[' && value[^1] == ']' && IsVersion(parts[0]) ||
            parts.Length == 2 && (parts[0].Length == 0 || IsVersion(parts[0])) && (parts[1].Length == 0 || IsVersion(parts[1]));
    }

    public static bool Contains(string range, string version)
    {
        if (!IsRange(range) || !Version.TryParse(version, out var candidate)) return false;
        var parts = range[1..^1].Split(',', StringSplitOptions.None);
        if (parts.Length == 1) return Version.Parse(parts[0]) == candidate;
        if (parts[0].Length > 0)
        {
            var comparison = candidate.CompareTo(Version.Parse(parts[0]));
            if (comparison < 0 || comparison == 0 && range[0] == '(') return false;
        }
        if (parts[1].Length > 0)
        {
            var comparison = candidate.CompareTo(Version.Parse(parts[1]));
            if (comparison > 0 || comparison == 0 && range[^1] == ')') return false;
        }
        return true;
    }
}
