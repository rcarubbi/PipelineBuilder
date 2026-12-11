using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Oracle.ManagedDataAccess.Client;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal enum RelationalEngine { SqlServer, Sqlite, Oracle }

internal sealed record RelationalProvider(string Id, RelationalEngine Engine, string Host, string Port, string Database,
    string Username, string Password, string Path, string Query, Column[] Schema, string WriteMode, string Destination,
    string TargetSchema, string TargetTable, string[] ConflictColumns, bool TrustServerCertificate = false, bool DisableTls = false)
{
    public static RelationalProvider From(DataProvider provider) => provider switch
    {
        SqlServerDataProvider sqlServer => new(sqlServer.Id, RelationalEngine.SqlServer, sqlServer.Host, sqlServer.Port,
            sqlServer.Database, sqlServer.Username, sqlServer.Password, "", sqlServer.Query, sqlServer.Schema,
            sqlServer.WriteMode, sqlServer.Destination, sqlServer.TargetSchema, sqlServer.TargetTable, sqlServer.ConflictColumns ?? [],
            sqlServer.TrustServerCertificate),
        SqliteDataProvider sqlite => new(sqlite.Id, RelationalEngine.Sqlite, "", "", "", "", "", sqlite.Path,
            sqlite.Query, sqlite.Schema, sqlite.WriteMode, sqlite.Destination, "main", sqlite.TargetTable, sqlite.ConflictColumns ?? []),
        OracleDataProvider oracle => new(oracle.Id, RelationalEngine.Oracle, oracle.Host, oracle.Port, oracle.ServiceName,
            oracle.Username, oracle.Password, "", oracle.Query, oracle.Schema, oracle.WriteMode,
            ProviderSettings.SqlDestinationDirect, oracle.TargetSchema, oracle.TargetTable, oracle.ConflictColumns ?? [],
            DisableTls: oracle.DisableTls),
        _ => throw new PipelineDataException("Unsupported relational provider.", provider.Id)
    };

    public DbConnection CreateConnection(IReadOnlyDictionary<string, string> secrets, ServerPaths paths, bool readOnly)
    {
        try
        {
            return Engine switch
            {
                RelationalEngine.SqlServer => new SqlConnection(SqlServerConnectionString(secrets, readOnly)),
                RelationalEngine.Sqlite => new SqliteConnection(SqliteConnectionString(paths, readOnly)),
                RelationalEngine.Oracle => new OracleConnection(OracleConnectionString(secrets)),
                _ => throw new PipelineDataException("Unsupported relational provider.", Id)
            };
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            throw new PipelineDataException($"{Name} connection settings are invalid.", Id, ex);
        }
    }

    public string Name => Engine switch
    {
        RelationalEngine.SqlServer => "SQL Server",
        RelationalEngine.Sqlite => "SQLite",
        RelationalEngine.Oracle => "Oracle",
        _ => "database"
    };

    public string Quote(string identifier) => Engine switch
    {
        RelationalEngine.SqlServer => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]",
        RelationalEngine.Sqlite => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"",
        _ => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
    };

    public string Parameter(int index) => Engine == RelationalEngine.Oracle ? $":p{index}" : $"@p{index}";

    private string SqlServerConnectionString(IReadOnlyDictionary<string, string> secrets, bool readOnly)
    {
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
            throw new ArgumentException("SQL Server port is invalid.");
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = $"{Host},{port}",
            InitialCatalog = Database,
            UserID = PipelineSecretResolver.ResolveExpression(Username, secrets, Id),
            Password = PipelineSecretResolver.ResolveExpression(Password, secrets, Id),
            Encrypt = true,
            TrustServerCertificate = TrustServerCertificate,
            ConnectTimeout = 15,
            ApplicationName = "PipelineBuilder",
            ApplicationIntent = readOnly ? ApplicationIntent.ReadOnly : ApplicationIntent.ReadWrite
        };
        return builder.ConnectionString;
    }

    private string SqliteConnectionString(ServerPaths paths, bool readOnly) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = paths.Database(Path),
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            DefaultTimeout = 60,
            Pooling = false
        }.ToString();

    private string OracleConnectionString(IReadOnlyDictionary<string, string> secrets)
    {
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535 ||
            Host.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-')) ||
            Database.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '$' or '-')))
            throw new ArgumentException("Oracle host, port or service name is invalid.");

        var security = DisableTls ? "" : "(SECURITY=(SSL_SERVER_DN_MATCH=YES))";
        var descriptor = $"(DESCRIPTION=(ADDRESS=(PROTOCOL={(DisableTls ? "TCP" : "TCPS")})(HOST={Host})(PORT={port}))(CONNECT_DATA=(SERVICE_NAME={Database})){security})";
        var builder = new DbConnectionStringBuilder
        {
            ["Data Source"] = descriptor,
            ["User Id"] = PipelineSecretResolver.ResolveExpression(Username, secrets, Id),
            ["Password"] = PipelineSecretResolver.ResolveExpression(Password, secrets, Id),
            ["Connection Timeout"] = 15
        };
        return builder.ConnectionString;
    }
}
