using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
public sealed class StoredJsonTests
{
    private const string Rabbit = """{ "providerType": "rabbitmq", "id": "p", "host": "h", "port": "5672", "username": "u", "password": "", "virtualHost": "/", "queue": "q", "exchange": "", "routingKey": "", "schema": [] }""";

    [TestMethod]
    public void DeserializeDocument_When_MessageTriggerHasSupportedProvider_Then_KeepsTrigger()
    {
        var document = StoredJson.DeserializeDocument(Document($$"""[{ "type": "reactiveStart", "id": "t", "environments": ["dev"], "provider": {{Rabbit}} }]"""));

        document.Triggers.ShouldHaveSingleItem().ShouldBeOfType<ReactiveStartTriggerRecord>().Id.ShouldBe("t");
    }

    [TestMethod]
    public void DeserializeDocument_When_ReactiveTriggerUsesKafka_Then_PreservesProviderSettings()
    {
        var document = StoredJson.DeserializeDocument(Document("""
            [{ "type": "reactiveStart", "id": "t", "environments": ["dev"],
               "provider": { "providerType": "kafka", "id": "k", "bootstrapServers": "broker:9092",
                 "topic": "events", "groupId": "consumers", "schema": [],
                 "securityProtocol": "SaslSsl", "saslMechanism": "ScramSha256",
                 "username": "user", "password": "${secret.KAFKA}", "initialOffset": "Earliest" } }]
            """));

        var trigger = document.Triggers.ShouldHaveSingleItem().ShouldBeOfType<ReactiveStartTriggerRecord>();
        var kafka = trigger.Provider.ShouldBeOfType<KafkaProviderRecord>();
        kafka.BootstrapServers.ShouldBe("broker:9092");
        kafka.Topic.ShouldBe("events");
        kafka.GroupId.ShouldBe("consumers");
        kafka.Password.ShouldBe("${secret.KAFKA}");
        kafka.InitialOffset.ShouldBe("Earliest");
    }

    [TestMethod]
    public void DeserializeDocument_When_MessageTriggerHasUnknownProviderType_Then_DropsOnlyThatTrigger()
    {
        var document = StoredJson.DeserializeDocument(Document($$"""
            [
              { "type": "reactiveStop", "id": "bad", "environments": ["dev"], "provider": { "providerType": "future", "id": "p" } },
              { "type": "reactiveStop", "id": "good", "environments": ["dev"], "provider": {{Rabbit}} }
            ]
            """));

        document.Name.ShouldBe("Example");
        document.Triggers.ShouldHaveSingleItem().Id.ShouldBe("good");
    }

    [TestMethod]
    public void DeserializeDocument_When_TriggerTypeIsUnknown_Then_DropsOnlyThatTrigger()
    {
        var document = StoredJson.DeserializeDocument(Document("""
            [
              { "type": "future", "id": "x", "environments": [] },
              { "type": "schedule", "id": "s", "schedule": "daily", "environments": ["dev"] }
            ]
            """));

        document.Triggers.ShouldHaveSingleItem().ShouldBeOfType<ScheduleTriggerRecord>();
    }

    [TestMethod]
    public void DeserializeDocument_When_StepTypeIsUnknown_Then_ReturnsInvalidDocument()
    {
        var json = Document("[]").Replace("\"steps\": []", "\"steps\": [{ \"type\": \"future\", \"id\": \"x\" }]");

        var document = StoredJson.DeserializeDocument(json);

        document.Name.ShouldBe("Invalid pipeline document");
    }

    [TestMethod]
    public void DeserializeDocument_When_ProviderStepHasUnknownProviderType_Then_ReturnsInvalidDocument()
    {
        var json = Document("[]").Replace("\"steps\": []",
            "\"steps\": [{ \"type\": \"read\", \"id\": \"r\", \"provider\": { \"providerType\": \"future\", \"id\": \"p\" } }]");

        StoredJson.DeserializeDocument(json).Name.ShouldBe("Invalid pipeline document");
    }

    private static string Document(string triggers) => $$"""
        { "name": "Example", "definition": { "formatVersion": 1, "steps": [] }, "workspace": {}, "environments": { "dev": {} }, "triggers": {{triggers}} }
        """;
}
