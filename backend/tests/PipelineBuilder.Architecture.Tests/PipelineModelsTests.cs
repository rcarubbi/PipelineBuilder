using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Validation;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Presentation.Models;
using Shouldly;

namespace PipelineBuilder.Architecture.Tests;

[TestClass]
public sealed class PipelineModelsTests
{
    [TestMethod]
    public void DefinitionModel_When_GroupAndLookupStepsRoundTrip_Then_PreservesJsonAndDomainModels()
    {
        var definition = new DefinitionRecord(1, [
            new CsvRecord("csv", "input.csv", [new("region", ColumnTypeRecord.String), new("sales", ColumnTypeRecord.Int64)]),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Sum", "sales", new("total", ColumnTypeRecord.Int64)),
                new("Count", null, new("rows", ColumnTypeRecord.Int64)),
            ]),
            new LookupRecord("lookup", "regions.csv", [new("key", ColumnTypeRecord.String), new("label", ColumnTypeRecord.String)],
                "region", "key", [new("label", new("region_label", ColumnTypeRecord.String, true))], "Keep"),
            new CsvOutputRecord("out", "output.csv")
        ]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var model = DefinitionModel.MapFrom(definition);

        var restored = JsonSerializer.Deserialize<DefinitionModel>(JsonSerializer.Serialize(model, options), options)!;
        var domainSteps = restored.MapTo().MapTo().Steps;

        domainSteps[1].ShouldBeOfType<GroupAggregateStep>().Aggregations.Select(item => item.Operation).ShouldBe([
            AggregateOperation.Sum, AggregateOperation.Count
        ]);
        domainSteps[2].ShouldBeOfType<LookupStep>().OnMissing.ShouldBe(LookupMissingAction.Keep);
    }

    [TestMethod]
    public void AggregationModel_When_CountOmitsSource_Then_DeserializesAsNullSource()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
        };
        var json = JsonSerializer.Serialize(new AggregationModel("Count", new ColumnModel("rows", ColumnTypeRecord.Int64)), options);
        var payload = JsonNode.Parse(json)!.AsObject();
        payload.Remove("source");

        var restored = JsonSerializer.Deserialize<AggregationModel>(payload.ToJsonString(), options);

        restored.ShouldNotBeNull();
        restored.Source.ShouldBeNull();
    }

    [TestMethod]
    public void DocumentModel_When_TriggersRoundTrip_Then_PreservesTriggerData()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
        };
        var document = new DocumentRecord("Example", new(1, []), JsonDocument.Parse("{}").RootElement,
            new Dictionary<string, Dictionary<string, string>> { ["test"] = new() { ["TOKEN"] = "value" } },
            [new FileTriggerRecord("watch", "incoming.csv", "added", ["test"])]);
        var json = JsonSerializer.Serialize(DocumentModel.MapFrom(document), options);

        var restored = JsonSerializer.Deserialize<DocumentModel>(json, options)!;
        var mapped = restored.MapTo();

        mapped.Triggers.ShouldNotBeNull();
        var trigger = mapped.Triggers[0].ShouldBeOfType<FileTriggerRecord>();
        trigger.Id.ShouldBe("watch");
        trigger.Path.ShouldBe("incoming.csv");
        trigger.Change.ShouldBe("added");
        trigger.Environments.ShouldBe(["test"]);
        mapped.Environments["test"]["TOKEN"].ShouldBe("value");
    }

    [TestMethod]
    public void DocumentModel_When_UnknownTriggerIsSubmitted_Then_KeepsItForValidationToReport()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            AllowOutOfOrderMetadataProperties = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        };
        const string json = """
            {
              "name": "Example",
              "definition": { "formatVersion": 1, "steps": [] },
              "workspace": {},
              "environments": { "test": {} },
              "triggers": [
                { "type": "future", "id": "unknown" },
                { "type": "file", "id": "bad", "path": "input.csv", "change": "added", "environments": [] },
                { "type": "file", "id": "watch", "path": "input.csv", "change": "added", "environments": ["test"] }
              ]
            }
            """;

        var restored = JsonSerializer.Deserialize<DocumentModel>(json, options)!;

        restored.Triggers!.Length.ShouldBe(3);
        restored.Triggers[0].ShouldBeOfType<UnsupportedTriggerRecord>().Id.ShouldBe("unknown");
        restored.Triggers[2].ShouldBeOfType<FileTriggerRecord>().Id.ShouldBe("watch");
        var normalized = PipelineTriggerValidation.Normalize(restored.MapTo());
        normalized.IsError.ShouldBeTrue();
        normalized.FirstError.Code.ShouldBe("unknown");
    }

    [TestMethod]
    public void DocumentModel_When_TriggerPayloadIsNotAnArray_Then_TreatsItAsEmptyTriggers()
    {
        const string json = """
            {
              "name": "Example",
              "definition": { "formatVersion": 1, "steps": [] },
              "workspace": {},
              "environments": { "test": {} },
              "triggers": { "type": "play", "id": "old" }
            }
            """;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        };

        var restored = JsonSerializer.Deserialize<DocumentModel>(json, options)!;

        restored.Triggers.ShouldBeEmpty();
    }

    [TestMethod]
    public void DocumentModel_WhenTriggerHasInvalidValue_Then_ValidationReportsIt()
    {
        const string json = """
            {
              "name": "Example",
              "definition": { "formatVersion": 1, "steps": [] },
              "workspace": {},
              "environments": { "test": {} },
              "triggers": [{ "type": "file", "id": "bad", "path": "input.csv", "change": "sideways", "environments": ["test"] }]
            }
            """;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        };

        var restored = JsonSerializer.Deserialize<DocumentModel>(json, options)!;

        restored.Triggers.ShouldHaveSingleItem().ShouldBeOfType<FileTriggerRecord>().Id.ShouldBe("bad");
        var normalized = PipelineTriggerValidation.Normalize(restored.MapTo());
        normalized.IsError.ShouldBeTrue();
        normalized.FirstError.Code.ShouldBe("bad");
    }
}
