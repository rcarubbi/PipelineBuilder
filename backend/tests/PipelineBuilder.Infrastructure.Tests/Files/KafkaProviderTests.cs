using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using Shouldly;
using Testcontainers.Kafka;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
[TestCategory("Docker")]
public sealed class KafkaProviderTests
{
    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.0.0").Build();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(90));
    private readonly IReadOnlyDictionary<string, string> _secrets = new Dictionary<string, string>();
    private string? _previousAllowedHosts;
    private string? _previousDiscovery;
    private KafkaDataProvider _provider = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        await _kafka.StartAsync(_timeout.Token);
        var bootstrap = _kafka.GetBootstrapAddress().Replace("PLAINTEXT://", "", StringComparison.OrdinalIgnoreCase);
        _previousAllowedHosts = Environment.GetEnvironmentVariable("PipelineKafka__AllowedHosts");
        _previousDiscovery = Environment.GetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery");
        Environment.SetEnvironmentVariable("PipelineKafka__AllowedHosts", new Uri("http://" + bootstrap).Host);
        Environment.SetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery", "true");
        _provider = new("kafka", bootstrap, $"test-{Guid.NewGuid():N}", $"group-{Guid.NewGuid():N}",
            [new Column("id", ColumnType.Int64)], InitialOffset: "Earliest", IdleTimeoutMilliseconds: 15000);
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrap }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = _provider.Topic, NumPartitions = 1, ReplicationFactor = 1 }]);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        Environment.SetEnvironmentVariable("PipelineKafka__AllowedHosts", _previousAllowedHosts);
        Environment.SetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery", _previousDiscovery);
        await _kafka.DisposeAsync();
        _timeout.Dispose();
    }

    [TestMethod]
    public async Task Read_WhenJsonIsSettled_ThenCommitsOffsetAndDoesNotRedeliver()
    {
        await Publish("""{"id":42}""");
        await using (var source = new KafkaRowSource(_provider, null, _secrets, null))
        {
            await source.Open(_timeout.Token);
            await using var rows = source.Read(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
            (await rows.MoveNextAsync()).ShouldBeTrue();
            rows.Current.Values!["id"].ShouldBe(42L);
            rows.Current.Settle.ShouldNotBeNull();
            await rows.Current.Settle(_timeout.Token);
        }
        CommittedOffset().ShouldBe(1);
    }

    [TestMethod]
    public async Task Read_WhenNotSettled_ThenMessageIsRedelivered()
    {
        await Publish("""{"id":7}""");
        await using (var source = new KafkaRowSource(_provider, null, _secrets, null))
        {
            await source.Open(_timeout.Token);
            await using var rows = source.Read(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
            (await rows.MoveNextAsync()).ShouldBeTrue();
            rows.Current.Values!["id"].ShouldBe(7L);
        }
        await using var retry = new KafkaRowSource(_provider, null, _secrets, null);
        await retry.Open(_timeout.Token);
        await using var redelivery = retry.Read(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
        (await redelivery.MoveNextAsync()).ShouldBeTrue();
        redelivery.Current.Values!["id"].ShouldBe(7L);
    }

    [TestMethod]
    public async Task Read_WhenOnReceipt_ThenCommitsBeforeReturningRow()
    {
        await Publish("""{"id":8}""");
        await using var source = new KafkaRowSource(_provider with { AcknowledgmentMode = "OnReceipt" }, null, _secrets, null);
        await source.Open(_timeout.Token);
        await using var rows = source.Read(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
        (await rows.MoveNextAsync()).ShouldBeTrue();
        rows.Current.Values!["id"].ShouldBe(8L);
        rows.Current.Settle.ShouldBeNull();
        CommittedOffset().ShouldBe(1);
    }

    [TestMethod]
    public async Task Read_WhenInvalidMessageIsSkipped_ThenReturnsRejectedRowAndContinues()
    {
        await Publish("invalid");
        await Publish("""{"id":9}""");
        await using var source = new KafkaRowSource(_provider with { InvalidMessageBehavior = "WarnAndSkip" }, null, _secrets, null);
        await source.Open(_timeout.Token);
        await using var rows = source.Read(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
        (await rows.MoveNextAsync()).ShouldBeTrue();
        rows.Current.Rejected.ShouldBeTrue();
        await rows.Current.Settle!(_timeout.Token);
        (await rows.MoveNextAsync()).ShouldBeTrue();
        rows.Current.Values!["id"].ShouldBe(9L);
        await rows.Current.Settle(_timeout.Token);
        CommittedOffset().ShouldBe(2);
    }

    [TestMethod]
    public async Task Read_WhenInvalidMessageFails_ThenLeavesOffsetUncommitted()
    {
        await Publish("invalid");
        await using (var source = new KafkaRowSource(_provider, null, _secrets, null))
        {
            await source.Open(_timeout.Token);
            await using var rows = source.Read(_timeout.Token).GetAsyncEnumerator(_timeout.Token);
            await Should.ThrowAsync<PipelineDataException>(async () => await rows.MoveNextAsync());
        }
        CommittedOffset().ShouldBe(Offset.Unset.Value);
    }

    [TestMethod]
    public async Task Write_WhenRowHasKey_ThenPublishesJsonAndSettlesBoundary()
    {
        var settled = false;
        async IAsyncEnumerable<PipelineRow> Rows()
        {
            yield return new(new Dictionary<string, object?> { ["id"] = 12L }, 1);
            yield return PipelineRow.Boundary(1, _ => { settled = true; return Task.CompletedTask; });
            await Task.CompletedTask;
        }
        var count = await KafkaOutputWriter.Write(_provider with { KeyColumn = "id" }, _provider.Schema, Rows(),
            Guid.NewGuid(), _secrets, _ => Task.FromResult(false), _timeout.Token);
        count.ShouldBe(1);
        settled.ShouldBeTrue();
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _provider.BootstrapServers, GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe(_provider.Topic);
        var message = consumer.Consume(_timeout.Token);
        message.Message.Key.ShouldBe("12");
        using var json = JsonDocument.Parse(message.Message.Value);
        json.RootElement.GetProperty("id").GetInt64().ShouldBe(12);
        consumer.Close();
    }

    [TestMethod]
    public async Task Write_WhenKeyIsMissingOrNull_ThenPublishesWithoutKey()
    {
        var schema = new[] { new Column("id", ColumnType.Int64, Nullable: true), new Column("name", ColumnType.String) };
        static async IAsyncEnumerable<PipelineRow> Rows()
        {
            yield return new(new Dictionary<string, object?> { ["name"] = "missing" }, 1);
            yield return new(new Dictionary<string, object?> { ["id"] = null, ["name"] = "null" }, 2);
            await Task.CompletedTask;
        }

        var count = await KafkaOutputWriter.Write(_provider with { KeyColumn = "id" }, schema, Rows(),
            Guid.NewGuid(), _secrets, _ => Task.FromResult(false), _timeout.Token);

        count.ShouldBe(2);
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _provider.BootstrapServers, GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe(_provider.Topic);
        var first = consumer.Consume(_timeout.Token);
        var second = consumer.Consume(_timeout.Token);
        first.Message.Key.ShouldBeNull();
        second.Message.Key.ShouldBeNull();
        using var firstBody = JsonDocument.Parse(first.Message.Value);
        using var secondBody = JsonDocument.Parse(second.Message.Value);
        firstBody.RootElement.GetProperty("name").GetString().ShouldBe("missing");
        firstBody.RootElement.TryGetProperty("id", out _).ShouldBeFalse();
        secondBody.RootElement.GetProperty("id").ValueKind.ShouldBe(JsonValueKind.Null);
        consumer.Close();
    }

    [TestMethod]
    public async Task Write_WhenNonKeyColumnIsMissing_ThenFails()
    {
        var schema = new[] { new Column("id", ColumnType.Int64), new Column("name", ColumnType.String) };
        static async IAsyncEnumerable<PipelineRow> Rows()
        {
            yield return new(new Dictionary<string, object?> { ["id"] = 1L }, 1);
            await Task.CompletedTask;
        }

        var error = await Should.ThrowAsync<PipelineDataException>(() => KafkaOutputWriter.Write(
            _provider with { KeyColumn = "id" }, schema, Rows(), Guid.NewGuid(), _secrets,
            _ => Task.FromResult(false), _timeout.Token));
        error.Message.ShouldContain("name");
    }

    private async Task Publish(string value)
    {
        using var producer = new ProducerBuilder<Null, byte[]>(new ProducerConfig { BootstrapServers = _provider.BootstrapServers }).Build();
        await producer.ProduceAsync(_provider.Topic, new Message<Null, byte[]> { Value = Encoding.UTF8.GetBytes(value) }, _timeout.Token);
    }

    private long CommittedOffset()
    {
        using var consumer = new ConsumerBuilder<Ignore, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _provider.BootstrapServers, GroupId = _provider.GroupId,
            EnableAutoCommit = false
        }).Build();
        return consumer.Committed([new TopicPartition(_provider.Topic, new Partition(0))], TimeSpan.FromSeconds(10)).Single().Offset.Value;
    }
}
