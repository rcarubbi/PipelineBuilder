using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Runs;

[TestClass]
public sealed class StartRunCommandTests
{
    private readonly Mock<IDesignerQueries> _queries = new();
    private readonly Mock<IPipelineRepository> _repository = new();
    private StartRunCommand _sut = null!;
    private SavedPipelineRecord _pipeline = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;
    public StartRunCommandTests() => CreateSut();

    private void CreateSut()
    {
        _queries.Reset(); _repository.Reset();
        _pipeline = new(Guid.NewGuid(), 2, new("Example", new(1, [TestSteps.CsvIn("csv", "${INPUT}", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "${OUTPUT}")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() { ["INPUT"] = "test.csv", ["OUTPUT"] = "test.parquet" } }));
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);
        _repository.Setup(r => r.Enqueue(_pipeline.Id, 2, It.IsAny<RunSnapshotRecord>(), _ct)).ReturnsAsync(new RunRecord(Guid.NewGuid(), _pipeline.Id, 2, "test", "Queued", DateTimeOffset.UtcNow, null, null, 0, 0, null, null));
        _sut = new(_queries.Object, new RunAdmission(_repository.Object));
    }

    [TestMethod]
    public async Task Handle_When_EnvironmentSelected_Then_QueuesResolvedSnapshotWithoutChangingDefinition()
    {
        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(s => s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "test.csv" && s.Definition.Steps[1].Provider<ParquetProviderRecord>().Path == "test.parquet"), _ct), Times.Once);
        _pipeline.Document.Definition.Steps[0].Provider<CsvProviderRecord>().Path.ShouldBe("${INPUT}");
    }

    [TestMethod]
    public async Task Handle_When_DevelopmentEnvironmentContainsEmptyUnusedVariable_Then_QueuesRun()
    {
        _pipeline = _pipeline with
        {
            Document = _pipeline.Document with
            {
                Definition = new DefinitionRecord(1, [
                    TestSteps.CsvIn("csv", "trades.csv", [new("account", ColumnTypeRecord.Int64)]),
                    TestSteps.ParquetOut("out", "result.parquet")
                ]),
                Environments = new() { ["development"] = new() { ["name"] = "" } }
            }
        };
        _queries.Setup(queries => queries.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "development"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(repository => repository.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(snapshot =>
            snapshot.Environment == "development" && snapshot.Variables["name"] == ""), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_TriggeredByIsProvided_Then_StoresActorOnQueuedSnapshot()
    {
        const string actor = "operator@example.test";

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test", actor), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2,
            It.Is<RunSnapshotRecord>(snapshot => snapshot.TriggeredBy == actor), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_VariableMissing_Then_DoesNotQueueRun()
    {
        _pipeline.Document.Environments["test"].Remove("INPUT");

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeTrue();
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_When_RevisionIsStale_Then_RejectsRun()
    {
        var result = await _sut.Handle(new(_pipeline.Id, 1, "test"), _ct);

        result.FirstError.Type.ShouldBe(ErrorOr.ErrorType.Conflict);
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_When_PathUsesExpressions_Then_ResolvesEnvironmentVariableAndUtcInSnapshot()
    {
        var input = new TextEnvironmentRecord("env", new TextLiteralRecord("env-name", "INPUT"));
        var output = new TextConcatRecord("concat", new TextVariableRecord("ref", "prefix"),
            new TextUtcRecord("clock", new TextLiteralRecord("format", "yyyyMMdd")));
        var definition = new DefinitionRecord(1,
            [TestSteps.CsvIn("csv", "expression", [new("age", ColumnTypeRecord.Int64)], PathExpression: input),
             TestSteps.ParquetOut("out", "expression", output)],
            [new VariableRecord("prefix", new TextLiteralRecord("literal", "export-"))]);
        _pipeline = _pipeline with { Document = _pipeline.Document with { Definition = definition } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(s =>
            s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "test.csv" &&
            s.Definition.Steps[1].Provider<ParquetProviderRecord>().Path.StartsWith("export-") &&
            s.Definition.Steps[1].Provider<ParquetProviderRecord>().Path.Length == 15 &&
            s.Definition.Steps[1].Provider<ParquetProviderRecord>().PathExpression == null), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_JoinPathUsesEnvironmentExpression_Then_ResolvesReferencePathInSnapshot()
    {
        var definition = new DefinitionRecord(1, [
            TestSteps.CsvIn("csv", "${INPUT}", [new("account", ColumnTypeRecord.Int64)]),
            TestSteps.Join("join", "expression", "csv", [new("account_id", ColumnTypeRecord.Int64), new("region", ColumnTypeRecord.String)],
                [new("account", "account_id")], [new("region", new("region", ColumnTypeRecord.String, true))],
                 PathExpression: new TextEnvironmentRecord("join-path", new TextLiteralRecord("reference-name", "REFERENCE"))),
            TestSteps.CsvOut("out", "${OUTPUT}")
        ]);
        _pipeline = _pipeline with
        {
            Document = _pipeline.Document with
            {
                Definition = definition,
                Environments = new() { ["test"] = new() { ["INPUT"] = "trades.csv", ["REFERENCE"] = "accounts.csv", ["OUTPUT"] = "joined.csv" } }
            }
        };
        _queries.Setup(queries => queries.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(repository => repository.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(snapshot =>
            snapshot.Definition.Steps[1].Provider<CsvProviderRecord>().Path == "accounts.csv" &&
            snapshot.Definition.Steps[1].Provider<CsvProviderRecord>().PathExpression == null), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_ApiTextPropertiesUseVariableScopes_Then_ResolvesAllAndKeepsSecretReference()
    {
        var definition = new DefinitionRecord(1, [
            TestSteps.ApiIn("api", "https://${env.HOST}/v1", [new("${var.COLUMN}", ColumnTypeRecord.String, true,
                TypeVariable: "${env.COLUMN_TYPE}", NullableVariable: "${env.COLUMN_NULLABLE}")],
                DataPath: "${var.DATA_PATH}", Method: "${var.API_METHOD}", Authentication: "bearer", Token: "${secret.API_TOKEN}",
                Headers: new() { ["X-Tenant"] = "${env.TENANT}" }, UseLinkHeaderVariable: "${env.LINK_HEADER}"),
            new MapRecord("map", [new MappingRecord("id", new ColumnRecord("amount", ColumnTypeRecord.Decimal,
                PrecisionVariable: "${env.PRECISION}", ScaleVariable: "${env.SCALE}"))]),
            new FilterRecord("filter", new LogicalRecord("and", [
                new ComparisonRecord("amount", "equal", "7", OperatorVariable: "${env.OPERATOR}"),
                new NullRecord("amount", true, "${env.IS_NULL}")
            ])),
            TestSteps.CsvOut("out", "result.csv", "${env.DELIMITER}", HasHeaderVariable: "${env.HAS_HEADER}")
        ], [new VariableRecord("COLUMN", new TextLiteralRecord("column", "id")),
            new VariableRecord("DATA_PATH", new TextLiteralRecord("path", "payload.items")),
            new VariableRecord("API_METHOD", new TextLiteralRecord("method", "POST"))]);
        _pipeline = _pipeline with
        {
            Document = _pipeline.Document with
            {
                Definition = definition,
                Environments = new() { ["test"] = new() { ["HOST"] = "api.example.com", ["TENANT"] = "tenant-1", ["DELIMITER"] = ";", ["LINK_HEADER"] = "true", ["HAS_HEADER"] = "false", ["COLUMN_TYPE"] = "int64", ["COLUMN_NULLABLE"] = "false", ["OPERATOR"] = "greater", ["IS_NULL"] = "false", ["PRECISION"] = "12", ["SCALE"] = "3" } }
            }
        };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(snapshot =>
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Url == "https://api.example.com/v1" &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Method == "POST" &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Schema[0].Name == "id" &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Schema[0].Type == ColumnTypeRecord.Int64 &&
            !snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Schema[0].Nullable &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().DataPath == "payload.items" &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Token == "${secret.API_TOKEN}" &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().Headers!["X-Tenant"] == "tenant-1" &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().UseLinkHeader &&
            snapshot.Definition.Steps[0].Provider<ApiProviderRecord>().UseLinkHeaderVariable == null &&
            ((MapRecord)snapshot.Definition.Steps[1]).Mappings[0].Target.Precision == 12 &&
            ((MapRecord)snapshot.Definition.Steps[1]).Mappings[0].Target.Scale == 3 &&
            ((MapRecord)snapshot.Definition.Steps[1]).Mappings[0].Target.PrecisionVariable == null &&
            ((ComparisonRecord)((LogicalRecord)((FilterRecord)snapshot.Definition.Steps[2]).Criteria).Children[0]).Operator == "greater" &&
            ((ComparisonRecord)((LogicalRecord)((FilterRecord)snapshot.Definition.Steps[2]).Criteria).Children[0]).OperatorVariable == null &&
            !((NullRecord)((LogicalRecord)((FilterRecord)snapshot.Definition.Steps[2]).Criteria).Children[1]).IsNull &&
            snapshot.Definition.Steps[3].Provider<CsvProviderRecord>().Delimiter == ";" &&
            !snapshot.Definition.Steps[3].Provider<CsvProviderRecord>().HasHeader &&
            snapshot.Definition.Steps[3].Provider<CsvProviderRecord>().HasHeaderVariable == null), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_PostgresPropertiesUseVariables_Then_ResolvesConnectionAndQuery()
    {
        var definition = new DefinitionRecord(1, [
            TestSteps.PostgresIn("postgres", "${env.PG_HOST}", "${env.PG_PORT}", "${var.DB_NAME}", "${env.PG_USER}",
                "${secret.PG_PASSWORD}", "${env.PG_SSL_MODE}", "SELECT id FROM ${var.TABLE}", [new("id", ColumnTypeRecord.Int64)]),
            TestSteps.CsvOut("out", "result.csv")
        ], [new VariableRecord("DB_NAME", new TextLiteralRecord("database", "customers")),
            new VariableRecord("TABLE", new TextLiteralRecord("table", "public.customers"))]);
        _pipeline = _pipeline with { Document = _pipeline.Document with {
            Definition = definition,
            Environments = new() { ["test"] = new() { ["PG_HOST"] = "db.example", ["PG_PORT"] = "5432", ["PG_USER"] = "reader", ["PG_SSL_MODE"] = "Require" } }
        } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(snapshot =>
            snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().Host == "db.example" && snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().Port == "5432" &&
            snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().Database == "customers" && snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().Username == "reader" &&
            snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().Password == "${secret.PG_PASSWORD}" && snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().SslMode == "Require" &&
            snapshot.Definition.Steps[0].Provider<PostgresProviderRecord>().Query == "SELECT id FROM public.customers"), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_RabbitPropertiesUseEnvironmentVariables_ThenResolvesBrokerButKeepsSecretReference()
    {
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new RabbitMqProviderRecord("rabbit", "${env.RABBIT_HOST}", "${env.RABBIT_PORT}",
                "${env.RABBIT_USER}", "${secret.RABBIT_PASSWORD}", "${env.RABBIT_VHOST}", "${env.RABBIT_QUEUE}",
                "", "", [new("id", ColumnTypeRecord.Int64)], IdleTimeoutMilliseconds: 700,
                AcknowledgmentMode: "OnReceipt"), Criteria: new ManualStopReadCriteriaRecord(), BatchSize: 1),
            new WriteRecord("write", new CsvProviderRecord("output", "output.csv", []))
        ]);
        _pipeline = _pipeline with { Document = _pipeline.Document with {
            Definition = definition,
            Environments = new() { ["test"] = new() {
                ["RABBIT_HOST"] = "broker.example", ["RABBIT_PORT"] = "5671", ["RABBIT_USER"] = "pipeline",
                ["RABBIT_VHOST"] = "/", ["RABBIT_QUEUE"] = "orders"
            } }
        } };
        _queries.Setup(query => query.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse(string.Join("; ", result.Errors.Select(error => error.Description)));
        _repository.Verify(repository => repository.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(snapshot =>
            ((RabbitMqProviderRecord)((ReadRecord)snapshot.Definition.Steps[0]).Provider).Host == "broker.example" &&
            ((RabbitMqProviderRecord)((ReadRecord)snapshot.Definition.Steps[0]).Provider).Port == "5671" &&
            ((RabbitMqProviderRecord)((ReadRecord)snapshot.Definition.Steps[0]).Provider).Password == "${secret.RABBIT_PASSWORD}" &&
            ((ReadRecord)snapshot.Definition.Steps[0]).Criteria is ManualStopReadCriteriaRecord), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_BooleanPropertyVariableIsNotBoolean_Then_RejectsRun()
    {
        var definition = new DefinitionRecord(1, [
            TestSteps.CsvIn("csv", "input.csv", [new("id", ColumnTypeRecord.Int64)]),
            TestSteps.CsvOut("out", "output.csv", HasHeaderVariable: "${env.HAS_HEADER}")
        ]);
        _pipeline = _pipeline with
        {
            Document = _pipeline.Document with
            {
                Definition = definition,
                Environments = new() { ["test"] = new() { ["HAS_HEADER"] = "sometimes" } }
            }
        };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeTrue();
        result.FirstError.Description.ShouldContain("true");
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_When_ColumnTypeVariableResolvesToUndefinedNumericEnum_Then_RejectsRun()
    {
        var definition = new DefinitionRecord(1, [
            TestSteps.CsvIn("csv", "input.csv", [new("id", ColumnTypeRecord.String, TypeVariable: "${env.COLUMN_TYPE}")]),
            TestSteps.CsvOut("out", "output.csv")
        ]);
        _pipeline = _pipeline with
        {
            Document = _pipeline.Document with
            {
                Definition = definition,
                Environments = new() { ["test"] = new() { ["COLUMN_TYPE"] = "999" } }
            }
        };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeTrue();
        result.FirstError.Description.ShouldContain("supported type");
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_When_ComparisonOperatorVariableIsUnsupported_Then_RejectsRun()
    {
        var definition = new DefinitionRecord(1, [
            TestSteps.CsvIn("csv", "input.csv", [new("id", ColumnTypeRecord.Int64)]),
            new FilterRecord("filter", new ComparisonRecord("id", "equal", "1", OperatorVariable: "${env.OPERATOR}")),
            TestSteps.CsvOut("out", "output.csv")
        ]);
        _pipeline = _pipeline with
        {
            Document = _pipeline.Document with
            {
                Definition = definition,
                Environments = new() { ["test"] = new() { ["OPERATOR"] = "999" } }
            }
        };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeTrue();
        result.FirstError.Description.ShouldContain("supported operator");
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_When_CurrentEnvironmentIsReferenced_Then_UsesSelectedNameForPathsAndExpressions()
    {
        _pipeline.Document.Environments["test"]["CURRENT_ENVIRONMENT"] = "other";
        var definition = new DefinitionRecord(1,
            [TestSteps.CsvIn("csv", "${CURRENT_ENVIRONMENT}.csv", [new("age", ColumnTypeRecord.Int64)]),
             TestSteps.ParquetOut("out", "expression", new TextConcatRecord("concat",
                 new TextEnvironmentRecord("env", new TextLiteralRecord("environment-name", "CURRENT_ENVIRONMENT")), new TextLiteralRecord("suffix", ".parquet")))]);
        _pipeline = _pipeline with { Document = _pipeline.Document with { Definition = definition } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(s =>
            s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "test.csv" &&
            s.Definition.Steps[1].Provider<ParquetProviderRecord>().Path == "test.parquet"), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_ComparisonAndUtcFormatUseVariables_Then_ResolvesBeforeValidation()
    {
        var definition = new DefinitionRecord(1,
            [TestSteps.CsvIn("csv", "input.csv", [new("age", ColumnTypeRecord.Int64)]),
             new FilterRecord("filter", new ComparisonRecord("missing", "greater", "invalid",
                 new TextVariableRecord("column-ref", "column"), new TextVariableRecord("value-ref", "threshold"))),
             TestSteps.ParquetOut("out", "expression", new TextUtcRecord("utc", new TextVariableRecord("format-ref", "format")))],
            [new VariableRecord("column", new TextLiteralRecord("column-value", "age")),
             new VariableRecord("threshold", new TextLiteralRecord("threshold-value", "18")),
             new VariableRecord("format", new TextLiteralRecord("format-value", "'fixed.parquet'"))]);
        _pipeline = _pipeline with { Document = _pipeline.Document with { Definition = definition } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(s =>
            ((ComparisonRecord)((FilterRecord)s.Definition.Steps[1]).Criteria).Column == "age" &&
            ((ComparisonRecord)((FilterRecord)s.Definition.Steps[1]).Criteria).Value == "18" &&
            ((ComparisonRecord)((FilterRecord)s.Definition.Steps[1]).Criteria).ColumnExpression == null &&
            s.Definition.Steps[2].Provider<ParquetProviderRecord>().Path == "fixed.parquet"), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_OutputVariableCombinesEnvironmentAndUtc_Then_ResolvesSnapshot()
    {
        var output = new TextConcatRecord("outer",
            new TextConcatRecord("prefix", new TextLiteralRecord("name", "customers_"),
                 new TextEnvironmentRecord("env", new TextLiteralRecord("environment-name", "CURRENT_ENVIRONMENT"))),
            new TextConcatRecord("suffix", new TextLiteralRecord("separator", "_"),
                new TextConcatRecord("timestamp", new TextUtcRecord("utc", new TextLiteralRecord("format", "yyyyMMdd_HHmmss")),
                    new TextLiteralRecord("extension", ".parquet"))));
        var definition = new DefinitionRecord(1,
             [TestSteps.CsvIn("csv", "expression", [new("age", ColumnTypeRecord.Int64)], PathExpression:
                 new TextEnvironmentRecord("input", new TextLiteralRecord("environment-name", "name"))),
             TestSteps.ParquetOut("out", "expression", new TextVariableRecord("output-ref", "outputname"))],
            [new VariableRecord("outputname", output)]);
        _pipeline.Document.Environments["test"]["name"] = "customers.csv";
        _pipeline = _pipeline with { Document = _pipeline.Document with { Definition = definition } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(s =>
            s.Definition.Steps[0].Provider<CsvProviderRecord>().Path == "customers.csv" &&
            s.Definition.Steps[1].Provider<ParquetProviderRecord>().Path.StartsWith("customers_test_") &&
            s.Definition.Steps[1].Provider<ParquetProviderRecord>().Path.EndsWith(".parquet")), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_ExcelPathsUseEnvironment_Then_ResolvesInputAndOutput()
    {
        var definition = new DefinitionRecord(1,
            [TestSteps.ExcelIn("input", "${INPUT}", [new("age", ColumnTypeRecord.Int64)], "Source"),
              TestSteps.ExcelOut("out", "expression", "Results", PathExpression:
                  new TextEnvironmentRecord("env", new TextLiteralRecord("environment-name", "OUTPUT")))]);
        _pipeline = _pipeline with { Document = _pipeline.Document with { Definition = definition } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeFalse();
        _repository.Verify(r => r.Enqueue(_pipeline.Id, 2, It.Is<RunSnapshotRecord>(s =>
            s.Definition.Steps[0].Provider<ExcelProviderRecord>().Path == "test.csv" &&
            s.Definition.Steps[1].Provider<ExcelProviderRecord>().Path == "test.parquet" &&
            s.Definition.Steps[1].Provider<ExcelProviderRecord>().Sheet == "Results"), _ct), Times.Once);
    }

    [TestMethod]
    public async Task Handle_When_VariableIsCircular_Then_RejectsRun()
    {
        var definition = new DefinitionRecord(1,
            [TestSteps.CsvIn("csv", "expression", [new("age", ColumnTypeRecord.Int64)], PathExpression: new TextVariableRecord("ref", "loop")),
             TestSteps.ParquetOut("out", "out.parquet")],
            [new VariableRecord("loop", new TextVariableRecord("cycle", "loop"))]);
        _pipeline = _pipeline with { Document = _pipeline.Document with { Definition = definition } };
        _queries.Setup(q => q.GetPipeline(_pipeline.Id, _ct)).ReturnsAsync(_pipeline);

        var result = await _sut.Handle(new(_pipeline.Id, 2, "test"), _ct);

        result.IsError.ShouldBeTrue();
        result.FirstError.Code.ShouldBe("cycle");
        _repository.Verify(r => r.Enqueue(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<RunSnapshotRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
