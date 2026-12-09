using Microsoft.VisualStudio.TestTools.UnitTesting;
using Oracle.ManagedDataAccess.Client;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;
using Testcontainers.Oracle;

namespace PipelineBuilder.Infrastructure.Tests.Files;

public sealed partial class PipelineFilesTests
{
    [TestMethod]
    [TestCategory("Docker")]
    public async Task Oracle_WhenDiscoveringAndUpserting_ThenReadsAndUpdatesRows()
    {
        await using var container = new OracleBuilder("gvenzl/oracle-xe:21.3.0-slim-faststart").Build();
        await container.StartAsync(_ct);
        var host = container.Hostname;
        var port = container.GetMappedPublicPort(1521).ToString();
        var previous = Environment.GetEnvironmentVariable("PipelineDatabase__AllowedHosts");
        Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", host);
        try
        {
            await using (var connection = new OracleConnection(container.GetConnectionString()))
            {
                await connection.OpenAsync(_ct);
                await using var create = connection.CreateCommand();
                create.CommandText = "CREATE TABLE CUSTOMERS (ID NUMBER(18) PRIMARY KEY, NAME VARCHAR2(100) NOT NULL)";
                await create.ExecuteNonQueryAsync(_ct);
                create.CommandText = "INSERT INTO CUSTOMERS (ID, NAME) VALUES (1, 'Old')";
                await create.ExecuteNonQueryAsync(_ct);
            }
            var secrets = new Dictionary<string, string> { ["ORACLE_PASSWORD"] = "oracle" };
            var provider = new OracleDataProvider("oracle", host, port, "XEPDB1", "oracle", "${secret.ORACLE_PASSWORD}",
                "SELECT ID, NAME FROM CUSTOMERS", [], DisableTls: true);
            var schema = await _sut.DiscoverOracle(provider, secrets, _ct);
            await File.WriteAllTextAsync(Path.Combine(_root, "input", "oracle.csv"), "ID,NAME\n1,Updated\n2,New\n", _ct);
            var definition = new DefinitionRecord(1, [
                new ReadRecord("read", new CsvProviderRecord("source", "oracle.csv",
                    [new("ID", ColumnTypeRecord.Int64), new("NAME", ColumnTypeRecord.String)])),
                new WriteRecord("write", new OracleProviderRecord("destination", host, port, "XEPDB1", "oracle",
                    "${secret.ORACLE_PASSWORD}", "", [], "Upsert", "ORACLE", "CUSTOMERS", ["ID"], true))
            ]);

            var result = await _sut.Execute(Guid.Empty, definition, secrets, _ => Task.FromResult(false), null, null, _ct);

            schema.Select(column => column.Name).ShouldBe(["ID", "NAME"]);
            result.RowsWritten.ShouldBe(2);
            await using var verifyConnection = new OracleConnection(container.GetConnectionString());
            await verifyConnection.OpenAsync(_ct);
            await using var verify = verifyConnection.CreateCommand();
            verify.CommandText = "SELECT NAME FROM CUSTOMERS WHERE ID = 1";
            (await verify.ExecuteScalarAsync(_ct)).ShouldBe("Updated");
            var readSchema = new[] { new ColumnRecord("ID", ColumnTypeRecord.Int64), new ColumnRecord("NAME", ColumnTypeRecord.String) };
            var readDefinition = new DefinitionRecord(1, [
                new ReadRecord("oracle-read", new OracleProviderRecord("oracle-source", host, port, "XEPDB1", "oracle",
                    "${secret.ORACLE_PASSWORD}", "SELECT ID, NAME FROM CUSTOMERS ORDER BY ID", readSchema, DisableTls: true)),
                new WriteRecord("csv-write", new CsvProviderRecord("csv-destination", "oracle-read.csv", []))
            ]);
            var readResult = await _sut.Execute(Guid.Empty, readDefinition, secrets, _ => Task.FromResult(false), null, null, _ct);
            readResult.RowsRead.ShouldBe(2);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output", "oracle-read.csv"), _ct))
                .Replace("\r\n", "\n").ShouldBe("ID,NAME\n1,Updated\n2,New\n");

            await File.WriteAllTextAsync(Path.Combine(_root, "input", "oracle-conflict.csv"), "ID,NAME\n3,Transient\n1,Conflict\n", _ct);
            var conflictDefinition = new DefinitionRecord(1, [
                new ReadRecord("conflict-read", new CsvProviderRecord("conflict-source", "oracle-conflict.csv", readSchema)),
                new WriteRecord("conflict-write", new OracleProviderRecord("oracle-destination", host, port, "XEPDB1", "oracle",
                    "${secret.ORACLE_PASSWORD}", "", [], TargetSchema: "ORACLE", TargetTable: "CUSTOMERS", DisableTls: true))
            ]);
            var error = await Should.ThrowAsync<PipelineDataException>(() =>
                _sut.Execute(Guid.Empty, conflictDefinition, secrets, _ => Task.FromResult(false), null, null, _ct));
            error.BlockId.ShouldBe("oracle-destination");
            verify.CommandText = "SELECT COUNT(*) FROM CUSTOMERS WHERE ID = 3";
            Convert.ToInt64(await verify.ExecuteScalarAsync(_ct)).ShouldBe(0);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", previous);
        }
    }
}
