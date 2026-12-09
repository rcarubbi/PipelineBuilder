using Microsoft.Data.SqlClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;
using Testcontainers.MsSql;

namespace PipelineBuilder.Infrastructure.Tests.Files;

public sealed partial class PipelineFilesTests
{
    [TestMethod]
    [TestCategory("Docker")]
    public async Task SqlServer_WhenServerCertificateIsUntrusted_ThenDiscoveryRejectsConnection()
    {
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await container.StartAsync(_ct);
        var connection = new SqlConnectionStringBuilder(container.GetConnectionString());
        var host = container.Hostname;
        var port = container.GetMappedPublicPort(1433).ToString();
        var previous = Environment.GetEnvironmentVariable("PipelineDatabase__AllowedHosts");
        Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", host);
        try
        {
            var provider = new SqlServerDataProvider("sqlserver", host, port, "master", connection.UserID,
                "${secret.DB_PASSWORD}", "SELECT 1 AS id", []);
            var secrets = new Dictionary<string, string> { ["DB_PASSWORD"] = connection.Password };

            var error = await Should.ThrowAsync<PipelineDataException>(() => _sut.DiscoverSqlServer(provider, secrets, _ct));

            error.BlockId.ShouldBe("sqlserver");
            error.InnerException.ShouldBeOfType<SqlException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", previous);
        }
    }

    [TestMethod]
    [TestCategory("Docker")]
    [DataRow("Direct")]
    [DataRow("Staging")]
    public async Task SqlServer_WhenExplicitlyTrustingTestCertificate_ThenDiscoversReadsAndUpserts(string mode)
    {
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await container.StartAsync(_ct);
        var settings = new SqlConnectionStringBuilder(container.GetConnectionString()) { TrustServerCertificate = true };
        var host = container.Hostname;
        var port = container.GetMappedPublicPort(1433).ToString();
        var previous = Environment.GetEnvironmentVariable("PipelineDatabase__AllowedHosts");
        Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", host);
        try
        {
            await using (var connection = new SqlConnection(settings.ConnectionString))
            {
                await connection.OpenAsync(_ct);
                await using var create = connection.CreateCommand();
                create.CommandText = "CREATE TABLE dbo.customers (id bigint PRIMARY KEY, name nvarchar(100) NOT NULL); INSERT INTO dbo.customers VALUES (1, N'Old')";
                await create.ExecuteNonQueryAsync(_ct);
            }
            var secrets = new Dictionary<string, string> { ["DB_PASSWORD"] = settings.Password };
            var input = new SqlServerDataProvider("source", host, port, "master", settings.UserID, "${secret.DB_PASSWORD}",
                "SELECT id, name FROM dbo.customers", [], TrustServerCertificate: true);
            var schema = await _sut.DiscoverSqlServer(input, secrets, _ct);
            await File.WriteAllTextAsync(Path.Combine(_root, "input", "sqlserver.csv"), "id,name\n1,Updated\n2,New\n", _ct);
            var definition = new DefinitionRecord(1, [
                new ReadRecord("read", new CsvProviderRecord("csv", "sqlserver.csv",
                    [new("id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)])),
                new WriteRecord("write", new SqlServerProviderRecord("destination", host, port, "master", settings.UserID,
                    "${secret.DB_PASSWORD}", "", [], "Upsert", mode, "dbo", "customers", ["id"], true))
            ]);

            var result = await _sut.Execute(Guid.Empty, definition, secrets, _ => Task.FromResult(false), null, null, _ct);

            schema.Select(column => column.Name).ShouldBe(["id", "name"]);
            result.RowsWritten.ShouldBe(2);
            await using var verifyConnection = new SqlConnection(settings.ConnectionString);
            await verifyConnection.OpenAsync(_ct);
            await using var verify = verifyConnection.CreateCommand();
            verify.CommandText = "SELECT name FROM dbo.customers WHERE id = 1";
            (await verify.ExecuteScalarAsync(_ct)).ShouldBe("Updated");
            var readDefinition = new DefinitionRecord(1, [
                new ReadRecord("read-sql", new SqlServerProviderRecord("sql-source", host, port, "master", settings.UserID,
                    "${secret.DB_PASSWORD}", "SELECT id, name FROM dbo.customers ORDER BY id", schema, TrustServerCertificate: true)),
                new WriteRecord("write-csv", new CsvProviderRecord("csv-output", "sqlserver-read.csv", []))
            ]);
            var readResult = await _sut.Execute(Guid.Empty, readDefinition, secrets, _ => Task.FromResult(false), null, null, _ct);
            readResult.RowsRead.ShouldBe(2);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output", "sqlserver-read.csv"), _ct))
                .Replace("\r\n", "\n").ShouldBe("id,name\n1,Updated\n2,New\n");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", previous);
        }
    }
}
