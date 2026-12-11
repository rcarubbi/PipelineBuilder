using System.Globalization;
using Npgsql;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class PostgresConnection
{
    private const int ConnectionTimeoutSeconds = 15;
    private const int CommandTimeoutSeconds = 60;
    private const string AllowedHostsSetting = "PipelinePostgres__AllowedHosts";

    public static NpgsqlConnection Create(string blockId, string host, string portValue, string database, string username,
        string password, string sslModeValue, IReadOnlyDictionary<string, string> secrets)
    {
        if (!int.TryParse(portValue, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535 ||
            !Enum.TryParse<SslMode>(sslModeValue, false, out var sslMode))
            throw new PipelineDataException("PostgreSQL port or SSL mode is invalid.", blockId);
        try
        {
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = port,
                Database = database,
                Username = PipelineSecretResolver.ResolveExpression(username, secrets, blockId),
                Password = PipelineSecretResolver.ResolveExpression(password, secrets, blockId),
                SslMode = sslMode,
                Timeout = ConnectionTimeoutSeconds,
                CommandTimeout = CommandTimeoutSeconds,
                ApplicationName = "PipelineBuilder"
            };
            return new(builder.ConnectionString);
        }
        catch (ArgumentException ex) { throw new PipelineDataException("PostgreSQL connection properties are invalid.", blockId, ex); }
    }

    public static async Task ValidateHost(string host, string blockId, CancellationToken ct)
    {
        await DatabaseHostGuard.Validate(host, "PostgreSQL", blockId, ct, AllowedHostsSetting);
    }
}
