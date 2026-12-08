using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Health;
using PipelineBuilder.Infrastructure.JobHandlers;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using Testcontainers.PostgreSql;
using TickerQ.DependencyInjection;
using TickerQ.Utilities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

[TestClass]
[TestCategory("Docker")]
public sealed partial class ExecutePipelineJobTests
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(60));
    private readonly Guid _pipelineId = Guid.NewGuid();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private PipelineWorkerState _worker = null!;
    private ExecutePipelineJob _sut = null!;
    private string _root = "";

    [TestInitialize]
    public async Task Initialize()
    {
        await _postgres.StartAsync(_timeout.Token);
        _root = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "input"));
        Directory.CreateDirectory(Path.Combine(_root, "output"));
        await File.WriteAllTextAsync(Path.Combine(_root, "input/in.csv"), "age\n32\n", _timeout.Token);
        await File.WriteAllTextAsync(Path.Combine(_root, "output/existing.parquet"), "preserve me", _timeout.Token);
    }

    private async Task StartApp(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment, ContentRootPath = _root,
            ApplicationName = typeof(ExecutePipelineJob).Assembly.GetName().Name
        });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pipelines"] = _postgres.GetConnectionString(),
            ["PipelineSecrets:EncryptionKey"] = Convert.ToBase64String(new byte[32]),
            ["Files:InputRoot"] = "input", ["Files:OutputRoot"] = "output",
            ["Cors:AllowedOrigins:0"] = "https://designer.example.test",
            ["Authentication:Authority"] = "https://identity.example.test",
            ["Authentication:Audience"] = "pipeline-builder"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false)));
        builder.Services.AddApplication().AddInfrastructure(builder.Configuration, builder.Environment);
        _app = builder.Build();
        _app.UseRouting();
        _app.UseTickerQ(TickerQStartMode.Manual);
        _app.MapControllers();
        await _app.StartAsync(_timeout.Token);
        _worker = _app.Services.GetRequiredService<PipelineWorkerState>();
        CreateSut();
        _client = new HttpClient { BaseAddress = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    }

    private void CreateSut() => _sut = new(_app.Services.GetRequiredService<IServiceScopeFactory>(), _worker,
        _app.Services.GetRequiredService<PipelineWorkerSettings>(), NullLogger<ExecutePipelineJob>.Instance);

    [TestCleanup]
    public async Task Cleanup()
    {
        _client?.Dispose();
        if (_app is not null) await _app.DisposeAsync();
        await _postgres.DisposeAsync();
        _timeout.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private async Task QueueRuns(int count)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var start = scope.ServiceProvider.GetRequiredService<IUseCase<StartRunInput, StartRunOutput>>();
        for (var index = 0; index < count; index++)
        {
            var queued = await start.Handle(new(_pipelineId, 1, "test"), _timeout.Token);
            queued.IsError.ShouldBeFalse(string.Join("; ", queued.Errors.Select(error => $"{error.Code}: {error.Description}")));
        }
    }

    private async Task<RunRecord[]> WaitForRuns(int count)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        while (true)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var runs = await scope.ServiceProvider.GetRequiredService<IDesignerQueries>().GetRuns(0, 25, _pipelineId, limit.Token);
            if (runs.Length == count && runs.All(run => run.Status is "Succeeded" or "Failed" or "Stopped")) return runs;
            await Task.Delay(TimeSpan.FromMilliseconds(25), limit.Token);
        }
    }

    [TestMethod]
    public async Task Start_WhenRunHadPendingStop_ThenMarksRunAndStepInterrupted()
    {
        var runId = Guid.NewGuid();
        await using (var db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>()
            .UseNpgsql(_postgres.GetConnectionString()).Options))
        {
            await db.Initialize(_timeout.Token);
            var document = new DocumentRecord("Recovery", new DefinitionRecord(1, [
                TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]),
                TestSteps.ParquetOut("out", "out.parquet")
            ]), JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
            db.Pipelines.Add(new PipelineEntity
            {
                Id = _pipelineId, Revision = 1,
                Document = JsonSerializer.Serialize(document, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
            db.Runs.Add(new RunEntity
            {
                Id = runId, PipelineId = _pipelineId, Revision = 1, Environment = "test", Snapshot = "{}",
                Status = "Running", StopState = "Requested", CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(_timeout.Token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "RunSteps" ("RunId", "StepId", "StepType", "Status", "StartedAt")
                VALUES ({runId}, {"read"}, {"Read"}, {"Running"}, {DateTimeOffset.UtcNow})
                """, _timeout.Token);
        }

        await StartApp("Development");

        await using var scope = _app.Services.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IDesignerQueries>();
        var run = (await queries.GetRun(runId, _timeout.Token))!;
        run.Status.ShouldBe("Interrupted");
        run.Error.ShouldNotBeNullOrWhiteSpace();
        (await queries.GetRunStepLogs(runId, _timeout.Token)).Single().Status.ShouldBe("Interrupted");
    }

    [TestMethod]
    public async Task Execute_When_QueuedAfterIdle_Then_StartsPromptlyAndDrainsWithoutSchedulingGaps()
    {
        await StartApp("Development");
        _worker.IsRunning.ShouldBeTrue();
        var schedulerOnly = new WorkerHealthCheck(_app.Services.GetRequiredService<ITickerHost>(), new PipelineWorkerState());
        (await schedulerOnly.CheckHealthAsync(new(), _timeout.Token)).Status.ShouldBe(HealthStatus.Unhealthy);
        var definition = new DefinitionRecord(1, [TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "existing.parquet")]);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var save = scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>();
            (await save.Handle(new(_pipelineId, 0, new("Worker regression", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() })), _timeout.Token)).IsError.ShouldBeFalse();
        }
        await Task.Delay(TimeSpan.FromSeconds(3), _timeout.Token);
        await QueueRuns(3);

        var runs = await WaitForRuns(3);

        runs.ShouldAllBe(run => run.StartedAt.HasValue && (run.StartedAt.Value - run.CreatedAt).TotalSeconds < 2);
        (runs.Max(run => run.StartedAt)!.Value - runs.Min(run => run.StartedAt)!.Value).TotalSeconds.ShouldBeLessThan(1);
        runs.ShouldAllBe(run => run.Status == "Succeeded" && run.Error == null);
        foreach (var run in runs)
            File.Exists(Path.Combine(_root, "output", "runs", run.Id.ToString("N"), "existing.parquet")).ShouldBeTrue();
        await _sut.Execute(_timeout.Token); // A second dashboard invocation must not create another pump.
        _worker.IsRunning.ShouldBeTrue();
        await Task.Delay(TimeSpan.FromSeconds(2), _timeout.Token);
        await QueueRuns(1);
        var afterIdle = (await WaitForRuns(4)).OrderByDescending(run => run.CreatedAt).First();
        (afterIdle.StartedAt!.Value - afterIdle.CreatedAt).TotalSeconds.ShouldBeLessThan(2);
        (await File.ReadAllTextAsync(Path.Combine(_root, "output/existing.parquet"), _timeout.Token)).ShouldBe("preserve me");
        await _app.StopAsync(_timeout.Token);
        using var stopLimit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (_worker.IsRunning) await Task.Delay(TimeSpan.FromMilliseconds(10), stopLimit.Token);
    }

    [TestMethod]
    public async Task Dashboard_When_Development_Then_ServesUiAndNumericStatuses()
    {
        await StartApp("Development");

        var html = await _client.GetStringAsync("/tickerq-dashboard", _timeout.Token);
        var json = await _client.GetStringAsync("/tickerq-dashboard/api/time-tickers", _timeout.Token);

        html.ShouldContain("TickerQConfig");
        html.ShouldContain("/tickerq-dashboard/");
        using var result = JsonDocument.Parse(json);
        result.RootElement.EnumerateArray().ShouldContain(ticker => ticker.GetProperty("function").GetString() == "ExecutePipeline" && ticker.GetProperty("status").ValueKind == JsonValueKind.Number);
    }

    [TestMethod]
    public async Task Dashboard_When_Production_Then_DoesNotExposeUiOrControllers()
    {
        await StartApp("Production");

        using var dashboard = await _client.GetAsync("/tickerq-dashboard", _timeout.Token);
        using var dashboardApi = await _client.GetAsync("/api/options", _timeout.Token);

        dashboard.StatusCode.ShouldBe(System.Net.HttpStatusCode.NotFound);
        dashboardApi.StatusCode.ShouldBe(System.Net.HttpStatusCode.NotFound);
        _worker.IsRunning.ShouldBeTrue();
    }
}
