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
using PipelineBuilder.Application.UseCases.Schedules;
using PipelineBuilder.Infrastructure.Health;
using PipelineBuilder.Infrastructure.JobHandlers;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using RabbitMQ.Client;
using TickerQ.DependencyInjection;
using TickerQ.Utilities;
using TickerQ.Utilities.Enums;
using TickerQ.Utilities.Interfaces;
using TickerQ.Utilities.Models.Ticker;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

[TestClass]
[TestCategory("Docker")]
public sealed class ExecutePipelineJobTests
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
    public async Task StopTrigger_WhenMessageArrives_ThenStopsBoundRunAndCompletes()
    {
        await using var rabbit = new RabbitMqBuilder("rabbitmq:4-alpine").WithUsername("pipelinebuilder").WithPassword("test-password").Build();
        await rabbit.StartAsync(_timeout.Token);
        var uri = new Uri(rabbit.GetConnectionString());
        var host = uri.Host;
        var port = uri.Port.ToString();
        var user = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[0]);
        var password = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[1]);
        var vhost = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (vhost.Length == 0) vhost = "/";
        var secretName = $"PIPELINE_STOP_RABBIT_{Guid.NewGuid():N}";
        var queue = $"data-{Guid.NewGuid():N}";
        var exchange = $"control-{Guid.NewGuid():N}";
        const string routingKey = "stop";
        var previousAllowed = Environment.GetEnvironmentVariable("PipelineRabbitMq__AllowedHosts");
        var previousSecret = Environment.GetEnvironmentVariable(secretName);
        Environment.SetEnvironmentVariable("PipelineRabbitMq__AllowedHosts", host);
        Environment.SetEnvironmentVariable(secretName, password);
        try
        {
            await using (var connection = await new ConnectionFactory
                { HostName = host, Port = uri.Port, UserName = user, Password = password, VirtualHost = vhost }
                .CreateConnectionAsync(_timeout.Token))
            await using (var channel = await connection.CreateChannelAsync(cancellationToken: _timeout.Token))
            {
                await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
                    arguments: null, cancellationToken: _timeout.Token);
                await channel.ExchangeDeclareAsync(exchange, ExchangeType.Direct, durable: true, autoDelete: false,
                    arguments: null, cancellationToken: _timeout.Token);
            }

            await StartApp("Development");
            var environment = new Dictionary<string, string>
            {
                ["RMQ_HOST"] = host, ["RMQ_PORT"] = port, ["RMQ_USER"] = user,
                ["RMQ_VHOST"] = vhost, ["RMQ_QUEUE"] = queue, ["RMQ_EXCHANGE"] = exchange, ["RMQ_KEY"] = routingKey
            };
            var definition = new DefinitionRecord(2, [
                new ReadRecord("read", new RabbitMqProviderRecord("rabbit-read", "${env.RMQ_HOST}", "${env.RMQ_PORT}",
                    "${env.RMQ_USER}", $"${{secret.{secretName}}}", "${env.RMQ_VHOST}", "${env.RMQ_QUEUE}", "", "",
                    [new("id", ColumnTypeRecord.Int64)], IdleTimeoutMilliseconds: 500), Criteria: new ManualStopReadCriteriaRecord(), BatchSize: 10),
                new WriteRecord("write", new ParquetProviderRecord("out", "existing.parquet"))
            ]);
            var document = new DocumentRecord("Stop trigger", definition, JsonSerializer.SerializeToElement(new { }),
                new() { ["test"] = environment }, [
                    new RabbitMqStopTriggerRecord("stop-trigger", new RabbitMqProviderRecord("stop-provider",
                        "${env.RMQ_HOST}", "${env.RMQ_PORT}", "${env.RMQ_USER}", $"${{secret.{secretName}}}",
                        "${env.RMQ_VHOST}", "", "${env.RMQ_EXCHANGE}", "${env.RMQ_KEY}", [], SslEnabled: false), ["test"])
                ]);
            await using (var scope = _app.Services.CreateAsyncScope())
            {
                var saved = await scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>()
                    .Handle(new(_pipelineId, 0, document), _timeout.Token);
                saved.IsError.ShouldBeFalse(string.Join("; ", saved.Errors.Select(error => $"{error.Code}: {error.Description}")));
            }
            await using (var scope = _app.Services.CreateAsyncScope())
            {
                var stored = await scope.ServiceProvider.GetRequiredService<IDesignerQueries>().GetPipeline(_pipelineId, _timeout.Token);
                stored.ShouldNotBeNull();
                stored.Document.Environments.Keys.ShouldContain("test");
            }
            await QueueRuns(1);
            await WaitForStatus("Running");
            await Task.Delay(TimeSpan.FromSeconds(1), _timeout.Token); // binding happens as the run starts
            await using (var connection = await new ConnectionFactory
                { HostName = host, Port = uri.Port, UserName = user, Password = password, VirtualHost = vhost }
                .CreateConnectionAsync(_timeout.Token))
            await using (var channel = await connection.CreateChannelAsync(cancellationToken: _timeout.Token))
                await channel.BasicPublishAsync(exchange, routingKey, mandatory: true,
                    basicProperties: new BasicProperties(), body: "stop"u8.ToArray(), cancellationToken: _timeout.Token);

            var run = (await WaitForRuns(1)).Single();

            run.Status.ShouldBe("Stopped", run.Error);
            run.StopState.ShouldBe("Completed");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineRabbitMq__AllowedHosts", previousAllowed);
            Environment.SetEnvironmentVariable(secretName, previousSecret);
        }
    }

    [TestMethod]
    public async Task StartTrigger_WhenMessageArrives_ThenAdmitsOneRunPerMessageId()
    {
        await using var rabbit = new RabbitMqBuilder("rabbitmq:4-alpine").WithUsername("pipelinebuilder").WithPassword("test-password").Build();
        await rabbit.StartAsync(_timeout.Token);
        var uri = new Uri(rabbit.GetConnectionString());
        var host = uri.Host;
        var user = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[0]);
        var password = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[1]);
        var vhost = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (vhost.Length == 0) vhost = "/";
        var secretName = $"PIPELINE_START_RABBIT_{Guid.NewGuid():N}";
        var controlQueue = $"starts-{Guid.NewGuid():N}";
        var previousAllowed = Environment.GetEnvironmentVariable("PipelineRabbitMq__AllowedHosts");
        var previousSecret = Environment.GetEnvironmentVariable(secretName);
        Environment.SetEnvironmentVariable("PipelineRabbitMq__AllowedHosts", host);
        Environment.SetEnvironmentVariable(secretName, password);
        try
        {
            await using (var connection = await new ConnectionFactory
                { HostName = host, Port = uri.Port, UserName = user, Password = password, VirtualHost = vhost }
                .CreateConnectionAsync(_timeout.Token))
            await using (var channel = await connection.CreateChannelAsync(cancellationToken: _timeout.Token))
                await channel.QueueDeclareAsync(controlQueue, durable: true, exclusive: false, autoDelete: false,
                    arguments: null, cancellationToken: _timeout.Token);

            await StartApp("Development");
            var environment = new Dictionary<string, string>
            {
                ["RMQ_HOST"] = host, ["RMQ_PORT"] = uri.Port.ToString(), ["RMQ_USER"] = user,
                ["RMQ_VHOST"] = vhost, ["RMQ_CONTROL_QUEUE"] = controlQueue
            };
            var definition = new DefinitionRecord(2, [
                new ReadRecord("read", new CsvProviderRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)])),
                new WriteRecord("write", new ParquetProviderRecord("out", "existing.parquet"))
            ]);
            var document = new DocumentRecord("Start trigger", definition, JsonSerializer.SerializeToElement(new { }),
                new() { ["test"] = environment }, [
                    new RabbitMqStartTriggerRecord("start-trigger", new RabbitMqProviderRecord("start-provider",
                        "${env.RMQ_HOST}", "${env.RMQ_PORT}", "${env.RMQ_USER}", $"${{secret.{secretName}}}",
                        "${env.RMQ_VHOST}", "${env.RMQ_CONTROL_QUEUE}", "", "", [], SslEnabled: false), ["test"])
                ]);
            await using (var scope = _app.Services.CreateAsyncScope())
            {
                var saved = await scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>()
                    .Handle(new(_pipelineId, 0, document), _timeout.Token);
                saved.IsError.ShouldBeFalse(string.Join("; ", saved.Errors.Select(error => $"{error.Code}: {error.Description}")));
                var stored = await scope.ServiceProvider.GetRequiredService<IDesignerQueries>().GetPipeline(_pipelineId, _timeout.Token);
                ((RabbitMqProviderRecord)stored!.Document.Triggers!.OfType<RabbitMqStartTriggerRecord>().ShouldHaveSingleItem().Provider)
                    .Queue.ShouldBe("${env.RMQ_CONTROL_QUEUE}");
            }

            await PublishControl("message-1");
            await WaitForRunCount(1);
            await PublishControl("message-1"); // Redelivery of the same publisher message ID.
            await Task.Delay(TimeSpan.FromSeconds(1), _timeout.Token);
            (await CurrentRuns()).Length.ShouldBe(1);
            await PublishControl("message-2");
            await WaitForRunCount(2);

            async Task PublishControl(string messageId)
            {
                await using var connection = await new ConnectionFactory
                    { HostName = host, Port = uri.Port, UserName = user, Password = password, VirtualHost = vhost }
                    .CreateConnectionAsync(_timeout.Token);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: _timeout.Token);
                await channel.BasicPublishAsync("", controlQueue, mandatory: true,
                    basicProperties: new BasicProperties { MessageId = messageId },
                    body: "start"u8.ToArray(), cancellationToken: _timeout.Token);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineRabbitMq__AllowedHosts", previousAllowed);
            Environment.SetEnvironmentVariable(secretName, previousSecret);
        }
    }

    private async Task<RunRecord[]> CurrentRuns()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDesignerQueries>().GetRuns(0, 25, _pipelineId, _timeout.Token);
    }

    private async Task WaitForRunCount(int count)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        while ((await CurrentRuns()).Length < count) await Task.Delay(TimeSpan.FromMilliseconds(50), limit.Token);
    }

    private async Task WaitForStatus(string status)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var runs = await scope.ServiceProvider.GetRequiredService<IDesignerQueries>().GetRuns(0, 25, _pipelineId, limit.Token);
            if (runs.Any(run => run.Status == status)) return;
            await Task.Delay(TimeSpan.FromMilliseconds(50), limit.Token);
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
                new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]),
                new ParquetRecord("out", "out.parquet")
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
        var definition = new DefinitionRecord(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "existing.parquet")]);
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
    public async Task Schedules_When_PipelineHasScheduleTrigger_Then_RegistersCronTickerQueuesScheduledRunsAndRestoresAfterRestart()
    {
        await StartApp("Development");
        var scheduleId = Guid.NewGuid();
        var alias = "every-minute-" + scheduleId.ToString("N")[..8];
        var definition = new DefinitionRecord(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "existing.parquet")]);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            (await services.GetRequiredService<IUseCase<SaveScheduleInput, SaveScheduleOutput>>().Handle(new(scheduleId, 0, alias, "* * * * *", true), _timeout.Token)).IsError.ShouldBeFalse();
            CronTickers(alias).ShouldHaveSingleItem(); // enabled schedules remain registered even without subscriptions
            var document = new DocumentRecord("Scheduled", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() },
                [new ScheduleTriggerRecord("schedule-block", alias.ToUpperInvariant(), ["test"])]);
            (await services.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>().Handle(new(_pipelineId, 0, document), _timeout.Token)).IsError.ShouldBeFalse();
        }
        var ticker = CronTickers(alias).ShouldHaveSingleItem();
        ticker.Function.ShouldBe(TriggerScheduleJob.FunctionName);
        ticker.Expression.ShouldBe("* * * * *");
        TickerHelper.ReadTickerRequest<Guid>(ticker.Request).ShouldBe(scheduleId);

        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<TriggerScheduledRunsInput, TriggerScheduledRunsOutput>>()
                .Handle(new(scheduleId, DateTimeOffset.UtcNow.AddMinutes(2)), _timeout.Token)).Value.Queued.ShouldBe(1);
        var run = (await WaitForRuns(1)).Single();
        run.Trigger.ShouldBe($"Scheduled: {alias}");
        run.Status.ShouldBe("Succeeded");
        run.Error.ShouldBeNull();
        File.Exists(Path.Combine(_root, "output", "runs", run.Id.ToString("N"), "existing.parquet")).ShouldBeTrue();

        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<SaveScheduleInput, SaveScheduleOutput>>().Handle(new(scheduleId, 1, alias, "*/5 * * * *", false), _timeout.Token)).IsError.ShouldBeFalse();
        CronTickers(alias).ShouldBeEmpty();
        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<SaveScheduleInput, SaveScheduleOutput>>().Handle(new(scheduleId, 2, alias, "*/5 * * * *", true), _timeout.Token)).IsError.ShouldBeFalse();
        CronTickers(alias).ShouldHaveSingleItem().Expression.ShouldBe("*/5 * * * *");

        // TickerQ storage is static in-process memory; clear it to simulate a real process restart.
        var storage = _app.Services.GetRequiredService<ITickerPersistenceProvider<TimeTicker, CronTicker>>();
        await storage.RemoveCronTickers(CronTickers(alias), cancellationToken: _timeout.Token);
        await _app.DisposeAsync();
        _client.Dispose();
        await StartApp("Development");

        CronTickers(alias).ShouldHaveSingleItem().Expression.ShouldBe("*/5 * * * *");
    }

    [TestMethod]
    public async Task FileTriggers_WhenWatchedFileIsAddedThenUpdated_ThenQueuesOnceAndRestoresObservationAfterRestart()
    {
        await StartApp("Development");
        var document = new DocumentRecord("File trigger test",
            new(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "existing.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() },
            [new FileTriggerRecord("added", "watched.csv", "added", ["test"]),
                new FileTriggerRecord("updated", "watched.csv", "updated", ["test"])]);
        await using (var scope = _app.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>()
                .Handle(new(_pipelineId, 0, document), _timeout.Token)).IsError.ShouldBeFalse();

        await Task.Delay(TimeSpan.FromSeconds(3), _timeout.Token); // establish the persisted missing-file baseline
        var watchedPath = Path.Combine(_root, "input", "watched.csv");
        await File.WriteAllTextAsync(watchedPath, "a", _timeout.Token);
        var added = (await WaitForRuns(1)).ShouldHaveSingleItem();
        added.Trigger.ShouldStartWith("File: added:");
        added.TriggeredBy.ShouldBe("File added: watched.csv");

        await File.WriteAllTextAsync(watchedPath, "updated contents", _timeout.Token);
        var updatedRuns = await WaitForRuns(2);
        updatedRuns.Select(run => run.Trigger).ShouldContain(trigger => trigger.StartsWith("File: updated:", StringComparison.Ordinal));
        updatedRuns.Count(run => run.Trigger.StartsWith("File: added:", StringComparison.Ordinal)).ShouldBe(1);

        await _app.DisposeAsync();
        _client.Dispose();
        await StartApp("Development");
        await Task.Delay(TimeSpan.FromSeconds(3), _timeout.Token);

        await using var restartedScope = _app.Services.CreateAsyncScope();
        var persistedRuns = await restartedScope.ServiceProvider.GetRequiredService<IDesignerQueries>()
            .GetRuns(0, 25, _pipelineId, _timeout.Token);
        persistedRuns.Length.ShouldBe(2);
    }

    private CronTicker[] CronTickers(string alias) => _app.Services.GetRequiredService<ITickerPersistenceProvider<TimeTicker, CronTicker>>()
        .GetAllCronTickers(cancellationToken: _timeout.Token).GetAwaiter().GetResult().Where(t => t.Description?.Contains($"'{alias}'") == true).ToArray();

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
