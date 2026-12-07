using System.Net.Sockets;
using Npgsql;
using NpgsqlTypes;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class PostgresOutputWriter
{
    private const int CancellationCheckInterval = 1024;

    public static async Task<long> Write(PostgresDataProvider provider, Column[] schema,
        IAsyncEnumerable<PipelineFiles.PipelineRow> rows, int batchSize,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        await PostgresConnection.ValidateHost(provider.Host, provider.Id, ct);
        ValidateIdentifiers(provider);
        try
        {
            await using var connection = PostgresConnection.Create(provider.Id, provider.Host, provider.Port, provider.Database,
                provider.Username, provider.Password, provider.SslMode);
            await connection.OpenAsync(ct);
            long written = 0;
            await foreach (var batch in RowsByBatch(rows, batchSize, ct))
            {
                await using var transaction = await connection.BeginTransactionAsync(ct);
                await using (var timezone = new NpgsqlCommand("SET LOCAL TIME ZONE 'UTC'", connection, transaction))
                    await timezone.ExecuteNonQueryAsync(ct);
                var batchRows = ToRows(batch);
                written += provider.Destination == "Staging"
                    ? await WriteStaged(connection, transaction, provider, schema, batchRows, isCancelled, ct)
                    : await WriteDirect(connection, transaction, provider, schema, batchRows, isCancelled, ct);
                ct.ThrowIfCancellationRequested();
                if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                await transaction.CommitAsync(ct);
                foreach (var delivery in batch.Where(row => row.IsBoundary && row.Settlement is not null))
                    await delivery.Settlement!(ct);
            }
            return written;
        }
        catch (Exception ex) when (ex is NpgsqlException or SocketException or TimeoutException or ArgumentException or InvalidOperationException)
        {
            throw new PipelineDataException("PostgreSQL write failed. Check the destination table, columns, conflict keys and database permissions.", provider.Id, ex);
        }
    }

    private static async IAsyncEnumerable<List<PipelineFiles.PipelineRow>> RowsByBatch(
        IAsyncEnumerable<PipelineFiles.PipelineRow> rows, int batchSize,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        List<PipelineFiles.PipelineRow> batch = [];
        long? batchNumber = null;
        await foreach (var row in rows.WithCancellation(ct))
        {
            if (row.IsBoundary)
            {
                batch.Add(row);
                yield return batch;
                batch = [];
                batchNumber = null;
                continue;
            }
            if (batch.Count > 0 && batchNumber != row.BatchNumber)
            {
                yield return batch;
                batch = [];
            }
            batchNumber = row.BatchNumber;
            batch.Add(row);
            if (batchSize == 0 && row.BatchNumber == 0 && batch.Count >= PipelineFiles.BatchSize)
            {
                yield return batch;
                batch = [];
            }
        }
        if (batch.Count > 0) yield return batch;
    }

    private static async IAsyncEnumerable<Dictionary<string, object?>> ToRows(IEnumerable<PipelineFiles.PipelineRow> rows)
    {
        foreach (var row in rows)
            if (!row.IsBoundary)
                yield return row.Values;
        await Task.CompletedTask;
    }

    private static async Task<long> WriteDirect(NpgsqlConnection connection, NpgsqlTransaction transaction, PostgresDataProvider provider, Column[] schema,
        IAsyncEnumerable<Dictionary<string, object?>> rows, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(InsertSql(provider, schema), connection, transaction);
        var parameters = schema.Select((column, index) =>
        {
            var parameter = new NpgsqlParameter($"p{index}", Type(column));
            command.Parameters.Add(parameter);
            return parameter;
        }).ToArray();
        await command.PrepareAsync(ct);

        long written = 0;
        long processed = 0;
        await foreach (var row in rows.WithCancellation(ct))
        {
            ValidateRow(provider, schema, row);
            for (var index = 0; index < schema.Length; index++)
                parameters[index].Value = row[schema[index].Name] ?? DBNull.Value;
            written += await command.ExecuteNonQueryAsync(ct);
            if (++processed % CancellationCheckInterval == 0 && await isCancelled(ct))
                throw new OperationCanceledException("Run cancelled.", ct);
        }
        return written;
    }

    private static async Task<long> WriteStaged(NpgsqlConnection connection, NpgsqlTransaction transaction, PostgresDataProvider provider, Column[] schema,
        IAsyncEnumerable<Dictionary<string, object?>> rows, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        var stageName = $"pipelinebuilder_{Guid.NewGuid():N}";
        var ordinalName = $"ordinal_{Guid.NewGuid():N}";
        var stage = Quote(stageName);
        var ordinal = Quote(ordinalName);
        var fields = schema.Select(column => $"{Quote(column.Name)} {SqlType(column)}").Append($"{ordinal} bigint NOT NULL");
        await using (var create = new NpgsqlCommand($"CREATE TEMP TABLE {stage} ({string.Join(", ", fields)}) ON COMMIT DROP", connection, transaction))
            await create.ExecuteNonQueryAsync(ct);

        var importColumns = string.Join(", ", schema.Select(column => Quote(column.Name)).Append(ordinal));
        await using (var importer = await connection.BeginBinaryImportAsync($"COPY {stage} ({importColumns}) FROM STDIN (FORMAT BINARY)", ct))
        {
            long processed = 0;
            await foreach (var row in rows.WithCancellation(ct))
            {
                ValidateRow(provider, schema, row);
                await importer.StartRowAsync(ct);
                foreach (var column in schema)
                {
                    var value = row[column.Name];
                    if (value is null) await importer.WriteNullAsync(ct);
                    else await WriteValue(importer, value, column, provider.Id, ct);
                }
                await importer.WriteAsync(++processed, NpgsqlDbType.Bigint, ct);
                if (processed % CancellationCheckInterval == 0 && await isCancelled(ct))
                    throw new OperationCanceledException("Run cancelled.", ct);
            }
            await importer.CompleteAsync(ct);
        }

        var target = Target(provider);
        var columns = string.Join(", ", schema.Select(column => Quote(column.Name)));
        var source = provider.WriteMode == "Upsert"
            ? $"SELECT DISTINCT ON ({string.Join(", ", provider.ConflictColumns!.Select(Quote))}) {columns} FROM {stage} ORDER BY {string.Join(", ", provider.ConflictColumns!.Select(key => Quote(key) + " ASC"))}, {ordinal} DESC"
            : $"SELECT {columns} FROM {stage} ORDER BY {ordinal}";
        await using var merge = new NpgsqlCommand($"INSERT INTO {target} ({columns}) {source}{ConflictSql(provider, schema)}", connection, transaction);
        return await merge.ExecuteNonQueryAsync(ct);
    }

    private static async Task WriteValue(NpgsqlBinaryImporter importer, object value, Column column, string blockId, CancellationToken ct)
    {
        try
        {
            switch (column.Type)
            {
                case ColumnType.String: await importer.WriteAsync((string)value, NpgsqlDbType.Text, ct); break;
                case ColumnType.Boolean: await importer.WriteAsync((bool)value, NpgsqlDbType.Boolean, ct); break;
                case ColumnType.Int64: await importer.WriteAsync((long)value, NpgsqlDbType.Bigint, ct); break;
                case ColumnType.Decimal: await importer.WriteAsync((decimal)value, NpgsqlDbType.Numeric, ct); break;
                case ColumnType.Double: await importer.WriteAsync((double)value, NpgsqlDbType.Double, ct); break;
                case ColumnType.Date: await importer.WriteAsync((DateOnly)value, NpgsqlDbType.Date, ct); break;
                case ColumnType.Timestamp: await importer.WriteAsync((DateTime)value, NpgsqlDbType.TimestampTz, ct); break;
                default: throw new PipelineDataException("Unsupported PostgreSQL output column type.", blockId);
            }
        }
        catch (InvalidCastException ex) { throw new PipelineDataException($"Output value for column '{column.Name}' does not match its configured type.", blockId, ex); }
    }

    private static void ValidateRow(PostgresDataProvider provider, Column[] schema, Dictionary<string, object?> row)
    {
        foreach (var column in schema)
        {
            if (!row.TryGetValue(column.Name, out var value))
                throw new PipelineDataException($"Output row is missing column '{column.Name}'.", provider.Id);
            if (value is null && !column.Nullable)
                throw new PipelineDataException($"Output row has null in required column '{column.Name}'.", provider.Id);
            if (provider.WriteMode == "Upsert" && provider.ConflictColumns!.Contains(column.Name, StringComparer.Ordinal) && value is null)
                throw new PipelineDataException($"Upsert conflict column '{column.Name}' cannot be null.", provider.Id);
        }
    }

    private static string InsertSql(PostgresDataProvider provider, Column[] schema)
    {
        var columns = string.Join(", ", schema.Select(column => Quote(column.Name)));
        var values = string.Join(", ", schema.Select((_, index) => $"@p{index}"));
        return $"INSERT INTO {Target(provider)} ({columns}) VALUES ({values}){ConflictSql(provider, schema)}";
    }

    private static string ConflictSql(PostgresDataProvider provider, Column[] schema)
    {
        if (provider.WriteMode != "Upsert") return "";
        var keys = provider.ConflictColumns ?? [];
        var target = string.Join(", ", keys.Select(Quote));
        var updates = schema.Where(column => !keys.Contains(column.Name, StringComparer.Ordinal))
            .Select(column => $"{Quote(column.Name)} = EXCLUDED.{Quote(column.Name)}").ToArray();
        return updates.Length == 0
            ? $" ON CONFLICT ({target}) DO NOTHING"
            : $" ON CONFLICT ({target}) DO UPDATE SET {string.Join(", ", updates)}";
    }

    private static string Target(PostgresDataProvider provider) => $"{Quote(provider.TargetSchema)}.{Quote(provider.TargetTable)}";

    private static string SqlType(Column column) => column.Type switch
    {
        ColumnType.String => "text",
        ColumnType.Boolean => "boolean",
        ColumnType.Int64 => "bigint",
        ColumnType.Decimal when column.Precision is >= 1 and <= 28 && column.Scale >= 0 && column.Scale <= column.Precision => $"numeric({column.Precision}, {column.Scale})",
        ColumnType.Decimal => throw new PipelineDataException($"Decimal precision or scale is invalid for column '{column.Name}'."),
        ColumnType.Double => "double precision",
        ColumnType.Date => "date",
        ColumnType.Timestamp => "timestamp with time zone",
        _ => throw new PipelineDataException($"Unsupported PostgreSQL output column type '{column.Type}'.")
    };

    private static NpgsqlDbType Type(Column column) => column.Type switch
    {
        ColumnType.String => NpgsqlDbType.Text,
        ColumnType.Boolean => NpgsqlDbType.Boolean,
        ColumnType.Int64 => NpgsqlDbType.Bigint,
        ColumnType.Decimal => NpgsqlDbType.Numeric,
        ColumnType.Double => NpgsqlDbType.Double,
        ColumnType.Date => NpgsqlDbType.Date,
        ColumnType.Timestamp => NpgsqlDbType.TimestampTz,
        _ => throw new PipelineDataException($"Unsupported PostgreSQL output column type '{column.Type}'.")
    };

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static void ValidateIdentifiers(PostgresDataProvider provider)
    {
        if (new[] { provider.TargetSchema, provider.TargetTable }.Any(identifier => string.IsNullOrWhiteSpace(identifier) ||
                identifier.Contains('\0') || System.Text.Encoding.UTF8.GetByteCount(identifier) > 63))
            throw new PipelineDataException("PostgreSQL schema and table names must be nonempty and at most 63 UTF-8 bytes.", provider.Id);
    }
}
