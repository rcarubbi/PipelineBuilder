using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Infrastructure.Persistence;
using RabbitMQ.Client;
using Shouldly;
using Testcontainers.RabbitMq;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
[TestCategory("Docker")]
public sealed class RabbitMqProviderTests
{
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-alpine")
        .WithUsername("pipelinebuilder")
        .WithPassword("test-password")
        .Build();
    private readonly CancellationToken _ct = new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token;
    private string _root = "";
    private string _secretName = "";
    private string? _previousAllowedHosts;
    private IReadOnlyDictionary<string, string> _secrets = new Dictionary<string, string>(StringComparer.Ordinal);
    private MessageDataProvider _connection = null!;
    private PipelineFiles _files = null!;
    private HttpClient _http = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        await _rabbit.StartAsync(_ct);
        var uri = new Uri(_rabbit.GetConnectionString());
        _secretName = $"PIPELINE_TEST_RABBIT_{Guid.NewGuid():N}";
        _previousAllowedHosts = Environment.GetEnvironmentVariable("PipelineRabbitMq__AllowedHosts");
        _secrets = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [_secretName] = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[1])
        };
        Environment.SetEnvironmentVariable("PipelineRabbitMq__AllowedHosts", uri.Host);
        _connection = new MessageDataProvider("rabbit", uri.Host, uri.Port.ToString(), Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[0]),
            $"${{secret.{_secretName}}}", Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')) is { Length: 0 } ? "/" :
                Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')), "", "", "", []);

        _root = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "input"));
        Directory.CreateDirectory(Path.Combine(_root, "output"));
        var options = Options.Create(new PipelineFileOptions { InputRoot = "input", OutputRoot = "output" });
        _http = new HttpClient(new ApiRequestAuthenticationHandler
        {
            InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false }
        });
        _files = new PipelineFiles(new ServerPaths(options, new TestEnvironment { ContentRootPath = _root }),
            Polly.ResiliencePipeline.Empty, new PipelineApiClient(_http, Options.Create(new PipelineApiOptions())));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        _http?.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        Environment.SetEnvironmentVariable("PipelineRabbitMq__AllowedHosts", _previousAllowedHosts);
        await _rabbit.DisposeAsync();
    }

    private Task<ExecutionResultRecord> Execute(Guid runId, DefinitionRecord definition,
        Func<CancellationToken, Task<bool>> isCancelled, Func<CancellationToken, Task<bool>>? isStopRequested,
        Func<StepExecutionLogRecord, CancellationToken, Task>? recordStepLog, CancellationToken ct) =>
        _files.Execute(runId, definition, "", new Dictionary<string, string>(), [], [], _secrets,
            isCancelled, isStopRequested, recordStepLog, ct);

    [TestMethod]
    public async Task Read_WhenValidMessagesArrive_ThenWritesRowsAndAcknowledgesAfterBatchCommit()
    {
        var queue = $"read-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, """{"id":1}""");
            await Publish(setup.Channel, queue, """{"id":2}""");
        }
        var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64) };
        var read = _connection with
        {
            Queue = queue, Schema = schema.Select(column => column.MapTo()).ToArray(),
            AcknowledgmentMode = "AfterDownstreamCommit", IdleTimeoutMilliseconds = 100
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), BatchSize: 2),
            new WriteRecord("write", new CsvProviderRecord("output", "messages.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await Execute(runId, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(2);
        var output = Path.Combine(_root, "output", "runs", runId.ToString("N"), "messages_1.csv");
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("id\r\n1\r\n2\r\n");
        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(queue, _ct)).MessageCount.ShouldBe(0u);
    }

    [TestMethod]
    public async Task Read_WhenQueueBecomesIdleWithPartialBatch_ThenFlushesAndAcknowledgesIt()
    {
        var queue = $"partial-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, """{"id":3}""");
        }
        var read = _connection with
        {
            Queue = queue, Schema = [new Column("id", ColumnType.Int64)],
            IdleTimeoutMilliseconds = 100
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), BatchSize: 10, MaxBatchIntervalMilliseconds: 100),
            new WriteRecord("write", new CsvProviderRecord("output", "partial.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await Execute(runId, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsWritten.ShouldBe(1);
        var file = Path.Combine(_root, "output", "runs", runId.ToString("N"), "partial_1.csv");
        (await File.ReadAllTextAsync(file, _ct)).ShouldBe("id\r\n3\r\n");
        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(queue, _ct)).MessageCount.ShouldBe(0u);
    }

    [TestMethod]
    public async Task Read_WhenMaxRecordsReached_ThenLeavesFollowingMessageQueued()
    {
        var queue = $"limit-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, """{"id":1}""");
            await Publish(setup.Channel, queue, """{"id":2}""");
        }
        var read = _connection with { Queue = queue, Schema = [new Column("id", ColumnType.Int64)] };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), MaxRecords: 1, BatchSize: 1),
            new WriteRecord("write", new CsvProviderRecord("output", "limited.csv", [], HasHeader: true))
        ]);

        (await Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false), null, null, _ct)).RowsRead.ShouldBe(1);

        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(queue, _ct)).MessageCount.ShouldBe(1u);
    }

    [TestMethod]
    public async Task Read_WhenWhilePredicateFails_ThenAcknowledgesMarkerAndRedeliversPrefetchedTail()
    {
        var queue = $"predicate-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, """{"id":1}""");
            await Publish(setup.Channel, queue, """{"id":2}""");
            await Publish(setup.Channel, queue, """{"id":3}""");
        }
        var read = _connection with
        {
            Queue = queue, Schema = [new Column("id", ColumnType.Int64)],
            IdleTimeoutMilliseconds = 60_000
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), new RowReadCriteriaRecord(new ComparisonRecord("id", "greaterOrEqual", "2")), BatchSize: 10),
            new WriteRecord("write", new CsvProviderRecord("output", "predicate.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await Execute(runId, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsWritten.ShouldBe(1);
        var output = Path.Combine(_root, "output", "runs", runId.ToString("N"), "predicate_1.csv");
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("id\r\n1\r\n");
        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(queue, _ct)).MessageCount.ShouldBe(1u);
        var tail = await verify.Channel.BasicGetAsync(queue, autoAck: true, cancellationToken: _ct);
        tail.ShouldNotBeNull();
        JsonDocument.Parse(tail.Body.ToArray()).RootElement.GetProperty("id").GetInt64().ShouldBe(3);
    }

    [TestMethod]
    public async Task Read_WhenWarnAndSkipSeesMalformedMessage_ThenRejectsItAndContinues()
    {
        var queue = $"skip-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, "not-json");
            await Publish(setup.Channel, queue, """{"id":7}""");
        }
        var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64) };
        var read = _connection with
        {
            Queue = queue, Schema = schema.Select(column => column.MapTo()).ToArray(),
            InvalidMessageBehavior = "WarnAndSkip", IdleTimeoutMilliseconds = 100
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), BatchSize: 2),
            new WriteRecord("write", new CsvProviderRecord("output", "valid.csv", [], HasHeader: true))
        ]);

        var result = await Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsRead.ShouldBe(2);
        result.RowsRejected.ShouldBe(1);
        result.RowsWritten.ShouldBe(1);
        var output = Directory.GetFiles(Path.Combine(_root, "output", "runs"), "valid_1.csv", SearchOption.AllDirectories).Single();
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("id\r\n7\r\n");
    }

    [TestMethod]
    public async Task Read_WhenInvalidMessageFails_ThenRejectsWithoutRequeue()
    {
        var queue = $"invalid-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, """{"other":1}""");
        }
        var read = _connection with { Queue = queue, Schema = [new Column("id", ColumnType.Int64)] };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), BatchSize: 1),
            new WriteRecord("write", new CsvProviderRecord("output", "never.csv", [], HasHeader: true))
        ]);

        await Should.ThrowAsync<PipelineDataException>(() =>
            Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false), null, null, _ct));

        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(queue, _ct)).MessageCount.ShouldBe(0u);
    }

    [TestMethod]
    public async Task Read_WhenDeadLetterExchangeConfigured_ThenInvalidMessageIsDeadLettered()
    {
        var queue = $"dead-letter-{Guid.NewGuid():N}";
        var deadLetter = $"dead-letter-target-{Guid.NewGuid():N}";
        var deadLetterExchange = $"dead-letter-exchange-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.ExchangeDeclareAsync(deadLetterExchange, ExchangeType.Direct, durable: true, autoDelete: false,
                arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueDeclareAsync(deadLetter, durable: true, exclusive: false, autoDelete: false,
                arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueBindAsync(deadLetter, deadLetterExchange, "dead", arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    ["x-dead-letter-exchange"] = deadLetterExchange,
                    ["x-dead-letter-routing-key"] = "dead"
                }, cancellationToken: _ct);
            await Publish(setup.Channel, queue, "not-json");
        }
        var read = _connection with
        {
            Queue = queue, Schema = [new Column("id", ColumnType.Int64)], InvalidMessageBehavior = "WarnAndSkip"
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), BatchSize: 1),
            new WriteRecord("write", new CsvProviderRecord("output", "dead-letter.csv", [], HasHeader: true))
        ]);

        await Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false), null, null, _ct);

        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(queue, _ct)).MessageCount.ShouldBe(0u);
        var dead = await verify.Channel.BasicGetAsync(deadLetter, autoAck: true, cancellationToken: _ct);
        dead.ShouldNotBeNull();
        Encoding.UTF8.GetString(dead.Body.Span).ShouldBe("not-json");
    }

    [TestMethod]
    public async Task Read_WhenUnbatchedAndOnReceipt_ThenWritesNoBoundaryRecords()
    {
        var queue = $"unbatched-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, queue, """{"id":1}""");
            await Publish(setup.Channel, queue, """{"id":2}""");
        }
        var read = _connection with
        {
            Queue = queue, Schema = [new Column("id", ColumnType.Int64)],
            AcknowledgmentMode = "OnReceipt", IdleTimeoutMilliseconds = 100
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read)),
            new WriteRecord("write", new CsvProviderRecord("output", "plain.csv", [], HasHeader: true))
        ]);
        var runId = Guid.NewGuid();

        var result = await Execute(runId, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsWritten.ShouldBe(2);
        var output = Path.Combine(_root, "output", "runs", runId.ToString("N"), "plain.csv");
        (await File.ReadAllTextAsync(output, _ct)).ShouldBe("id\r\n1\r\n2\r\n");
    }

    [TestMethod]
    public async Task Write_WhenExchangeRoutesMessage_ThenPublishesPersistentPlainJson()
    {
        var exchange = $"exchange-{Guid.NewGuid():N}";
        var queue = $"write-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "source.csv"), "id\n9\n", _ct);
        await using (var setup = await Connect())
        {
            await setup.Channel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true, autoDelete: false, arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueBindAsync(queue, exchange, "items", arguments: null, cancellationToken: _ct);
        }
        var output = _connection with { Exchange = exchange, RoutingKey = "items" };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "source.csv", [new("id", ColumnTypeRecord.Int64)])),
            new WriteRecord("write", MapProvider(output))
        ]);

        var result = await Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsWritten.ShouldBe(1);
        await using var verify = await Connect();
        var message = await verify.Channel.BasicGetAsync(queue, autoAck: true, cancellationToken: _ct);
        message.ShouldNotBeNull();
        JsonDocument.Parse(message.Body.ToArray()).RootElement.GetProperty("id").GetInt64().ShouldBe(9);
        message.BasicProperties.Persistent.ShouldBeTrue();
    }

    [TestMethod]
    public async Task Write_WhenRunningAggregatePublishesUpdates_ThenSendsVersionedEnvelope()
    {
        var exchange = $"updates-{Guid.NewGuid():N}";
        var queue = $"updates-q-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "update-source.csv"), "region,amount\nwest,3\nwest,4\n", _ct);
        await using (var setup = await Connect())
        {
            await setup.Channel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true, autoDelete: false, arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await setup.Channel.QueueBindAsync(queue, exchange, "updates", arguments: null, cancellationToken: _ct);
        }
        var output = _connection with { Id = "rabbit-output", Exchange = exchange, RoutingKey = "updates", PublishUpdateEvents = true };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "update-source.csv", [
                new("region", ColumnTypeRecord.String), new("amount", ColumnTypeRecord.Int64)
            ]), BatchSize: 2),
            new GroupAggregateRecord("aggregate", ["region"], [
                new("Sum", "amount", new("total", ColumnTypeRecord.Int64))
            ], Mode: "running"),
            new WriteRecord("write", MapProvider(output))
        ]);
        var runId = Guid.NewGuid();
        var issues = PipelineValidation.Analyze(definition.MapTo()).Issues;
        issues.ShouldBeEmpty(string.Join("; ", issues.Select(issue => issue.Message)));

        var result = await Execute(runId, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsWritten.ShouldBe(1);
        await using var verify = await Connect();
        var message = await verify.Channel.BasicGetAsync(queue, autoAck: true, cancellationToken: _ct);
        message.ShouldNotBeNull();
        using var envelope = JsonDocument.Parse(message.Body.ToArray());
        envelope.RootElement.GetProperty("version").GetInt32().ShouldBe(1);
        envelope.RootElement.GetProperty("eventType").GetString().ShouldBe("update");
        envelope.RootElement.GetProperty("runId").GetGuid().ShouldBe(runId);
        envelope.RootElement.GetProperty("groupKey").GetString().ShouldBe("west");
        envelope.RootElement.GetProperty("batchSequence").GetInt64().ShouldBe(1);
        envelope.RootElement.GetProperty("data").GetProperty("total").GetInt64().ShouldBe(7);
    }

    [TestMethod]
    [DataRow("AfterDownstreamCommit", 1u)]
    [DataRow("OnReceipt", 0u)]
    public async Task Write_WhenMessageIsUnroutable_ThenAppliesConfiguredAcknowledgmentMode(string acknowledgmentMode, uint remainingInputMessages)
    {
        var inputQueue = $"input-{Guid.NewGuid():N}";
        var exchange = $"unroutable-{Guid.NewGuid():N}";
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "source.csv"), "id\n11\n", _ct);
        await using (var setup = await Connect())
        {
            await setup.Channel.QueueDeclareAsync(inputQueue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
            await setup.Channel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true, autoDelete: false, arguments: null, cancellationToken: _ct);
            await Publish(setup.Channel, inputQueue, """{"id":11}""");
        }
        var schema = new[] { new ColumnRecord("id", ColumnTypeRecord.Int64) };
        var source = _connection with
        {
            Id = "source-rabbit", Queue = inputQueue, Schema = schema.Select(column => column.MapTo()).ToArray(),
            IdleTimeoutMilliseconds = 100, AcknowledgmentMode = acknowledgmentMode
        };
        var sink = _connection with { Id = "sink-rabbit", Exchange = exchange, RoutingKey = "unbound-key" };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(source), BatchSize: 1),
            new WriteRecord("write", MapProvider(sink))
        ]);
        ((MessageDataProvider)((ReadStep)definition.MapTo().Steps[0]).Provider).AcknowledgmentMode.ShouldBe(acknowledgmentMode);

        var error = await Should.ThrowAsync<PipelineDataException>(() =>
            Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false), null, null, _ct));
        error.Message.ShouldContain("RabbitMQ publish failed");
        error.InnerException.ShouldBeAssignableTo<Exception>();

        await using var verify = await Connect();
        (await verify.Channel.QueueDeclarePassiveAsync(inputQueue, _ct)).MessageCount.ShouldBe(remainingInputMessages);
        if (remainingInputMessages == 0) return;
        var redelivered = await verify.Channel.BasicGetAsync(inputQueue, autoAck: true, cancellationToken: _ct);
        redelivered.ShouldNotBeNull();
        JsonDocument.Parse(redelivered.Body.ToArray()).RootElement.GetProperty("id").GetInt64().ShouldBe(11);
    }

    [TestMethod]
    public async Task Read_WhenStopRequestedBeforeDelivery_ThenCompletesAcceptedBatchWithoutFailing()
    {
        var queue = $"stop-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                arguments: null, cancellationToken: _ct);
        var read = _connection with { Queue = queue, Schema = [new Column("id", ColumnType.Int64)] };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), new ManualStopReadCriteriaRecord(), BatchSize: 10),
            new WriteRecord("write", new CsvProviderRecord("output", "stopped-empty.csv", [], HasHeader: true))
        ]);

        var result = await Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false),
            _ => Task.FromResult(true), null, _ct);

        result.RowsRead.ShouldBe(0);
        result.RowsWritten.ShouldBe(0);
    }

    [TestMethod]
    public async Task Read_WhenUntilStoppedAndIdle_ThenStopsWithoutWaitingForAnotherMessage()
    {
        var queue = $"idle-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: _ct);
        var read = _connection with
        {
            Queue = queue, Schema = [new Column("id", ColumnType.Int64)],
            AcknowledgmentMode = "OnReceipt", IdleTimeoutMilliseconds = 60_000
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), new ManualStopReadCriteriaRecord(), BatchSize: 1),
            new WriteRecord("write", new CsvProviderRecord("output", "idle.csv", []))
        ]);
        var checks = 0;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await Execute(Guid.NewGuid(), definition, _ => Task.FromResult(false),
            _ => Task.FromResult(Interlocked.Increment(ref checks) > 5), null, limit.Token);

        result.RowsRead.ShouldBe(0);
        result.RowsWritten.ShouldBe(0);
        limit.IsCancellationRequested.ShouldBeFalse();
    }

    [TestMethod]
    public async Task Read_WhenRunIsInterruptedWhileWaiting_ThenCancelsThePendingRead()
    {
        var queue = $"interrupted-{Guid.NewGuid():N}";
        await using (var setup = await Connect())
            await setup.Channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                arguments: null, cancellationToken: _ct);
        var read = _connection with
        {
            Queue = queue, Schema = [new Column("id", ColumnType.Int64)],
            AcknowledgmentMode = "OnReceipt", IdleTimeoutMilliseconds = 60_000
        };
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", MapProvider(read), new ManualStopReadCriteriaRecord(), BatchSize: 10),
            new WriteRecord("write", new CsvProviderRecord("output", "interrupted.csv", []))
        ]);
        var checks = 0;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await Should.ThrowAsync<OperationCanceledException>(() => Execute(Guid.NewGuid(), definition,
            _ => Task.FromResult(Interlocked.Increment(ref checks) > 0), _ => Task.FromResult(false), null, limit.Token));

        limit.IsCancellationRequested.ShouldBeFalse();
        checks.ShouldBeGreaterThan(0);
    }

    private static RabbitMqProviderRecord MapProvider(MessageDataProvider provider) => new(provider.Id, provider.Host, provider.Port,
        provider.Username, provider.Password, provider.VirtualHost, provider.Queue, provider.Exchange, provider.RoutingKey,
        provider.Schema.Select(column => column.MapTo()).ToArray(), provider.IdleTimeoutMilliseconds,
        provider.AcknowledgmentMode, provider.InvalidMessageBehavior, provider.SslEnabled, provider.PublishUpdateEvents);

    private async Task<RabbitSession> Connect()
    {
        var factory = new ConnectionFactory
        {
            HostName = _connection.Host, Port = int.Parse(_connection.Port), UserName = _connection.Username,
            Password = _secrets[_secretName], VirtualHost = _connection.VirtualHost
        };
        var connection = await factory.CreateConnectionAsync(_ct);
        var channel = await connection.CreateChannelAsync(cancellationToken: _ct);
        return new(connection, channel);
    }

    private async Task Publish(IChannel channel, string queue, string body)
    {
        await channel.BasicPublishAsync("", queue, mandatory: false,
            basicProperties: new BasicProperties { Persistent = true, ContentType = "application/json" },
            body: Encoding.UTF8.GetBytes(body), cancellationToken: _ct);
    }

    private sealed class RabbitSession(IConnection connection, IChannel channel) : IAsyncDisposable
    {
        public IChannel Channel => channel;

        public async ValueTask DisposeAsync()
        {
            if (channel.IsOpen) await channel.CloseAsync();
            await channel.DisposeAsync();
            if (connection.IsOpen) await connection.CloseAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = nameof(RabbitMqProviderTests);
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
