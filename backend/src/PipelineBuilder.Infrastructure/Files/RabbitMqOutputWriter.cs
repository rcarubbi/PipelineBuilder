using System.Text.Json;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using RabbitMQ.Client;

namespace PipelineBuilder.Infrastructure.Files;

internal static class RabbitMqOutputWriter
{
    public static async Task<long> Write(MessageDataProvider provider, Column[] schema,
        IAsyncEnumerable<PipelineRow> rows, Guid runId, IReadOnlyDictionary<string, string> secrets,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        await RabbitMqConnection.ValidateHost(provider.Host, provider.Id, ct);
        await using var connection = await RabbitMqConnection.Create(provider, secrets).CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            ct);
        long written = 0;
        try
        {
            await foreach (var entry in rows.WithCancellation(ct))
            {
                if (entry.IsBoundary)
                {
                    if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                    if (entry.Settlement is not null) await entry.Settlement(ct);
                    continue;
                }
                ct.ThrowIfCancellationRequested();
                if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                var row = Row(entry.Values, schema, provider.Id);
                var body = provider.PublishUpdateEvents
                    ? JsonSerializer.SerializeToUtf8Bytes(new UpdateEnvelope(1, "update", runId,
                        entry.GroupKey ?? throw new PipelineDataException("RabbitMQ update events require running aggregation output.", provider.Id),
                        entry.BatchNumber, row), JsonSerializerOptions.Web)
                    : JsonSerializer.SerializeToUtf8Bytes(row);
                var properties = new BasicProperties { Persistent = true, ContentType = "application/json" };
                await channel.BasicPublishAsync(provider.Exchange, provider.RoutingKey, mandatory: true,
                    basicProperties: properties, body: body, cancellationToken: ct);
                written++;
            }
            return written;
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new PipelineDataException("RabbitMQ publish failed, was rejected, or could not be routed.", provider.Id, ex);
        }
    }

    private sealed record UpdateEnvelope(int Version, string EventType, Guid RunId, string GroupKey,
        long BatchSequence, Dictionary<string, object?> Data);

    private static Dictionary<string, object?> Row(Dictionary<string, object?> values, Column[] schema, string blockId)
    {
        if (schema.Length is < 1 or > 200 ||
            schema.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != schema.Length)
            throw new PipelineDataException("RabbitMQ output requires 1 to 200 uniquely named columns.", blockId);
        var missing = schema.FirstOrDefault(column => !values.ContainsKey(column.Name));
        if (missing is not null) throw new PipelineDataException($"RabbitMQ output is missing column '{missing.Name}'.", blockId);
        return schema.ToDictionary(column => column.Name, column => values[column.Name], StringComparer.Ordinal);
    }
}
