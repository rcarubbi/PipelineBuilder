using System.Net;
using System.Net.Sockets;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Files;

internal static class DatabaseHostGuard
{
    public const string AllowedHostsSetting = "PipelineDatabase__AllowedHosts";
    public const string PostgresAllowedHostsSetting = "PipelinePostgres__AllowedHosts";

    public static async Task Validate(string host, string providerName, string blockId, CancellationToken ct,
        params string[] additionalAllowlistSettings)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Contains(',') || host.Contains('/') || host.Contains('\\'))
            throw new PipelineDataException($"Use one {providerName} host name or IP address.", blockId);

        var allowed = new[] { AllowedHostsSetting }.Concat(additionalAllowlistSettings)
            .SelectMany(setting => (Environment.GetEnvironmentVariable(setting) ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (allowed.Contains(host, StringComparer.OrdinalIgnoreCase)) return;

        IPAddress[] addresses;
        try { addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException ex) { throw new PipelineDataException($"{providerName} host could not be resolved.", blockId, ex); }
        if (addresses.Length == 0 || addresses.Any(IsPrivate))
            throw new PipelineDataException(
                $"{providerName} host resolves to a private or local address; add it to {AllowedHostsSetting} to allow it explicitly.", blockId);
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
}
