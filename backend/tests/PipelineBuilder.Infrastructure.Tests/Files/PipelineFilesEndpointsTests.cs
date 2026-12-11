using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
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
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", Schema)),
            new FilterRecord("filter", new ComparisonRecord("id", PredicateOperators.Greater, "1")),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ]);

        var result = await _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsRead.ShouldBe(3);
        result.RowsWritten.ShouldBe(2);
        _endpoints.Written.Select(row => row["id"]).ShouldBe([2L, 3L]);
        _endpoints.Disposed.ShouldBe(["source", "sink"], ignoreOrder: true);
    }

    [TestMethod]
    public async Task Execute_When_SourceEnumerationFails_Then_AttributesFailureToSourceProvider()
    {
        _endpoints.SourceFailure = new IOException("read failed");
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", Schema)),
            new FilterRecord("filter", new ComparisonRecord("id", PredicateOperators.Greater, "1")),
            new WriteRecord("write", new CsvProviderRecord("destination", "${env.OUTPUT}", []))
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() =>
            _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct));

        error.BlockId.ShouldBe("source");
        _endpoints.Disposed.ShouldBe(["source", "sink"], ignoreOrder: true);
    }

    [TestMethod]
    public async Task Execute_WhenEnvironmentExpressionContainsSecret_ThenResolvesOnlyForProvider()
    {
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", Schema)),
            new WriteRecord("write", new CsvProviderRecord("destination", "${env.OUTPUT}", []))
        ]);
        var expressions = new EnvironmentExpressionRecord[]
        {
            new("test", "OUTPUT", new TextConcatRecord("join", new TextLiteralRecord("prefix", "out-"),
                new TextSecretRecord("secret", "OUTPUT_SUFFIX")))
        };
        var secrets = new Dictionary<string, string> { ["OUTPUT_SUFFIX"] = "private.csv" };

        await _sut.Execute(Guid.Empty, definition, "test", new Dictionary<string, string>(), expressions, [], secrets,
            _ => Task.FromResult(false), null, null, _ct);

        _endpoints.SinkProvider!.ShouldBeOfType<CsvDataProvider>().Path.ShouldBe("out-private.csv");
        _endpoints.SinkSecrets!["OUTPUT_SUFFIX"].ShouldBe("private.csv");
    }

    [TestMethod]
    public async Task Execute_When_SinkFailsAfterReading_Then_AttributesFailureToDestinationProvider()
    {
        _endpoints.SinkFailure = new IOException("write failed");
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", Schema)),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() =>
            _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct));

        error.BlockId.ShouldBe("destination");
        _endpoints.Disposed.ShouldBe(["source", "sink"], ignoreOrder: true);
    }

    private sealed class MemoryEndpoints(long[] ids) : IRowEndpoints
    {
        public List<Dictionary<string, object?>> Written { get; } = [];
        public List<string> Disposed { get; } = [];
        public DataProvider? SourceProvider { get; private set; }
        public DataProvider? SinkProvider { get; private set; }
        public IReadOnlyDictionary<string, string>? SinkSecrets { get; private set; }
        public Exception? SourceFailure { get; set; }
        public Exception? SinkFailure { get; set; }

        public IRowSource CreateSource(DataProvider provider, ReadStep? read, IReadOnlyDictionary<string, string> secrets)
        {
            SourceProvider = provider;
            return new MemorySource(ids, () => Disposed.Add("source"), SourceFailure);
        }

        public IRowSink CreateSink(SinkRequest request)
        {
            SinkProvider = request.Provider;
            SinkSecrets = request.Secrets;
            return new MemorySink(Written, () => Disposed.Add("sink"), SinkFailure);
        }
    }

    private sealed class MemorySource(long[] ids, Action disposed, Exception? failure) : IRowSource
    {
        public Task Open(CancellationToken ct) => Task.CompletedTask;

        public async IAsyncEnumerable<InputRow> Read([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var id in ids) yield return new(new Dictionary<string, object?> { ["id"] = id });
            if (failure is not null) throw new PipelineDataException("Source enumeration failed.", "source", failure);
            await Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            disposed();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MemorySink(List<Dictionary<string, object?>> written, Action disposed, Exception? failure) : IRowSink
    {
        public async Task<SinkResult> Write(IAsyncEnumerable<PipelineRow> rows, CancellationToken ct)
        {
            await foreach (var row in rows.WithCancellation(ct))
                if (!row.IsBoundary) written.Add(row.Values);
            if (failure is not null) throw failure;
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
