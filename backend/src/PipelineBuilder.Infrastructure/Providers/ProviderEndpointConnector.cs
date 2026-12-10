using System.Net;
using System.Net.Sockets;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.Infrastructure.Files;

namespace PipelineBuilder.Infrastructure.Providers;

internal static class ProviderEndpointConnector
{
    public static async ValueTask<Stream> Connect(string host, int port, PipelineApiOptions options, CancellationToken ct)
    {
        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await ResolveAddresses(host, ct, (name, family, token) => Dns.GetHostAddressesAsync(name, family, token));
        if (addresses.Length == 0 || !ApiInputHttpClientRegistration.IsAllowedHost(host, options) && addresses.Any(ApiInputHttpClientRegistration.IsPrivate))
            throw new HttpRequestException("Provider destination resolves to a private or local network address.");

        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                lastError = ex;
                if (ex is OperationCanceledException) throw;
            }
        }
        throw new HttpRequestException("Could not connect to provider destination.", lastError);
    }

    internal static async Task<IPAddress[]> ResolveAddresses(string host, CancellationToken ct,
        Func<string, AddressFamily, CancellationToken, Task<IPAddress[]>> resolve)
    {
        List<IPAddress> addresses = [];
        SocketException? lastError = null;
        foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            try { addresses.AddRange(await resolve(host, family, ct)); }
            catch (SocketException ex) { lastError = ex; }
        }
        if (addresses.Count == 0 && lastError is not null) throw lastError;
        return addresses.Distinct().ToArray();
    }
}
