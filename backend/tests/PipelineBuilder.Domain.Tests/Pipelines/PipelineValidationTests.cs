using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;

namespace PipelineBuilder.Domain.Tests.Pipelines;

[TestClass]
public sealed class PipelineValidationTests
{
    private PipelineDefinition _sut = null!;
    public PipelineValidationTests() => CreateSut();
    private void CreateSut() => _sut = new(1, [
        new CsvStep("csv", "customers.csv", [new("Age", ColumnType.String)]),
        new MapStep("map", [new("Age", new("age", ColumnType.Int64))]),
        new FilterStep("filter", new ComparisonPredicate("age", ComparisonOperator.GreaterOrEqual, "18")),
        new ParquetStep("parquet", "adults.parquet")
    ]);

    [TestMethod]
    public void Analyze_When_ColumnsAreMapped_Then_PropagatesSchema()
    {
        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldBeEmpty();
        result.Schemas[^1].Input.ShouldBe([new Column("age", ColumnType.Int64)]);
        result.Schemas[^1].Output.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_UpstreamColumnIsRenamed_Then_RejectsStaleFilter()
    {
        _sut = _sut with { Steps = _sut.Steps.Select(s => s is FilterStep f ? f with { Criteria = new ComparisonPredicate("Age", ComparisonOperator.Equal, "18") } : s).ToArray() };

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldContain(i => i.BlockId == "filter" && i.Message.Contains("Unknown filter column"));
    }

    [TestMethod]
    public void Analyze_When_FilterConstantHasWrongType_Then_RejectsDefinition()
    {
        _sut = _sut with { Steps = [new CsvStep("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new FilterStep("filter", new ComparisonPredicate("age", ComparisonOperator.Equal, "not-an-integer")), new ParquetStep("out", "out.parquet")] };

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldContain(i => i.BlockId == "filter" && i.Message.Contains("constant"));
    }

    [TestMethod]
    public void Analyze_When_ValidateRowsUsesCurrentSchema_Then_PreservesSchema()
    {
        _sut = new(1, [
            new CsvStep("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new ValidateRowsStep("validate", [new("adult", new ComparisonPredicate("age", ComparisonOperator.GreaterOrEqual, "18"))]),
            new ParquetStep("out", "out.parquet")
        ]);

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldBeEmpty();
        result.Schemas[1].Input.ShouldBe([new Column("age", ColumnType.Int64)]);
        result.Schemas[1].Output.ShouldBe([new Column("age", ColumnType.Int64)]);
    }

    [TestMethod]
    public void Analyze_When_ValidationRuleUsesUnknownColumn_Then_RejectsDefinition()
    {
        _sut = new(1, [
            new CsvStep("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new ValidateRowsStep("validate", [new("adult", new NullPredicate("missing", true))]),
            new ParquetStep("out", "out.parquet")
        ]);

        PipelineValidation.Analyze(_sut).Issues.ShouldContain(issue => issue.BlockId == "validate" && issue.Message.Contains("Unknown filter column"));
    }

    [TestMethod]
    public void Analyze_When_AggregateIsValid_Then_EmitsGroupedOutputSchema()
    {
        _sut = new(1, [
            new CsvStep("csv", "in.csv", [new("region", ColumnType.String), new("sales", ColumnType.Decimal, true)]),
            new GroupAggregateStep("aggregate", ["region"], [
                new(null, new("rows", ColumnType.Int64), AggregateOperation.Count),
                new("sales", new("total", ColumnType.Decimal, true), AggregateOperation.Sum),
                new("sales", new("max", ColumnType.Decimal, true), AggregateOperation.Max),
            ]),
            new CsvOutputStep("out", "out.csv")
        ]);

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldBeEmpty();
        result.Schemas[1].Output.ShouldBe([
            new Column("region", ColumnType.String), new Column("rows", ColumnType.Int64),
            new Column("total", ColumnType.Decimal, true), new Column("max", ColumnType.Decimal, true)
        ]);
    }

    [TestMethod]
    public void Analyze_When_AggregateHasInvalidSourceOrGroupLimit_Then_RejectsDefinition()
    {
        _sut = new(1, [
            new CsvStep("csv", "in.csv", [new("region", ColumnType.String), new("sales", ColumnType.String)]),
            new GroupAggregateStep("aggregate", ["missing"], [
                new("sales", new("total", ColumnType.Decimal), AggregateOperation.Sum),
            ], 50001),
            new CsvOutputStep("out", "out.csv")
        ]);

        var issues = PipelineValidation.Analyze(_sut).Issues;

        issues.ShouldContain(issue => issue.BlockId == "aggregate" && issue.Message.Contains("group limit"));
        issues.ShouldContain(issue => issue.BlockId == "aggregate" && issue.Message.Contains("Unknown group column"));
        issues.ShouldContain(issue => issue.BlockId == "aggregate" && issue.Message.Contains("Sum requires"));
    }

    [TestMethod]
    public void Analyze_When_LookupIsValid_Then_AppendsNullableColumns()
    {
        _sut = new(1, [
            new CsvStep("csv", "in.csv", [new("id", ColumnType.Int64)]),
            new LookupStep("lookup", "reference.csv", [new("key", ColumnType.Int64), new("region", ColumnType.String)],
                "id", "key", [new("region", new("region", ColumnType.String, true))], LookupMissingAction.Keep),
            new CsvOutputStep("out", "out.csv")
        ]);

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldBeEmpty();
        result.Schemas[1].Output.ShouldBe([new Column("id", ColumnType.Int64), new Column("region", ColumnType.String, true)]);
    }

    [TestMethod]
    public void Analyze_When_LookupKeysHaveDifferentTypesOrOutputCollides_Then_RejectsDefinition()
    {
        _sut = new(1, [
            new CsvStep("csv", "in.csv", [new("id", ColumnType.Int64), new("region", ColumnType.String)]),
            new LookupStep("lookup", "reference.csv", [new("key", ColumnType.String), new("area", ColumnType.String)],
                "id", "key", [new("area", new("region", ColumnType.String, true))]),
            new CsvOutputStep("out", "out.csv")
        ]);

        var issues = PipelineValidation.Analyze(_sut).Issues;

        issues.ShouldContain(issue => issue.BlockId == "lookup" && issue.Message.Contains("same type"));
        issues.ShouldContain(issue => issue.BlockId == "lookup" && issue.Message.Contains("new, unique"));
    }

    [TestMethod]
    public void Analyze_When_CompositeLeftJoinIsValid_Then_AppendsNullableReferenceColumns()
    {
        _sut = new(1, [
            new CsvStep("csv", "trades.csv", [new("account", ColumnType.Int64), new("symbol", ColumnType.String)]),
            new JoinStep("join", "accounts.parquet", "parquet",
                [new("account_id", ColumnType.Int64), new("ticker", ColumnType.String), new("region", ColumnType.String)],
                [new("account", "account_id"), new("symbol", "ticker")],
                [new("region", new("region", ColumnType.String, true))]),
            new CsvOutputStep("out", "enriched.csv")
        ]);

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldBeEmpty();
        result.Schemas[1].Output.ShouldBe([
            new Column("account", ColumnType.Int64), new Column("symbol", ColumnType.String), new Column("region", ColumnType.String, true)
        ]);
    }

    [TestMethod]
    public void Analyze_When_JoinHasDuplicateKeyOrOutputCollision_Then_RejectsDefinition()
    {
        _sut = new(1, [
            new CsvStep("csv", "trades.csv", [new("account", ColumnType.Int64)]),
            new JoinStep("join", "accounts.csv", "csv", [new("account_id", ColumnType.String), new("region", ColumnType.String)],
                [new("account", "account_id"), new("account", "account_id")],
                [new("region", new("account", ColumnType.String, true))]),
            new CsvOutputStep("out", "enriched.csv")
        ]);

        var issues = PipelineValidation.Analyze(_sut).Issues;

        issues.ShouldContain(issue => issue.BlockId == "join" && issue.Message.Contains("same column type"));
        issues.ShouldContain(issue => issue.BlockId == "join" && issue.Message.Contains("unique on each side"));
        issues.ShouldContain(issue => issue.BlockId == "join" && issue.Message.Contains("duplicates an existing column"));
    }

    [TestMethod]
    public void Analyze_When_ApiInputUsesServerSecretReference_Then_AcceptsApiSource()
    {
        var pipeline = new PipelineDefinition(1, [
            new ApiInputStep("api", "https://example.com/items", [new("id", ColumnType.Int64)],
                Authentication: "bearer", Token: "${secret.API_TOKEN}", DataPath: "data.items"),
            new CsvOutputStep("out", "items.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_ApiInputContainsLiteralCredential_Then_RejectsIt()
    {
        var pipeline = new PipelineDefinition(1, [
            new ApiInputStep("api", "https://example.com/items", [new("id", ColumnType.Int64)],
                Authentication: "bearer", Token: "do-not-store"),
            new CsvOutputStep("out", "items.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldContain(issue => issue.BlockId == "api" && issue.Message.Contains("server-side"));
    }

    [TestMethod]
    public void Analyze_When_PostgresInputUsesSecretPassword_Then_AcceptsExternalSource()
    {
        var pipeline = new PipelineDefinition(1, [
            new PostgresInputStep("postgres", "db.example", "5432", "customers", "reader", "${secret.PG_PASSWORD}", "Require",
                "SELECT id FROM customers", [new("id", ColumnType.Int64)]),
            new CsvOutputStep("out", "customers.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_PostgresInputContainsLiteralPassword_Then_RejectsIt()
    {
        var pipeline = new PipelineDefinition(1, [
            new PostgresInputStep("postgres", "db.example", "5432", "customers", "reader", "plain-text", "Require",
                "SELECT id FROM customers", [new("id", ColumnType.Int64)]),
            new CsvOutputStep("out", "customers.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldContain(issue => issue.BlockId == "postgres" && issue.Message.Contains("server-side"));
    }
}
