using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed class PipelineFilesEndpointsTests
{
    private static readonly ColumnRecord[] Schema = [new("id", ColumnTypeRecord.Int64)];
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    private MemoryEndpoints _endpoints = null!;
    private PipelineFiles _sut = null!;

    public PipelineFilesEndpointsTests() => CreateSut();

    private void CreateSut()
    {
        _endpoints = new MemoryEndpoints([1L, 2L, 3L]);
        var paths = new ServerPaths(Options.Create(new PipelineFileOptions { InputRoot = "input", OutputRoot = "output" }),
            new TestEnvironment { ContentRootPath = Path.GetTempPath() });
        _sut = new PipelineFiles(paths, ResiliencePipeline.Empty,
            new PipelineApiClient(new HttpClient(), Options.Create(new PipelineApiOptions())), _endpoints);
    }

    [TestMethod]
    public async Task Execute_When_EndpointsAreInMemory_Then_ComposesSourceTransformsAndSink()
    {
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", Schema)),
            new FilterRecord("filter", new ComparisonRecord("id", PredicateOperators.Greater, "1")),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(3);
        result.RowsWritten.ShouldBe(2);
        _endpoints.Written.Select(row => row["id"]).ShouldBe([2L, 3L]);
        _endpoints.Disposed.ShouldBe(["source", "sink"], ignoreOrder: true);
    }

    [TestMethod]
    public async Task Execute_When_DefinitionUsesLegacyCsvSteps_Then_EndpointsReceiveUpgradedProviders()
    {
        var definition = new DefinitionRecord(1,
        [
            new CsvRecord("in", "in.csv", Schema),
            new CsvOutputRecord("out", "out.csv", ";", false)
        ]);

        await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        _endpoints.SourceProvider.ShouldBeOfType<CsvDataProvider>().Id.ShouldBe("in");
        _endpoints.SinkProvider.ShouldBeOfType<CsvDataProvider>().ShouldSatisfyAllConditions(
            provider => provider.Id.ShouldBe("out"),
            provider => provider.Delimiter.ShouldBe(";"),
            provider => provider.HasHeader.ShouldBeFalse());
    }

    [TestMethod]
    public void Supports_When_AnyDomainProviderTypeIsChecked_Then_EveryTypeHasEndpoints()
    {
        var paths = new ServerPaths(Options.Create(new PipelineFileOptions()), new TestEnvironment { ContentRootPath = Path.GetTempPath() });
        var endpoints = new RowEndpoints(paths, ResiliencePipeline.Empty,
            new PipelineApiClient(new HttpClient(), Options.Create(new PipelineApiOptions())), null, null);
        var providerTypes = typeof(DataProvider).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(DataProvider)));

        providerTypes.ShouldAllBe(type => endpoints.Supports(type));
    }

    private sealed class MemoryEndpoints(long[] ids) : IRowEndpoints
    {
        public List<Dictionary<string, object?>> Written { get; } = [];
        public List<string> Disposed { get; } = [];
        public DataProvider? SourceProvider { get; private set; }
        public DataProvider? SinkProvider { get; private set; }

        public IRowSource CreateSource(DataProvider provider, ReadStep? read)
        {
            SourceProvider = provider;
            return new MemorySource(ids, () => Disposed.Add("source"));
        }

        public IRowSink CreateSink(SinkRequest request)
        {
            SinkProvider = request.Provider;
            return new MemorySink(Written, () => Disposed.Add("sink"));
        }
    }

    private sealed class MemorySource(long[] ids, Action disposed) : IRowSource
    {
        public Task Open(CancellationToken ct) => Task.CompletedTask;

        public async IAsyncEnumerable<InputRow> Read([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var id in ids) yield return new(new Dictionary<string, object?> { ["id"] = id });
            await Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            disposed();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MemorySink(List<Dictionary<string, object?>> written, Action disposed) : IRowSink
    {
        public async Task<SinkResult> Write(IAsyncEnumerable<PipelineFiles.PipelineRow> rows, CancellationToken ct)
        {
            await foreach (var row in rows.WithCancellation(ct))
                if (!row.IsBoundary) written.Add(row.Values);
            return new(written.Count);
        }

        public void Dispose() => disposed();
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "PipelineBuilder";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
