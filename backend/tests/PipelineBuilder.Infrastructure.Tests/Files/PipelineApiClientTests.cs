using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Infrastructure.Providers;
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed class PipelineApiClientTests
{
    private static readonly IReadOnlyDictionary<string, string> NoSecrets = new Dictionary<string, string>(StringComparer.Ordinal);
    private static ServiceProvider CreateServices(string allowedHosts = "127.0.0.1")
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PipelineApi:AllowedHosts"] = allowedHosts })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPipelineApiClient();
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public void IsAllowedHost_WhenWildcardConfigured_ThenAllowsPrivateAndExternalHosts()
    {
        var options = new PipelineApiOptions { AllowedHosts = "*" };

        ApiInputHttpClientRegistration.IsAllowedHost("127.0.0.1", options).ShouldBeTrue();
        ApiInputHttpClientRegistration.IsAllowedHost("api.example.test", options).ShouldBeTrue();
    }

    [TestMethod]
    public async Task ResolveAddresses_WhenBothFamiliesAreAvailable_ThenTriesIPv4BeforeIPv6()
    {
        List<AddressFamily> families = [];
        var ipv4 = IPAddress.Parse("192.0.2.10");
        var ipv6 = IPAddress.Parse("2001:db8::10");

        var addresses = await ProviderEndpointConnector.ResolveAddresses("api.example.test", CancellationToken.None,
            (_, family, _) =>
            {
                families.Add(family);
                return Task.FromResult(family == AddressFamily.InterNetwork ? new[] { ipv4 } : new[] { ipv6 });
            });

        families.ShouldBe([AddressFamily.InterNetwork, AddressFamily.InterNetworkV6]);
        addresses.ShouldBe([ipv4, ipv6]);
    }

    [TestMethod]
    public async Task Discover_WhenTransientFailureThenAnonymousCall_ThenRetriesAllowlistedHttp()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var observed = new List<ObservedRequest>();
        var server = Task.Run(async () =>
        {
            for (var requestNumber = 0; requestNumber < 3; requestNumber++)
            {
                using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                var request = await ReadRequest(connection.GetStream(), timeout.Token);
                observed.Add(request);
                var body = "{\"items\":[{\"id\":1}]}";
                var response = requestNumber == 0
                    ? "HTTP/1.1 503 Service Unavailable\r\nRetry-After: 0\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
                await connection.GetStream().WriteAsync(Encoding.UTF8.GetBytes(response), timeout.Token);
            }
        }, timeout.Token);

        try
        {
            using var services = CreateServices();
            var client = services.GetRequiredService<PipelineApiClient>();
            var url = $"http://127.0.0.1:{port}/items";

            (await client.Discover(new HttpDataProvider("api", url, [], "items"), NoSecrets, timeout.Token)).Schema.Single().Name.ShouldBe("id");
            (await client.Discover(new HttpDataProvider("api", url, [], "items"), NoSecrets, timeout.Token)).Schema.Single().Name.ShouldBe("id");
            await server;

            observed.Count.ShouldBe(3);
            observed.ShouldAllBe(request => !request.Headers.ContainsKey("Authorization"));
            observed.ShouldAllBe(request => !request.Headers.ContainsKey("X-Source"));
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task Discover_WhenHttpApiRequestHasAuthentication_ThenRejectsBeforeSending()
    {
        using var services = CreateServices();
        var client = services.GetRequiredService<PipelineApiClient>();
        var api = new HttpDataProvider("api", "http://127.0.0.1/items", [], "items",
            Authentication: "bearer", Token: "${secret.API_TOKEN}");

        var error = await Should.ThrowAsync<PipelineDataException>(() => client.Discover(api, NoSecrets, CancellationToken.None));

        error.Message.ShouldBe("API credentials and custom headers require HTTPS.");
    }

    [TestMethod]
    public async Task Discover_WhenHttpApiRequestHasCustomHeaders_ThenRejectsBeforeSending()
    {
        using var services = CreateServices();
        var client = services.GetRequiredService<PipelineApiClient>();
        var api = new HttpDataProvider("api", "http://127.0.0.1/items", [], "items",
            Headers: new() { ["X-Source"] = "pipeline" });

        var error = await Should.ThrowAsync<PipelineDataException>(() => client.Discover(api, NoSecrets, CancellationToken.None));

        error.Message.ShouldBe("API credentials and custom headers require HTTPS.");
    }

    [TestMethod]
    public async Task Discover_WhenAnonymousHttpHostIsNotAllowlisted_ThenRejectsBeforeSending()
    {
        using var services = CreateServices();
        var client = services.GetRequiredService<PipelineApiClient>();

        var error = await Should.ThrowAsync<PipelineDataException>(() =>
            client.Discover(new HttpDataProvider("api", "http://api.test/items", [], "items"), NoSecrets, CancellationToken.None));

        error.Message.ShouldBe("HTTP API destinations must be explicitly allowlisted.");
    }

    [TestMethod]
    public async Task Discover_WhenOAuthTokenUrlUsesHttp_ThenRejectsBeforeSendingCredentials()
    {
        using var services = CreateServices("127.0.0.1,api.test");
        var client = services.GetRequiredService<PipelineApiClient>();
        var api = new HttpDataProvider("api", "https://api.test/items", [], "items", Authentication: "oauth2",
            OAuthTokenUrl: "http://127.0.0.1/token", ClientId: "client", ClientSecret: "${secret.API_SECRET}");

        var error = await Should.ThrowAsync<PipelineDataException>(() => client.Discover(api, NoSecrets, CancellationToken.None));

        error.Message.ShouldBe("API credentials and custom headers require HTTPS.");
    }

    [TestMethod]
    public async Task AuthenticationHandler_WhenAuthIsRequestScoped_ThenDoesNotLeakItToFollowingRequest()
    {
        var capture = new CaptureHandler();
        using var client = new HttpClient(new ApiRequestAuthenticationHandler { InnerHandler = capture });
        using var authenticated = new HttpRequestMessage(HttpMethod.Get, "https://api.test/items");
        authenticated.Options.Set(ApiRequestContext.OptionKey, new ApiRequestContext("api", "bearer", null, null,
            "${secret.API_TOKEN}", null, null, new() { ["X-Source"] = "pipeline" },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["API_TOKEN"] = "test-token" }));

        using (var response = await client.SendAsync(authenticated)) response.EnsureSuccessStatusCode();
        using (var response = await client.GetAsync("https://api.test/public")) response.EnsureSuccessStatusCode();

        capture.Requests[0].Headers["Authorization"].ShouldBe("Bearer test-token");
        capture.Requests[0].Headers["X-Source"].ShouldBe("pipeline");
        capture.Requests[1].Headers.ContainsKey("Authorization").ShouldBeFalse();
        capture.Requests[1].Headers.ContainsKey("X-Source").ShouldBeFalse();
    }

    [TestMethod]
    public async Task Discover_WhenPostReturnsTransientFailure_ThenDoesNotRetry()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            var request = await ReadRequest(connection.GetStream(), timeout.Token);
            request.Method.ShouldBe("POST");
            const string response = "HTTP/1.1 503 Service Unavailable\r\nRetry-After: 0\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await connection.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
        }, timeout.Token);

        using var services = CreateServices();
        var client = services.GetRequiredService<PipelineApiClient>();
        var api = new HttpDataProvider("api", $"http://127.0.0.1:{port}/items", [], "items", Method: "POST", Body: "{}");

        var error = await Should.ThrowAsync<PipelineDataException>(() => client.Discover(api, NoSecrets, timeout.Token));
        error.Message.ShouldBe("API returned HTTP 503.");
        await server;
    }

    [TestMethod]
    [DataRow("POST")]
    [DataRow("PUT")]
    [DataRow("PATCH")]
    public async Task Write_WhenTransientFailureOccurs_ThenDoesNotRetry(string method)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            var request = await ReadRequest(connection.GetStream(), timeout.Token);
            request.Method.ShouldBe(method);
            const string response = "HTTP/1.1 503 Service Unavailable\r\nRetry-After: 0\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await connection.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
        }, timeout.Token);

        using var services = CreateServices();
        var client = services.GetRequiredService<PipelineApiClient>();
        var provider = new HttpDataProvider("api", $"http://127.0.0.1:{port}/items", [], Method: method);

        var error = await Should.ThrowAsync<PipelineDataException>(() => client.Write(provider, Encoding.UTF8.GetBytes("{}"), NoSecrets, timeout.Token));

        error.Message.ShouldBe("API returned HTTP 503.");
        await server;
    }

    private static async Task<ObservedRequest> ReadRequest(NetworkStream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync(ct) ?? throw new IOException("HTTP request line is missing.");
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrEmpty(line)) break;
            var separator = line.IndexOf(':');
            if (separator > 0) headers[line[..separator]] = line[(separator + 1)..].Trim();
        }
        return new ObservedRequest(requestLine.Split(' ')[0], headers);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public List<ObservedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new ObservedRequest(request.Method.Method,
                request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed record ObservedRequest(string Method, Dictionary<string, string> Headers);
}
