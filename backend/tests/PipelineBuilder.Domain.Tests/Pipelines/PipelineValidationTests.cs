using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;

namespace PipelineBuilder.Domain.Tests.Pipelines;

[TestClass]
public sealed class PipelineValidationTests
{
    [TestMethod]
    public void Analyze_When_PluginRowSourceIsConfigured_Then_UsesItsStaticSchemaWithoutAddingSinkSupport()
    {
        var plugin = new PluginDataProvider("plugin-source", "example.module", "source", 1, "{}", [new("id", ColumnType.String)]);
        var definition = new PipelineDefinition(1, [new ReadStep("read", plugin), new WriteStep("write", new CsvDataProvider("output", "out.csv", []))]);

        PipelineValidation.Analyze(definition).Issues.ShouldBeEmpty();
        plugin.SupportsRead.ShouldBeTrue();
        plugin.SupportsWrite.ShouldBeFalse();
        plugin.SupportsReferenceRead.ShouldBeFalse();

        var writeAnalysis = PipelineValidation.Analyze(new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("id", ColumnType.String)])),
            new WriteStep("write", plugin)
        ]));
        writeAnalysis.Issues.ShouldContain(issue => issue.Message.Contains("supported write provider", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Analyze_WhenRabbitAckAfterCommitHasNoBatch_ThenRejectsDefinition()
    {
        var rabbit = new MessageDataProvider("rabbit", "broker", "5672", "pipeline", "${secret.RABBIT_PASSWORD}",
            "/", "orders", "", "", [new("id", ColumnType.Int64)]);
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", rabbit),
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);

        var issues = PipelineValidation.Analyze(definition).Issues;

        issues.ShouldContain(issue => issue.Message == "Message acknowledgment after downstream commit requires nonzero Read batching.");
    }

    [TestMethod]
    public void Analyze_WhenRabbitUntilStoppedIsBoundedByRecordLimit_ThenAcceptsRead()
    {
        var rabbit = new MessageDataProvider("rabbit", "broker", "5672", "pipeline", "${secret.RABBIT_PASSWORD}",
            "/", "orders", "", "", [new("id", ColumnType.Int64)]);
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", rabbit, ReadCriteria.ManualStop, MaxRecords: 100, BatchSize: 10),
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_WhenReadCriterionAndCombinesRowAndEndOfInput_ThenRejectsDefinition()
    {
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("id", ColumnType.Int64)]),
                 ReadCriteria.And(
                    ReadCriteria.Match(new ComparisonPredicate("id", ComparisonOperator.Equal, "1")),
                    ReadCriteria.EndOfInput
                 )),
            new WriteStep("write", new CsvDataProvider("destination", "out.csv", []))
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldContain(issue =>
            issue.Message == "AND Read criteria must combine conditions from the same event type.");
    }

    [TestMethod]
    public void Analyze_WhenReadCriterionNegatesManualStop_ThenRejectsDefinition()
    {
        var rabbit = new MessageDataProvider("source", "broker", "5672", "pipeline", "${secret.PASSWORD}",
            "/", "orders", "", "", [new("id", ColumnType.Int64)], AcknowledgmentMode: "OnReceipt");
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", rabbit, ReadCriteria.Not(ReadCriteria.ManualStop), BatchSize: 10),
            new WriteStep("write", new CsvDataProvider("destination", "out.csv", []))
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldContain(issue =>
            issue.Message == "NOT Read criteria can only negate row conditions.");
    }

    [TestMethod]
    public void Analyze_WhenRunningAggregateLacksReadBatchingOrDirectWrite_ThenRejectsDefinition()
    {
        var aggregate = new GroupAggregateStep("aggregate", ["id"], [
            new AggregateColumn(null, new("count", ColumnType.Int64), AggregateOperation.Count)
        ], Mode: AggregateMode.Running);
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("id", ColumnType.Int64)])),
            aggregate,
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);

        var issues = PipelineValidation.Analyze(definition).Issues;

        issues.ShouldContain(issue => issue.Message == "Running aggregation requires inherited Read batching.");

        var withBatchingButTransform = new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("id", ColumnType.Int64)]), BatchSize: 10),
            aggregate,
            new MapStep("map", [new("id", new("id", ColumnType.Int64))]),
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);

        PipelineValidation.Analyze(withBatchingButTransform).Issues
            .ShouldContain(issue => issue.Message == "Running aggregation must feed Write directly.");
    }

    [TestMethod]
    public void Analyze_WhenRabbitGroupingIsUnboundedOrRunningToRabbit_ThenRejectsDefinition()
    {
        var rabbit = new MessageDataProvider("rabbit", "broker", "5672", "pipeline", "${secret.RABBIT_PASSWORD}",
            "/", "orders", "", "", [new("id", ColumnType.Int64)]);
        var aggregate = new GroupAggregateStep("aggregate", ["id"], [
            new AggregateColumn(null, new("count", ColumnType.Int64), AggregateOperation.Count)
        ], Mode: AggregateMode.Running);
        var unbounded = new PipelineDefinition(1, [
            new ReadStep("read", rabbit, BatchSize: 10),
            aggregate,
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);

        PipelineValidation.Analyze(unbounded).Issues
            .ShouldContain(issue => issue.Message == "Message-source grouping requires a hard source record limit.");

        var runningToRabbit = new PipelineDefinition(1, [
            new ReadStep("read", rabbit, MaxRecords: 100, BatchSize: 10),
            aggregate,
            new WriteStep("write", rabbit with { Id = "rabbit-output", Exchange = "events", RoutingKey = "updates" })
        ]);

        PipelineValidation.Analyze(runningToRabbit).Issues
            .ShouldContain(issue => issue.Message == "The selected output provider does not support running aggregation.");

        var runningWithUpdates = new PipelineDefinition(1, [
            new ReadStep("read", rabbit, MaxRecords: 100, BatchSize: 10),
            aggregate,
            new WriteStep("write", rabbit with { Id = "rabbit-output", Exchange = "events", RoutingKey = "updates",
                PublishUpdateEvents = true })
        ]);

        PipelineValidation.Analyze(runningWithUpdates).Issues.ShouldBeEmpty();

        var runningToApi = new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("id", ColumnType.Int64)]), BatchSize: 10),
            aggregate,
            new WriteStep("write", new HttpDataProvider("api-output", "https://example.test/items", []))
        ]);

        PipelineValidation.Analyze(runningToApi).Issues
            .ShouldContain(issue => issue.Message == "The selected output provider does not support running aggregation.");
    }

    [TestMethod]
    public void Analyze_WhenWholeRunAggregateReadsUntilStoppedOrUncommittedRabbit_ThenRejectsDefinition()
    {
        var aggregate = new GroupAggregateStep("aggregate", ["id"], [
            new AggregateColumn(null, new("count", ColumnType.Int64), AggregateOperation.Count)
        ]);
        var untilStopped = new PipelineDefinition(1, [
            new ReadStep("read", new MessageDataProvider("rabbit", "broker", "5672", "pipeline", "${secret.RABBIT_PASSWORD}",
                "/", "orders", "", "", [new("id", ColumnType.Int64)]), ReadCriteria.ManualStop),
            aggregate,
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);
        PipelineValidation.Analyze(untilStopped).Issues
            .ShouldContain(issue => issue.Message == "Whole-run aggregation cannot finish on a manual-stop-only read; choose Running aggregation.");

        var rabbit = new MessageDataProvider("rabbit", "broker", "5672", "pipeline", "${secret.RABBIT_PASSWORD}",
            "/", "orders", "", "", [new("id", ColumnType.Int64)]);
        var finiteRabbit = new PipelineDefinition(1, [
            new ReadStep("read", rabbit),
            aggregate,
            new WriteStep("write", new CsvDataProvider("output", "out.csv", []))
        ]);
        PipelineValidation.Analyze(finiteRabbit).Issues
            .ShouldContain(issue => issue.Message == "Whole-run aggregation on a message source requires On receipt acknowledgments.");
    }

    [TestMethod]
    public void Validate_When_ReadModeRequiresUnavailableContinuousSource_Then_RejectsDefinition()
    {
        var definition = new PipelineDefinition(1, [
            new ReadStep("read",
                new CsvDataProvider("source", "input.csv", [new Column("id", ColumnType.Int64)]),
                ReadCriteria.ManualStop),
            new WriteStep("write", new CsvDataProvider("destination", "output.csv", []))
        ]);

        var issues = PipelineValidation.Analyze(definition).Issues;

        issues.ShouldContain(issue => issue.Message == "Manual stop is valid only for message providers.");
    }

    private PipelineDefinition _sut = null!;
    public PipelineValidationTests() => CreateSut();
    private void CreateSut() => _sut = new(1, [
        DomainSteps.CsvIn("csv", "customers.csv", [new("Age", ColumnType.String)]),
        new MapStep("map", [new("Age", new("age", ColumnType.Int64))]),
        new FilterStep("filter", new ComparisonPredicate("age", ComparisonOperator.GreaterOrEqual, "18")),
        DomainSteps.ParquetOut("parquet", "adults.parquet")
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
        _sut = _sut with { Steps = [DomainSteps.CsvIn("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new FilterStep("filter", new ComparisonPredicate("age", ComparisonOperator.Equal, "not-an-integer")), DomainSteps.ParquetOut("out", "out.parquet")] };

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldContain(i => i.BlockId == "filter" && i.Message.Contains("constant"));
    }

    [TestMethod]
    public void Analyze_When_ValidateRowsUsesCurrentSchema_Then_PreservesSchema()
    {
        _sut = new(1, [
            DomainSteps.CsvIn("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new ValidateRowsStep("validate", [new("adult", new ComparisonPredicate("age", ComparisonOperator.GreaterOrEqual, "18"))]),
            DomainSteps.ParquetOut("out", "out.parquet")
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
            DomainSteps.CsvIn("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new ValidateRowsStep("validate", [new("adult", new NullPredicate("missing", true))]),
            DomainSteps.ParquetOut("out", "out.parquet")
        ]);

        PipelineValidation.Analyze(_sut).Issues.ShouldContain(issue => issue.BlockId == "validate" && issue.Message.Contains("Unknown filter column"));
    }

    [TestMethod]
    public void Analyze_When_ValidationRuleNamesDuplicateOrAreBlank_Then_RejectsDefinition()
    {
        _sut = new(1, [
            DomainSteps.CsvIn("csv", "in.csv", [new("age", ColumnType.Int64)]),
            new ValidateRowsStep("validate", [
                new("adult", new NullPredicate("age", false)),
                new("ADULT", new NullPredicate("age", false)),
                new(" ", new NullPredicate("age", false))
            ]),
            DomainSteps.ParquetOut("out", "out.parquet")
        ]);

        PipelineValidation.Analyze(_sut).Issues.ShouldContain(issue => issue.BlockId == "validate" && issue.Message.Contains("rule names"));
    }

    [TestMethod]
    public void Analyze_When_AggregateIsValid_Then_EmitsGroupedOutputSchema()
    {
        _sut = new(1, [
            DomainSteps.CsvIn("csv", "in.csv", [new("region", ColumnType.String), new("sales", ColumnType.Decimal, true)]),
            new GroupAggregateStep("aggregate", ["region"], [
                new(null, new("rows", ColumnType.Int64), AggregateOperation.Count),
                new("sales", new("total", ColumnType.Decimal, true), AggregateOperation.Sum),
                new("sales", new("max", ColumnType.Decimal, true), AggregateOperation.Max),
            ]),
            DomainSteps.CsvOut("out", "out.csv")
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
            DomainSteps.CsvIn("csv", "in.csv", [new("region", ColumnType.String), new("sales", ColumnType.String)]),
            new GroupAggregateStep("aggregate", ["missing"], [
                new("sales", new("total", ColumnType.Decimal), AggregateOperation.Sum),
            ], 50001),
            DomainSteps.CsvOut("out", "out.csv")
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
            DomainSteps.CsvIn("csv", "in.csv", [new("id", ColumnType.Int64)]),
            new LookupStep("lookup", new(new CsvDataProvider("reference", "reference.csv", [new("key", ColumnType.Int64), new("region", ColumnType.String)])),
                "id", "key", [new("region", new("region", ColumnType.String, true))], LookupMissingAction.Keep),
            DomainSteps.CsvOut("out", "out.csv")
        ]);

        var result = PipelineValidation.Analyze(_sut);

        result.Issues.ShouldBeEmpty();
        result.Schemas[1].Output.ShouldBe([new Column("id", ColumnType.Int64), new Column("region", ColumnType.String, true)]);
    }

    [TestMethod]
    public void Analyze_When_LookupKeysHaveDifferentTypesOrOutputCollides_Then_RejectsDefinition()
    {
        _sut = new(1, [
            DomainSteps.CsvIn("csv", "in.csv", [new("id", ColumnType.Int64), new("region", ColumnType.String)]),
            new LookupStep("lookup", new(new CsvDataProvider("reference", "reference.csv", [new("key", ColumnType.String), new("area", ColumnType.String)])),
                "id", "key", [new("area", new("region", ColumnType.String, true))]),
            DomainSteps.CsvOut("out", "out.csv")
        ]);

        var issues = PipelineValidation.Analyze(_sut).Issues;

        issues.ShouldContain(issue => issue.BlockId == "lookup" && issue.Message.Contains("same type"));
        issues.ShouldContain(issue => issue.BlockId == "lookup" && issue.Message.Contains("new, unique"));
    }

    [TestMethod]
    public void Analyze_When_CompositeLeftJoinIsValid_Then_AppendsNullableReferenceColumns()
    {
        _sut = new(1, [
            DomainSteps.CsvIn("csv", "trades.csv", [new("account", ColumnType.Int64), new("symbol", ColumnType.String)]),
            new JoinStep("join", new(new ParquetDataProvider("reference", "accounts.parquet",
                [new("account_id", ColumnType.Int64), new("ticker", ColumnType.String), new("region", ColumnType.String)])),
                [new("account", "account_id"), new("symbol", "ticker")],
                [new("region", new("region", ColumnType.String, true))]),
            DomainSteps.CsvOut("out", "enriched.csv")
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
            DomainSteps.CsvIn("csv", "trades.csv", [new("account", ColumnType.Int64)]),
            new JoinStep("join", new(new CsvDataProvider("reference", "accounts.csv", [new("account_id", ColumnType.String), new("region", ColumnType.String)])),
                [new("account", "account_id"), new("account", "account_id")],
                [new("region", new("account", ColumnType.String, true))]),
            DomainSteps.CsvOut("out", "enriched.csv")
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
            DomainSteps.HttpIn("api", "https://example.com/items", [new("id", ColumnType.Int64)],
                authentication: "bearer", token: "${secret.API_TOKEN}", dataPath: "data.items"),
            DomainSteps.CsvOut("out", "items.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_ApiInputContainsLiteralCredential_Then_RejectsIt()
    {
        var pipeline = new PipelineDefinition(1, [
            DomainSteps.HttpIn("api", "https://example.com/items", [new("id", ColumnType.Int64)],
                authentication: "bearer", token: "do-not-store"),
            DomainSteps.CsvOut("out", "items.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldContain(issue => issue.BlockId == "api-provider" && issue.Message.Contains("server-side"));
    }

    [TestMethod]
    public void Analyze_When_PostgresInputUsesSecretPassword_Then_AcceptsExternalSource()
    {
        var pipeline = new PipelineDefinition(1, [
            DomainSteps.SqlIn("postgres", "db.example", "5432", "customers", "reader", "${secret.PG_PASSWORD}", "Require",
                "SELECT id FROM customers", [new("id", ColumnType.Int64)]),
            DomainSteps.CsvOut("out", "customers.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_PostgresInputContainsLiteralPassword_Then_RejectsIt()
    {
        var pipeline = new PipelineDefinition(1, [
            DomainSteps.SqlIn("postgres", "db.example", "5432", "customers", "reader", "plain-text", "Require",
                "SELECT id FROM customers", [new("id", ColumnType.Int64)]),
            DomainSteps.CsvOut("out", "customers.csv")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldContain(issue => issue.BlockId == "postgres-provider" && issue.Message.Contains("server-side"));
    }

    [TestMethod]
    public void Analyze_When_ReadConditionAndBatchAreValid_Then_AcceptsReadOptions()
    {
        var pipeline = new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("age", ColumnType.Int64)]),
                ReadCriteria.Match(new ComparisonPredicate("age", ComparisonOperator.Less, "18")), MaxRecords: 100),
            DomainSteps.ParquetOut("out", "out.parquet")
        ]);

        PipelineValidation.Analyze(pipeline).Issues.ShouldBeEmpty();
    }

    [TestMethod]
    public void Analyze_When_ReadOptionsAreInvalid_Then_RejectsDefinition()
    {
        var pipeline = new PipelineDefinition(1, [
            new ReadStep("read", new CsvDataProvider("source", "in.csv", [new("age", ColumnType.Int64)]),
                ReadCriteria.Match(new ComparisonPredicate("age", ComparisonOperator.Less, "18")), MaxRecords: 0),
            DomainSteps.ParquetOut("out", "out.parquet")
        ]);

        var issues = PipelineValidation.Analyze(pipeline).Issues;
        issues.ShouldContain(issue => issue.BlockId == "read" && issue.Message.Contains("record limit"));
    }

    [TestMethod]
    [DataRow("SQL Server", DisplayName = "SQL Server source, destination and reference")]
    [DataRow("SQLite", DisplayName = "SQLite source, destination and reference")]
    [DataRow("Oracle", DisplayName = "Oracle source, destination and reference")]
    [DataRow("MongoDB", DisplayName = "MongoDB source, destination and reference")]
    public void Analyze_WhenNewDatabaseProviderIsUsedForEveryRole_ThenAcceptsDefinition(string database)
    {
        var schema = new[] { new Column("id", ColumnType.Int64), new Column("name", ColumnType.String, true) };
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", CreateDatabaseProvider(database, "source", schema)),
            new JoinStep("join", new ReferenceSource(CreateDatabaseProvider(database, "reference", schema)),
                [new("id", "id")], [new("name", new("reference_name", ColumnType.String, true))]),
            new WriteStep("write", CreateDatabaseProvider(database, "destination", schema, write: true))
        ]);

        var analysis = PipelineValidation.Analyze(definition);

        analysis.Issues.ShouldBeEmpty();
        definition.Steps[0].ConnectedProvider!.SupportsRead.ShouldBeTrue();
        definition.Steps[1].ConnectedProvider!.SupportsReferenceRead.ShouldBeTrue();
        definition.Steps[2].ConnectedProvider!.SupportsWrite.ShouldBeTrue();
    }

    [TestMethod]
    public void Analyze_WhenSqlitePathEscapesConfiguredRoot_ThenRejectsDefinition()
    {
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", new SqliteDataProvider("sqlite-source", "../secrets.db", "SELECT id FROM data",
                [new("id", ColumnType.Int64)])),
            DomainSteps.CsvOut("out", "out.csv")
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldContain(issue =>
            issue.BlockId == "sqlite-source" && issue.Message.Contains("relative to the configured database root"));
    }

    [TestMethod]
    public void Analyze_WhenMongoConnectionUriContainsPlaintextCredentials_ThenRejectsDefinition()
    {
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", new MongoDataProvider("mongo-source", "mongodb://user:password@db.example:27017",
                "sales", "customers", "[]", [new("id", ColumnType.Int64)])),
            DomainSteps.CsvOut("out", "out.csv")
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldContain(issue =>
            issue.BlockId == "mongo-source" && issue.Message.Contains("must be stored as a ${secret.NAME} reference"));
    }

    [TestMethod]
    public void Analyze_WhenMongoAggregationIsNotAnArrayOfStages_ThenRejectsDefinition()
    {
        var definition = new PipelineDefinition(1, [
            new ReadStep("read", new MongoDataProvider("mongo-source", "mongodb://db.example:27017",
                "sales", "customers", "{\"$match\":{}}", [new("id", ColumnType.Int64)])),
            DomainSteps.CsvOut("out", "out.csv")
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldContain(issue =>
            issue.BlockId == "mongo-source" && issue.Message.Contains("JSON array of stage objects"));
    }

    [TestMethod]
    public void Analyze_WhenOracleUpsertKeyIsMissing_ThenRejectsDestination()
    {
        var provider = (OracleDataProvider)CreateDatabaseProvider("Oracle", "destination",
            [new("id", ColumnType.Int64)], write: true);
        var definition = new PipelineDefinition(1, [
            DomainSteps.CsvIn("in", "in.csv", [new("id", ColumnType.Int64)]),
            new WriteStep("write", provider with { ConflictColumns = [] })
        ]);

        PipelineValidation.Analyze(definition).Issues.ShouldContain(issue =>
            issue.BlockId == "destination" && issue.Message.Contains("Oracle upsert requires unique key columns"));
    }

    private static DataProvider CreateDatabaseProvider(string database, string id, Column[] schema, bool write = false) => database switch
    {
        "SQL Server" => new SqlServerDataProvider(id, "db.example", "1433", "sales", "reader",
            write ? "${secret.DB_PASSWORD}" : "", "SELECT id, name FROM customers", schema,
            write ? ProviderSettings.SqlWriteUpsert : ProviderSettings.SqlWriteInsert,
            write ? ProviderSettings.SqlDestinationStaging : ProviderSettings.SqlDestinationDirect,
            "dbo", "customers", write ? ["id"] : []),
        "SQLite" => new SqliteDataProvider(id, "sales.db", "SELECT id, name FROM customers", schema,
            write ? ProviderSettings.SqlWriteUpsert : ProviderSettings.SqlWriteInsert,
            write ? ProviderSettings.SqlDestinationStaging : ProviderSettings.SqlDestinationDirect,
            "customers", write ? ["id"] : []),
        "Oracle" => new OracleDataProvider(id, "oracle.example", "1521", "FREEPDB1", "reader",
            write ? "${secret.DB_PASSWORD}" : "", "SELECT id, name FROM customers", schema,
            write ? ProviderSettings.SqlWriteUpsert : ProviderSettings.SqlWriteInsert,
            "APP", "CUSTOMERS", write ? ["id"] : []),
        "MongoDB" => new MongoDataProvider(id, "mongodb://db.example:27017", "sales", "customers", "[]", schema,
            write ? ProviderSettings.MongoWriteUpsert : ProviderSettings.MongoWriteInsert, write ? ["id"] : []),
        _ => throw new ArgumentOutOfRangeException(nameof(database))
    };
}
