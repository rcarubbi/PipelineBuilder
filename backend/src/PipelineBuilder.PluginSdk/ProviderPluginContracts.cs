using System.Text.Json;
using System.Text.Json.Serialization;

namespace PipelineBuilder.PluginSdk;

/// <summary>A required plugin module and its compatible numeric version range, such as <c>[1.0.0,2.0.0)</c>.</summary>
public sealed record ProviderPluginDependency(string Id, string VersionRange);
public enum ProviderPluginColumnType { String, Boolean, Int64, Decimal, Double, Date, Timestamp }
public sealed record ProviderPluginColumn(string Name, ProviderPluginColumnType Type, bool Nullable = false,
    int Precision = 18, int Scale = 2);
public sealed record ProviderPluginKindManifest(string Id, string Label, int ConfigVersion, string[] Capabilities,
    ProviderPluginColumn[] Schema, string[]? TextProperties = null, string[]? SensitiveProperties = null);
/// <summary>Package metadata declared in the root <c>plugin.json</c> file.</summary>
public sealed record ProviderPluginManifest(string Id, string Version, string HostVersionRange, int ApiVersion,
    ProviderPluginDependency[] Dependencies, ProviderPluginKindManifest[] Kinds);
/// <summary>ZIP entry point and manifest for one installed module package.</summary>
public sealed record ProviderPluginPackage(string EntryAssembly, string EntryType, ProviderPluginManifest Manifest);
public sealed record ProviderPluginConfiguration(int Version, string Json);
/// <summary>Creates JSON settings for portable plugin package manifests.</summary>
public static class ProviderPluginPackageJson
{
    public static JsonSerializerOptions CreateOptions() => new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };
}

/// <summary>Creates HTTP clients using the host's outbound endpoint policy.</summary>
public interface IProviderPluginHttpClientFactory
{
    HttpClient CreateClient(Uri endpoint);
}

/// <summary>Opens non-HTTP outbound connections through the host's address and endpoint policy.</summary>
public interface IProviderPluginEndpointPolicy
{
    ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct);
}

/// <summary>Required module dependencies initialized before a dependent module starts.</summary>
public sealed record ProviderPluginModuleContext(string ModuleId,
    IReadOnlyDictionary<string, IProviderPluginModule> Dependencies);

/// <summary>A loaded module may expose kinds or provide shared runtime contracts with no user-facing kinds.</summary>
public interface IProviderPluginModule
{
    string Id { get; }
    string Version { get; }
    void Initialize(ProviderPluginModuleContext context);
    IReadOnlyList<IProviderPluginKind> Kinds { get; }
}

/// <summary>Provider-kind-specific configuration and static schema behavior.</summary>
public interface IProviderPluginKind
{
    string Id { get; }
    int ConfigVersion { get; }
    IReadOnlyList<ProviderPluginColumn> Schema { get; }
    ProviderPluginConfiguration MigrateConfiguration(int version, string json);
    void ValidateConfiguration(string json);
}

/// <summary>Execution context. Secret values are resolved in memory and must not be persisted or logged.</summary>
public sealed record ProviderPluginContext(string ModuleId, string KindId, string ProviderBlockId,
    IReadOnlyDictionary<string, string> Secrets, IProviderPluginHttpClientFactory HttpClientFactory,
    IProviderPluginEndpointPolicy EndpointPolicy, IReadOnlyDictionary<string, IProviderPluginModule> Dependencies)
{
    public HttpClient CreateHttpClient(Uri endpoint) => HttpClientFactory.CreateClient(endpoint);
    public ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct) => EndpointPolicy.ConnectAsync(host, port, ct);
}

public interface IProviderRowSourcePlugin
{
    /// <summary>Returns generic rows matching the kind's static schema; cancellation is owned by the host.</summary>
    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Read(ProviderPluginConfiguration configuration,
        ProviderPluginContext context, CancellationToken ct);
}

/// <summary>A control event. Start identity must be stable for repeated delivery; payload is never passed to the pipeline.</summary>
public sealed record ProviderPluginTriggerEvent(string Identity);
public sealed record ProviderPluginTriggerContext(Guid PipelineId, string ModuleId, string KindId, string TriggerId,
    string Environment, string ProviderBlockId, IReadOnlyDictionary<string, string> Secrets,
    IProviderPluginHttpClientFactory HttpClientFactory, IProviderPluginEndpointPolicy EndpointPolicy,
    IReadOnlyDictionary<string, IProviderPluginModule> Dependencies)
{
    public HttpClient CreateHttpClient(Uri endpoint) => HttpClientFactory.CreateClient(endpoint);
    public ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct) => EndpointPolicy.ConnectAsync(host, port, ct);
}

/// <summary>Establishes a Start subscription before returning; the host owns cancellation, admission, and deduplication.</summary>
public interface IProviderStartTriggerPlugin
{
    Task<IAsyncEnumerable<ProviderPluginTriggerEvent>> SubscribeStart(ProviderPluginConfiguration configuration,
        ProviderPluginTriggerContext context, CancellationToken ct);
}

/// <summary>Establishes a control-only Stop subscription before returning; the host requests graceful stop.</summary>
public interface IProviderStopTriggerPlugin
{
    Task<IAsyncEnumerable<ProviderPluginTriggerEvent>> SubscribeStop(ProviderPluginConfiguration configuration,
        ProviderPluginTriggerContext context, CancellationToken ct);
}

public static class ProviderPluginCapabilities
{
    public const string RowSource = "rowSource";
    public const string StartTrigger = "startTrigger";
    public const string StopTrigger = "stopTrigger";
}
