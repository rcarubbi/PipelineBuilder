using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class KafkaConnection
{
    internal const string AllowedHostsSetting = "PipelineKafka__AllowedHosts";
    internal const string DiscoveryOptInSetting = "PipelineKafka__AllowUnrestrictedBrokerDiscovery";

    internal static async Task ValidateHosts(KafkaDataProvider provider, CancellationToken ct)
    {
        // The .NET client cannot filter metadata-discovered broker sockets. Opt-in only after
        // network policy restricts egress; validating bootstrap DNS alone is not sufficient.
        if (!string.Equals(Environment.GetEnvironmentVariable(DiscoveryOptInSetting), "true", StringComparison.OrdinalIgnoreCase))
            throw new PipelineDataException($"Kafka broker discovery is unrestricted. Restrict network egress and explicitly set {DiscoveryOptInSetting}=true.", provider.Id);
        var servers = provider.BootstrapServers.Split(',', StringSplitOptions.TrimEntries);
        foreach (var server in servers)
        {
            if (!Uri.TryCreate("http://" + server, UriKind.Absolute, out var uri) ||
                uri.UserInfo.Length != 0 || uri.IsDefaultPort || uri.Port is < 1 or > 65535 ||
                uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new PipelineDataException("Kafka bootstrap servers must be host:port pairs.", provider.Id);
            await RabbitMqConnection.ValidateHost(uri.Host.Trim('[', ']'), provider.Id, ct, AllowedHostsSetting);
        }
    }

    internal static ClientConfig Create(KafkaDataProvider provider, IReadOnlyDictionary<string, string> secrets)
    {
        var config = new ClientConfig
        {
            BootstrapServers = provider.BootstrapServers,
            SecurityProtocol = provider.SecurityProtocol switch
            {
                "Plaintext" => SecurityProtocol.Plaintext,
                "Ssl" => SecurityProtocol.Ssl,
                "SaslPlaintext" => SecurityProtocol.SaslPlaintext,
                "SaslSsl" => SecurityProtocol.SaslSsl,
                _ => throw new PipelineDataException("Unsupported Kafka security protocol.", provider.Id)
            }
        };
        if (provider.SecurityProtocol is "SaslPlaintext" or "SaslSsl")
        {
            config.SaslMechanism = provider.SaslMechanism switch
            {
                "Plain" => SaslMechanism.Plain,
                "ScramSha256" => SaslMechanism.ScramSha256,
                "ScramSha512" => SaslMechanism.ScramSha512,
                _ => throw new PipelineDataException("Unsupported Kafka SASL mechanism.", provider.Id)
            };
            config.SaslUsername = provider.Username;
            config.SaslPassword = PipelineSecretResolver.ResolveExpression(provider.Password, secrets, provider.Id);
        }
        config.Set("allow.auto.create.topics", "false");
        return config;
    }
}

internal sealed class KafkaRowSource(KafkaDataProvider provider, ReadStep? read,
    IReadOnlyDictionary<string, string> secrets, ILogger? logger) : IRowSource
{
    private IConsumer<Ignore, byte[]>? _consumer;
    private readonly Lock _gate = new();
    private long _generation;

    public async Task Open(CancellationToken ct)
    {
        await KafkaConnection.ValidateHosts(provider, ct);
        var config = new ConsumerConfig(KafkaConnection.Create(provider, secrets))
        {
            GroupId = provider.GroupId,
            AutoOffsetReset = provider.InitialOffset == "Earliest" ? AutoOffsetReset.Earliest : AutoOffsetReset.Latest,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false
        };
        _consumer = new ConsumerBuilder<Ignore, byte[]>(config)
            .SetPartitionsRevokedHandler((_, _) => { _generation++; })
            .SetPartitionsLostHandler((_, _) => { _generation++; })
            .Build();
        _consumer.Subscribe(provider.Topic);
    }

    public async IAsyncEnumerable<InputRow> Read([EnumeratorCancellation] CancellationToken ct)
    {
        var idleStarted = Stopwatch.GetTimestamp();
        long record = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (read?.EffectiveCriteria.IsContinuous != true &&
                Stopwatch.GetElapsedTime(idleStarted) >= TimeSpan.FromMilliseconds(provider.IdleTimeoutMilliseconds))
                yield break;
            ConsumeResult<Ignore, byte[]>? message;
            long generation = 0;
            try
            {
                message = await Task.Run(() =>
                {
                    lock (_gate)
                    {
                        var result = _consumer!.Consume(TimeSpan.FromMilliseconds(100));
                        generation = _generation;
                        return result;
                    }
                }, ct);
            }
            catch (KafkaException ex) { throw new PipelineDataException("Kafka consume failed.", provider.Id, ex); }
            if (message is null || message.IsPartitionEOF) continue;
            idleStarted = Stopwatch.GetTimestamp();
            record++;
            Dictionary<string, object?>? row = null;
            var rejected = false;
            try { row = RabbitMqInputReader.Parse(message.Message.Value ?? [], provider.Schema, record, provider.Id, "Kafka"); }
            catch (PipelineDataException ex)
            {
                if (provider.InvalidMessageBehavior == ProviderSettings.MessageInvalidFail) throw;
                logger?.LogWarning(ex, "Skipped invalid Kafka message for block {BlockId}: {Reason}", provider.Id, ex.Message);
                rejected = true;
            }

            Task Commit(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (_generation != generation || !_consumer!.Assignment.Contains(message.TopicPartition))
                        throw new PipelineDataException("Kafka partition was revoked before its offset could be committed.", provider.Id);
                    try { _consumer.Commit(message); }
                    catch (KafkaException ex) { throw new PipelineDataException("Kafka offset commit failed.", provider.Id, ex); }
                }
                return Task.CompletedTask;
            }

            if (provider.AcknowledgmentMode == ProviderSettings.MessageAcknowledgmentOnReceipt)
            {
                await Commit(ct);
                yield return new(row, Rejected: rejected);
            }
            else yield return new(row, Commit, rejected);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_consumer is not null)
        {
            lock (_gate)
            {
                _consumer.Close();
                _consumer.Dispose();
            }
        }
        return ValueTask.CompletedTask;
    }
}

internal static class KafkaOutputWriter
{
    private sealed record UpdateEnvelope(int Version, string EventType, Guid RunId, string GroupKey,
        long BatchSequence, Dictionary<string, object?> Data);

    internal static async Task<long> Write(KafkaDataProvider provider, Column[] schema, IAsyncEnumerable<PipelineRow> rows,
        Guid runId, IReadOnlyDictionary<string, string> secrets, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        await KafkaConnection.ValidateHosts(provider, ct);
        var config = new ProducerConfig(KafkaConnection.Create(provider, secrets)) { Acks = Acks.All, MessageTimeoutMs = 30000 };
        using var producer = new ProducerBuilder<string, byte[]>(config).Build();
        long written = 0;
        await foreach (var entry in rows.WithCancellation(ct))
        {
            if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
            if (entry.IsBoundary)
            {
                if (entry.Settlement is not null) await entry.Settlement(ct);
                continue;
            }
            if (schema.Length is < 1 or > 200 || schema.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != schema.Length)
                throw new PipelineDataException("Kafka output requires 1 to 200 uniquely named columns.", provider.Id);
            var missing = schema.FirstOrDefault(c => c.Name != provider.KeyColumn && !entry.Values.ContainsKey(c.Name));
            if (missing is not null) throw new PipelineDataException($"Kafka output is missing column '{missing.Name}'.", provider.Id);
            var row = schema.Where(c => entry.Values.ContainsKey(c.Name))
                .ToDictionary(c => c.Name, c => entry.Values[c.Name], StringComparer.Ordinal);
            var body = provider.PublishUpdateEvents
                ? JsonSerializer.SerializeToUtf8Bytes(new UpdateEnvelope(1, "update", runId,
                    entry.GroupKey ?? throw new PipelineDataException("Kafka update events require running aggregation output.", provider.Id),
                    entry.BatchNumber, row), JsonSerializerOptions.Web)
                : JsonSerializer.SerializeToUtf8Bytes(row);
            var key = !string.IsNullOrEmpty(provider.KeyColumn) && row.TryGetValue(provider.KeyColumn, out var value) && value is not null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
            try { await producer.ProduceAsync(provider.Topic, new Message<string, byte[]> { Key = key!, Value = body }, ct); }
            catch (KafkaException ex) { throw new PipelineDataException("Kafka publish failed.", provider.Id, ex); }
            written++;
        }
        return written;
    }
}
