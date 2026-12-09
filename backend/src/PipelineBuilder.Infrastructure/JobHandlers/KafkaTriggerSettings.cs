using System.Security.Cryptography;
using System.Text;
using Confluent.Kafka;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Infrastructure.JobHandlers;

internal static class KafkaTriggerSettings
{
    internal static string StartGroup(Guid pipelineId, string triggerId, string environment) =>
        "pipelinebuilder-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{pipelineId:D}\n{triggerId.Length}:{triggerId}{environment.Length}:{environment}"))).ToLowerInvariant();

    internal static ConsumerConfig Config(KafkaProviderRecord provider, string password, string group, bool stop) => new()
    {
        BootstrapServers = provider.BootstrapServers,
        GroupId = group,
        EnableAutoCommit = false,
        EnableAutoOffsetStore = false,
        AutoOffsetReset = stop || provider.InitialOffset == "Latest" ? AutoOffsetReset.Latest : AutoOffsetReset.Earliest,
        SecurityProtocol = Enum.Parse<SecurityProtocol>(provider.SecurityProtocol, true),
        SaslMechanism = provider.SecurityProtocol.StartsWith("Sasl", StringComparison.OrdinalIgnoreCase)
            ? Enum.Parse<SaslMechanism>(provider.SaslMechanism, true) : null,
        SaslUsername = string.IsNullOrEmpty(provider.Username) ? null : provider.Username,
        SaslPassword = string.IsNullOrEmpty(password) ? null : password
    };
}
