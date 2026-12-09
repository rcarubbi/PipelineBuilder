using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Providers;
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

        PipelineSecretReferences.InDocument(document, "production").ToArray().ShouldBe(expected, ignoreOrder: true);
        PipelineSecretReferences.InProvider(provider with { Authentication = "basic" }).ToArray().ShouldBe(expected, ignoreOrder: true);
    }
}
