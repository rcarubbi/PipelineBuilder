using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class RelationalInputReader
{
    private const int CommandTimeoutSeconds = 60;
    private const int DiscoverySampleRows = 100;

    public static async Task<ColumnRecord[]> Discover(RelationalProvider provider,
        IReadOnlyDictionary<string, string> secrets, ServerPaths paths, CancellationToken ct)
    {
        await ValidateHost(provider, ct);
        try
        {
            await using var connection = provider.CreateConnection(secrets, paths, readOnly: true);
            await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await SetReadOnly(provider, connection, transaction, ct);
            AuthorizeSqliteSource(connection, provider.Id);
            await using var command = CreateCommand(provider.Query, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, ct);
            var columns = await reader.GetColumnSchemaAsync(ct);
            if (columns.Count is < 1 or > 200)
                throw new PipelineDataException($"{provider.Name} query must return 1 to 200 columns.", provider.Id);
            var names = Enumerable.Range(0, columns.Count).Select(reader.GetName).ToArray();
            if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new PipelineDataException($"{provider.Name} query columns must have unique, nonempty names; add aliases where needed.", provider.Id);

            var nullable = columns.Select(column => column.AllowDBNull is not false).ToArray();
            var hasNull = new bool[columns.Count];
            var samples = 0;
            while (samples < DiscoverySampleRows && await reader.ReadAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                samples++;
                for (var index = 0; index < columns.Count; index++) hasNull[index] |= reader.IsDBNull(index);
            }

            return columns.Select((column, index) => MapColumn(names[index], reader.GetDataTypeName(index), column,
                hasNull[index] || samples == 0 && nullable[index])).ToArray();
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            throw new PipelineDataException($"{provider.Name} discovery failed. Check the connection, read-only access and query.", provider.Id, ex);
        }
    }

    public static async IAsyncEnumerable<Dictionary<string, object?>> Read(RelationalProvider provider,
        IReadOnlyDictionary<string, string> secrets, ServerPaths paths, [EnumeratorCancellation] CancellationToken ct,
        Func<CancellationToken, Task<bool>>? stopRequested = null)
    {
        await ValidateHost(provider, ct);
        await using var connection = provider.CreateConnection(secrets, paths, readOnly: true);
        try { await connection.OpenAsync(ct); }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            throw new PipelineDataException($"{provider.Name} connection failed. Check the host, credentials and TLS settings.", provider.Id, ex);
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);
        await SetReadOnly(provider, connection, transaction, ct);
        AuthorizeSqliteSource(connection, provider.Id);
        await using var command = CreateCommand(provider.Query, connection, transaction);
        DbDataReader reader;
        try { reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleResult, ct); }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            throw new PipelineDataException($"{provider.Name} query failed to start.", provider.Id, ex);
        }
        await using (reader)
        {
            var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            if (reader.FieldCount != provider.Schema.Length || names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
                !provider.Schema.All(column => names.Contains(column.Name, StringComparer.Ordinal)))
                throw new PipelineDataException($"{provider.Name} result columns do not match the confirmed schema.", provider.Id);

            long rowNumber = 0;
            bool hasRow;
            try { hasRow = await reader.ReadAsync(ct); }
            catch (Exception ex) when (IsDatabaseException(ex))
            {
                throw new PipelineDataException($"{provider.Name} query failed while reading rows.", provider.Id, ex);
            }

            while (hasRow)
            {
                ct.ThrowIfCancellationRequested();
                if (stopRequested is not null && await stopRequested(ct)) yield break;
                rowNumber++;
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var index = 0; index < reader.FieldCount; index++)
                {
                    var column = provider.Schema.Single(item => item.Name == names[index]);
                    var value = reader.IsDBNull(index) ? null : ToText(reader.GetValue(index), column.Type);
                    row[column.Name] = RowConversion.Convert(value, column, null, rowNumber, provider.Id);
                }
                yield return row;
                try { hasRow = await reader.ReadAsync(ct); }
                catch (Exception ex) when (IsDatabaseException(ex))
                {
                    throw new PipelineDataException($"{provider.Name} query failed while reading rows.", provider.Id, ex);
                }
            }
        }
    }

    private static async Task ValidateHost(RelationalProvider provider, CancellationToken ct)
    {
        if (provider.Engine != RelationalEngine.Sqlite)
            await DatabaseHostGuard.Validate(provider.Host, provider.Name, provider.Id, ct);
    }

    private static async Task SetReadOnly(RelationalProvider provider, DbConnection connection, DbTransaction transaction,
        CancellationToken ct)
    {
        if (provider.Engine != RelationalEngine.Oracle) return;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SET TRANSACTION READ ONLY";
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void AuthorizeSqliteSource(DbConnection connection, string blockId)
    {
        if (connection is not SqliteConnection sqlite) return;
        SQLitePCL.strdelegate_authorizer authorizer = (_, action, argument, function, _, _) =>
            action is SQLitePCL.raw.SQLITE_SELECT or SQLitePCL.raw.SQLITE_READ or SQLitePCL.raw.SQLITE_RECURSIVE or
                SQLitePCL.raw.SQLITE_TRANSACTION ||
            action == SQLitePCL.raw.SQLITE_PRAGMA && argument is "table_info" or "table_xinfo" or "index_list" or "index_info" ||
            action == SQLitePCL.raw.SQLITE_FUNCTION && !string.Equals(function, "load_extension", StringComparison.OrdinalIgnoreCase)
                ? SQLitePCL.raw.SQLITE_OK : SQLitePCL.raw.SQLITE_DENY;
        if (SQLitePCL.raw.sqlite3_set_authorizer(sqlite.Handle, authorizer, null!) != SQLitePCL.raw.SQLITE_OK)
            throw new PipelineDataException("Could not enforce SQLite read-only query restrictions.", blockId);
    }

    private static DbCommand CreateCommand(string query, DbConnection connection, DbTransaction transaction) =>
        connection.CreateCommand() is { } command
        ? Configure(command, transaction, query)
        : throw new InvalidOperationException("Could not create database command.");

    private static DbCommand Configure(DbCommand command, DbTransaction transaction, string query)
    {
        command.Transaction = transaction;
        command.CommandText = query;
        command.CommandTimeout = CommandTimeoutSeconds;
        return command;
    }

    private static ColumnRecord MapColumn(string name, string dataType, DbColumn column, bool nullable)
    {
        var typeName = dataType.ToLowerInvariant();
        var type = typeName switch
        {
            "bool" or "boolean" or "bit" => ColumnTypeRecord.Boolean,
            "int" or "integer" or "int2" or "smallint" or "int4" or "int8" or "bigint" or "tinyint" => ColumnTypeRecord.Int64,
            "numeric" or "decimal" or "number" or "money" or "smallmoney" when column.NumericPrecision is > 0 and <= 28 => ColumnTypeRecord.Decimal,
            "numeric" or "decimal" or "number" or "money" or "smallmoney" => ColumnTypeRecord.String,
            "real" or "float" or "float4" or "float8" or "double" or "binary_float" or "binary_double" => ColumnTypeRecord.Double,
            "date" => ColumnTypeRecord.Date,
            "datetime" or "datetime2" or "datetimeoffset" or "timestamp" or "timestamp without time zone" or
                "timestamp with time zone" or "timestamptz" => ColumnTypeRecord.Timestamp,
            _ => ColumnTypeRecord.String
        };
        var precision = type == ColumnTypeRecord.Decimal ? Math.Clamp(column.NumericPrecision ?? 28, 1, 28) : 18;
        var scale = type == ColumnTypeRecord.Decimal ? Math.Clamp(column.NumericScale ?? 2, 0, precision) : 2;
        return new(name, type, nullable, precision, scale);
    }

    private static string? ToText(object? value, ColumnType type)
    {
        if (value is null or DBNull) return null;
        if (type == ColumnType.Date) return value switch
        {
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };
        if (type == ColumnType.Timestamp) return value switch
        {
            DateTimeOffset timestamp => timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateTime timestamp => DateTime.SpecifyKind(timestamp, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };
        return value switch
        {
            byte[] bytes => Convert.ToBase64String(bytes),
            Array array => JsonSerializer.Serialize(array),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }

    private static bool IsDatabaseException(Exception exception) =>
        exception is DbException or SocketException or TimeoutException or ArgumentException or InvalidOperationException;
}
