using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PipelineBuilder.Infrastructure.Files;

internal sealed record InputRow(
    Dictionary<string, object?>? Values,
    Func<CancellationToken, Task>? Settle = null,
    bool Rejected = false);

internal sealed record RabbitMqDelivery(
    Dictionary<string, object?>? Values,
    Func<CancellationToken, Task>? Settle = null,
    bool Rejected = false);
internal sealed record BufferedRabbitMqDelivery(ulong DeliveryTag, byte[] Body);

internal static class RabbitMqConnection
{
    private const string AllowedHostsSetting = "PipelineRabbitMq__AllowedHosts";

    public static async Task ValidateHost(string host, string blockId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Contains('/') || host.Contains('\\') || host.Contains(','))
            throw new PipelineDataException("Use one RabbitMQ host name or IP address.", blockId);
        var allowed = (Environment.GetEnvironmentVariable(AllowedHostsSetting) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowed.Contains(host, StringComparer.OrdinalIgnoreCase)) return;
        IPAddress[] addresses;
        try { addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException ex) { throw new PipelineDataException("RabbitMQ host could not be resolved.", blockId, ex); }
        if (addresses.Length == 0 || addresses.Any(IsPrivate))
            throw new PipelineDataException($"RabbitMQ host resolves to a private or local address; add it to {AllowedHostsSetting} to allow it explicitly.", blockId);
    }

    public static ConnectionFactory Create(RabbitMqDataProvider provider) =>
        Create(provider.Id, provider.Host, provider.Port, provider.Username, provider.Password, provider.VirtualHost, provider.SslEnabled);

    public static ConnectionFactory Create(string blockId, string host, string port, string username, string password,
        string virtualHost, bool sslEnabled) => new()
    {
        HostName = host,
        Port = int.Parse(port, NumberStyles.None, CultureInfo.InvariantCulture),
        UserName = username,
        Password = ResolveSecret(password, blockId),
        VirtualHost = virtualHost,
        Ssl = { Enabled = sslEnabled },
        AutomaticRecoveryEnabled = true,
        NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
        RequestedConnectionTimeout = TimeSpan.FromSeconds(15),
        ClientProvidedName = $"PipelineBuilder:{blockId}"
    };

    private static string ResolveSecret(string value, string blockId)
    {
        if (!value.StartsWith("${secret.", StringComparison.Ordinal) || !value.EndsWith('}')) return value;
        return Environment.GetEnvironmentVariable(value[9..^1]) ??
            throw new PipelineDataException("Referenced server secret is unavailable.", blockId);
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) return IsPrivate(ip.MapToIPv4());
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal ||
            ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return (ip.GetAddressBytes()[0] & 0xfe) == 0xfc;
        var bytes = ip.GetAddressBytes();
        return bytes[0] is 0 or 10 or 127 or >= 224 ||
            bytes[0] == 169 && bytes[1] == 254 ||
            bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
            bytes[0] == 192 && bytes[1] == 168 ||
            bytes[0] == 100 && bytes[1] is >= 64 and <= 127;
    }
}

internal static class RabbitMqInputReader
{
    public static async Task<RabbitMqInputSession> Open(RabbitMqDataProvider provider, int batchSize, CancellationToken ct)
    {
        await RabbitMqConnection.ValidateHost(provider.Host, provider.Id, ct);
        var connection = await RabbitMqConnection.Create(provider).CreateConnectionAsync(ct);
        IChannel? channel = null;
        try
        {
            channel = await connection.CreateChannelAsync(cancellationToken: ct);
            var prefetch = (ushort)Math.Clamp(batchSize == 0 ? 1 : batchSize, 1, 1024);
            await channel.BasicQosAsync(0, prefetch, false, ct);
            var deliveries = Channel.CreateBounded<BufferedRabbitMqDelivery>(new BoundedChannelOptions(prefetch)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, delivery) =>
            {
                try { await deliveries.Writer.WriteAsync(new(delivery.DeliveryTag, delivery.Body.ToArray()), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                deliveries.Writer.TryComplete();
            }
            catch (ChannelClosedException ex)
            {
                deliveries.Writer.TryComplete(ex);
            }
            };
            consumer.ShutdownAsync += (_, reason) =>
            {
                deliveries.Writer.TryComplete(new IOException($"RabbitMQ consumer stopped: {reason.ReplyText}"));
                return Task.CompletedTask;
            };
            var consumerTag = await channel.BasicConsumeAsync(provider.Queue, autoAck: false, consumer, ct);
            return new RabbitMqInputSession(provider, connection, channel, deliveries, consumerTag);
        }
        catch
        {
            if (channel is not null) await channel.DisposeAsync();
            await connection.DisposeAsync();
            throw;
        }
    }

    internal static Dictionary<string, object?> Parse(ReadOnlySpan<byte> body, Column[] schema, long record, string blockId)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException ex) { throw new PipelineDataException("RabbitMQ message is not valid JSON.", blockId, ex); }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new PipelineDataException("RabbitMQ message must be one JSON object.", blockId);
            var properties = document.RootElement.EnumerateObject().ToArray();
            if (properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length ||
                properties.Length != schema.Length ||
                properties.Any(p => !schema.Any(c => c.Name == p.Name)))
                throw new PipelineDataException("RabbitMQ message columns do not match the confirmed schema.", blockId);
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in schema)
            {
                var value = properties.Single(p => p.Name == column.Name).Value;
                if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Undefined ||
                    value.ValueKind == JsonValueKind.Null && !column.Nullable)
                    throw new PipelineDataException($"RabbitMQ value for '{column.Name}' does not match the confirmed schema.", blockId);
                var text = value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => value.GetRawText()
                };
                row[column.Name] = PipelineFiles.ConvertValue(text, column, null, record, blockId);
            }
            return row;
        }
    }
}

internal sealed class RabbitMqInputSession(RabbitMqDataProvider provider, IConnection connection, IChannel channel,
    Channel<BufferedRabbitMqDelivery> deliveries, string consumerTag) : IAsyncDisposable
{
    private bool _consumerCancelled;

    // Stop is polled by the caller that owns the run's DbContext; this session must never
    // call back into it while a read is pending, or two operations would share one context.
    public async IAsyncEnumerable<RabbitMqDelivery> Read(bool continuous,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, ILogger? logger = null)
    {
        var idle = TimeSpan.FromMilliseconds(provider.IdleTimeoutMilliseconds);
        var idleElapsed = TimeSpan.Zero;
        long recordNumber = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!continuous && idleElapsed >= idle) yield break;
                if (deliveries.Reader.TryRead(out var delivery))
                {
                    idleElapsed = TimeSpan.Zero;
                    recordNumber++;
                    Dictionary<string, object?> row;
                    var invalid = false;
                    try { row = RabbitMqInputReader.Parse(delivery.Body, provider.Schema, recordNumber, provider.Id); }
                    catch (PipelineDataException ex)
                    {
                        await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, ct);
                        if (provider.InvalidMessageBehavior == "Fail") throw;
                        logger?.LogWarning(ex, "Rejected invalid RabbitMQ message for block {BlockId}: {Reason}", provider.Id, ex.Message);
                        invalid = true;
                        row = null!;
                    }
                    if (invalid) { yield return new(null, Rejected: true); continue; }

                    if (provider.AcknowledgmentMode == "OnReceipt")
                    {
                        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
                        yield return new(row);
                    }
                    else yield return new(row, token => channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, token).AsTask());
                    continue;
                }

                var waitStarted = Stopwatch.GetTimestamp();
                var waitTask = deliveries.Reader.WaitToReadAsync(ct).AsTask();
                var checkInterval = TimeSpan.FromMilliseconds(250);
                var timeout = continuous ? checkInterval : idle - idleElapsed;
                var wait = timeout <= checkInterval ? timeout : checkInterval;
                var completed = await Task.WhenAny(waitTask, Task.Delay(wait, ct));
                idleElapsed += Stopwatch.GetElapsedTime(waitStarted);
                if (completed == waitTask)
                {
                    try
                    {
                        if (!await waitTask) yield break;
                    }
                    catch (ChannelClosedException ex)
                    {
                        throw new PipelineDataException("RabbitMQ connection was lost while reading messages.", provider.Id, ex);
                    }
                }
                if (!continuous && idleElapsed >= idle) yield break;
            }
        }
        finally
        {
            if (!_consumerCancelled && channel.IsOpen)
            {
                await channel.BasicCancelAsync(consumerTag, noWait: false, CancellationToken.None);
                _consumerCancelled = true;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        deliveries.Writer.TryComplete();
        if (channel.IsOpen) await channel.CloseAsync();
        await channel.DisposeAsync();
        if (connection.IsOpen) await connection.CloseAsync();
        await connection.DisposeAsync();
    }
}
