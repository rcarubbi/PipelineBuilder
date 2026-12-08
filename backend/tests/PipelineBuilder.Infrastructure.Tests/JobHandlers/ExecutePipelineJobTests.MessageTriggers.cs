using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using Shouldly;
using Testcontainers.RabbitMq;
using RabbitMQ.Client;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

public sealed partial class ExecutePipelineJobTests
{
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
            var definition = new DefinitionRecord(1, [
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
            var definition = new DefinitionRecord(1, [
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

}
