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
using Shouldly;

namespace PipelineBuilder.Infrastructure.Tests.Files;

[TestClass]
public sealed class PipelineApiClientTests
{
    private static ServiceProvider CreateServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PipelineApi:AllowedHosts"] = "127.0.0.1" })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPipelineApiClient();
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public async Task Discover_WhenTransientFailureThenAnonymousCall_ThenRetriesAndDoesNotReuseCredentials()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var previousSecret = Environment.GetEnvironmentVariable("PIPELINE_BUILDER_TEST_API_TOKEN");
        Environment.SetEnvironmentVariable("PIPELINE_BUILDER_TEST_API_TOKEN", "test-token");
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
            var authenticated = new ApiInputStep("api", url, [], "items", Authentication: "bearer",
                Token: "${secret.PIPELINE_BUILDER_TEST_API_TOKEN}", Headers: new() { ["X-Source"] = "pipeline" });

            (await client.Discover(authenticated, timeout.Token)).Schema.Single().Name.ShouldBe("id");
            (await client.Discover(new ApiInputStep("api", url, [], "items"), timeout.Token)).Schema.Single().Name.ShouldBe("id");
            await server;

            observed.Count.ShouldBe(3);
            observed.Take(2).ShouldAllBe(request => request.Headers["Authorization"] == "Bearer test-token");
            observed.Take(2).ShouldAllBe(request => request.Headers["X-Source"] == "pipeline");
            observed[2].Headers.ContainsKey("Authorization").ShouldBeFalse();
            observed[2].Headers.ContainsKey("X-Source").ShouldBeFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PIPELINE_BUILDER_TEST_API_TOKEN", previousSecret);
            listener.Stop();
        }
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
        var api = new ApiInputStep("api", $"http://127.0.0.1:{port}/items", [], "items", Method: "POST", Body: "{}");

        var error = await Should.ThrowAsync<PipelineDataException>(() => client.Discover(api, timeout.Token));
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

    private sealed record ObservedRequest(string Method, Dictionary<string, string> Headers);
}
