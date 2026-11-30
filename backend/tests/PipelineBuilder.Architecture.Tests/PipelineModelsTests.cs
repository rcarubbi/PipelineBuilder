using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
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
}
