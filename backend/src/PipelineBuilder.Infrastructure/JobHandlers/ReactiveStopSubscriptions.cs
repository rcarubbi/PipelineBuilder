using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed class ReactiveStopSubscriptions(RabbitMqStopSubscriptions rabbit, KafkaStopSubscriptions kafka,
    ProviderPluginStopSubscriptions plugins) : IRunStopSubscriptions
{
    public async Task Open(ClaimedRunRecord run, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        await rabbit.Open(run, secrets, ct);
        try
        {
            await kafka.Open(run, secrets, ct);
            await plugins.Open(run, secrets, ct);
        }
        catch { await rabbit.Close(run.Id); throw; }
    }

    public async Task Close(Guid runId)
    {
        try { await plugins.Close(runId); }
        finally
        {
            try { await kafka.Close(runId); }
            finally { await rabbit.Close(runId); }
        }
    }
}
