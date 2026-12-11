using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Infrastructure.Providers;
using PipelineBuilder.PluginSdk;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Providers;

[TestClass]
public sealed class ProviderPluginHostTests
{
    [TestMethod]
    public void Load_WhenPluginDirectoryIsAbsent_ThenLeavesPluginlessHostAvailable()
    {
        var absentDirectory = Path.Combine(Path.GetTempPath(), $"missing-plugins-{Guid.NewGuid():N}");

        ProviderPluginRegistry.Load(absentDirectory).All.ShouldBeEmpty();
    }

    [TestMethod]
    public void DeserializeDocument_WhenPluginIsNotInstalled_ThenPreservesModuleKindAndOpaqueConfiguration()
    {
        var config = JsonDocument.Parse("{\"endpoint\":\"${env.ENDPOINT}\",\"secret\":\"${secret.PASSWORD}\"}").RootElement.Clone();
        var document = new DocumentRecord("Plugin pipeline", new(1, [
            new ReadRecord("read", new PluginProviderRecord("source", "example.module", "source", 4, config,
                [new("id", ColumnTypeRecord.String)])),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ]), JsonDocument.Parse("{}").RootElement.Clone(), new(), []);

        var restored = StoredJson.DeserializeDocument(JsonSerializer.Serialize(document, StoredJson.Options));

        var restoredProvider = restored.Definition.Steps[0].ConnectedProvider.ShouldBeOfType<PluginProviderRecord>();
        restoredProvider.ModuleId.ShouldBe("example.module");
        restoredProvider.KindId.ShouldBe("source");
        restoredProvider.Config.GetRawText().ShouldBe(config.GetRawText());
        restoredProvider.ConfigVersion.ShouldBe(4);
    }

    [TestMethod]
    public void PreparePluginConfiguration_WhenJsonContainsTypedValues_ThenResolvesSecretsAndPreservesTypes()
    {
        var schema = new ProviderPluginColumn("key", ProviderPluginColumnType.Int64);
        var kindManifest = new ProviderPluginKindManifest("batch", "Batch", 2,
            [ProviderPluginCapabilities.RowSource], [schema], ["clientSecret"], ["clientSecret"]);
        var moduleManifest = new ProviderPluginManifest("example.module", "1.0.0", "[1.0.0,2.0.0)", 1, [], [kindManifest]);
        var kind = new LoadedProviderKind(moduleManifest, new FixtureFoundationModule(), kindManifest,
            new FixtureBatchKind());
        const string json = "{\"clientSecret\":\"${secret.PASSWORD}\",\"showDeleted\":false,\"maxRecords\":100,\"options\":[1,{\"enabled\":true}]}";

        var resolved = ProviderPluginConfigurationResolver.Prepare(kind, 2, json,
            new Dictionary<string, string> { ["PASSWORD"] = "resolved-secret" }, "provider",
            new TextResolver("test", new Dictionary<string, string>()));
        using var document = JsonDocument.Parse(resolved.Json);

        document.RootElement.GetProperty("clientSecret").GetString().ShouldBe("resolved-secret");
        document.RootElement.GetProperty("showDeleted").GetBoolean().ShouldBeFalse();
        document.RootElement.GetProperty("maxRecords").GetInt32().ShouldBe(100);
        document.RootElement.GetProperty("options")[0].GetInt32().ShouldBe(1);
        document.RootElement.GetProperty("options")[1].GetProperty("enabled").GetBoolean().ShouldBeTrue();
    }

    [TestMethod]
    [DataRow("{\"clientSecret\":\"${secret.PASSWORD}\",\"other\":\"${secret.PASSWORD}\"}", "{\"clientSecret\":\"${secret.PASSWORD}\"}")]
    public void PreparePluginConfiguration_WhenMigrationPreservesSecretReferenceSet_ThenResolvesConfiguration(string original, string migrated)
    {
        var (kind, _) = CreateKind(new MigratingBatchKind(migrated));

        var result = ProviderPluginConfigurationResolver.Prepare(kind, 1, original,
            new Dictionary<string, string> { ["PASSWORD"] = "resolved" }, "provider",
            new TextResolver("test", new Dictionary<string, string>()));

        result.Version.ShouldBe(2);
        result.Json.ShouldContain("resolved");
    }

    [TestMethod]
    [DataRow("{\"clientSecret\":\"${secret.OLD}\"}", "{\"clientSecret\":\"${secret.NEW}\"}")]
    [DataRow("{\"clientSecret\":\"${secret.PASSWORD}\"}", "{\"clientSecret\":\"plain\"}")]
    public void PreparePluginConfiguration_WhenMigrationChangesSecretReferenceSet_ThenRejectsWithoutSecretValues(string original, string migrated)
    {
        var (kind, _) = CreateKind(new MigratingBatchKind(migrated));

        var error = Should.Throw<PipelineDataException>(() => ProviderPluginConfigurationResolver.Prepare(kind, 1, original,
            new Dictionary<string, string> { ["OLD"] = "private-old", ["NEW"] = "private-new" }, "provider",
            new TextResolver("test", new Dictionary<string, string>())));

        error.Message.ShouldContain("example.module/batch");
        error.Message.ShouldContain("changed its secret references");
        error.Message.ShouldNotContain("private-old");
        error.Message.ShouldNotContain("private-new");
    }

    [TestMethod]
    public void PreparePluginConfiguration_WhenMigrationAddsEnvironmentExpandedReference_ThenRejectsIt()
    {
        var (kind, _) = CreateKind(new MigratingBatchKind("{\"clientSecret\":\"${secret.NEW}\"}"));

        var error = Should.Throw<PipelineDataException>(() => ProviderPluginConfigurationResolver.Prepare(kind, 1,
            "{\"clientSecret\":\"${env.CREDENTIAL}\"}", new Dictionary<string, string> { ["NEW"] = "secret" }, "provider",
            new TextResolver("test", new Dictionary<string, string> { ["CREDENTIAL"] = "plain" })));

        error.Message.ShouldContain("changed its secret references");
    }

    [TestMethod]
    public void PreparePluginConfiguration_WhenSecretReferenceIsResolvedFromEnvironmentAfterMigration_ThenAllowsSameReferenceSet()
    {
        const string original = "{\"clientSecret\":\"${env.CREDENTIAL}\"}";
        const string migrated = "{\"clientSecret\":\"${secret.PASSWORD}\"}";
        var (kind, _) = CreateKind(new MigratingBatchKind(migrated));

        var result = ProviderPluginConfigurationResolver.Prepare(kind, 1, original,
            new Dictionary<string, string> { ["PASSWORD"] = "resolved" }, "provider",
            new TextResolver("test", new Dictionary<string, string> { ["CREDENTIAL"] = "${secret.PASSWORD}" }));

        result.Json.ShouldContain("resolved");
    }

    [TestMethod]
    public async Task ReadPluginRows_WhenHttpRequestFails_ThenReportsStatusWithoutResponseDetails()
    {
        var column = new ProviderPluginColumn("id", ProviderPluginColumnType.String);
        var kindManifest = new ProviderPluginKindManifest("source", "Source", 1,
            [ProviderPluginCapabilities.RowSource], [column], [], []);
        var moduleManifest = new ProviderPluginManifest("example.module", "1.0.0", "[1.0.0,2.0.0)", 1, [], [kindManifest]);
        var kind = new LoadedProviderKind(moduleManifest, new FixtureFoundationModule(), kindManifest,
            new HttpFailureProviderKind());
        var provider = new PluginDataProvider("provider", "example.module", "source", 1, "{}",
            [new Column("id", ColumnType.String)]);
        await using var source = new PluginRowSource(kind, provider, new Dictionary<string, string>(),
            new TextResolver("", new Dictionary<string, string>()), ProviderPluginHttpClientFactory.Unavailable,
            ProviderPluginEndpointPolicy.Unavailable,
            new Dictionary<string, IProviderPluginModule>());
        await source.Open(CancellationToken.None);

        var error = await Should.ThrowAsync<PipelineDataException>(async () =>
        {
            await foreach (var row in source.Read(CancellationToken.None)) row.Values.ShouldNotBeNull();
        });

        error.Message.ShouldBe("Provider plugin request failed with HTTP 401 (Unauthorized).");
    }

    [TestMethod]
    public void Load_WhenModuleProvidesMultipleKinds_ThenLoadsEachKindsMetadataAndCapabilities()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"provider-modules-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var assemblyPath = typeof(FixtureProviderModule).Assembly.Location;
            WritePackage(directory, assemblyPath, typeof(FixtureProviderModule),
                Manifest("example.connector", "1.0.0", kinds: FixtureProviderModule.ManifestKinds));

            var loaded = ProviderPluginRegistry.Load(directory);

            loaded.TryGetModule("example.connector", out var module).ShouldBeTrue();
            module.Kinds.Count.ShouldBe(2);
            loaded.TryGetKind("example.connector", "stream", out var stream).ShouldBeTrue();
            stream.Manifest.ConfigVersion.ShouldBe(1);
            stream.Manifest.Capabilities.ShouldContain(ProviderPluginCapabilities.StartTrigger);
            loaded.TryGetKind("example.connector", "batch", out var batch).ShouldBeTrue();
            batch.Manifest.ConfigVersion.ShouldBe(2);
            batch.Manifest.Capabilities.ShouldNotContain(ProviderPluginCapabilities.StartTrigger);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void FrontendCatalog_WhenPackageContainsKindBundle_ThenListsAndServesOnlyFrontendFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"provider-frontend-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var manifest = Manifest("example.connector", "1.0.0");
            WritePackage(directory, typeof(FixtureProviderModule).Assembly.Location, typeof(FixtureProviderModule), manifest,
                new Dictionary<string, string>
                {
                    ["frontend/stream.kind.js"] = "var PipelineBuilderProviderPlugin = {};",
                    ["frontend/assets/logo.svg"] = "<svg />",
                    ["frontend/stream.kind.ts"] = "source must not be served",
                });
            var catalog = new ProviderPluginFrontendCatalog(ProviderPluginRegistry.Load(directory));

            catalog.ListKinds().ShouldBe([new ProviderPluginFrontendKindRecord("example.connector", "stream")]);
            catalog.GetFile("example.connector", "stream.kind.js")!.ContentType.ShouldBe("text/javascript; charset=utf-8");
            System.Text.Encoding.UTF8.GetString(catalog.GetFile("example.connector", "assets/logo.svg")!.Content).ShouldBe("<svg />");
            catalog.GetFile("example.connector", "stream.kind.ts").ShouldBeNull();
            catalog.GetFile("example.connector", "../PipelineBuilder.PluginSdk.dll").ShouldBeNull();
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void Load_WhenFoundationModuleHasNoKindsButIsRequired_ThenLoadsItForDependentModule()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"provider-foundation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var assemblyPath = typeof(FixtureProviderModule).Assembly.Location;
            WritePackage(directory, assemblyPath, typeof(FixtureFoundationModule), Manifest("example.foundation", "1.0.0", kinds: []));
            WritePackage(directory, assemblyPath, typeof(FixtureProviderModule), Manifest("example.connector", "1.0.0",
                dependencies: [new("example.foundation", "[1.0.0,2.0.0)")], kinds: FixtureProviderModule.ManifestKinds));

            var loaded = ProviderPluginRegistry.Load(directory);

            loaded.TryGetModule("example.foundation", out var foundation).ShouldBeTrue();
            foundation.Kinds.ShouldBeEmpty();
            loaded.Dependencies("example.connector").ShouldContainKey("example.foundation");
            loaded.TryGetModule("example.connector", out var connector).ShouldBeTrue();
            ((FixtureProviderModule)connector.Runtime).Foundation.ShouldBe(foundation.Runtime);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void Order_WhenProviderModuleRequiresFoundationModule_ThenOrdersFoundationFirstWithoutKinds()
    {
        var foundation = Manifest("example.foundation", "1.0.0", kinds: []);
        var provider = Manifest("example.provider", "1.0.0", dependencies: [new("example.foundation", "[1.0.0,2.0.0)")]);

        ProviderPluginGraph.Order([provider, foundation]).Select(module => module.Id)
            .ShouldBe(["example.foundation", "example.provider"]);
    }

    [TestMethod]
    public void Order_When_InstalledPluginDoesNotSupportHostVersion_ThenFailsStartup()
    {
        var incompatible = Manifest("example.source", "1.0.0") with { HostVersionRange = "[2.0.0,3.0.0)" };

        Should.Throw<InvalidOperationException>(() => ProviderPluginGraph.Order([incompatible]));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("incompatible")]
    [DataRow("cycle")]
    public void Order_When_RequiredDependencyCannotBeSatisfied_ThenFailsStartup(string scenario)
    {
        var provider = Manifest("example.provider", "1.0.0");
        var dependent = Manifest("example.dependent", "1.0.0");
        var manifests = scenario switch
        {
            "missing" => new[] { dependent with { Dependencies = [new("absent", "[1.0.0,2.0.0)")] } },
            "incompatible" => new[] { dependent with { Dependencies = [new("example.provider", "[2.0.0,3.0.0)")] }, provider },
            _ => new[]
            {
                dependent with { Dependencies = [new("example.provider", "[1.0.0,2.0.0)")] },
                provider with { Dependencies = [new("example.dependent", "[1.0.0,2.0.0)")] }
            }
        };

        Should.Throw<InvalidOperationException>(() => ProviderPluginGraph.Order(manifests));
    }

    private static ProviderPluginManifest Manifest(string id, string version,
        ProviderPluginDependency[]? dependencies = null, ProviderPluginKindManifest[]? kinds = null) =>
        new(id, version, "[1.0.0,2.0.0)", ProviderPluginGraph.ApiVersion, dependencies ?? [], kinds ?? FixtureProviderModule.ManifestKinds);

    private static (LoadedProviderKind Kind, ProviderPluginKindManifest Manifest) CreateKind(IProviderPluginKind runtime)
    {
        var schema = new ProviderPluginColumn("key", ProviderPluginColumnType.Int64);
        var kindManifest = new ProviderPluginKindManifest("batch", "Batch", 2,
            [ProviderPluginCapabilities.RowSource], [schema], ["clientSecret"], ["clientSecret"]);
        var moduleManifest = new ProviderPluginManifest("example.module", "1.0.0", "[1.0.0,2.0.0)", 1, [], [kindManifest]);
        var module = new LoadedProviderModule(moduleManifest, new FixtureProviderModule(),
            new Dictionary<string, LoadedProviderKind>(), new Dictionary<string, byte[]>());
        return (new LoadedProviderKind(moduleManifest, module.Runtime, kindManifest, runtime), kindManifest);
    }

    private static void WritePackage(string directory, string assemblyPath, Type entryType, ProviderPluginManifest manifest,
        Dictionary<string, string>? frontendFiles = null)
    {
        var package = new ProviderPluginPackage(Path.GetFileName(assemblyPath), entryType.FullName!, manifest);
        using var archive = ZipFile.Open(Path.Combine(directory, $"{manifest.Id}-{manifest.Version}.zip"), ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry("plugin.json").Open()))
            writer.Write(JsonSerializer.Serialize(package, ProviderPluginPackageJson.CreateOptions()));
        archive.CreateEntryFromFile(assemblyPath, Path.GetFileName(assemblyPath));
        foreach (var (path, content) in frontendFiles ?? new Dictionary<string, string>())
            using (var writer = new StreamWriter(archive.CreateEntry(path).Open())) writer.Write(content);
    }

    private sealed class HttpFailureProviderKind : IProviderPluginKind, IProviderRowSourcePlugin
    {
        private static readonly ProviderPluginColumn[] columns = [new("id", ProviderPluginColumnType.String)];
        public string Id => "source";
        public int ConfigVersion => 1;
        public IReadOnlyList<ProviderPluginColumn> Schema => columns;
        public ProviderPluginConfiguration MigrateConfiguration(int version, string json) => new(1, json);
        public void ValidateConfiguration(string json) => JsonDocument.Parse(json).Dispose();

        public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Read(ProviderPluginConfiguration configuration,
            ProviderPluginContext context, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return new Dictionary<string, object?> { ["id"] = "row" };
            await Task.Yield();
            throw new HttpRequestException("Sensitive response details must not be surfaced.", null, HttpStatusCode.Unauthorized);
        }
    }
}

public sealed class FixtureProviderModule : IProviderPluginModule
{
    public IProviderPluginModule? Foundation { get; private set; }
    public static ProviderPluginKindManifest[] ManifestKinds =>
    [
        new("stream", "Stream", 1, [ProviderPluginCapabilities.RowSource, ProviderPluginCapabilities.StartTrigger],
            [new("id", ProviderPluginColumnType.String)]),
        new("batch", "Batch", 2, [ProviderPluginCapabilities.RowSource], [new("key", ProviderPluginColumnType.Int64)])
    ];

    public string Id => "example.connector";
    public string Version => "1.0.0";
    public void Initialize(ProviderPluginModuleContext context) => Foundation = context.Dependencies.GetValueOrDefault("example.foundation");
    public IReadOnlyList<IProviderPluginKind> Kinds => [new FixtureStreamKind(), new FixtureBatchKind()];
}

public sealed class FixtureFoundationModule : IProviderPluginModule
{
    public string? InitializedModuleId { get; private set; }
    public string Id => "example.foundation";
    public string Version => "1.0.0";
    public void Initialize(ProviderPluginModuleContext context) => InitializedModuleId = context.ModuleId;
    public IReadOnlyList<IProviderPluginKind> Kinds => [];
}

public abstract class FixtureProviderKind(string id, int configVersion, ProviderPluginColumn[] schema) : IProviderPluginKind, IProviderRowSourcePlugin
{
    public string Id => id;
    public int ConfigVersion => configVersion;
    public IReadOnlyList<ProviderPluginColumn> Schema => schema;
    public virtual ProviderPluginConfiguration MigrateConfiguration(int version, string json) => new(configVersion, json);
    public void ValidateConfiguration(string json) => JsonDocument.Parse(json).Dispose();

    public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Read(ProviderPluginConfiguration configuration,
        ProviderPluginContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }
}

public sealed class FixtureStreamKind() : FixtureProviderKind("stream", 1, [new("id", ProviderPluginColumnType.String)]),
    IProviderStartTriggerPlugin
{
    public Task<IAsyncEnumerable<ProviderPluginTriggerEvent>> SubscribeStart(ProviderPluginConfiguration configuration,
        ProviderPluginTriggerContext context, CancellationToken ct) => Task.FromResult(EmptyEvents(ct));

    private static async IAsyncEnumerable<ProviderPluginTriggerEvent> EmptyEvents([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        yield break;
    }
}

public sealed class FixtureBatchKind() : FixtureProviderKind("batch", 2, [new("key", ProviderPluginColumnType.Int64)]);

public sealed class MigratingBatchKind(string migratedJson) : FixtureProviderKind("batch", 2, [new("key", ProviderPluginColumnType.Int64)])
{
    public override ProviderPluginConfiguration MigrateConfiguration(int version, string json) => new(2, migratedJson);
}
