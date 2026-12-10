using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Http.Resilience;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Infrastructure.Providers;

public sealed class ProviderPluginHttpClientFactory(IHttpClientFactory clients) : IProviderPluginHttpClientFactory
{
    internal static IProviderPluginHttpClientFactory Unavailable { get; } = new UnavailableFactory();

    public HttpClient CreateClient(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") || endpoint.UserInfo.Length > 0)
            throw new InvalidOperationException("Provider plugin HTTP endpoints must be absolute HTTP or HTTPS URIs without credentials.");
        var client = clients.CreateClient(ProviderPluginRegistry.HttpClientName);
        client.BaseAddress = endpoint;
        return client;
    }

    private sealed class UnavailableFactory : IProviderPluginHttpClientFactory
    {
        public HttpClient CreateClient(Uri endpoint) => throw new InvalidOperationException("Provider plugin HTTP policy is unavailable.");
    }
}

public sealed class ProviderPluginEndpointPolicy(IOptions<PipelineApiOptions> options) : IProviderPluginEndpointPolicy
{
    internal static IProviderPluginEndpointPolicy Unavailable { get; } = new UnavailablePolicy();

    public ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
            throw new ArgumentException("Provider endpoints need a host and valid port.");
        return ProviderEndpointConnector.Connect(host, port, options.Value, ct);
    }

    private sealed class UnavailablePolicy : IProviderPluginEndpointPolicy
    {
        public ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct) =>
            ValueTask.FromException<Stream>(new InvalidOperationException("Provider plugin endpoint policy is unavailable."));
    }
}

internal static class ProviderPluginHttpRegistration
{
    public static IServiceCollection AddProviderPluginHttpClient(this IServiceCollection services)
    {
        services.AddHttpClient(ProviderPluginRegistry.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider =>
            {
                var options = provider.GetRequiredService<IOptions<PipelineApiOptions>>();
                return new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    ConnectCallback = (context, ct) => ApiInputHttpClientRegistration.ConnectSafely(context, options.Value, ct)
                };
            })
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(2);
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);
                options.Retry.DisableForUnsafeHttpMethods();
                options.CircuitBreaker.FailureRatio = 1;
                options.CircuitBreaker.MinimumThroughput = 5;
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(1);
                options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
            });
        services.AddSingleton<IProviderPluginHttpClientFactory, ProviderPluginHttpClientFactory>();
        services.AddSingleton<IProviderPluginEndpointPolicy, ProviderPluginEndpointPolicy>();
        return services;
    }
}
