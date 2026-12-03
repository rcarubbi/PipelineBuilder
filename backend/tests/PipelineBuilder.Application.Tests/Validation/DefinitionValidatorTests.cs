using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Application.Validation;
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
        var definition = new DefinitionRecord(2,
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
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new WriteRecord("write", new ApiProviderRecord("destination", "https://example.test", Schema))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeFalse();
    }

    [TestMethod]
    public async Task ValidateAsync_When_JoinUsesUnsupportedProvider_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new CsvProviderRecord("source", "input.csv", Schema)),
            new JoinRecord("join", Keys: [new("id", "id")], Columns: [new("name", new("joined_name", ColumnTypeRecord.String, true))])
            {
                Provider = new ExcelProviderRecord("reference", "reference.xlsx", Schema, "Sheet1")
            },
            new WriteRecord("write", new ParquetProviderRecord("destination", "output.parquet"))
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeFalse();
    }

    [TestMethod]
    public async Task ValidateAsync_When_ActionAndProviderIdsAreDuplicated_Then_RejectsDefinition()
    {
        var definition = new DefinitionRecord(2,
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
        var pipeline = new SavedPipelineRecord(Guid.NewGuid(), 1, new DocumentRecord("Input", new DefinitionRecord(2,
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
    public void Analyze_When_V2ProviderSettingsAreInvalid_Then_AttributesIssueToProviderBlock()
    {
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new PostgresProviderRecord("postgres-provider", "db", "5432", "sales", "reader", "plaintext", "Require", "SELECT id FROM orders", Schema)),
            new WriteRecord("write", new ParquetProviderRecord("destination", "out.parquet"))
        ]);

        var analysis = PipelineValidation.Analyze(definition.MapTo());

        analysis.Issues.ShouldContain(issue => issue.BlockId == "postgres-provider" && issue.Message.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task ValidateAsync_When_V1ProviderSpecificStepsAreStored_Then_AcceptsLegacyDefinition()
    {
        var definition = new DefinitionRecord(1,
        [
            new CsvRecord("read", "input.csv", Schema),
            new ParquetRecord("write", "output.parquet")
        ]);

        var result = await new DefinitionValidator().ValidateAsync(definition);

        result.IsValid.ShouldBeTrue();
    }

    [TestMethod]
    public void Serialization_When_V2ActionsContainProviders_Then_RoundTripsProviderDiscriminators()
    {
        var definition = new DefinitionRecord(2,
        [
            new ReadRecord("read", new PostgresProviderRecord("source", "db", "5432", "sales", "reader", "${secret.PASSWORD}", "Require", "SELECT id FROM orders", Schema)),
            new LookupRecord("lookup", Key: "id", LookupKey: "id", Columns: [new("id", new("order_id", ColumnTypeRecord.Int64, true))])
            {
                Provider = new CsvProviderRecord("reference", "lookup.csv", Schema)
            },
            new WriteRecord("write", new ExcelProviderRecord("destination", "output.xlsx", Sheet: "Results"))
        ]);

        var restored = JsonSerializer.Deserialize<DefinitionRecord>(JsonSerializer.Serialize(definition));

        restored.ShouldNotBeNull();
        restored.FormatVersion.ShouldBe(2);
        restored.Steps[0].ShouldBeOfType<ReadRecord>().Provider.ShouldBeOfType<PostgresProviderRecord>().Query.ShouldBe("SELECT id FROM orders");
        restored.Steps[1].ShouldBeOfType<LookupRecord>().Provider.ShouldBeOfType<CsvProviderRecord>().Path.ShouldBe("lookup.csv");
        restored.Steps[2].ShouldBeOfType<WriteRecord>().Provider.ShouldBeOfType<ExcelProviderRecord>().Sheet.ShouldBe("Results");
    }
}
