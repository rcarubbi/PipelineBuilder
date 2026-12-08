using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

public sealed partial class PipelineFilesTests
{
    private static ColumnRecord[] ReferenceSchema => [new("id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)];

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Execute_When_ReferenceIsExcelOrParquet_Then_EnrichesRows(bool join)
    {
        var referencePath = join ? "reference.xlsx" : "reference.parquet";
        await File.WriteAllTextAsync(Path.Combine(_root, "input/reference.csv"), "id,name\n7,Ana\n", _ct);
        await _sut.Execute(Guid.Empty, new DefinitionRecord(1, [TestSteps.CsvIn("csv", "reference.csv", ReferenceSchema),
            join ? TestSteps.ExcelOut("out", referencePath, "Labels") : TestSteps.ParquetOut("out", referencePath)]),
            _ => Task.FromResult(false), null, null, _ct);
        File.Move(Path.Combine(_root, "output", referencePath), Path.Combine(_root, "input", referencePath));
        DataProviderRecord provider = join
            ? new ExcelProviderRecord("reference", referencePath, ReferenceSchema, "Labels")
            : new ParquetProviderRecord("reference", referencePath, ReferenceSchema);

        await AssertReferenceEnrichment(provider, join, _ct);
    }

    [TestMethod]
    public async Task Execute_When_LookupReferenceIsHttp_Then_EnrichesRows()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var response = Respond();

        await AssertReferenceEnrichment(new ApiProviderRecord("reference", $"http://127.0.0.1:{port}/items", ReferenceSchema), join: false, limit.Token);
        await response;

        async Task Respond()
        {
            using var client = await listener.AcceptTcpClientAsync(limit.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            string? header;
            do { header = await reader.ReadLineAsync(limit.Token); } while (!string.IsNullOrEmpty(header));
            const string body = "[{\"id\":7,\"name\":\"Ana\"}]";
            var message = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(message), limit.Token);
        }
    }

    private async Task AssertReferenceEnrichment(DataProviderRecord provider, bool join, CancellationToken ct,
        IReadOnlyDictionary<string, string>? secrets = null)
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/keys.csv"), "id\n7\n", ct);
        var output = new ColumnRecord("label", ColumnTypeRecord.String, true);
        StepRecord reference = join
            ? new JoinRecord("join", provider, Keys: [new("id", "id")], Columns: [new("name", output)])
            : new LookupRecord("lookup", provider, Key: "id", LookupKey: "id", Columns: [new("name", output)]);
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "keys.csv", [new("id", ColumnTypeRecord.Int64)])),
            reference,
            new WriteRecord("write", new CsvProviderRecord("destination", "enriched.csv", []))
        ]);

        var result = secrets is null
            ? await _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, ct)
            : await _sut.Execute(Guid.Empty, definition, secrets, _ => Task.FromResult(false), null, null, ct);

        result.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/enriched.csv"), ct)).ShouldContain("7,Ana");
    }
}
