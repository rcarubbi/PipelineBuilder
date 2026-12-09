using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

public sealed partial class PipelineFilesTests
{
    [TestMethod]
    public async Task Sqlite_WhenDiscoveringAndReadingExistingDatabase_ThenReturnsTypedRows()
    {
        var databasePath = Path.Combine(_root, "input", "customers.db");
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = databasePath, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(_ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE customers (id INTEGER NOT NULL, name TEXT NOT NULL); INSERT INTO customers VALUES (7, 'Ana');";
            await command.ExecuteNonQueryAsync(_ct);
        }

        var provider = new SqliteDataProvider("sqlite", "customers.db", "SELECT id, name FROM customers", []);
        var schema = await _sut.DiscoverSqlite(provider, _ct);
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new SqliteProviderRecord("source", provider.Path, provider.Query, schema)),
            new WriteRecord("write", new CsvProviderRecord("destination", "sqlite.csv", []))
        ]);

        var result = await _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct);

        schema.Select(column => column.Name).ShouldBe(["id", "name"]);
        result.RowsRead.ShouldBe(1);
        result.RowsWritten.ShouldBe(1);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output", "sqlite.csv"), _ct))
            .Replace("\r\n", "\n").ShouldBe("id,name\n7,Ana\n");
    }

    [TestMethod]
    [DataRow("Direct")]
    [DataRow("Staging")]
    public async Task Sqlite_WhenUpserting_ThenUpdatesExistingAndInsertsNewRows(string mode)
    {
        var databasePath = Path.Combine(_root, "input", "output.db");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync(_ct);
            await using var create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL); INSERT INTO customers VALUES (1, 'Old');";
            await create.ExecuteNonQueryAsync(_ct);
        }
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "data.csv"), "id,name\n1,Updated\n2,New\n", _ct);
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "data.csv",
                [new("id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)])),
            new WriteRecord("write", new SqliteProviderRecord("destination", "output.db", "", [],
                "Upsert", mode, "customers", ["id"]))
        ]);

        var result = await _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct);

        result.RowsWritten.ShouldBe(2);
        await using var verifyConnection = new SqliteConnection(connectionString);
        await verifyConnection.OpenAsync(_ct);
        await using var verify = verifyConnection.CreateCommand();
        verify.CommandText = "SELECT group_concat(id || ':' || name, ',') FROM (SELECT id, name FROM customers ORDER BY id)";
        (await verify.ExecuteScalarAsync(_ct)).ShouldBe("1:Updated,2:New");
    }

    [TestMethod]
    [DataRow("Direct")]
    [DataRow("Staging")]
    public async Task Sqlite_WhenInsertBatchContainsDuplicate_ThenRollsBackBatch(string mode)
    {
        var databasePath = Path.Combine(_root, "input", "rollback.db");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync(_ct);
            await using var create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL); INSERT INTO customers VALUES (1, 'Existing');";
            await create.ExecuteNonQueryAsync(_ct);
        }
        await File.WriteAllTextAsync(Path.Combine(_root, "input", "rollback.csv"), "id,name\n2,Transient\n1,Conflict\n", _ct);
        var definition = new DefinitionRecord(1, [
            new ReadRecord("read", new CsvProviderRecord("source", "rollback.csv",
                [new("id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)])),
            new WriteRecord("write", new SqliteProviderRecord("destination", "rollback.db", "", [],
                "Insert", mode, "customers"))
        ]);

        var error = await Should.ThrowAsync<PipelineDataException>(() =>
            _sut.Execute(Guid.Empty, definition, _ => Task.FromResult(false), null, null, _ct));

        error.BlockId.ShouldBe("destination");
        await using var verifyConnection = new SqliteConnection(connectionString);
        await verifyConnection.OpenAsync(_ct);
        await using var verify = verifyConnection.CreateCommand();
        verify.CommandText = "SELECT COUNT(*) FROM customers WHERE id = 2";
        (await verify.ExecuteScalarAsync(_ct)).ShouldBe(0L);
    }

    [TestMethod]
    public async Task Sqlite_WhenSourceQueryAttachesAnotherDatabase_ThenRejectsQuery()
    {
        var databasePath = Path.Combine(_root, "input", "source.db");
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = databasePath, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(_ct);
        }
        var provider = new SqliteDataProvider("sqlite", "source.db", "ATTACH DATABASE ':memory:' AS extra; SELECT 1 AS id", []);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.DiscoverSqlite(provider, _ct));

        error.BlockId.ShouldBe("sqlite");
        error.InnerException.ShouldBeOfType<SqliteException>();
    }

    [TestMethod]
    [DataRow("PRAGMA writable_schema = ON")]
    [DataRow("PRAGMA user_version = 5")]
    public async Task Sqlite_WhenSourceQueryUsesWritePragma_ThenRejectsQuery(string query)
    {
        var databasePath = Path.Combine(_root, "input", "pragma.db");
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = databasePath, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(_ct);
        }
        var provider = new SqliteDataProvider("sqlite", "pragma.db", query, []);

        var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.DiscoverSqlite(provider, _ct));

        error.BlockId.ShouldBe("sqlite");
        error.InnerException.ShouldBeOfType<SqliteException>();
    }
}
