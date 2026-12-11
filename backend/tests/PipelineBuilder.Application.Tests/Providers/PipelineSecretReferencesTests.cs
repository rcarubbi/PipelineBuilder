using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.PluginSdk;
using Shouldly;

namespace PipelineBuilder.Application.Tests.Providers;

[TestClass]
public sealed class PipelineSecretReferencesTests
{
    [TestMethod]
    public void InDocument_WhenKafkaPasswordUsesEnvironmentVariable_ThenFindsResolvedSecret()
    {
        var kafka = new KafkaProviderRecord("kafka", "broker:9092", "events", "group", [],
            Password: "${env.KAFKA_PASSWORD}");
        var document = new DocumentRecord("Test", new(1, [new ReadRecord("read", kafka)]),
            System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(),
            new() { ["test"] = new() { ["KAFKA_PASSWORD"] = "${secret.KAFKA_PASSWORD}" } });

        PipelineSecretReferences.InDocument(document, "test")
            .ShouldContain(new PipelineSecretReference("KAFKA_PASSWORD", "kafka"));
        PipelineSecretReferences.InProvider(kafka with { Password = "${secret.KAFKA_PASSWORD}" })
            .ShouldContain(new PipelineSecretReference("KAFKA_PASSWORD", "kafka"));
    }

    [TestMethod]
    public void InDocument_WhenProvidersAndRabbitTriggersUseSecrets_ThenReturnsTheirNamesAndBlocks()
    {
        var document = new DocumentRecord("Test", new(1, [
            new ReadRecord("read", new PostgresProviderRecord("postgres", "db", "5432", "sales", "${secret.PG_USER}",
                "${secret.PG_PASSWORD}", "Require", "SELECT 1", [])),
            new WriteRecord("write", new ApiProviderRecord("api", "https://example.test", [], Authentication: "apiKey",
                ApiKey: "${secret.API_KEY}", Headers: new() { ["X-Token"] = "${secret.HEADER_TOKEN}" }))
        ]), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new() { ["test"] = new() }, [
            new ReactiveStartTriggerRecord("start", new RabbitMqProviderRecord("start-provider", "broker", "5672",
                "pipeline", "${secret.START_PASSWORD}", "/", "starts", "", "", []), ["test"])
        ]);

        var references = PipelineSecretReferences.InDocument(document).ToArray();

        references.ShouldContain(new PipelineSecretReference("PG_USER", "postgres"));
        references.ShouldContain(new PipelineSecretReference("PG_PASSWORD", "postgres"));
        references.ShouldContain(new PipelineSecretReference("API_KEY", "api"));
        references.ShouldContain(new PipelineSecretReference("HEADER_TOKEN", "api"));
        references.ShouldContain(new PipelineSecretReference("START_PASSWORD", "start-provider"));
    }

    [TestMethod]
    public void InDocument_WhenNewDatabaseCredentialsUseSecrets_ThenFindsEachCredentialReference()
    {
        var document = new DocumentRecord("Database credentials", new(1, [
            new ReadRecord("sql-read", new SqlServerProviderRecord("sqlserver", "db.example", "1433", "sales",
                "${secret.SQL_USER}", "${secret.SQL_PASSWORD}", "SELECT 1", [])),
            new ReadRecord("oracle-read", new OracleProviderRecord("oracle", "oracle.example", "1521", "FREEPDB1",
                "${secret.ORACLE_USER}", "${secret.ORACLE_PASSWORD}", "SELECT 1 FROM dual", [])),
            new ReadRecord("mongo-read", new MongoProviderRecord("mongo", "${secret.MONGO_URI}", "sales", "customers", "[]", []))
        ]), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new() { ["test"] = new() });

        var references = PipelineSecretReferences.InDocument(document).ToArray();

        references.ShouldContain(new PipelineSecretReference("SQL_USER", "sqlserver"));
        references.ShouldContain(new PipelineSecretReference("SQL_PASSWORD", "sqlserver"));
        references.ShouldContain(new PipelineSecretReference("ORACLE_USER", "oracle"));
        references.ShouldContain(new PipelineSecretReference("ORACLE_PASSWORD", "oracle"));
        references.ShouldContain(new PipelineSecretReference("MONGO_URI", "mongo"));
    }

    [TestMethod]
    public void InProvider_WhenPluginConfigContainsSecretReferences_ThenReturnsOnlyNamesAndBlockId()
    {
        var plugin = new PluginProviderRecord("plugin-source", "example.module", "source", 1,
            System.Text.Json.JsonDocument.Parse("{\"credential\":\"${secret.PASSWORD}\",\"other\":\"${secret.TOKEN}\"}").RootElement.Clone(),
            [new("id", ColumnTypeRecord.String)]);

        PipelineSecretReferences.InProvider(plugin).ShouldBe([
            new PipelineSecretReference("PASSWORD", "plugin-source"), new PipelineSecretReference("TOKEN", "plugin-source")]);
    }

    [TestMethod]
    public void InDocument_WhenPluginEnvironmentTextResolvesToSecretReference_ThenFindsTheEnvironmentScopedSecret()
    {
        var plugin = new PluginProviderRecord("plugin-source", "example.module", "source", 1,
            System.Text.Json.JsonDocument.Parse("{\"credential\":\"${env.PLUGIN_CREDENTIAL}\"}").RootElement.Clone(),
            [new("id", ColumnTypeRecord.String)]);
        var document = new DocumentRecord("Plugin", new(1, [new ReadRecord("read", plugin),
            new WriteRecord("write", new CsvProviderRecord("csv", "out.csv", []))]),
            System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new()
            {
                ["test"] = new() { ["PLUGIN_CREDENTIAL"] = "${secret.PASSWORD}" },
                ["other"] = new() { ["PLUGIN_CREDENTIAL"] = "not-a-secret" }
            });

        PipelineSecretReferences.InDocument(document, "test").ShouldContain(new PipelineSecretReference("PASSWORD", "plugin-source"));
        PipelineSecretReferences.InDocument(document, "other").ShouldNotContain(reference => reference.Name == "PASSWORD");
    }

    [TestMethod]
    public void TryParse_WhenReferenceIsMalformed_ThenRejectsIt()
    {
        PipelineSecretReferences.TryParse("${secret.DB_PASSWORD}", out var name).ShouldBeTrue();
        name.ShouldBe("DB_PASSWORD");
        PipelineSecretReferences.TryParse("${secret.}", out _).ShouldBeFalse();
        PipelineSecretReferences.TryParse("${secret.DB-PASSWORD}", out _).ShouldBeFalse();
        PipelineSecretReferences.TryParse("${env.DB_PASSWORD}", out _).ShouldBeFalse();
    }

    [TestMethod]
    public void InDocument_WhenAuthenticationModeChangesByEnvironment_ThenReturnsOnlyActiveCredentials()
    {
        var document = new DocumentRecord("Test", new(1, [
            new ReadRecord("read", new ApiProviderRecord("api", "https://example.test", [], Authentication: "${env.API_AUTH}",
                Token: "${secret.API_TOKEN}")),
            new WriteRecord("write", new CsvProviderRecord("csv", "out.csv", []))
        ]), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new()
        {
            ["test"] = new() { ["API_AUTH"] = "none" },
            ["production"] = new() { ["API_AUTH"] = "bearer" }
        });

        PipelineSecretReferences.InDocument(document, "test").ShouldNotContain(reference => reference.Name == "API_TOKEN");
        PipelineSecretReferences.InDocument(document, "production").ShouldContain(reference => reference.Name == "API_TOKEN");
    }

    [TestMethod]
    public void InDocument_WhenAuthenticationIsResolved_ThenUsesTheSameActiveFieldsAsExecution()
    {
        var provider = new ApiProviderRecord("api", "https://example.test", [], Authentication: "${env.API_AUTH}",
            Username: "${secret.USER}", Password: "${secret.PASSWORD}", Token: "${secret.TOKEN}",
            Headers: new() { ["X-Key"] = "${secret.HEADER}" });
        var document = new DocumentRecord("Test", new(1, [
            new ReadRecord("read", provider),
            new WriteRecord("write", new CsvProviderRecord("csv", "out.csv", []))
        ]), System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new()
        {
            ["production"] = new() { ["API_AUTH"] = "basic" }
        });
        var expected = new[]
        {
            new PipelineSecretReference("USER", "api"), new PipelineSecretReference("PASSWORD", "api"),
            new PipelineSecretReference("HEADER", "api")
        };

        PipelineSecretReferences.InDocument(document, "production").ShouldBe(expected, ignoreOrder: true);
        PipelineSecretReferences.InProvider(provider with { Authentication = "basic" }).ShouldBe(expected, ignoreOrder: true);
    }

    [TestMethod]
    public void InDocument_WhenEnvironmentExpressionComposesSecretIntoProviderText_ThenFindsTheSecret()
    {
        var provider = new KafkaProviderRecord("kafka", "broker:9092", "events", "worker", [],
            Password: "${env.CREDENTIAL}");
        var expression = new TextConcatRecord("join", new TextLiteralRecord("prefix", "token="),
            new TextSecretRecord("secret", "KAFKA_PASSWORD"));
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", provider),
            new WriteRecord("write", new CsvProviderRecord("out", "out.csv", []))
        ], EnvironmentExpressions: [new("production", "CREDENTIAL", expression)]);
        var document = new DocumentRecord("Composed", definition, System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(),
            new() { ["production"] = new() });

        PipelineSecretReferences.InDocument(document, "production")
            .ShouldContain(new PipelineSecretReference("KAFKA_PASSWORD", "Environment.production.CREDENTIAL"));
    }

    [TestMethod]
    public void InExecution_WhenVariableComposesEnvironmentSecret_ThenFindsTheSecret()
    {
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "in.csv", [])),
            new WriteRecord("write", new CsvProviderRecord("destination", "out.csv", []))
        ]);
        var environmentExpressions = new[]
        {
            new EnvironmentExpressionRecord("production", "TOKEN",
                new TextConcatRecord("secret-expression", new TextLiteralRecord("prefix", "prefix-"),
                    new TextSecretRecord("secret", "API_TOKEN")))
        };
        var variableExpressions = new[]
        {
            new VariableRecord("Authorization", new TextConcatRecord("variable-expression",
                new TextLiteralRecord("bearer-prefix", "Bearer "),
                new TextEnvironmentRecord("environment-reference", "TOKEN")))
        };

        PipelineSecretReferences.InExecution(definition, null, environmentExpressions, variableExpressions)
            .ShouldContain(new PipelineSecretReference("API_TOKEN", "Environment.production.TOKEN"));
    }
}
