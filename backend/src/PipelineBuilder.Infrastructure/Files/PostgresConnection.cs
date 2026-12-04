using System.Globalization;
using System.Net;
using System.Net.Sockets;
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
        string password, string sslModeValue)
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
                Username = Secret(username, blockId),
                Password = Secret(password, blockId),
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
        if (string.IsNullOrWhiteSpace(host) || host.Contains(',') || host.Contains('/') || host.Contains('\\'))
            throw new PipelineDataException("Use one PostgreSQL host name or IP address.", blockId);
        var allowed = (Environment.GetEnvironmentVariable(AllowedHostsSetting) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowed.Contains(host, StringComparer.OrdinalIgnoreCase)) return;
        IPAddress[] addresses;
        try { addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException ex) { throw new PipelineDataException("PostgreSQL host could not be resolved.", blockId, ex); }
        if (addresses.Length == 0 || addresses.Any(IsPrivate))
            throw new PipelineDataException($"PostgreSQL host resolves to a private or local address; add it to {AllowedHostsSetting} to allow it explicitly.", blockId);
    }

    private static bool IsPrivate(IPAddress ip) => ip.IsIPv4MappedToIPv6 && IsPrivate(ip.MapToIPv4()) ||
        IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any) ||
        ip.MapToIPv6().GetAddressBytes()[0] is 0xfc or 0xfd ||
        ip.AddressFamily == AddressFamily.InterNetwork && (ip.GetAddressBytes()[0] is 0 or 10 or 127 or >= 224 ||
            ip.GetAddressBytes()[0] == 169 && ip.GetAddressBytes()[1] == 254 ||
            ip.GetAddressBytes()[0] == 100 && ip.GetAddressBytes()[1] is >= 64 and <= 127 ||
            ip.GetAddressBytes()[0] == 192 && ip.GetAddressBytes()[1] == 168 ||
            ip.GetAddressBytes()[0] == 192 && ip.GetAddressBytes()[1] == 0 && ip.GetAddressBytes()[2] == 0 ||
            ip.GetAddressBytes()[0] == 198 && ip.GetAddressBytes()[1] is 18 or 19 ||
            ip.GetAddressBytes()[0] == 172 && ip.GetAddressBytes()[1] is >= 16 and <= 31);

    private static string? Secret(string? value, string blockId)
    {
        if (value is null || !value.StartsWith("${secret.", StringComparison.Ordinal) || !value.EndsWith('}')) return value;
        return Environment.GetEnvironmentVariable(value[9..^1]) ?? throw new PipelineDataException("Referenced server secret is unavailable.", blockId);
    }
}
