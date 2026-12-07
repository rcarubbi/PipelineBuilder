using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Parquet;
using ExcelReader.Core.Reader;
using Npgsql;
using Polly;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using Testcontainers.PostgreSql;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed partial class PipelineFilesTests
{
    private PipelineFiles _sut = null!;
    private string _root = "";
    private PipelineApiOptions _apiOptions = null!;
    private HttpClient _apiHttpClient = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    public PipelineFilesTests() => CreateSut();

    [TestMethod]
    public void StoredDocument_When_V2ContainsActionProviderSteps_Then_RestoresEnvironments()
    {
        const string json = """
            {
              "name": "Example",
              "definition": { "formatVersion": 2, "steps": [
                { "type": "read", "id": "read", "provider": { "providerType": "csv", "id": "source", "path": "input.csv", "schema": [{ "name": "id", "type": "int64" }], "delimiter": ",", "hasHeader": true } },
                { "type": "join", "id": "join", "provider": { "providerType": "parquet", "id": "join-reference", "path": "reference.parquet", "schema": [{ "name": "id", "type": "int64" }] }, "keys": [{ "leftColumn": "id", "rightColumn": "id" }], "columns": [{ "source": "id", "target": { "name": "reference_id", "type": "int64", "nullable": true } }], "joinType": "Left" },
                { "type": "lookup", "id": "lookup", "provider": { "providerType": "csv", "id": "lookup-reference", "path": "lookup.csv", "schema": [{ "name": "id", "type": "int64" }], "delimiter": ",", "hasHeader": true }, "key": "id", "lookupKey": "id", "columns": [{ "source": "id", "target": { "name": "lookup_id", "type": "int64", "nullable": true } }], "onMissing": "Fail" },
                { "type": "write", "id": "write", "provider": { "providerType": "parquet", "id": "destination", "path": "output.parquet" } }
              ] },
              "workspace": {},
              "environments": { "development": { "INPUT": "input.csv" } }
            }
            """;

        var restored = StoredJson.DeserializeDocument(json);

        restored.Name.ShouldBe("Example");
        restored.Environments.ShouldContainKey("development");
        restored.Definition.FormatVersion.ShouldBe(2);
        restored.Definition.Steps[0].ShouldBeOfType<ReadRecord>().Provider.ShouldBeOfType<CsvProviderRecord>();
        restored.Definition.Steps[1].ShouldBeOfType<JoinRecord>().Provider.ShouldBeOfType<ParquetProviderRecord>();
        restored.Definition.Steps[2].ShouldBeOfType<LookupRecord>().Provider.ShouldBeOfType<CsvProviderRecord>();
        RunSnapshotFactory.Create(new(Guid.NewGuid(), 1, restored), "development", RunTriggers.Manual).IsError.ShouldBeFalse();
    }

    [TestMethod]
    public void DefinitionRecord_When_ReadCriteriaSerialize_Then_UsesDesignerShapeAndDomainOwnsContinuity()
    {
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new RabbitMqProviderRecord("rabbit", "broker", "5672", "pipeline",
                "${secret.PASSWORD}", "/", "orders", "", "", [new("id", ColumnTypeRecord.Int64)]),
                new LogicalReadCriteriaRecord("or", [new ManualStopReadCriteriaRecord(), new EndOfInputReadCriteriaRecord()])),
            new WriteRecord("write", new CsvProviderRecord("out", "out.csv", []))
        ]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var json = JsonSerializer.Serialize(definition, options);
        var restored = JsonSerializer.Deserialize<DefinitionRecord>(json, options)!;

        json.ShouldContain("\"kind\":\"logical\"");
        json.ShouldContain("\"kind\":\"manualStop\"");
        restored.Steps[0].ShouldBeOfType<ReadRecord>().MapTo().ShouldBeOfType<ReadStep>()
            .EffectiveCriteria.IsContinuous.ShouldBeFalse();
        var manualOnly = definition with { Steps = [(ReadRecord)definition.Steps[0] with { Criteria = new ManualStopReadCriteriaRecord() }, definition.Steps[1]] };
        JsonSerializer.Serialize(manualOnly, options).ShouldNotContain("\"continuous\"");
        manualOnly.MapTo().Steps[0].ShouldBeOfType<ReadStep>().EffectiveCriteria.IsContinuous.ShouldBeTrue();
        var oldSnapshot = JsonSerializer.Serialize((ReadRecord)manualOnly.Steps[0] with { LegacyContinuous = true }, options);
        JsonSerializer.Deserialize<ReadRecord>(oldSnapshot, options)!.LegacyContinuous.ShouldBe(true);
    }

    [TestMethod]
    public void StoredDocument_When_RabbitMqProviderAndStopTrigger_Then_RestoresEnvironments()
    {
        var document = new DocumentRecord("Rabbit", new DefinitionRecord(2, [
            new ReadRecord("read", new RabbitMqProviderRecord("rabbit", "broker", "5672", "pipeline", "${secret.PASSWORD}",
                "/", "orders", "", "", [new("id", ColumnTypeRecord.Int64)])),
            new WriteRecord("write", new ParquetProviderRecord("out", "out.parquet"))
        ]), JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() { ["HOST"] = "broker" } },
        [
            new RabbitMqStopTriggerRecord("stop", new RabbitMqProviderRecord("stop-provider", "broker", "5672",
                "pipeline", "${secret.PASSWORD}", "/", "", "control", "stop", []), ["test"]),
            new RabbitMqStartTriggerRecord("start", new RabbitMqProviderRecord("start-provider", "broker", "5672",
                "pipeline", "${secret.PASSWORD}", "/", "starts", "", "", []), ["test"])
        ]);

        static DocumentRecord Restore(DocumentRecord candidate) =>
            StoredJson.DeserializeDocument(JsonSerializer.Serialize(candidate, StoredJson.Options));
        static bool Restores(DocumentRecord candidate) => Restore(candidate).Environments.ContainsKey("test");
        var baseline = document with { Triggers = null, Definition = new(2, [
            new ReadRecord("read", new CsvProviderRecord("csv", "in.csv", [new("id", ColumnTypeRecord.Int64)])),
            new WriteRecord("write", new ParquetProviderRecord("out", "out.parquet"))
        ]) };

        var triggers = document.Triggers!;
        Restores(baseline).ShouldBeTrue("baseline");
        Restores(document with { Triggers = null }).ShouldBeTrue("rabbitmq provider");
        Restore(baseline with { Triggers = [triggers[0]] }).Triggers!.Length.ShouldBe(1, "rabbitmq stop trigger");
        Restore(baseline with { Triggers = [triggers[1]] }).Triggers!.Length.ShouldBe(1, "rabbitmq start trigger");
        Restores(document).ShouldBeTrue("combined");
    }

    private void CreateSut()
    {
        _root = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "input"));
        Directory.CreateDirectory(Path.Combine(_root, "output"));
        _apiOptions = new PipelineApiOptions();
        _apiHttpClient = new HttpClient(new ApiRequestAuthenticationHandler
        {
            InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false }
        });
        var options = Options.Create(new PipelineFileOptions { InputRoot = "input", OutputRoot = "output" });
        _sut = new(new ServerPaths(options, new TestEnvironment { ContentRootPath = _root }), ResiliencePipeline.Empty,
            new PipelineApiClient(_apiHttpClient, Options.Create(_apiOptions)));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _apiHttpClient.Dispose();
        Directory.Delete(_root, true);
    }

    [TestMethod]
    public void ManagedPaths_WhenGivenRunAndInputIds_ThenUseCatalogStorageLocations()
    {
        var paths = new ServerPaths(Options.Create(new PipelineFileOptions { InputRoot = "input", OutputRoot = "output" }),
            new TestEnvironment { ContentRootPath = _root });
        var inputId = Guid.NewGuid();
        var runId = Guid.NewGuid();

        paths.Input($"managed:shared:{inputId:N}.csv").ShouldBe(Path.Combine(_root, "input", "managed", "shared", $"{inputId:N}.csv"));
        paths.ManagedOutput(runId, "../result.csv").ShouldBe(Path.Combine(_root, "output", "runs", runId.ToString("N"), "result.csv"));
    }

    private static DefinitionRecord Definition() => new(1, [
        new CsvRecord("csv", "data.csv", [new("age", ColumnTypeRecord.String), new("name", ColumnTypeRecord.String)]),
        new MapRecord("map", [new("age", new("age", ColumnTypeRecord.Int64)), new("name", new("full_name", ColumnTypeRecord.String))]),
        new FilterRecord("filter", new ComparisonRecord("age", "greaterOrEqual", "18")), new ParquetRecord("out", "adults.parquet")
    ]);

    [TestMethod]
    public void DefinitionRecord_When_NewStepsSerialize_Then_RoundTripsPolymorphicTypes()
    {
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "input.csv", [new("region", ColumnTypeRecord.String), new("sales", ColumnTypeRecord.Decimal, true)]),
            new GroupAggregateRecord("aggregate", ["region"], [new("Sum", "sales", new("total", ColumnTypeRecord.Decimal, true))]),
            new LookupRecord("lookup", "reference.csv", [new("key", ColumnTypeRecord.String), new("name", ColumnTypeRecord.String)],
                "region", "key", [new("name", new("display_name", ColumnTypeRecord.String, true))], "Keep"),
            new JoinRecord("join", "accounts.parquet", "parquet", [new("account_id", ColumnTypeRecord.Int64)],
                [new("id", "account_id")], [new("account_id", new("account_id", ColumnTypeRecord.Int64, true))]),
            new CsvOutputRecord("out", "result.csv")
        ]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var restored = JsonSerializer.Deserialize<DefinitionRecord>(JsonSerializer.Serialize(definition, options), options)
            ?? throw new AssertFailedException("Definition JSON deserialized to null.");

        restored.MapTo().Steps.Select(step => step.GetType()).ShouldBe([
            typeof(CsvStep), typeof(GroupAggregateStep), typeof(LookupStep), typeof(JoinStep), typeof(CsvOutputStep)
        ]);
        restored.Steps[1].ShouldBeOfType<GroupAggregateRecord>().GroupBy.ShouldBe(["region"]);
        restored.Steps[2].ShouldBeOfType<LookupRecord>().OnMissing.ShouldBe("Keep");
        restored.Steps[3].ShouldBeOfType<JoinRecord>().JoinType.ShouldBe("Left");
    }

    [TestMethod]
    public async Task Execute_When_ValidCsv_Then_WritesFilteredTypedParquet()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n17,Sam\n25,\"Lee, Jo\"\n", _ct);

        var result = await _sut.Execute(Definition(), _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(3);
        result.RowsWritten.ShouldBe(2);
        await using var parquet = await ParquetReader.CreateAsync(Path.Combine(_root, "output/adults.parquet"), cancellationToken: _ct);
        using var group = parquet.OpenRowGroupReader(0);
        group.RowCount.ShouldBe(2);
        long[] ages = new long[2];
        await group.ReadAsync<long>(parquet.Schema.DataFields[0], ages, cancellationToken: _ct);
        ages.ShouldBe([32, 25]);
        string?[] names = new string?[2];
        await group.ReadAsync(parquet.Schema.DataFields[1], names, cancellationToken: _ct);
        names.ShouldBe(["Ana", "Lee, Jo"]);
    }

    [TestMethod]
    public async Task Execute_When_V2ReadAndWriteUseSeparateProviders_Then_StreamsRowsAndLogsActions()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age\n32\n17\n25\n", _ct);
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "data.csv", [new("age", ColumnTypeRecord.Int64)])),
            new FilterRecord("filter", new ComparisonRecord("age", "greaterOrEqual", "18")),
            new WriteRecord("write", new CsvProviderRecord("destination", "adults.csv", [], HasHeader: true))
        ]);
        List<StepExecutionLogRecord> logs = [];

        var result = await _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false),
            (record, _) => { logs.Add(record); return Task.CompletedTask; }, _ct);

        result.RowsRead.ShouldBe(3);
        result.RowsWritten.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/adults.csv"), _ct)).ShouldBe("age\r\n32\r\n25\r\n");
        logs.Where(log => log.Status == "Succeeded").Select(log => (log.StepId, log.StepType))
            .ShouldBe([("read", "Read (CSV)"), ("filter", nameof(FilterStep)), ("write", "Write (CSV)")]);
    }

    [TestMethod]
    public async Task Execute_When_V1AndV2DefinitionsUseSameFixture_Then_PreserveRowsAndOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n17,Sam\n25,Lee\n", _ct);
        var schema = new[] { new ColumnRecord("age", ColumnTypeRecord.Int64), new ColumnRecord("name", ColumnTypeRecord.String) };
        var legacy = new DefinitionRecord(1,
        [
            new CsvRecord("csv", "data.csv", schema),
            new FilterRecord("filter", new ComparisonRecord("age", "greaterOrEqual", "18")),
            new CsvOutputRecord("csv-output", "legacy.csv")
        ]);
        var separated = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "data.csv", schema)),
            new FilterRecord("filter", new ComparisonRecord("age", "greaterOrEqual", "18")),
            new WriteRecord("write", new CsvProviderRecord("destination", "separated.csv", [], HasHeader: true))
        ]);

        var legacyResult = await _sut.Execute(legacy, _ => Task.FromResult(false), _ct);
        var separatedResult = await _sut.Execute(separated, _ => Task.FromResult(false), _ct);
        var legacyOutput = await File.ReadAllTextAsync(Path.Combine(_root, "output/legacy.csv"), _ct);
        var separatedOutput = await File.ReadAllTextAsync(Path.Combine(_root, "output/separated.csv"), _ct);

        separatedResult.ShouldBe(legacyResult);
        separatedOutput.ShouldBe(legacyOutput);
    }

    [TestMethod]
    public async Task Execute_When_V2JoinUsesSeparateReferenceProvider_Then_JoinsRows()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/orders.csv"), "id\n1\n2\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/labels.csv"), "id,label\n1,North\n2,South\n", _ct);
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "orders.csv", [new("id", ColumnTypeRecord.Int64)])),
            new JoinRecord("join", Keys: [new("id", "id")], Columns: [new("label", new("label", ColumnTypeRecord.String, true))])
            {
                Provider = new CsvProviderRecord("reference", "labels.csv", [new("id", ColumnTypeRecord.Int64), new("label", ColumnTypeRecord.String)])
            },
            new WriteRecord("write", new CsvProviderRecord("destination", "joined.csv", [], HasHeader: true))
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsWritten.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/joined.csv"), _ct)).ShouldContain("1,North");
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/joined.csv"), _ct)).ShouldContain("2,South");
    }

    [TestMethod]
    public async Task Execute_When_V2LookupUsesSeparateReferenceProvider_Then_LooksUpRows()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/orders.csv"), "id\n1\n2\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/labels.csv"), "id,label\n1,North\n2,South\n", _ct);
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "orders.csv", [new("id", ColumnTypeRecord.Int64)])),
            new LookupRecord("lookup", Key: "id", LookupKey: "id", Columns: [new("label", new("label", ColumnTypeRecord.String, true))])
            {
                Provider = new CsvProviderRecord("reference", "labels.csv", [new("id", ColumnTypeRecord.Int64), new("label", ColumnTypeRecord.String)])
            },
            new WriteRecord("write", new CsvProviderRecord("destination", "looked-up.csv", [], HasHeader: true))
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsWritten.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/looked-up.csv"), _ct)).ShouldContain("1,North");
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/looked-up.csv"), _ct)).ShouldContain("2,South");
    }

    [TestMethod]
    public async Task Execute_When_V2ReadProviderSchemaDoesNotMatch_Then_AttributesFailureToProviderBlock()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "wrong\n1\n", _ct);
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("csv-provider", "data.csv", [new("id", ColumnTypeRecord.Int64)])),
            new WriteRecord("write", new ParquetProviderRecord("destination", "output.parquet"))
        ]);
        List<StepExecutionLogRecord> logs = [];

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(Guid.Empty, definition,
            _ => Task.FromResult(false), (record, _) => { logs.Add(record); return Task.CompletedTask; }, _ct));

        error.BlockId.ShouldBe("csv-provider");
        logs.ShouldContain(log => log.StepId == "read" && log.StepType == "Read (CSV)" && log.Status == "Failed");
    }

    [TestMethod]
    public async Task Execute_When_ValidCsv_Then_PersistsEachStepLifecycle()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n17,Sam\n", _ct);
        List<StepExecutionLogRecord> logs = [];

        await _sut.Execute(Guid.NewGuid(), Definition(), _ => Task.FromResult(false),
            (record, _) => { logs.Add(record); return Task.CompletedTask; }, _ct);

        logs.Where(log => log.Status == "Succeeded").Select(log => log.StepId)
            .ShouldBe(["csv", "map", "filter", "out"]);
        logs.ShouldContain(log => log.StepId == "csv" && log.Status == "Running" && log.FinishedAt == null);
        logs.ShouldAllBe(log => log.StartedAt != default);
    }

    [TestMethod]
    public async Task Execute_When_LeftJoinHasUnmatchedAndNullKeys_Then_PreservesLeftRowsWithNullEnrichment()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/trades.csv"),
            "account,symbol,quantity\n7,ALPHA,10\n7,BETA,4\n,ALPHA,2\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/reference.csv"),
            "account_id,ticker,region\n7,ALPHA,West\n7,BETA,East\n", _ct);

        var result = await _sut.Execute(JoinDefinition("reference.csv", "csv", "left.csv", JoinType.Left),
            _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(3);
        result.RowsWritten.ShouldBe(3);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/left.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("account,symbol,quantity,region\n7,ALPHA,10,West\n7,BETA,4,East\n,ALPHA,2,\n");
    }

    [TestMethod]
    public async Task Execute_When_InnerJoinHasUnmatchedLeftRows_Then_OnlyWritesMatches()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/trades.csv"),
            "account,symbol,quantity\n7,ALPHA,10\n7,BETA,4\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/reference.csv"),
            "account_id,ticker,region\n7,ALPHA,West\n", _ct);

        var result = await _sut.Execute(JoinDefinition("reference.csv", "csv", "inner.csv", JoinType.Inner),
            _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/inner.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("account,symbol,quantity,region\n7,ALPHA,10,West\n");
    }

    [TestMethod]
    public async Task Execute_When_JoinRightKeyIsDuplicated_Then_FailsWithoutPublishingOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/trades.csv"), "account,symbol,quantity\n7,ALPHA,10\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/reference.csv"),
            "account_id,ticker,region\n7,ALPHA,West\n7,ALPHA,East\n", _ct);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(
            JoinDefinition("reference.csv", "csv", "duplicate.csv", JoinType.Left), _ => Task.FromResult(false), _ct));

        error.Message.ShouldContain("Join reference key is duplicated");
        error.BlockId.ShouldBe("join");
        File.Exists(Path.Combine(_root, "output/duplicate.csv")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Execute_When_JoinReferenceExceedsFileLimit_Then_FailsBeforeReadingIt()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/trades.csv"), "account,symbol,quantity\n7,ALPHA,10\n", _ct);
        var oversizedReference = Path.Combine(_root, "input/large.csv");
        await using (var stream = new FileStream(oversizedReference, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.SetLength(50L * 1024 * 1024 + 1);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(
            JoinDefinition("large.csv", "csv", "too-large.csv", JoinType.Left), _ => Task.FromResult(false), _ct));

        error.Message.ShouldBe("Join reference exceeds the 50 MiB file limit.");
        error.BlockId.ShouldBe("join");
        File.Exists(Path.Combine(_root, "output/too-large.csv")).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Execute_When_RightReferenceIsParquet_Then_JoinsTypedKeys()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/trades.csv"), "account,symbol,quantity\n7,ALPHA,10\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/reference.csv"), "account_id,ticker,region\n7,ALPHA,West\n", _ct);
        var rightAsParquet = new DefinitionRecord(1, [
            new CsvRecord("source", "reference.csv", [new("account_id", ColumnTypeRecord.Int64), new("ticker", ColumnTypeRecord.String), new("region", ColumnTypeRecord.String)]),
            new ParquetRecord("output", "reference.parquet")
        ]);
        await _sut.Execute(rightAsParquet, _ => Task.FromResult(false), _ct);
        File.Copy(Path.Combine(_root, "output/reference.parquet"), Path.Combine(_root, "input/reference.parquet"));

        var result = await _sut.Execute(JoinDefinition("reference.parquet", "parquet", "parquet-join.csv", JoinType.Inner),
            _ => Task.FromResult(false), _ct);

        result.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/parquet-join.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("account,symbol,quantity,region\n7,ALPHA,10,West\n");
    }

    private static DefinitionRecord JoinDefinition(string rightPath, string format, string outputPath, JoinType type) => new(1, [
        new CsvRecord("trades", "trades.csv", [new("account", ColumnTypeRecord.Int64, true), new("symbol", ColumnTypeRecord.String), new("quantity", ColumnTypeRecord.Int64)]),
        new JoinRecord("join", rightPath, format,
            [new("account_id", ColumnTypeRecord.Int64), new("ticker", ColumnTypeRecord.String), new("region", ColumnTypeRecord.String)],
            [new("account", "account_id"), new("symbol", "ticker")],
            [new("region", new("region", ColumnTypeRecord.String, type == JoinType.Left))], type.ToString()),
        new CsvOutputRecord("out", outputPath)
    ]);

    [TestMethod]
    public async Task Execute_When_InvalidRowsAreSkipped_Then_SeparatesRejectedFromFilteredCounts()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age\n21\n17\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "data.csv", [new("age", ColumnTypeRecord.Int64)]),
            new ValidateRowsRecord("validate", [new("adult", new ComparisonRecord("age", "greaterOrEqual", "18"))], "Skip"),
            new CsvOutputRecord("out", "result.csv")
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(1);
        result.RowsRejected.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/result.csv"), _ct)).Replace("\r\n", "\n").ShouldBe("age\n21\n");
    }

    [TestMethod]
    public async Task Execute_When_InvalidRowsFailRun_Then_ReportsRuleAndRecordWithoutPublishingOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age\n21\n17\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "data.csv", [new("age", ColumnTypeRecord.Int64)]),
            new ValidateRowsRecord("validate", [new("adult", new ComparisonRecord("age", "greaterOrEqual", "18"))]),
            new CsvOutputRecord("out", "result.csv")
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(definition, _ => Task.FromResult(false), _ct));

        error.Message.ShouldContain("adult");
        error.Message.ShouldContain("source record 2");
        error.BlockId.ShouldBe("validate");
        File.Exists(Path.Combine(_root, "output/result.csv")).ShouldBeFalse();
        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Execute_When_GroupAggregateRuns_Then_WritesFirstSeenGroupsAndTypedResults()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/sales.csv"), "region,sales\nwest,10.5\neast,7\nwest,5.5\nwest,\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "sales.csv", [new("region", ColumnTypeRecord.String), new("sales", ColumnTypeRecord.Decimal, true)]),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Count", null, new("rows", ColumnTypeRecord.Int64)),
                new("Sum", "sales", new("total", ColumnTypeRecord.Decimal, true)),
                new("Max", "sales", new("max", ColumnTypeRecord.Decimal, true)),
            ]),
            new CsvOutputRecord("out", "summary.csv")
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(4);
        result.RowsWritten.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/summary.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("region,rows,total,max\nwest,3,16.0,10.5\neast,1,7,7\n");
    }

    [TestMethod]
    public async Task Execute_When_ExcelStarterWorkbookRuns_Then_AggregatesWarehouseInventory()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "inventory.xlsx"), Path.Combine(_root, "input/inventory.xlsx"));
        var definition = new DefinitionRecord(1, [
            new ExcelInputRecord("inventory", "inventory.xlsx", [
                new("warehouse", ColumnTypeRecord.String), new("sku", ColumnTypeRecord.String),
                new("quantity", ColumnTypeRecord.Int64), new("unit_cost", ColumnTypeRecord.Decimal, false, 10, 2),
            ], "Inventory", true),
            new GroupAggregateRecord("aggregate", ["warehouse"], [
                new("Sum", "quantity", new("units_in_stock", ColumnTypeRecord.Int64))
            ]),
            new CsvOutputRecord("out", "inventory-summary.csv")
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(6);
        result.RowsWritten.ShouldBe(3);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/inventory-summary.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("warehouse,units_in_stock\nNorth,25\nSouth,16\nWest,12\n");
    }

    [TestMethod]
    public async Task Execute_When_LookupKeepMisses_Then_AppendsReferenceValuesAndNulls()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/orders.csv"), "id,order\n1,A\n2,B\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/regions.csv"), "key,region\n1,west\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "orders.csv", [new("id", ColumnTypeRecord.Int64), new("order", ColumnTypeRecord.String)]),
            new LookupRecord("lookup", "regions.csv", [new("key", ColumnTypeRecord.Int64), new("region", ColumnTypeRecord.String)],
                "id", "key", [new("region", new("region", ColumnTypeRecord.String, true))], "Keep"),
            new CsvOutputRecord("out", "enriched.csv")
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsWritten.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/enriched.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("id,order,region\n1,A,west\n2,B,\n");
    }

    [TestMethod]
    public async Task Execute_When_LookupSkipsMisses_Then_DropsOnlyUnmatchedRows()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/orders.csv"), "id\n1\n2\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/regions.csv"), "key,region\n1,west\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "orders.csv", [new("id", ColumnTypeRecord.Int64)]),
            new LookupRecord("lookup", "regions.csv", [new("key", ColumnTypeRecord.Int64), new("region", ColumnTypeRecord.String)],
                "id", "key", [new("region", new("region", ColumnTypeRecord.String, true))], "Skip"),
            new CsvOutputRecord("out", "enriched.csv")
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/enriched.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("id,region\n1,west\n");
    }

    [TestMethod]
    public async Task Execute_When_LookupKeyIsDuplicated_Then_FailsWithoutPublishingOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/orders.csv"), "id\n1\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/regions.csv"), "key,region\n1,west\n1,east\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "orders.csv", [new("id", ColumnTypeRecord.Int64)]),
            new LookupRecord("lookup", "regions.csv", [new("key", ColumnTypeRecord.Int64), new("region", ColumnTypeRecord.String)],
                "id", "key", [new("region", new("region", ColumnTypeRecord.String, true))]),
            new CsvOutputRecord("out", "enriched.csv")
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(definition, _ => Task.FromResult(false), _ct));

        error.BlockId.ShouldBe("lookup");
        error.Message.ShouldContain("not unique");
        File.Exists(Path.Combine(_root, "output/enriched.csv")).ShouldBeFalse();
        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Execute_When_LookupHasNoMatchAndFails_Then_ReportsSourceRecordAndCleansTemporaryOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/orders.csv"), "id\n1\n2\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/regions.csv"), "key,region\n1,west\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "orders.csv", [new("id", ColumnTypeRecord.Int64)]),
            new LookupRecord("lookup", "regions.csv", [new("key", ColumnTypeRecord.Int64), new("region", ColumnTypeRecord.String)],
                "id", "key", [new("region", new("region", ColumnTypeRecord.String, true))]),
            new CsvOutputRecord("out", "enriched.csv")
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(definition, _ => Task.FromResult(false), _ct));

        error.BlockId.ShouldBe("lookup");
        error.Message.ShouldContain("source record 2");
        File.Exists(Path.Combine(_root, "output/enriched.csv")).ShouldBeFalse();
        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Execute_When_GroupCountExceedsConfiguredLimit_Then_FailsAndCleansTemporaryOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/sales.csv"), "region,sales\nwest,1\neast,2\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "sales.csv", [new("region", ColumnTypeRecord.String), new("sales", ColumnTypeRecord.Int64)]),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Count", null, new("rows", ColumnTypeRecord.Int64))
            ], 1),
            new CsvOutputRecord("out", "summary.csv")
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(definition, _ => Task.FromResult(false), _ct));

        error.BlockId.ShouldBe("aggregate");
        error.Message.ShouldContain("configured limit of 1");
        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Execute_When_AggregateFeedsLookup_Then_EnrichesGroupedRows()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/sales.csv"), "country,sales\nUS,10\nCA,7\nUS,5\n", _ct);
        await File.WriteAllTextAsync(Path.Combine(_root, "input/owners.csv"), "code,owner\nUS,Ana\nCA,Lee\n", _ct);
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "sales.csv", [new("country", ColumnTypeRecord.String), new("sales", ColumnTypeRecord.Int64)]),
            new GroupAggregateRecord("aggregate", ["country"], [
                new("Sum", "sales", new("total", ColumnTypeRecord.Int64))
            ]),
            new LookupRecord("lookup", "owners.csv", [new("code", ColumnTypeRecord.String), new("owner", ColumnTypeRecord.String)],
                "country", "code", [new("owner", new("owner", ColumnTypeRecord.String, true))]),
            new CsvOutputRecord("out", "summary.csv")
        ]);

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsWritten.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/summary.csv"), _ct)).Replace("\r\n", "\n")
            .ShouldBe("country,total,owner\nUS,15,Ana\nCA,7,Lee\n");
    }

    [TestMethod]
    public async Task DiscoverParquet_When_FileHasPrimitiveFields_Then_UsesParquetMetadata()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n", _ct);
        await _sut.Execute(Definition(), _ => Task.FromResult(false), _ct);
        File.Copy(Path.Combine(_root, "output/adults.parquet"), Path.Combine(_root, "input/adults.parquet"));

        var schema = await _sut.DiscoverParquet("adults.parquet", _ct);

        schema.Select(column => (column.Name, column.Type)).ShouldBe([
            ("age", ColumnTypeRecord.Int64), ("full_name", ColumnTypeRecord.String)
        ]);
    }

    [TestMethod]
    [TestCategory("Docker")]
    public async Task Execute_WhenLaterBatchFails_ThenEarlierPartsRemainRegisteredAndDownloadable()
    {
        await using var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await container.StartAsync(_ct);
        await using var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>()
            .UseNpgsql(container.GetConnectionString()).Options);
        await db.Initialize(_ct);
        var pipelineId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        db.Pipelines.Add(new PipelineEntity
        {
            Id = pipelineId, Revision = 1,
            Document = JsonSerializer.Serialize(new DocumentRecord("Parts",
                new DefinitionRecord(2, [
                    new ReadRecord("read", new CsvProviderRecord("source", "parts.csv", [new("id", ColumnTypeRecord.Int64)]), BatchSize: 2),
                    new WriteRecord("write", new CsvProviderRecord("output", "parts.csv", [], HasHeader: true))
                ]),
                JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() }),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
        });
        db.Runs.Add(new RunEntity
        {
            Id = runId, PipelineId = pipelineId, Revision = 1, Environment = "test", Snapshot = "{}",
            Status = "Running", CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(_ct);
        var paths = new ServerPaths(Options.Create(new PipelineFileOptions { InputRoot = "input", OutputRoot = "output" }),
            new TestEnvironment { ContentRootPath = _root });
        var catalog = new ManagedFileCatalog(db, paths);
        var files = new PipelineFiles(paths, ResiliencePipeline.Empty,
            new PipelineApiClient(_apiHttpClient, Options.Create(_apiOptions)), catalog);
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "parts.csv"), "id\n1\n2\nnot-a-number\n", _ct);

        await Should.ThrowAsync<PipelineDataException>(() => files.Execute(runId, Definition(), _ => Task.FromResult(false), _ct));

        (await catalog.GetOutput(runId, "parts_1.csv", _ct)).ShouldNotBeNull();
        (await catalog.GetOutput(runId, "parts_2.csv", _ct)).ShouldBeNull();

        static DefinitionRecord Definition() => new(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "parts.csv", [new("id", ColumnTypeRecord.Int64)]), BatchSize: 2),
            new WriteRecord("write", new CsvProviderRecord("output", "parts.csv", [], HasHeader: true))
        ]);
    }

    [TestMethod]
    [TestCategory("Docker")]
    public async Task PostgresInput_When_QueryReturnsRows_Then_DiscoversAndStreamsTypedData()
    {
        await using var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await container.StartAsync(_ct);
        var connection = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { SslMode = SslMode.Disable };
        var host = connection.Host!;
        var database = connection.Database!;
        var username = connection.Username!;
        var password = connection.Password!;
        var allowedHosts = Environment.GetEnvironmentVariable("PipelinePostgres__AllowedHosts");
        var testPassword = Environment.GetEnvironmentVariable("PG_TEST_PASSWORD");
        Environment.SetEnvironmentVariable("PipelinePostgres__AllowedHosts", host);
        Environment.SetEnvironmentVariable("PG_TEST_PASSWORD", password);
        try
        {
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using (var create = new NpgsqlCommand("CREATE TABLE public.customers (id integer NOT NULL, name text NOT NULL)", db))
                    await create.ExecuteNonQueryAsync(_ct);
                await using var insert = new NpgsqlCommand("INSERT INTO public.customers VALUES (7, 'Ana')", db);
                await insert.ExecuteNonQueryAsync(_ct);
            }
            var input = new SqlInputStep("postgres", host, connection.Port.ToString(), database,
                username, "${secret.PG_TEST_PASSWORD}", "Disable", "SELECT id, name FROM public.customers", []);

            var discovered = await _sut.DiscoverPostgres(input, _ct);

            discovered.Select(column => (column.Name, column.Type, column.Nullable)).ShouldBe([
                ("id", ColumnTypeRecord.Int64, false), ("name", ColumnTypeRecord.String, false)
            ]);
            var definition = new DefinitionRecord(1, [
                new PostgresInputRecord(input.Id, input.Host, input.Port, input.Database, input.Username, input.Password, input.SslMode, input.Query, discovered),
                new CsvOutputRecord("out", "postgres.csv")
            ]);
            var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

            result.RowsRead.ShouldBe(1);
            result.RowsWritten.ShouldBe(1);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output/postgres.csv"), _ct)).Replace("\r\n", "\n").ShouldBe("id,name\n7,Ana\n");

            await AssertReferenceEnrichment(new PostgresProviderRecord("reference", input.Host, input.Port, input.Database,
                input.Username, input.Password, input.SslMode, input.Query, discovered), join: true, _ct);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelinePostgres__AllowedHosts", allowedHosts);
            Environment.SetEnvironmentVariable("PG_TEST_PASSWORD", testPassword);
        }
    }

    [TestMethod]
    [TestCategory("Docker")]
    public async Task PostgresWrite_When_InsertUpsertAndConflictOccur_Then_WritesAtomically()
    {
        await using var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await container.StartAsync(_ct);
        var connection = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { SslMode = SslMode.Disable };
        var host = connection.Host!;
        var allowedHosts = Environment.GetEnvironmentVariable("PipelinePostgres__AllowedHosts");
        var testPassword = Environment.GetEnvironmentVariable("PG_TEST_PASSWORD");
        Environment.SetEnvironmentVariable("PipelinePostgres__AllowedHosts", host);
        Environment.SetEnvironmentVariable("PG_TEST_PASSWORD", connection.Password);
        try
        {
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var create = new NpgsqlCommand("CREATE TABLE public.customers (id bigint PRIMARY KEY, name text NOT NULL, created_at timestamp without time zone NOT NULL)", db);
                await create.ExecuteNonQueryAsync(_ct);
                await using var timezone = new NpgsqlCommand($"ALTER DATABASE \"{connection.Database}\" SET timezone TO 'Pacific/Kiritimati'", db);
                await timezone.ExecuteNonQueryAsync(_ct);
                await using var seedRow = new NpgsqlCommand("INSERT INTO public.customers VALUES (1, 'Existing', timestamp '2026-01-01 00:00:00')", db);
                await seedRow.ExecuteNonQueryAsync(_ct);
            }

            var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64), new ColumnRecord("name", ColumnTypeRecord.String),
                new ColumnRecord("created_at", ColumnTypeRecord.Timestamp) };
            DefinitionRecord Definition(string mode, string destination, string[]? keys = null) => new(2,
            [
                new ReadRecord("read", new CsvProviderRecord("source", "data.csv", schema)),
                new WriteRecord("write", new PostgresProviderRecord("destination", host, connection.Port.ToString(), connection.Database!,
                    connection.Username!, "${secret.PG_TEST_PASSWORD}", "Disable", "", [], mode, destination, "public", "customers", keys))
            ]);

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "id,name,created_at\n2,Inserted,2026-01-02T12:00:00.0000000Z\n", _ct);
            var inserted = await _sut.Execute(Definition("Insert", "Direct"), _ => Task.FromResult(false), _ct);
            inserted.RowsWritten.ShouldBe(1);

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "id,name,created_at\n6,Staged,2026-01-08T12:00:00.0000000Z\n", _ct);
            var stagedInsert = await _sut.Execute(Definition("Insert", "Staging"), _ => Task.FromResult(false), _ct);
            stagedInsert.RowsWritten.ShouldBe(1);

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "id,name,created_at\n1,First,2026-01-03T12:00:00.0000000Z\n1,Last,2026-01-04T12:00:00.0000000Z\n3,New,2026-01-05T12:00:00.0000000Z\n", _ct);
            var upserted = await _sut.Execute(Definition("Upsert", "Staging", ["id"]), _ => Task.FromResult(false), _ct);
            upserted.RowsWritten.ShouldBe(2);

            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var verify = new NpgsqlCommand("SELECT id, name, created_at FROM public.customers ORDER BY id", db);
                await using var reader = await verify.ExecuteReaderAsync(_ct);
                var rows = new List<(long Id, string Name, DateTime CreatedAt)>();
                while (await reader.ReadAsync(_ct)) rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetDateTime(2)));
                rows.ShouldBe([
                    (1, "Last", new DateTime(2026, 1, 4, 12, 0, 0, DateTimeKind.Unspecified)),
                    (2, "Inserted", new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Unspecified)),
                    (3, "New", new DateTime(2026, 1, 5, 12, 0, 0, DateTimeKind.Unspecified)),
                    (6, "Staged", new DateTime(2026, 1, 8, 12, 0, 0, DateTimeKind.Unspecified))
                ]);
            }

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "id,name,created_at\n1,DirectFirst,2026-01-09T12:00:00.0000000Z\n1,DirectLast,2026-01-10T12:00:00.0000000Z\n", _ct);
            var directUpsert = await _sut.Execute(Definition("Upsert", "Direct", ["id"]), _ => Task.FromResult(false), _ct);
            directUpsert.RowsWritten.ShouldBe(2);
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var verify = new NpgsqlCommand("SELECT name FROM public.customers WHERE id = 1", db);
                (await verify.ExecuteScalarAsync(_ct)).ShouldBe("DirectLast");
            }

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"),
                "id,name,created_at\n10,BatchOne,2026-01-11T12:00:00.0000000Z\n11,BatchTwo,2026-01-12T12:00:00.0000000Z\n12,BatchTwo,2026-01-13T12:00:00.0000000Z\n", _ct);
            DefinitionRecord BatchedDefinition(string destination, string table) => new(2,
            [
                new ReadRecord("read", new CsvProviderRecord("source", "data.csv", schema), BatchSize: 2),
                new WriteRecord("write", new PostgresProviderRecord("destination", host, connection.Port.ToString(), connection.Database!,
                    connection.Username!, "${secret.PG_TEST_PASSWORD}", "Disable", "", [], "Insert", destination, "public",
                    table))
            ]);
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var createBatchTable = new NpgsqlCommand(
                    "CREATE TABLE public.customers_batched (id bigint PRIMARY KEY, name text NOT NULL, created_at timestamp without time zone NOT NULL)", db);
                await createBatchTable.ExecuteNonQueryAsync(_ct);
            }
            var batched = await _sut.Execute(BatchedDefinition("Direct", "customers"), _ => Task.FromResult(false), _ct);
            batched.RowsWritten.ShouldBe(3);
            var stagedBatched = await _sut.Execute(BatchedDefinition("Staging", "customers_batched"), _ => Task.FromResult(false), _ct);
            stagedBatched.RowsWritten.ShouldBe(3);
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var verify = new NpgsqlCommand("SELECT count(*) FROM public.customers WHERE id BETWEEN 10 AND 12", db);
                (await verify.ExecuteScalarAsync(_ct)).ShouldBe(3L);
                await using var verifyStaged = new NpgsqlCommand("SELECT count(*) FROM public.customers_batched WHERE id BETWEEN 10 AND 12", db);
                (await verifyStaged.ExecuteScalarAsync(_ct)).ShouldBe(3L);
            }

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "id,name,created_at\n4,Transient,2026-01-06T12:00:00.0000000Z\n1,Conflict,2026-01-06T12:00:00.0000000Z\n", _ct);
            var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(Definition("Insert", "Direct"), _ => Task.FromResult(false), _ct));
            error.BlockId.ShouldBe("destination");
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var count = new NpgsqlCommand("SELECT count(*) FROM public.customers WHERE id = 4", db);
                (await count.ExecuteScalarAsync(_ct)).ShouldBe(0L);
            }

            await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "id,name,created_at\n5,Cancelled,2026-01-07T12:00:00.0000000Z\n", _ct);
            await Should.ThrowAsync<OperationCanceledException>(() => _sut.Execute(Definition("Insert", "Direct"), _ => Task.FromResult(true), _ct));
            await using (var db = new NpgsqlConnection(connection.ConnectionString))
            {
                await db.OpenAsync(_ct);
                await using var count = new NpgsqlCommand("SELECT count(*) FROM public.customers WHERE id = 5", db);
                (await count.ExecuteScalarAsync(_ct)).ShouldBe(0L);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelinePostgres__AllowedHosts", allowedHosts);
            Environment.SetEnvironmentVariable("PG_TEST_PASSWORD", testPassword);
        }
    }

    [TestMethod]
    [DataRow(0, "POST", 3)]
    [DataRow(1, "PUT", 3)]
    [DataRow(2, "PATCH", 2)]
    public async Task ApiWrite_When_BatchSizeIsConfigured_Then_SendsJsonObjectsOrArrays(int batchSize, string method, int expectedRequests)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        List<(string Method, string ContentType, JsonDocument Body)> requests = [];
        var server = Task.Run(async () =>
        {
            for (var index = 0; index < expectedRequests; index++)
            {
                using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                var request = await ReadHttpRequest(connection.GetStream(), timeout.Token);
                requests.Add((request.Method, request.Headers.GetValueOrDefault("Content-Type", ""), JsonDocument.Parse(request.Body)));
                var response = Encoding.ASCII.GetBytes("HTTP/1.1 202 Accepted\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await connection.GetStream().WriteAsync(response, timeout.Token);
            }
        }, timeout.Token);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(_root, "input/api-write.csv"), "id,name\n1,Ana\n2,Sam\n3,Lee\n", _ct);
            var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64), new ColumnRecord("name", ColumnTypeRecord.String) };
            var definition = new DefinitionRecord(2,
            [
                new ReadRecord("read", new CsvProviderRecord("source", "api-write.csv", schema)),
                new WriteRecord("write", new ApiProviderRecord("api-destination", $"http://127.0.0.1:{port}/items", [],
                    Method: method, Authentication: "none", BatchSize: batchSize))
            ]);

            var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

            result.RowsWritten.ShouldBe(3);
            await server;
            requests.Count.ShouldBe(expectedRequests);
            requests.ShouldAllBe(request => request.Method == method && request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase));
            var ids = batchSize == 0
                ? requests.Select(request => request.Body.RootElement.GetProperty("id").GetInt64()).ToArray()
                : requests.SelectMany(request =>
                {
                    request.Body.RootElement.ValueKind.ShouldBe(JsonValueKind.Array);
                    return request.Body.RootElement.EnumerateArray().Select(row => row.GetProperty("id").GetInt64());
                }).ToArray();
            ids.ShouldBe([1, 2, 3]);
            if (batchSize == 2)
            {
                requests[0].Body.RootElement.GetArrayLength().ShouldBe(2);
                requests[1].Body.RootElement.GetArrayLength().ShouldBe(1);
            }
        }
        finally
        {
            listener.Stop();
            foreach (var request in requests) request.Body.Dispose();
        }
    }

    [TestMethod]
    public async Task Execute_When_ApiProviderFails_Then_RecordsWriteActionAsFailed()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/api-write.csv"), "id\n1\n", _ct);
        _apiOptions.AllowedHosts = "api.example.test";
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "api-write.csv", [new("id", ColumnTypeRecord.Int64)])),
            new WriteRecord("write", new ApiProviderRecord("destination", "http://127.0.0.1/items", [], Method: "POST"))
        ]);
        List<StepExecutionLogRecord> stepLogs = [];

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(Guid.NewGuid(), definition,
            _ => Task.FromResult(false), (step, _) => { stepLogs.Add(step); return Task.CompletedTask; }, _ct));

        error.BlockId.ShouldBe("destination");
        var failure = stepLogs.Where(step => step.Status == "Failed").ShouldHaveSingleItem();
        failure.StepId.ShouldBe("write");
        failure.StepType.ShouldBe("Write (API)");
        failure.Error.ShouldBe(error.Message);
    }

    [TestMethod]
    public async Task Execute_When_RowsArriveFasterThanBatchDeadline_Then_KeepsOneBatch()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "deadline.csv"), "id\n1\n2\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "deadline.csv", [new("id", ColumnTypeRecord.Int64)]),
                BatchSize: 10, MaxBatchIntervalMilliseconds: 20),
            new WriteRecord("write", new CsvProviderRecord("destination", "deadline.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);

        result.Outputs!.Select(output => output.Name).ShouldBe(["deadline_1.csv"]);
        var directory = Path.Combine(_root, "output", "runs", runId.ToString("N"));
        (await File.ReadAllTextAsync(Path.Combine(directory, "deadline_1.csv"), _ct)).ShouldBe("id\r\n1\r\n2\r\n");
    }

    [TestMethod]
    public async Task Execute_When_StopRequestedDuringPendingRead_Then_FlushesAcceptedRowsWithoutNextPage()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            using (var first = await listener.AcceptTcpClientAsync(timeout.Token))
            {
                var stream = first.GetStream();
                await ReadHttpRequest(stream, timeout.Token);
                var bytes = Encoding.UTF8.GetBytes("{\"items\":[{\"id\":1}]}");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nLink: </items?page=2>; rel=\"next\"\r\nConnection: close\r\n\r\n"), timeout.Token);
                await stream.WriteAsync(bytes, timeout.Token);
            }
            using var second = await listener.AcceptTcpClientAsync(timeout.Token);
            await ReadHttpRequest(second.GetStream(), timeout.Token);
            waiting.TrySetResult();
            await release.Task.WaitAsync(timeout.Token);
        }, timeout.Token);
        try
        {
            var definition = new DefinitionRecord(2, [
                new ReadRecord("read", new ApiProviderRecord("source", $"http://127.0.0.1:{port}/items",
                    [new("id", ColumnTypeRecord.Int64)], "items", UseLinkHeader: true),
                    BatchSize: 3, MaxBatchIntervalMilliseconds: 60000),
                new WriteRecord("write", new CsvProviderRecord("destination", "stopped.csv", [], HasHeader: true))
            ]);
            var stop = 0;
            var runId = Guid.NewGuid();
            var execution = _sut.Execute(runId, definition, _ => Task.FromResult(false),
                _ => Task.FromResult(Volatile.Read(ref stop) != 0), null, timeout.Token);

            await waiting.Task.WaitAsync(timeout.Token);
            Interlocked.Exchange(ref stop, 1);
            var result = await execution.WaitAsync(timeout.Token);

            result.RowsRead.ShouldBe(1);
            result.RowsWritten.ShouldBe(1);
            var path = Path.Combine(_root, "output", "runs", runId.ToString("N"), result.Outputs!.Single().Name);
            (await File.ReadAllTextAsync(path, timeout.Token)).ShouldBe("id\r\n1\r\n");
        }
        finally
        {
            release.TrySetResult();
            await server;
        }
    }

    [TestMethod]
    public async Task Execute_When_InputWaitsForNextPage_Then_FlushesPartialBatchBeforePageArrives()
    {
        using var input = new TcpListener(IPAddress.Loopback, 0);
        using var output = new TcpListener(IPAddress.Loopback, 0);
        input.Start();
        output.Start();
        var inputPort = ((IPEndPoint)input.LocalEndpoint).Port;
        var outputPort = ((IPEndPoint)output.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var releasePage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputServer = Task.Run(async () =>
        {
            for (var page = 1; page <= 2; page++)
            {
                using var connection = await input.AcceptTcpClientAsync(timeout.Token);
                var stream = connection.GetStream();
                await ReadHttpRequest(stream, timeout.Token);
                if (page == 2) await releasePage.Task.WaitAsync(timeout.Token);
                var body = page == 1 ? "{\"items\":[{\"id\":1}]}" : "{\"items\":[]}";
                var bytes = Encoding.UTF8.GetBytes(body);
                var link = page == 1 ? "Link: </items?page=2>; rel=\"next\"\r\n" : "";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n{link}Connection: close\r\n\r\n"), timeout.Token);
                await stream.WriteAsync(bytes, timeout.Token);
            }
        }, timeout.Token);
        var outputServer = Task.Run(async () =>
        {
            using var connection = await output.AcceptTcpClientAsync(timeout.Token);
            var stream = connection.GetStream();
            var request = await ReadHttpRequest(stream, timeout.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 202 Accepted\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), timeout.Token);
            return request.Body;
        }, timeout.Token);
        try
        {
            var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64) };
            var definition = new DefinitionRecord(2, [
                new ReadRecord("read", new ApiProviderRecord("source", $"http://127.0.0.1:{inputPort}/items",
                    schema, "items", UseLinkHeader: true), BatchSize: 3, MaxBatchIntervalMilliseconds: 50),
                new WriteRecord("write", new ApiProviderRecord("destination", $"http://127.0.0.1:{outputPort}/items",
                    schema, Method: "POST"))
            ]);
            var execution = _sut.Execute(definition, _ => Task.FromResult(false), timeout.Token);

            var body = await outputServer.WaitAsync(timeout.Token);
            using var json = JsonDocument.Parse(body);
            json.RootElement[0].GetProperty("id").GetInt64().ShouldBe(1);
            execution.IsCompleted.ShouldBeFalse();
            releasePage.TrySetResult();
            (await execution).RowsWritten.ShouldBe(1);
            await inputServer;
        }
        finally
        {
            releasePage.TrySetResult();
            await timeout.CancelAsync();
        }
    }

    [TestMethod]
    public async Task ApiWrite_When_ReadBatchesAreInherited_Then_SendsOneRequestPerReadBatch()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        List<JsonDocument> bodies = [];
        var server = Task.Run(async () =>
        {
            for (var index = 0; index < 2; index++)
            {
                using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                var request = await ReadHttpRequest(connection.GetStream(), timeout.Token);
                bodies.Add(JsonDocument.Parse(request.Body));
                await connection.GetStream().WriteAsync(
                    Encoding.ASCII.GetBytes("HTTP/1.1 202 Accepted\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"),
                    timeout.Token);
            }
        }, timeout.Token);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(_root, "input/api-inherited-batches.csv"), "id\n1\n2\n3\n4\n5\n", _ct);
            var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64) };
            var definition = new DefinitionRecord(2, [
                new ReadRecord("read", new CsvProviderRecord("source", "api-inherited-batches.csv", schema), BatchSize: 3),
                new WriteRecord("write", new ApiProviderRecord("destination", $"http://127.0.0.1:{port}/items",
                    [new ColumnRecord("id", ColumnTypeRecord.Int64)], Method: "POST"))
            ]);

            var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);
            await server;

            result.RowsWritten.ShouldBe(5);
            bodies.Select(body => body.RootElement.EnumerateArray().Select(row => row.GetProperty("id").GetInt64()).ToArray())
                .ShouldBe(new long[][] { [1, 2, 3], [4, 5] });
        }
        finally
        {
            listener.Stop();
            foreach (var body in bodies) body.Dispose();
        }
    }

    [TestMethod]
    public async Task Execute_When_ReadUntilConditionIsMet_Then_StopsBeforeAndExcludesFirstMatchingRecord()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "ages.csv"), "age\n16\n21\n17\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "ages.csv", [new("age", ColumnTypeRecord.Int64)]),
                new RowReadCriteriaRecord(new ComparisonRecord("age", "greaterOrEqual", "18"))),
            new WriteRecord("write", new CsvProviderRecord("destination", "prefix.csv", [], HasHeader: true))
        ]);

        var result = await _sut.Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false), _ct);
        var output = Directory.GetFiles(Path.Combine(_root, "output", "runs"), "prefix.csv", SearchOption.AllDirectories).Single();

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("age\r\n16\r\n");
    }

    [TestMethod]
    public async Task Execute_When_ReadConditionEndsPartialBatch_Then_FlushesAcceptedRows()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "ages-batched.csv"), "age\n16\n21\n17\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "ages-batched.csv", [new("age", ColumnTypeRecord.Int64)]),
                new RowReadCriteriaRecord(new ComparisonRecord("age", "greaterOrEqual", "18")), BatchSize: 3),
            new WriteRecord("write", new CsvProviderRecord("destination", "prefix-batched.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);

        result.RowsWritten.ShouldBe(1);
        var path = Path.Combine(_root, "output", "runs", runId.ToString("N"), result.Outputs!.Single().Name);
        (await File.ReadAllTextAsync(path, _ct)).ShouldBe("age\r\n16\r\n");
    }

    [TestMethod]
    public async Task Execute_When_ReadBatchSizeIsConfigured_Then_WritesNumberedCommittedCsvParts()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "batch.csv"), "id\n1\n2\n3\n4\n5\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "batch.csv", [new("id", ColumnTypeRecord.Int64)]),
                BatchSize: 2),
            new WriteRecord("write", new CsvProviderRecord("destination", "parts.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);
        var runDirectory = Path.Combine(_root, "output", "runs", runId.ToString("N"));

        result.RowsRead.ShouldBe(5);
        result.RowsWritten.ShouldBe(5);
        result.Outputs!.Select(output => output.Name).ShouldBe(["parts_1.csv", "parts_2.csv", "parts_3.csv"]);
        (await File.ReadAllTextAsync(Path.Combine(runDirectory, "parts_1.csv"), _ct)).ShouldBe("id\r\n1\r\n2\r\n");
        (await File.ReadAllTextAsync(Path.Combine(runDirectory, "parts_2.csv"), _ct)).ShouldBe("id\r\n3\r\n4\r\n");
        (await File.ReadAllTextAsync(Path.Combine(runDirectory, "parts_3.csv"), _ct)).ShouldBe("id\r\n5\r\n");
    }

    [TestMethod]
    public async Task Execute_When_ReadBatchBoundariesCrossAggregate_Then_CarriesRunningTotalsForward()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "sales.csv"), "region,amount\nwest,3\nwest,4\neast,2\nwest,5\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "sales.csv", [
                new("region", ColumnTypeRecord.String), new("amount", ColumnTypeRecord.Int64)
            ]), BatchSize: 2),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Sum", "amount", new("total", ColumnTypeRecord.Int64))
            ], Mode: "running"),
            new WriteRecord("write", new CsvProviderRecord("destination", "totals.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);
        var parts = new List<string>();
        foreach (var output in result.Outputs!)
            parts.Add(await File.ReadAllTextAsync(Path.Combine(_root, "output", "runs", runId.ToString("N"), output.Name), _ct));

        result.Outputs.Select(output => output.Name).ShouldBe(["totals.csv"]);
        parts.ShouldBe(["region,total\r\nwest,12\r\neast,2\r\n"]);
    }

    [TestMethod]
    public async Task Execute_When_WholeRunAggregateHasReadBatches_Then_WritesOnlyFinalSnapshot()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "whole.csv"), "region,amount\nwest,3\nwest,4\neast,2\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "whole.csv", [
                new("region", ColumnTypeRecord.String), new("amount", ColumnTypeRecord.Int64)
            ]), BatchSize: 2),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Sum", "amount", new("total", ColumnTypeRecord.Int64))
            ]),
            new WriteRecord("write", new CsvProviderRecord("destination", "whole-totals.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);

        var output = result.Outputs!.ShouldHaveSingleItem();
        (await File.ReadAllTextAsync(Path.Combine(_root, "output", "runs", runId.ToString("N"), output.Name), _ct))
            .ShouldBe("region,total\r\nwest,7\r\neast,2\r\n");
    }

    [TestMethod]
    public async Task Execute_When_FilterDropsBatchTail_Then_CommitsBeforeNextInputFails()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "boundary-error.csv"), "id\n1\n2\ninvalid\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "boundary-error.csv", [new("id", ColumnTypeRecord.Int64)]),
                BatchSize: 2),
            new FilterRecord("filter", new ComparisonRecord("id", "less", "2")),
            new WriteRecord("write", new CsvProviderRecord("destination", "boundary.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct));

        var part = Path.Combine(_root, "output", "runs", runId.ToString("N"), "boundary_1.csv");
        (await File.ReadAllTextAsync(part, _ct)).ShouldBe("id\r\n1\r\n");
    }

    [TestMethod]
    public async Task Execute_When_AggregateBatchCompletes_Then_CommitsBeforeLaterReadFails()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "aggregate-error.csv"), "region,amount\nwest,3\nwest,4\neast,invalid\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "aggregate-error.csv", [
                new("region", ColumnTypeRecord.String), new("amount", ColumnTypeRecord.Int64)
            ]), BatchSize: 2),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Sum", "amount", new("total", ColumnTypeRecord.Int64))
            ], Mode: "running"),
            new WriteRecord("write", new CsvProviderRecord("destination", "aggregate.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct));

        var output = Path.Combine(_root, "output", "runs", runId.ToString("N"), "aggregate.csv");
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("region,total\r\nwest,7\r\n");
    }

    [TestMethod]
    public async Task Execute_When_ReadBatchPassesThroughFilter_Then_PreservesBoundaryWithoutEmptyParts()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "batch-filter.csv"), "id,keep\n1,true\n2,false\n3,true\n4,false\n5,true\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "batch-filter.csv", [
                new("id", ColumnTypeRecord.Int64), new("keep", ColumnTypeRecord.Boolean)
            ]), BatchSize: 2),
            new FilterRecord("filter", new ComparisonRecord("keep", "equal", "true")),
            new WriteRecord("write", new CsvProviderRecord("destination", "filtered-parts.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);

        result.Outputs!.Select(output => output.Name).ShouldBe(["filtered-parts_1.csv", "filtered-parts_2.csv", "filtered-parts_3.csv"]);
        var contents = new List<string>();
        foreach (var output in result.Outputs!)
            contents.Add(await File.ReadAllTextAsync(Path.Combine(_root, "output", "runs", runId.ToString("N"), output.Name), _ct));
        contents.ShouldBe(["id,keep\r\n1,True\r\n", "id,keep\r\n3,True\r\n", "id,keep\r\n5,True\r\n"]);
    }

    [TestMethod]
    public async Task Execute_When_ReadBatchSizeIsOne_Then_FlushesEachRecordAsInheritedPart()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "interval.csv"), "id\n1\n2\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "interval.csv", [new("id", ColumnTypeRecord.Int64)]),
                BatchSize: 1),
            new WriteRecord("write", new CsvProviderRecord("destination", "interval-parts.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await _sut.Execute(runId, definition, _ => Task.FromResult(false), _ct);

        result.Outputs!.Select(output => output.Name).ShouldBe(["interval-parts_1.csv", "interval-parts_2.csv"]);
    }

    [TestMethod]
    public async Task DiscoverExcel_When_HeaderAndRowsExist_Then_InfersColumnTypes()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n25,Bia\n", _ct);
        var export = Definition() with { Steps = [.. Definition().Steps[..^1], new ExcelOutputRecord("excel", "sample.xlsx", "Data")] };
        await _sut.Execute(export, _ => Task.FromResult(false), _ct);
        File.Copy(Path.Combine(_root, "output/sample.xlsx"), Path.Combine(_root, "input/sample.xlsx"));

        var schema = await _sut.DiscoverExcel("sample.xlsx", "Data", true, _ct);

        schema.Select(column => (column.Name, column.Type)).ShouldBe([
            ("age", ColumnTypeRecord.Int64), ("full_name", ColumnTypeRecord.String)
        ]);
    }

    [TestMethod]
    public async Task Execute_When_CsvOutputSelected_Then_WritesFilteredRowsWithEscaping()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,\"Lee, Jo\"\n17,Sam\n", _ct);
        var definition = Definition() with { Steps = [.. Definition().Steps[..^1], new CsvOutputRecord("out", "adults.csv")] };

        var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(1);
        var content = await File.ReadAllTextAsync(Path.Combine(_root, "output/adults.csv"), _ct);
        content.Replace("\r\n", "\n").ShouldBe("age,full_name\n32,\"Lee, Jo\"\n");
    }

    [TestMethod]
    [DataRow(".xls")]
    [DataRow(".xlsx")]
    public async Task Execute_When_ExcelOutputAndInputUseNamedSheet_Then_RoundTripsRows(string extension)
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n17,Sam\n", _ct);
        var export = Definition() with { Steps = [.. Definition().Steps[..^1], new ExcelOutputRecord("excel", "adults" + extension, "Results")] };
        var result = await _sut.Execute(export, _ => Task.FromResult(false), _ct);
        result.RowsWritten.ShouldBe(1);
        var exported = Path.Combine(_root, "output", "adults" + extension);
        await using (var book = await Excel.OpenAsync(exported, ct: _ct))
        {
            book.TryGetSheet("Results", out var sheet).ShouldBeTrue();
            using var reader = new SheetDataReader(sheet);
            reader.GetName(0).ShouldBe("age");
            reader.Read().ShouldBeTrue();
            System.Convert.ToDouble(reader.GetValue(0)).ShouldBe(32d);
        }
        File.Copy(exported, Path.Combine(_root, "input", "adults" + extension));
        var import = new DefinitionRecord(1, [
            new ExcelInputRecord("input", "adults" + extension, [new("age", ColumnTypeRecord.Int64), new("full_name", ColumnTypeRecord.String)], "Results"),
            new CsvOutputRecord("output", "roundtrip" + extension + ".csv")
        ]);
        var imported = await _sut.Execute(import, _ => Task.FromResult(false), _ct);
        imported.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output", "roundtrip" + extension + ".csv"), _ct)).Replace("\r\n", "\n").ShouldBe("age,full_name\n32,Ana\n");
    }

    [TestMethod]
    public async Task Execute_When_ParquetInputSelected_Then_ReadsTypedRows()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n17,Sam\n", _ct);
        await _sut.Execute(Definition(), _ => Task.FromResult(false), _ct);
        File.Copy(Path.Combine(_root, "output/adults.parquet"), Path.Combine(_root, "input/adults.parquet"));
        var import = new DefinitionRecord(1, [
            new ParquetInputRecord("input", "adults.parquet", [new("age", ColumnTypeRecord.Int64), new("full_name", ColumnTypeRecord.String)]),
            new CsvOutputRecord("output", "from-parquet.csv")
        ]);
        var result = await _sut.Execute(import, _ => Task.FromResult(false), _ct);
        result.RowsRead.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/from-parquet.csv"), _ct)).Replace("\r\n", "\n").ShouldBe("age,full_name\n32,Ana\n");
    }

    [TestMethod]
    public async Task Execute_When_ExcelSheetIsMissing_Then_DoesNotPublishOutput()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n", _ct);
        var export = Definition() with { Steps = [.. Definition().Steps[..^1], new ExcelOutputRecord("excel", "source.xlsx", "Actual")] };
        await _sut.Execute(export, _ => Task.FromResult(false), _ct);
        File.Copy(Path.Combine(_root, "output/source.xlsx"), Path.Combine(_root, "input/source.xlsx"));
        var import = new DefinitionRecord(1, [
            new ExcelInputRecord("input", "source.xlsx", [new("age", ColumnTypeRecord.Int64), new("full_name", ColumnTypeRecord.String)], "Missing"),
            new CsvOutputRecord("output", "should-not-exist.csv")
        ]);
        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(import, _ => Task.FromResult(false), _ct));
        error.BlockId.ShouldBe("input");
        File.Exists(Path.Combine(_root, "output/should-not-exist.csv")).ShouldBeFalse();
        Directory.GetFiles(Path.Combine(_root, "output"), "*.tmp").ShouldBeEmpty();
    }

    [TestMethod]
    [DataRow(".xls")]
    [DataRow(".xlsx")]
    public async Task Execute_When_ExcelHasNoHeader_Then_FirstRowIsPreserved(string extension)
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n25,Bia\n", _ct);
        var export = Definition() with { Steps = [.. Definition().Steps[..^1], new ExcelOutputRecord("excel", "noheader" + extension, "Data", HasHeader: false)] };
        await _sut.Execute(export, _ => Task.FromResult(false), _ct);
        File.Copy(Path.Combine(_root, "output", "noheader" + extension), Path.Combine(_root, "input", "noheader" + extension));
        var import = new DefinitionRecord(1, [
            new ExcelInputRecord("input", "noheader" + extension, [new("age", ColumnTypeRecord.Int64), new("full_name", ColumnTypeRecord.String)], "Data", HasHeader: false),
            new CsvOutputRecord("output", "noheader.csv")
        ]);

        var result = await _sut.Execute(import, _ => Task.FromResult(false), _ct);

        result.RowsRead.ShouldBe(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/noheader.csv"), _ct)).Replace("\r\n", "\n").ShouldBe("age,full_name\n32,Ana\n25,Bia\n");
    }

    [TestMethod]
    [DataRow("application/json", "{\"payload\":{\"items\":[{\"id\":7},{\"id\":8}]}}", "payload.items", "json")]
    [DataRow("application/xml", "<root><items><item><id>7</id></item><item><id>8</id></item></items></root>", "root/items", "xml")]
    public async Task Execute_When_ApiReturnsNestedJsonOrXml_Then_ExtractsRows(string contentType, string payload, string dataPath, string format)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        var server = Task.Run(async () =>
        {
            for (var requestNumber = 0; requestNumber < 2; requestNumber++)
            {
                using var client = await listener.AcceptTcpClientAsync(_ct);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                string? line;
                do { line = await reader.ReadLineAsync(_ct); } while (!string.IsNullOrEmpty(line));
                var bytes = Encoding.UTF8.GetBytes(payload);
                var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {contentType}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, _ct);
                await stream.WriteAsync(bytes, _ct);
            }
        }, _ct);
        try
        {
            var api = new HttpInputStep("api", $"http://127.0.0.1:{port}/items", [], dataPath, Format: format);
            var discovery = await _sut.DiscoverApi(api, _ct);
            discovery.Schema.Select(column => column.Name).ShouldBe(["id"]);
            discovery.DataPaths.ShouldContain(format == "json" ? "payload.items" : "items");
            var schema = discovery.Schema;
            var definition = new DefinitionRecord(1, [
                new ApiInputRecord("api", $"http://127.0.0.1:{port}/items", schema, dataPath, Format: format),
                new CsvOutputRecord("out", "api.csv")
            ]);

            var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

            result.RowsRead.ShouldBe(2);
            result.RowsWritten.ShouldBe(2);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output/api.csv"), _ct)).Replace("\r\n", "\n").ShouldBe("id\n7\n8\n");
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task Execute_When_ApiUsesLinkHeaderPagination_Then_FollowsRelativeNextLink()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        var server = Task.Run(async () =>
        {
            for (var page = 1; page <= 2; page++)
            {
                using var client = await listener.AcceptTcpClientAsync(_ct);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(_ct);
                string? line;
                do { line = await reader.ReadLineAsync(_ct); } while (!string.IsNullOrEmpty(line));
                requestLine!.ShouldContain(page == 1 ? "GET /items " : "GET /items?page=2 ");
                var body = page == 1 ? "{\"items\":[{\"id\":1}]}" : "{\"items\":[{\"id\":2}]}";
                var bytes = Encoding.UTF8.GetBytes(body);
                var link = page == 1 ? $"Link: </items?page=2>; rel=\"next\"\r\n" : "";
                var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n{link}Connection: close\r\n\r\n");
                await stream.WriteAsync(headers, _ct);
                await stream.WriteAsync(bytes, _ct);
            }
        }, _ct);
        try
        {
            var definition = new DefinitionRecord(1, [
                new ApiInputRecord("api", $"http://127.0.0.1:{port}/items", [new("id", ColumnTypeRecord.Int64)], "items", UseLinkHeader: true),
                new CsvOutputRecord("out", "pages.csv")
            ]);

            var result = await _sut.Execute(definition, _ => Task.FromResult(false), _ct);

            result.RowsRead.ShouldBe(2);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output/pages.csv"), _ct)).Replace("\r\n", "\n").ShouldBe("id\n1\n2\n");
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task Execute_When_ApiContainsNestedArraysAndObjects_Then_FlattensRowsAndDiscoversFieldPaths()
    {
        const string payload = "{\"data\":{\"rows\":[[{\"customer\":{\"id\":7}},{\"customer\":{\"id\":8}}]]}}";
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _apiOptions.AllowedHosts = "127.0.0.1";
        var server = Task.Run(async () =>
        {
            for (var requestNumber = 0; requestNumber < 2; requestNumber++)
            {
                using var client = await listener.AcceptTcpClientAsync(_ct);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                string? line;
                do { line = await reader.ReadLineAsync(_ct); } while (!string.IsNullOrEmpty(line));
                var bytes = Encoding.UTF8.GetBytes(payload);
                var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, _ct);
                await stream.WriteAsync(bytes, _ct);
            }
        }, _ct);
        try
        {
            var url = $"http://127.0.0.1:{port}/items";
            var api = new HttpInputStep("api", url, [], "data.rows");
            var discovery = await _sut.DiscoverApi(api, _ct);
            discovery.Schema.Select(column => column.Name).ShouldBe(["customer.id"]);
            discovery.DataPaths.ShouldContain("data.rows");

            var result = await _sut.Execute(new DefinitionRecord(1, [
                new ApiInputRecord("api", url, discovery.Schema, "data.rows"),
                new CsvOutputRecord("out", "nested.csv")
            ]), _ => Task.FromResult(false), _ct);

            result.RowsRead.ShouldBe(2);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output/nested.csv"), _ct))
                .Replace("\r\n", "\n").ShouldBe("customer.id\n7\n8\n");
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task Execute_When_RowCannotBeConverted_Then_PublishesNothingAndDeletesTemporaryFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\nsecret-invalid-value,Ana\n", _ct);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(Definition(), _ => Task.FromResult(false), _ct));

        error.BlockId.ShouldBe("map");
        error.Message.ShouldNotContain("secret-invalid-value");
        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Execute_When_OutputExists_Then_DoesNotOverwrite()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n", _ct);
        var output = Path.Combine(_root, "output/adults.parquet");
        await File.WriteAllTextAsync(output, "keep me", _ct);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.Execute(Definition(), _ => Task.FromResult(false), _ct));

        error.Message.ShouldBe("Output already exists; choose a different filename.");
        error.BlockId.ShouldBe("out");
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("keep me");
    }

    [TestMethod]
    public async Task Execute_When_ConcurrentRunsShareOutput_Then_OnlyOnePublishes()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n", _ct);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        async Task<bool> WaitForBoth(CancellationToken ct)
        {
            if (Interlocked.Increment(ref count) == 2) ready.TrySetResult();
            await ready.Task.WaitAsync(ct);
            return false;
        }
        async Task<bool> Run()
        {
            try { await _sut.Execute(Definition(), WaitForBoth, timeout.Token); return true; }
            catch (PipelineDataException) { return false; }
        }

        var results = await Task.WhenAll(Run(), Run()).WaitAsync(timeout.Token);

        results.Count(success => success).ShouldBe(1);
        Directory.GetFiles(Path.Combine(_root, "output")).Length.ShouldBe(1);
        await using var parquet = await ParquetReader.CreateAsync(Path.Combine(_root, "output/adults.parquet"), cancellationToken: _ct);
        using var group = parquet.OpenRowGroupReader(0);
        group.RowCount.ShouldBe(1);
    }

    [TestMethod]
    public async Task Execute_When_Cancelled_Then_PublishesNothing()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,Ana\n", _ct);

        await Should.ThrowAsync<OperationCanceledException>(() => _sut.Execute(Definition(), _ => Task.FromResult(true), _ct));

        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Execute_WhenRunIsInterruptedDuringUnbatchedRead_ThenPublishesNothing()
    {
        var rows = string.Join('\n', Enumerable.Range(1, 1500).Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), $"id\n{rows}\n", _ct);
        var definition = new DefinitionRecord(2, [
            new ReadRecord("read", new CsvProviderRecord("source", "data.csv", [new("id", ColumnTypeRecord.Int64)]),
                new EndOfInputReadCriteriaRecord()),
            new WriteRecord("write", new CsvProviderRecord("output", "interrupted.csv", []))
        ]);
        var checks = 0;

        await Should.ThrowAsync<OperationCanceledException>(() => _sut.Execute(Guid.NewGuid(), definition,
            _ => Task.FromResult(Interlocked.Increment(ref checks) > 0), _ => Task.FromResult(false), null, _ct));

        checks.ShouldBe(1);
        Directory.GetFiles(Path.Combine(_root, "output")).ShouldBeEmpty();
    }

    [TestMethod]
    public async Task Discover_When_SampleHasNullableAndQuotedFields_Then_InfersConservativeSchema()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "input/data.csv"), "age,name\n32,\"Lee, Jo\"\n,Ana\n", _ct);

        var schema = await _sut.Discover("data.csv", ",", true, _ct);

        schema[0].Type.ShouldBe(ColumnTypeRecord.Int64);
        schema[0].Nullable.ShouldBeTrue();
        schema[1].Type.ShouldBe(ColumnTypeRecord.String);
    }

    [TestMethod]
    public async Task Discover_When_PathEscapesRoot_Then_RejectsAccess() =>
        await Should.ThrowAsync<PipelineDataException>(() => _sut.Discover("../outside.csv", ",", true, _ct));

    private static async Task<(string Method, Dictionary<string, string> Headers, byte[] Body)> ReadHttpRequest(NetworkStream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var next = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(next.AsMemory(), ct) == 0) throw new IOException("HTTP request ended before its headers.");
            buffer.WriteByte(next[0]);
            if (buffer.Length < 4) continue;
            var bytes = buffer.GetBuffer();
            var last = (int)buffer.Length - 4;
            if (bytes[last] == 13 && bytes[last + 1] == 10 && bytes[last + 2] == 13 && bytes[last + 3] == 10) break;
        }

        var lines = Encoding.ASCII.GetString(buffer.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var requestLine = lines[0].Split(' ');
        var headers = lines.Skip(1).Select(line => line.Split(':', 2))
            .ToDictionary(parts => parts[0], parts => parts[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var body = new byte[int.Parse(headers.GetValueOrDefault("Content-Length", "0"), CultureInfo.InvariantCulture)];
        await stream.ReadExactlyAsync(body.AsMemory(), ct);
        return (requestLine[0], headers, body);
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "PipelineBuilder";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
