using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.UseCases.Pipelines;
using Shouldly;

namespace PipelineBuilder.Application.Tests.UseCases.Pipelines;

[TestClass]
public sealed class ValidateEnvironmentQueryTests
{
    private readonly ValidateEnvironmentQuery _sut = new();

    [TestMethod]
    public async Task Handle_When_SelectedEnvironmentResolvesAllValues_Then_ReturnsValidWithoutPersistence()
    {
        var document = CreateDocument(new() { ["INPUT"] = "in.csv", ["OUTPUT"] = "out.parquet" });

        var result = await _sut.Handle(new(document, "test"), CancellationToken.None);

        result.IsError.ShouldBeFalse();
        result.Value.Valid.ShouldBeTrue();
    }

    [TestMethod]
    public async Task Handle_When_SelectedEnvironmentIsMissingRequiredValue_Then_ReturnsActionableValidationError()
    {
        var document = CreateDocument(new() { ["INPUT"] = "in.csv" });

        var result = await _sut.Handle(new(document, "test"), CancellationToken.None);

        result.IsError.ShouldBeTrue();
        result.Errors.ShouldContain(error => error.Description.Contains("OUTPUT", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Handle_When_SelectedEnvironmentDoesNotExist_Then_RejectsPreflight()
    {
        var document = CreateDocument(new() { ["INPUT"] = "in.csv", ["OUTPUT"] = "out.parquet" });

        var result = await _sut.Handle(new(document, "production"), CancellationToken.None);

        result.IsError.ShouldBeTrue();
        result.FirstError.Description.ShouldBe("Select an existing environment.");
    }

    private static DocumentRecord CreateDocument(Dictionary<string, string> values) => new(
        "preflight",
        new DefinitionRecord(1,
        [
            TestSteps.CsvIn("input", "${INPUT}", [new ColumnRecord("id", ColumnTypeRecord.Int64)]),
            TestSteps.ParquetOut("output", "${OUTPUT}")
        ]),
        JsonSerializer.SerializeToElement(new { }),
        new() { ["test"] = values });
}
