using System.Text;
using Confluent.Kafka;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed class KafkaConfigurationTests
{
    private static readonly KafkaDataProvider Provider = new("kafka", "example.com:9092", "events", "group",
        [new Column("id", ColumnType.Int64)]);

    [TestMethod]
    public void Create_WhenSaslSslConfigured_ThenResolvesSecretAndDisablesTopicCreation()
    {
        var provider = Provider with { SecurityProtocol = "SaslSsl", SaslMechanism = "ScramSha512",
            Username = "user", Password = "${secret.KAFKA_PASSWORD}" };
        var config = KafkaConnection.Create(provider, new Dictionary<string, string> { ["KAFKA_PASSWORD"] = "password" });
        config.SecurityProtocol.ShouldBe(SecurityProtocol.SaslSsl);
        config.SaslMechanism.ShouldBe(SaslMechanism.ScramSha512);
        config.SaslPassword.ShouldBe("password");
        config.Get("allow.auto.create.topics").ShouldBe("false");
    }

    [TestMethod]
    public void Create_WhenUsedByProducerAndConsumer_ThenConfigurationIsAccepted()
    {
        var config = KafkaConnection.Create(Provider, new Dictionary<string, string>());
        using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig(config)).Build();
        using var consumer = new ConsumerBuilder<Ignore, byte[]>(new ConsumerConfig(config) { GroupId = "group" }).Build();
        producer.Name.ShouldNotBeNullOrWhiteSpace();
        consumer.Name.ShouldNotBeNullOrWhiteSpace();
    }

    [TestMethod]
    public void Parse_WhenMessageDoesNotMatchSchema_ThenFails()
    {
        var error = Should.Throw<PipelineDataException>(() =>
            RabbitMqInputReader.Parse(Encoding.UTF8.GetBytes("""{"other":1}"""), Provider.Schema, 1, Provider.Id, "Kafka"));
        error.Message.ShouldContain("Kafka message columns");
    }

    [TestMethod]
    public async Task ValidateHosts_WhenEndpointContainsCredentials_ThenRejects()
    {
        var previous = Environment.GetEnvironmentVariable(KafkaConnection.DiscoveryOptInSetting);
        try
        {
            Environment.SetEnvironmentVariable(KafkaConnection.DiscoveryOptInSetting, "true");
            var provider = Provider with { BootstrapServers = "user@localhost:9092" };
            var error = await Should.ThrowAsync<PipelineDataException>(() => KafkaConnection.ValidateHosts(provider, CancellationToken.None));
            error.Message.ShouldContain("host:port pairs");
        }
        finally { Environment.SetEnvironmentVariable(KafkaConnection.DiscoveryOptInSetting, previous); }
    }

    [TestMethod]
    public async Task ValidateHosts_WhenUnrestrictedDiscoveryIsNotEnabled_ThenRejectsBeforeConnecting()
    {
        var previous = Environment.GetEnvironmentVariable(KafkaConnection.DiscoveryOptInSetting);
        try
        {
            Environment.SetEnvironmentVariable(KafkaConnection.DiscoveryOptInSetting, null);
            var error = await Should.ThrowAsync<PipelineDataException>(() => KafkaConnection.ValidateHosts(Provider, CancellationToken.None));
            error.Message.ShouldContain(KafkaConnection.DiscoveryOptInSetting);
        }
        finally { Environment.SetEnvironmentVariable(KafkaConnection.DiscoveryOptInSetting, previous); }
    }
}
