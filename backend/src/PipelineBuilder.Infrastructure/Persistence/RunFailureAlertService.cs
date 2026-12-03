using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

internal sealed class RunFailureAlertService(PipelineDbContext db, IOptions<PipelineAlertOptions> options,
    IConfiguration configuration) : IRunFailureAlerts
{
    public async Task Queue(RunFailureAlertRecord alert, CancellationToken ct)
    {
        var recipients = options.Value.Recipients.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var recipient in recipients)
        {
            var dedupeKey = $"run-failed:{alert.RunId:N}:{recipient.ToUpperInvariant()}";
            if (await db.EmailOutbox.AnyAsync(item => item.DedupeKey == dedupeKey, ct)) continue;
            db.EmailOutbox.Add(new EmailOutboxEntity
            {
                Id = Guid.NewGuid(),
                To = recipient,
                Subject = $"Pipeline run failed: {alert.PipelineName}",
                Body = $"Pipeline: {alert.PipelineName}\n" +
                    $"Pipeline ID: {alert.PipelineId:N}\n" +
                    $"Open pipeline:\n{PipelineUrl(alert.PipelineId)}\n" +
                    $"Revision {alert.Revision} failed.\n" +
                    $"Run: {alert.RunId:N}\nEnvironment: {alert.Environment}\nTrigger: {alert.Trigger}\n" +
                    $"Failing step: {alert.BlockId ?? "unknown"}\nError: {alert.Error}",
                CreatedAt = DateTimeOffset.UtcNow,
                NextAttemptAt = DateTimeOffset.UtcNow,
                DedupeKey = dedupeKey
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private string PipelineUrl(Guid pipelineId) =>
        $"{(configuration["Email:FrontendUrl"] ?? throw new InvalidOperationException("Configure Email:FrontendUrl.")).TrimEnd('/')}/?page=designer&pipeline={Uri.EscapeDataString(pipelineId.ToString())}";
}
