using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Application.Validation;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.PluginSdk;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;

namespace PipelineBuilder.Application.Tests.Validation;

[TestClass]
public sealed class DefinitionValidatorTests
{
    private static readonly ColumnRecord[] Schema = [new("id", ColumnTypeRecord.Int64)];

    [TestMethod]
    public async Task ValidateAsync_When_V2ReadAndWriteUseSeparateProviders_Then_AcceptsDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new ParquetProviderRecord("destination", "output.parquet"))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeTrue();
        PipelineValidation.Analyze(definition.MapTo()).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task ValidateAsync_When_ProviderCapabilityDoesNotMatchAction_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new ApiProviderRecord("destination", "https://example.test", Schema))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeFalse();
    }

    [TestMethod]
    public async Task ValidateAsync_When_PostgresIsWriteDestination_Then_AcceptsItsSettings()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new PostgresProviderRecord("destination", "db.example", "5432", "sales", "writer",
                "${secret.PG_PASSWORD}", "Require", "", [], "Upsert", "Staging", "public", "customers", ["id"]))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeTrue();
        PipelineValidation.Analyze(definition.MapTo()).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task ValidateAsync_When_ApiIsWriteDestination_Then_AcceptsWriteVerbs()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new ApiProviderRecord("destination", "https://api.example.test/items", [], Method: "PATCH", BatchSize: 4))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeTrue();
        PipelineValidation.Analyze(definition.MapTo()).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_ApiWriteBatchSizeExceedsLimit_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new ApiProviderRecord("destination", "https://api.example.test/items", [], Method: "POST", BatchSize: 1025))
        ]);

        var analysis = PipelineValidation.Analyze(definition.MapTo());

        analysis.Issues.ShouldContain(issue => issue.BlockId == "destination" && issue.Message.Contains("batch size", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Analyze_When_PostgresUpsertKeyIsNotAnOutputColumn_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new PostgresProviderRecord("destination", "db.example", "5432", "sales", "writer",
                "", "Require", "", [], "Upsert", "Direct", "public", "customers", ["missing"]))
        ]);

        var analysis = PipelineValidation.Analyze(definition.MapTo());

        analysis.Issues.ShouldContain(issue => issue.BlockId == "destination" && issue.Message.Contains("conflict columns", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Create_When_PostgresTargetUsesEnvironmentVariables_Then_ResolvesTargetIdentifiers()
    {
        using var workspace = JsonDocument.Parse("{}");
        var pipeline = new SavedPipelineRecord(Guid.NewGuid(), 1, new DocumentRecord("PostgreSQL output", new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new PostgresProviderRecord("destination", "db.example", "5432", "sales", "writer",
                "${secret.PG_PASSWORD}", "Require", "", [], TargetSchema: "${env.PG_SCHEMA}", TargetTable: "${env.TABLE_NAME}"))
        ]), workspace.RootElement, new Dictionary<string, Dictionary<string, string>>
        {
            ["production"] = new() { ["PG_SCHEMA"] = "warehouse", ["TABLE_NAME"] = "customers" }
        }));

        var result = RunSnapshotFactory.Create(pipeline, "production", RunTriggers.Manual);

        result.IsError.ShouldBeFalse();
        var destination = result.Value.Definition.Steps[1].ShouldBeOfType<WriteRecord>().Provider.ShouldBeOfType<PostgresProviderRecord>();
        destination.TargetSchema.ShouldBe("warehouse");
        destination.TargetTable.ShouldBe("customers");
    }

    [TestMethod]
    public async Task ValidateAsync_When_JoinUsesUnsupportedProvider_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new JoinRecord("join", new RabbitMqProviderRecord("reference", "broker", "5672", "user", "", "/", "rows", "", "", Schema), Keys: [new("id", "id")], Columns: [new("name", new("joined_name", ColumnTypeRecord.String, true))]),
            new WriteRecord("write", new ParquetProviderRecord("destination", "output.parquet"))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeFalse();
    }

    [TestMethod]
    public async Task ValidateAsync_When_ActionAndProviderIdsAreDuplicated_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("same", new CsvProviderRecord("same", "input.csv", Schema)),
            new WriteRecord("write", new ParquetProviderRecord("destination", "output.parquet"))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeFalse();
    }

    [TestMethod]
    public void Create_When_V2ProviderUsesEnvironmentExpression_Then_ResolvesItIntoRunSnapshot()
    {
        using var workspace = JsonDocument.Parse("{}");
        var pipeline = new SavedPipelineRecord(Guid.NewGuid(), 1, new DocumentRecord("Input", new DefinitionRecord(1,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "expression", Schema, PathExpression: new TextEnvironmentRecord("input-path", "INPUT_FILE"))),
            new WriteRecord("write", new ParquetProviderRecord("destination", "result.parquet"))
        ]), workspace.RootElement, new Dictionary<string, Dictionary<string, string>> { ["dev"] = new() { ["INPUT_FILE"] = "customers.csv" } }));

        var result = RunSnapshotFactory.Create(pipeline, "dev", RunTriggers.Manual);

        result.IsError.ShouldBeFalse();
        var read = result.Value.Definition.Steps[0].ShouldBeOfType<ReadRecord>();
        var csv = read.Provider.ShouldBeOfType<CsvProviderRecord>();
        csv.Path.ShouldBe("customers.csv");
        csv.PathExpression.ShouldBeNull();
    }

    [TestMethod]
    public void Create_WhenStopTriggersExist_ThenSnapshotsOnlyTriggersForTheRunEnvironment()
    {
        using var workspace = JsonDocument.Parse("{}");
        var provider = new RabbitMqProviderRecord("stop-provider", "${env.RMQ_HOST}", "5672", "pipeline",
            "${secret.RMQ_PASSWORD}", "/", "", "control", "stop", []);
        var pipeline = new SavedPipelineRecord(Guid.NewGuid(), 3, new DocumentRecord("Continuous input",
            new DefinitionRecord(1, [
                new ReadRecord("read", new RabbitMqProviderRecord("source", "broker", "5672", "pipeline", "${secret.PASSWORD}",
                    "/", "orders", "", "", [new("id", ColumnTypeRecord.Int64)], AcknowledgmentMode: "OnReceipt"),
                    new ManualStopReadCriteriaRecord()),
                new WriteRecord("write", new ParquetProviderRecord("output", "out.parquet"))
            ]), workspace.RootElement,
            new() { ["production"] = new() { ["RMQ_HOST"] = "production-broker" }, ["development"] = new() { ["RMQ_HOST"] = "dev-broker" } },
            [new ReactiveStopTriggerRecord("production-stop", provider, ["production"]),
                new ReactiveStopTriggerRecord("development-stop", provider, ["development"])]));

        var result = RunSnapshotFactory.Create(pipeline, "production", RunTriggers.Manual);

        result.IsError.ShouldBeFalse();
        result.Value.IsContinuous.ShouldBe(true);
        var stopTriggers = result.Value.StopTriggers.ShouldNotBeNull();
        stopTriggers.Select(trigger => trigger.Id).ShouldBe(["production-stop"]);
        ((RabbitMqProviderRecord)stopTriggers[0].Provider).Host.ShouldBe("production-broker");
        result.Value.Variables["RMQ_HOST"].ShouldBe("production-broker");
    }

    [TestMethod]
    public void Create_WhenPluginStopConfigUsesEnvironmentSecretReference_ThenResolvesOnlyTheReferenceIntoTheRunSnapshot()
    {
        using var workspace = JsonDocument.Parse("{}");
        var plugin = new PluginProviderRecord("plugin-stop", "example.module", "control", 1,
            JsonDocument.Parse("{\"credential\":\"${env.PLUGIN_CREDENTIAL}\"}").RootElement.Clone(),
            [new("id", ColumnTypeRecord.String)]);
        var pipeline = new SavedPipelineRecord(Guid.NewGuid(), 1, new DocumentRecord("Plugin", new(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", [new("id", ColumnTypeRecord.String)])),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ]), workspace.RootElement, new() { ["test"] = new() { ["PLUGIN_CREDENTIAL"] = "${secret.PASSWORD}" } },
            [new ReactiveStopTriggerRecord("stop", plugin, ["test"])]));

        var result = RunSnapshotFactory.Create(pipeline, "test", RunTriggers.Manual);

        result.IsError.ShouldBeFalse();
        var stopProvider = (PluginProviderRecord)result.Value.StopTriggers!.Single().Provider;
        stopProvider.Config.GetRawText().ShouldContain("${secret.PASSWORD}");
        PipelineSecretReferences.InExecution(result.Value.Definition, result.Value.StopTriggers, result.Value.EnvironmentExpressions)
            .ShouldContain(new PipelineSecretReference("PASSWORD", "plugin-stop"));
    }

    [TestMethod]
    public void Create_WhenEnvironmentExpressionContainsSecret_ThenSnapshotKeepsExpressionWithoutSecretValue()
    {
        using var workspace = JsonDocument.Parse("{}");
        var expression = new TextConcatRecord("join",
            new TextLiteralRecord("prefix", "Bearer "),
            new TextSecretRecord("secret", "API_TOKEN"));
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", [new("id", ColumnTypeRecord.String)])),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ], EnvironmentExpressions: [new("production", "AUTHORIZATION", expression)]);
        var pipeline = new SavedPipelineRecord(Guid.NewGuid(), 1,
            new DocumentRecord("Environment secret", definition, workspace.RootElement,
                new() { ["production"] = new() }));

        var result = RunSnapshotFactory.Create(pipeline, "production", RunTriggers.Manual);

        result.IsError.ShouldBeFalse();
        var snapshotExpression = result.Value.EnvironmentExpressions!.Single().Value;
        snapshotExpression.ShouldBe(expression);
        JsonSerializer.Serialize(result.Value).ShouldContain("Bearer ");
        PipelineSecretReferences.InExecution(result.Value.Definition, result.Value.StopTriggers, result.Value.EnvironmentExpressions)
            .ShouldContain(new PipelineSecretReference("API_TOKEN", "Environment.production.AUTHORIZATION"));
    }

    [TestMethod]
    public void Analyze_When_V2ProviderSettingsAreInvalid_Then_AttributesIssueToProviderBlock()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new PostgresProviderRecord("postgres-provider", "db", "5432", "sales", "reader", "plaintext", "Require", "SELECT id FROM orders", Schema)),
            new WriteRecord("write", new ParquetProviderRecord("destination", "out.parquet"))
        ]);

        var analysis = PipelineValidation.Analyze(definition.MapTo());

        analysis.Issues.ShouldContain(issue => issue.BlockId == "postgres-provider" && issue.Message.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Serialization_When_V2ActionsContainProviders_Then_RoundTripsProviderDiscriminators()
    {
        var definition = new DefinitionRecord(1,
        [
            new ReadRecord("read", new PostgresProviderRecord("source", "db", "5432", "sales", "reader", "${secret.PASSWORD}", "Require", "SELECT id FROM orders", Schema)),
            new LookupRecord("lookup", new CsvProviderRecord("reference", "lookup.csv", Schema), Key: "id", LookupKey: "id", Columns: [new("id", new("order_id", ColumnTypeRecord.Int64, true))]),
            new WriteRecord("write", new ExcelProviderRecord("destination", "output.xlsx", Sheet: "Results"))
        ]);

        var restored = JsonSerializer.Deserialize<DefinitionRecord>(JsonSerializer.Serialize(definition));

        restored.ShouldNotBeNull();
        restored.FormatVersion.ShouldBe(1);
        restored.Steps[0].ShouldBeOfType<ReadRecord>().Provider.ShouldBeOfType<PostgresProviderRecord>().Query.ShouldBe("SELECT id FROM orders");
        restored.Steps[1].ShouldBeOfType<LookupRecord>().Provider.ShouldBeOfType<CsvProviderRecord>().Path.ShouldBe("lookup.csv");
        restored.Steps[2].ShouldBeOfType<WriteRecord>().Provider.ShouldBeOfType<ExcelProviderRecord>().Sheet.ShouldBe("Results");
    }
}
