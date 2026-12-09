using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using Shouldly;
using Testcontainers.Kafka;

namespace PipelineBuilder.Infrastructure.Tests.JobHandlers;

public sealed partial class ExecutePipelineJobTests
{
    [TestMethod]
    public async Task KafkaStopTrigger_WhenMessageArrives_ThenStopsRunningPipeline()
    {
        await using var kafka = new KafkaBuilder("apache/kafka:4.0.0").Build();
        await kafka.StartAsync(_timeout.Token);
        var bootstrap = kafka.GetBootstrapAddress().Replace("PLAINTEXT://", "", StringComparison.OrdinalIgnoreCase);
        var input = $"input-{Guid.NewGuid():N}";
        var control = $"stop-{Guid.NewGuid():N}";
        var previous = Environment.GetEnvironmentVariable("PipelineKafka__AllowedHosts");
        var previousDiscovery = Environment.GetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery");
        Environment.SetEnvironmentVariable("PipelineKafka__AllowedHosts", new Uri("http://" + bootstrap).Host);
        Environment.SetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery", "true");
        try
        {
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrap }).Build();
            await admin.CreateTopicsAsync([
                new TopicSpecification { Name = input, NumPartitions = 1, ReplicationFactor = 1 },
                new TopicSpecification { Name = control, NumPartitions = 1, ReplicationFactor = 1 }
            ]);
            await StartApp("Development");
            var definition = new DefinitionRecord(1, [
                new ReadRecord("read", new KafkaProviderRecord("source", bootstrap, input, $"data-{Guid.NewGuid():N}",
                    [new("id", ColumnTypeRecord.Int64)], InitialOffset: "Earliest"), new ManualStopReadCriteriaRecord(), BatchSize: 10),
                new WriteRecord("write", new ParquetProviderRecord("out", "existing.parquet"))
            ]);
            var trigger = new KafkaProviderRecord("stop-provider", bootstrap, control, "", []);
            var document = new DocumentRecord("Kafka stop", definition, JsonSerializer.SerializeToElement(new { }),
                new() { ["test"] = new() }, [new ReactiveStopTriggerRecord("stop", trigger, ["test"])]);
            await using (var scope = _app.Services.CreateAsyncScope())
            {
                var saved = await scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>()
                    .Handle(new(_pipelineId, 0, document), _timeout.Token);
                saved.IsError.ShouldBeFalse(string.Join("; ", saved.Errors.Select(error => $"{error.Code}: {error.Description}")));
            }
            await QueueRuns(1);
            await WaitForStatus("Running");
            using var producer = new ProducerBuilder<Null, string>(new ProducerConfig { BootstrapServers = bootstrap }).Build();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_timeout.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            RunRecord run;
            do
            {
                run = (await CurrentRuns()).Single();
                if (run.Status is "Succeeded" or "Failed" or "Stopped") break;
                await producer.ProduceAsync(control, new Message<Null, string> { Value = "stop" }, limit.Token);
                await Task.Delay(500, limit.Token);
            } while (true);
            run.Status.ShouldBe("Stopped", run.Error);
            run.StopState.ShouldBe("Completed");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineKafka__AllowedHosts", previous);
            Environment.SetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery", previousDiscovery);
        }
    }

    [TestMethod]
    public async Task KafkaStartTrigger_WhenTwoMessagesArrive_ThenAdmitsTwoRuns()
    {
        await using var kafka = new KafkaBuilder("apache/kafka:4.0.0").Build();
        await kafka.StartAsync(_timeout.Token);
        var bootstrap = kafka.GetBootstrapAddress().Replace("PLAINTEXT://", "", StringComparison.OrdinalIgnoreCase);
        var topic = $"start-{Guid.NewGuid():N}";
        var previous = Environment.GetEnvironmentVariable("PipelineKafka__AllowedHosts");
        var previousDiscovery = Environment.GetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery");
        Environment.SetEnvironmentVariable("PipelineKafka__AllowedHosts", new Uri("http://" + bootstrap).Host);
        Environment.SetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery", "true");
        try
        {
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrap }).Build();
            await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);
            await StartApp("Development");
            var definition = new DefinitionRecord(1, [
                new ReadRecord("read", new CsvProviderRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)])),
                new WriteRecord("write", new ParquetProviderRecord("out", "existing.parquet"))
            ]);
            var provider = new KafkaProviderRecord("start-provider", "${env.KAFKA}", "${env.TOPIC}",
                $"start-group-{Guid.NewGuid():N}", [], InitialOffset: "Earliest");
            var document = new DocumentRecord("Kafka start", definition, JsonSerializer.SerializeToElement(new { }),
                new() { ["test"] = new() { ["KAFKA"] = bootstrap, ["TOPIC"] = topic } },
                [new ReactiveStartTriggerRecord("start", provider, ["test"])]);
            await using (var scope = _app.Services.CreateAsyncScope())
            {
                var saved = await scope.ServiceProvider.GetRequiredService<IUseCase<SavePipelineInput, SavePipelineOutput>>()
                    .Handle(new(_pipelineId, 0, document), _timeout.Token);
                saved.IsError.ShouldBeFalse(string.Join("; ", saved.Errors.Select(error => $"{error.Code}: {error.Description}")));
            }
            using var producer = new ProducerBuilder<Null, string>(new ProducerConfig { BootstrapServers = bootstrap }).Build();
            await producer.ProduceAsync(topic, new Message<Null, string> { Value = "first" }, _timeout.Token);
            await producer.ProduceAsync(topic, new Message<Null, string> { Value = "second" }, _timeout.Token);
            await WaitForRunCount(2);
            (await CurrentRuns()).Length.ShouldBe(2);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineKafka__AllowedHosts", previous);
            Environment.SetEnvironmentVariable("PipelineKafka__AllowUnrestrictedBrokerDiscovery", previousDiscovery);
        }
    }
}
