using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.Email;
using PipelineBuilder.Infrastructure.Settings;

namespace PipelineBuilder.Infrastructure.Persistence;

internal sealed class RunFailureAlertPublisher(PipelineDbContext db, IOptions<PipelineAlertOptions> options,
    IOptions<EmailOptions> emailOptions, IEmailRenderer emails) : IRunFailureAlerts
{
    public async Task Queue(RunFailureAlertRecord alert, CancellationToken ct)
    {
        var email = emails.Render(EmailKind.RunFailed, new Dictionary<string, object>
        {
            ["pipelineName"] = alert.PipelineName, ["pipelineId"] = alert.PipelineId.ToString("N"),
            ["link"] = PipelineUrl(alert.PipelineId), ["revision"] = alert.Revision, ["runId"] = alert.RunId.ToString("N"),
            ["environment"] = alert.Environment, ["trigger"] = alert.Trigger, ["blockId"] = alert.BlockId ?? "unknown",
            ["error"] = alert.Error
        });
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
                Subject = email.Subject,
                Body = email.Text,
                HtmlBody = email.Html,
                CreatedAt = DateTimeOffset.UtcNow,
                NextAttemptAt = DateTimeOffset.UtcNow,
                DedupeKey = dedupeKey
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private string PipelineUrl(Guid pipelineId)
    {
        var frontendUrl = emailOptions.Value.FrontendUrl;
        if (string.IsNullOrWhiteSpace(frontendUrl)) throw new InvalidOperationException("Configure Email:FrontendUrl.");
        return $"{frontendUrl.TrimEnd('/')}/designer?pipeline={Uri.EscapeDataString(pipelineId.ToString())}";
    }
}
