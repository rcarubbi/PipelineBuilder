using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Http.Resilience;
using PipelineBuilder.Infrastructure.Providers;

namespace PipelineBuilder.Infrastructure.Files;

internal static class ApiInputHttpClientRegistration
{
    private const int MaxConcurrentRequests = 8;

    public static IServiceCollection AddPipelineApiClient(this IServiceCollection services)
    {
        services.AddOptions<PipelineApiOptions>()
            .BindConfiguration("PipelineApi")
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddTransient<ApiRequestAuthenticationHandler>();
        services.AddHttpClient<PipelineApiClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider =>
            {
                var options = provider.GetRequiredService<IOptions<PipelineApiOptions>>();
                return new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    ConnectCallback = (context, ct) => ConnectSafely(context, options.Value, ct)
                };
            })
            .AddHttpMessageHandler<ApiRequestAuthenticationHandler>()
            .AddStandardResilienceHandler(options =>
            {
                options.RateLimiter.DefaultRateLimiterOptions.PermitLimit = MaxConcurrentRequests;
                options.RateLimiter.DefaultRateLimiterOptions.QueueLimit = 0;
                options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(2);
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);
                options.Retry.MaxRetryAttempts = 2;
                options.Retry.Delay = TimeSpan.FromMilliseconds(250);
                options.Retry.MaxDelay = TimeSpan.FromSeconds(10);
                options.Retry.UseJitter = true;
                options.Retry.DisableForUnsafeHttpMethods();
                options.CircuitBreaker.FailureRatio = 1;
                options.CircuitBreaker.MinimumThroughput = 5;
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(1);
                options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
            })
            .SelectPipelineBy(static _ => static request =>
                request.RequestUri?.GetLeftPart(UriPartial.Authority) ?? "unknown");
        return services;
    }

    internal static ValueTask<Stream> ConnectSafely(SocketsHttpConnectionContext context, PipelineApiOptions options, CancellationToken ct) =>
        ProviderEndpointConnector.Connect(context.DnsEndPoint.Host, context.DnsEndPoint.Port, options, ct);

    internal static bool IsAllowedHost(string host, PipelineApiOptions options)
    {
        var allowedHosts = options.AllowedHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // A sole wildcard is an explicit opt-in to destinations that resolve to private or reserved addresses.
        return allowedHosts.Length == 1 && allowedHosts[0] == "*" || allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsPrivate(IPAddress ip) => ip.IsIPv4MappedToIPv6 && IsPrivate(ip.MapToIPv4()) ||
        IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal ||
        ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any) ||
        ip.MapToIPv6().GetAddressBytes()[0] is 0xfc or 0xfd ||
        ip.AddressFamily == AddressFamily.InterNetwork && (ip.GetAddressBytes()[0] is 0 or 10 or 127 or >= 224 ||
            ip.GetAddressBytes()[0] == 169 && ip.GetAddressBytes()[1] == 254 ||
            ip.GetAddressBytes()[0] == 100 && ip.GetAddressBytes()[1] is >= 64 and <= 127 ||
            ip.GetAddressBytes()[0] == 192 && ip.GetAddressBytes()[1] == 168 ||
            ip.GetAddressBytes()[0] == 192 && ip.GetAddressBytes()[1] == 0 && ip.GetAddressBytes()[2] == 0 ||
            ip.GetAddressBytes()[0] == 198 && ip.GetAddressBytes()[1] is 18 or 19 ||
            ip.GetAddressBytes()[0] == 172 && ip.GetAddressBytes()[1] is >= 16 and <= 31);
}
