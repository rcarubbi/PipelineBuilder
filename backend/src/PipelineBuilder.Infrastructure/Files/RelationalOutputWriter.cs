using System.Data;
using System.Data.Common;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class RelationalOutputWriter
{
    private const int CancellationCheckInterval = 1024;

    public static async Task<long> Write(RelationalProvider provider, Column[] schema, IAsyncEnumerable<PipelineRow> rows,
        int batchSize, IReadOnlyDictionary<string, string> secrets, ServerPaths paths,
        Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        await ValidateHost(provider, ct);
        ValidateIdentifiers(provider);
        try
        {
            await using var connection = provider.CreateConnection(secrets, paths, readOnly: false);
            await connection.OpenAsync(ct);
            long written = 0;
            await foreach (var batch in RowsByBatch(rows, batchSize, ct))
            {
                await using var transaction = await connection.BeginTransactionAsync(ct);
                var count = provider.Destination == ProviderSettings.SqlDestinationStaging
                    ? await WriteStaged(connection, transaction, provider, schema, batch, isCancelled, ct)
                    : await WriteDirect(connection, transaction, provider, schema, batch, isCancelled, ct);
                ct.ThrowIfCancellationRequested();
                if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                await transaction.CommitAsync(ct);
                written += count;
                foreach (var boundary in batch.Where(row => row.IsBoundary && row.Settlement is not null))
                    await boundary.Settlement!(ct);
            }
            return written;
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (ex is DbException or SocketException or TimeoutException or ArgumentException or InvalidOperationException)
        {
            throw new PipelineDataException($"{provider.Name} write failed. Check the destination table, columns, key constraints and database permissions.",
                provider.Id, ex);
        }
    }

    private static async Task ValidateHost(RelationalProvider provider, CancellationToken ct)
    {
        if (provider.Engine != RelationalEngine.Sqlite)
            await DatabaseHostGuard.Validate(provider.Host, provider.Name, provider.Id, ct);
    }

    private static async IAsyncEnumerable<List<PipelineRow>> RowsByBatch(IAsyncEnumerable<PipelineRow> rows, int batchSize,
        [EnumeratorCancellation] CancellationToken ct)
    {
        List<PipelineRow> batch = [];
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
            if (batchSize == 0 && row.BatchNumber == 0 && batch.Count >= PipelineRow.BatchSize)
            {
                yield return batch;
                batch = [];
            }
        }
        if (batch.Count > 0) yield return batch;
    }

    private static async Task<long> WriteDirect(DbConnection connection, DbTransaction transaction, RelationalProvider provider,
        Column[] schema, List<PipelineRow> rows, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        await using var command = CreateCommand(connection, transaction, InsertSql(provider, schema));
        AddParameters(command, schema);
        long written = 0;
        long processed = 0;
        foreach (var pipelineRow in rows)
        {
            if (pipelineRow.IsBoundary) continue;
            ValidateRow(provider, schema, pipelineRow.Values);
            SetParameters(command, schema, pipelineRow.Values);
            written += await command.ExecuteNonQueryAsync(ct);
            if (++processed % CancellationCheckInterval == 0 && await isCancelled(ct))
                throw new OperationCanceledException("Run cancelled.", ct);
        }
        return written;
    }

    private static async Task<long> WriteStaged(DbConnection connection, DbTransaction transaction, RelationalProvider provider,
        Column[] schema, List<PipelineRow> rows, Func<CancellationToken, Task<bool>> isCancelled, CancellationToken ct)
    {
        var stageName = $"{(provider.Engine == RelationalEngine.SqlServer ? "#" : "")}pb_stage_{Guid.NewGuid():N}";
        var ordinalName = "pb_ordinal";
        var stage = provider.Quote(stageName);
        var ordinal = provider.Quote(ordinalName);
        var fields = schema.Select(column => $"{provider.Quote(column.Name)} {SqlType(provider, column)}")
            .Append($"{ordinal} bigint NOT NULL");
        var createSql = provider.Engine == RelationalEngine.Sqlite
            ? $"CREATE TEMP TABLE {stage} ({string.Join(", ", fields)})"
            : $"CREATE TABLE {stage} ({string.Join(", ", fields)})";
        await using (var create = CreateCommand(connection, transaction, createSql))
            await create.ExecuteNonQueryAsync(ct);

        var stageColumns = schema.Select(column => provider.Quote(column.Name)).Append(ordinal).ToArray();
        await using (var insert = CreateCommand(connection, transaction,
            $"INSERT INTO {stage} ({string.Join(", ", stageColumns)}) VALUES ({string.Join(", ", schema.Select((_, index) => provider.Parameter(index)).Append(provider.Parameter(schema.Length)))})"))
        {
            AddParameters(insert, schema);
            AddParameter(insert, $"p{schema.Length}", ColumnType.Int64);
            long ordinalValue = 0;
            long processed = 0;
            foreach (var pipelineRow in rows)
            {
                if (pipelineRow.IsBoundary) continue;
                ValidateRow(provider, schema, pipelineRow.Values);
                SetParameters(insert, schema, pipelineRow.Values);
                insert.Parameters[$"p{schema.Length}"].Value = ++ordinalValue;
                await insert.ExecuteNonQueryAsync(ct);
                if (++processed % CancellationCheckInterval == 0 && await isCancelled(ct))
                    throw new OperationCanceledException("Run cancelled.", ct);
            }
        }

        await using var merge = CreateCommand(connection, transaction, StagedMergeSql(provider, schema, stage, ordinal));
        var written = await merge.ExecuteNonQueryAsync(ct);
        await using var drop = CreateCommand(connection, transaction, $"DROP TABLE {stage}");
        await drop.ExecuteNonQueryAsync(ct);
        return written;
    }

    private static string InsertSql(RelationalProvider provider, Column[] schema)
    {
        var columns = string.Join(", ", schema.Select(column => provider.Quote(column.Name)));
        var values = string.Join(", ", schema.Select((_, index) => provider.Parameter(index)));
        var insert = $"INSERT INTO {Target(provider)} ({columns}) VALUES ({values})";
        return provider.WriteMode == ProviderSettings.SqlWriteUpsert ? UpsertSql(provider, schema, insert) : insert;
    }

    private static string StagedMergeSql(RelationalProvider provider, Column[] schema, string stage, string ordinal)
    {
        var columns = string.Join(", ", schema.Select(column => provider.Quote(column.Name)));
        var target = Target(provider);
        if (provider.WriteMode != ProviderSettings.SqlWriteUpsert)
        {
            var ordering = provider.Engine == RelationalEngine.SqlServer
                ? $" ORDER BY {ordinal}"
                : $" WHERE 1 = 1 ORDER BY {ordinal}";
            return $"INSERT INTO {target} ({columns}) SELECT {columns} FROM {stage}{ordering}";
        }

        var keys = provider.ConflictColumns;
        var updates = schema.Where(column => !keys.Contains(column.Name, StringComparer.Ordinal)).ToArray();
        return provider.Engine switch
        {
            RelationalEngine.SqlServer => SqlServerStagedMerge(provider, schema, stage, ordinal, target, updates),
            RelationalEngine.Sqlite => SqliteStagedMerge(provider, stage, ordinal, target, columns, updates),
            _ => throw new PipelineDataException("Staging writes are not supported for this database.", provider.Id)
        };
    }

    private static string SqlServerStagedMerge(RelationalProvider provider, Column[] schema, string stage, string ordinal,
        string target, Column[] updates)
    {
        var columns = schema.Select(column => provider.Quote(column.Name)).ToArray();
        var keys = string.Join(" AND ", provider.ConflictColumns.Select(key => $"target.{provider.Quote(key)} = source.{provider.Quote(key)}"));
        var insertColumns = string.Join(", ", columns);
        var insertValues = string.Join(", ", columns.Select(column => $"source.{column}"));
        var source = $"SELECT {insertColumns}, ROW_NUMBER() OVER (PARTITION BY {string.Join(", ", provider.ConflictColumns.Select(provider.Quote))} ORDER BY {ordinal} DESC) AS [pb_rank] FROM {stage}";
        var matched = updates.Length == 0 ? "" : $"WHEN MATCHED THEN UPDATE SET {string.Join(", ", updates.Select(column => $"target.{provider.Quote(column.Name)} = source.{provider.Quote(column.Name)}"))} ";
        return $"WITH [pb_source] AS ({source}) MERGE {target} WITH (HOLDLOCK) AS target USING (SELECT {insertColumns} FROM [pb_source] WHERE [pb_rank] = 1) AS source ON {keys} " +
            $"{matched}WHEN NOT MATCHED THEN INSERT ({insertColumns}) VALUES ({insertValues});";
    }

    private static string SqliteStagedMerge(RelationalProvider provider, string stage, string ordinal,
        string target, string columns, Column[] updates)
    {
        var keys = string.Join(", ", provider.ConflictColumns.Select(provider.Quote));
        var updateSql = updates.Length == 0 ? "DO NOTHING" :
            $"DO UPDATE SET {string.Join(", ", updates.Select(column => $"{provider.Quote(column.Name)} = excluded.{provider.Quote(column.Name)}"))}";
        var rank = $"ROW_NUMBER() OVER (PARTITION BY {keys} ORDER BY {ordinal} DESC)";
        var source = $"SELECT {columns}, {rank} AS {provider.Quote("pb_rank")} FROM {stage}";
        return $"INSERT INTO {target} ({columns}) SELECT {columns} FROM ({source}) WHERE {provider.Quote("pb_rank")} = 1 " +
            $"ON CONFLICT ({keys}) {updateSql}";
    }

    private static string UpsertSql(RelationalProvider provider, Column[] schema, string insert)
    {
        var keys = provider.ConflictColumns;
        var updates = schema.Where(column => !keys.Contains(column.Name, StringComparer.Ordinal)).ToArray();
        return provider.Engine switch
        {
            RelationalEngine.Sqlite => $"{insert} ON CONFLICT ({string.Join(", ", keys.Select(provider.Quote))}) " +
                (updates.Length == 0 ? "DO NOTHING" : $"DO UPDATE SET {string.Join(", ", updates.Select(column =>
                    $"{provider.Quote(column.Name)} = excluded.{provider.Quote(column.Name)}"))}"),
            RelationalEngine.SqlServer => SqlServerMerge(provider, schema),
            RelationalEngine.Oracle => OracleMerge(provider, schema),
            _ => throw new PipelineDataException("Unsupported relational upsert.", provider.Id)
        };
    }

    private static string SqlServerMerge(RelationalProvider provider, Column[] schema)
    {
        var sourceValues = string.Join(", ", schema.Select((column, index) => $"{provider.Parameter(index)} AS {provider.Quote(column.Name)}"));
        var keys = string.Join(" AND ", provider.ConflictColumns.Select(key => $"target.{provider.Quote(key)} = source.{provider.Quote(key)}"));
        var columns = string.Join(", ", schema.Select(column => provider.Quote(column.Name)));
        var values = string.Join(", ", schema.Select(column => $"source.{provider.Quote(column.Name)}"));
        var updates = schema.Where(column => !provider.ConflictColumns.Contains(column.Name, StringComparer.Ordinal)).ToArray();
        var matched = updates.Length == 0 ? "" : $"WHEN MATCHED THEN UPDATE SET {string.Join(", ", updates.Select(column =>
            $"target.{provider.Quote(column.Name)} = source.{provider.Quote(column.Name)}"))}";
        return $"MERGE {Target(provider)} WITH (HOLDLOCK) AS target USING (SELECT {sourceValues}) AS source ON {keys} {matched} " +
            $"WHEN NOT MATCHED THEN INSERT ({columns}) VALUES ({values});";
    }

    private static string OracleMerge(RelationalProvider provider, Column[] schema)
    {
        var sourceValues = string.Join(", ", schema.Select((column, index) => $"{provider.Parameter(index)} AS {provider.Quote(column.Name)}"));
        var keys = string.Join(" AND ", provider.ConflictColumns.Select(key => $"target.{provider.Quote(key)} = source.{provider.Quote(key)}"));
        var columns = string.Join(", ", schema.Select(column => provider.Quote(column.Name)));
        var values = string.Join(", ", schema.Select(column => $"source.{provider.Quote(column.Name)}"));
        var updates = schema.Where(column => !provider.ConflictColumns.Contains(column.Name, StringComparer.Ordinal)).ToArray();
        var matched = updates.Length == 0 ? "" : $"WHEN MATCHED THEN UPDATE SET {string.Join(", ", updates.Select(column =>
            $"target.{provider.Quote(column.Name)} = source.{provider.Quote(column.Name)}"))}";
        return $"MERGE INTO {Target(provider)} target USING (SELECT {sourceValues} FROM dual) source ON ({keys}) {matched} " +
            $"WHEN NOT MATCHED THEN INSERT ({columns}) VALUES ({values})";
    }

    private static string Target(RelationalProvider provider) => provider.Engine == RelationalEngine.Sqlite
        ? provider.Quote(provider.TargetTable)
        : $"{provider.Quote(provider.TargetSchema)}.{provider.Quote(provider.TargetTable)}";

    private static string SqlType(RelationalProvider provider, Column column) => provider.Engine switch
    {
        RelationalEngine.Sqlite => column.Type switch
        {
            ColumnType.String or ColumnType.Date or ColumnType.Timestamp => "TEXT",
            ColumnType.Boolean or ColumnType.Int64 => "INTEGER",
            ColumnType.Decimal => "NUMERIC",
            ColumnType.Double => "REAL",
            _ => throw new PipelineDataException($"Unsupported SQLite output type '{column.Type}'.", provider.Id)
        },
        RelationalEngine.SqlServer => column.Type switch
        {
            ColumnType.String => "nvarchar(max)",
            ColumnType.Boolean => "bit",
            ColumnType.Int64 => "bigint",
            ColumnType.Decimal => $"decimal({column.Precision}, {column.Scale})",
            ColumnType.Double => "float",
            ColumnType.Date => "date",
            ColumnType.Timestamp => "datetime2",
            _ => throw new PipelineDataException($"Unsupported SQL Server output type '{column.Type}'.", provider.Id)
        },
        RelationalEngine.Oracle => column.Type switch
        {
            ColumnType.String => "varchar2(4000)",
            ColumnType.Boolean => "number(1)",
            ColumnType.Int64 => "number(19)",
            ColumnType.Decimal => $"number({column.Precision}, {column.Scale})",
            ColumnType.Double => "binary_double",
            ColumnType.Date => "date",
            ColumnType.Timestamp => "timestamp with time zone",
            _ => throw new PipelineDataException($"Unsupported Oracle output type '{column.Type}'.", provider.Id)
        },
        _ => throw new PipelineDataException("Unsupported relational output type.", provider.Id)
    };

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = 60;
        return command;
    }

    private static void AddParameters(DbCommand command, Column[] schema)
    {
        for (var index = 0; index < schema.Length; index++) AddParameter(command, $"p{index}", schema[index].Type);
    }

    private static void AddParameter(DbCommand command, string name, ColumnType type)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type switch
        {
            ColumnType.String => DbType.String,
            ColumnType.Boolean => DbType.Boolean,
            ColumnType.Int64 => DbType.Int64,
            ColumnType.Decimal => DbType.Decimal,
            ColumnType.Double => DbType.Double,
            ColumnType.Date => DbType.Date,
            ColumnType.Timestamp => DbType.DateTime2,
            _ => throw new InvalidOperationException($"Unsupported parameter type '{type}'.")
        };
        command.Parameters.Add(parameter);
    }

    private static void SetParameters(DbCommand command, Column[] schema, Dictionary<string, object?> row)
    {
        for (var index = 0; index < schema.Length; index++)
            command.Parameters[index].Value = ConvertForDatabase(row[schema[index].Name], schema[index]) ?? DBNull.Value;
    }

    private static object? ConvertForDatabase(object? value, Column column)
    {
        if (value is null) return null;
        if (column.Type == ColumnType.String && value is not string) return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        if (column.Type == ColumnType.Timestamp && value is DateTime timestamp) return DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);
        if (column.Type == ColumnType.Date && value is DateOnly date) return date.ToDateTime(TimeOnly.MinValue);
        return value;
    }

    private static void ValidateRow(RelationalProvider provider, Column[] schema, Dictionary<string, object?> row)
    {
        foreach (var column in schema)
        {
            if (!row.TryGetValue(column.Name, out var value))
                throw new PipelineDataException($"Output row is missing column '{column.Name}'.", provider.Id);
            if (value is null && !column.Nullable)
                throw new PipelineDataException($"Output row has null in required column '{column.Name}'.", provider.Id);
            if (provider.WriteMode == ProviderSettings.SqlWriteUpsert &&
                provider.ConflictColumns.Contains(column.Name, StringComparer.Ordinal) && value is null)
                throw new PipelineDataException($"Upsert key '{column.Name}' cannot be null.", provider.Id);
        }
    }

    private static void ValidateIdentifiers(RelationalProvider provider)
    {
        var identifiers = provider.Engine == RelationalEngine.Sqlite
            ? new[] { provider.TargetTable }
            : new[] { provider.TargetSchema, provider.TargetTable };
        if (identifiers.Any(identifier => string.IsNullOrWhiteSpace(identifier) || identifier.Contains('\0') || identifier.Length > 128))
            throw new PipelineDataException($"{provider.Name} target identifiers must be nonempty and at most 128 characters.", provider.Id);
        if (provider.WriteMode == ProviderSettings.SqlWriteUpsert &&
            (provider.ConflictColumns.Length == 0 || provider.ConflictColumns.Distinct(StringComparer.Ordinal).Count() != provider.ConflictColumns.Length))
            throw new PipelineDataException($"{provider.Name} upsert needs unique key columns.", provider.Id);
    }
}
