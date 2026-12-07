using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Infrastructure.Settings;

namespace PipelineBuilder.Infrastructure.Persistence;

internal sealed class EmailOutboxWorker(
    IServiceScopeFactory scopes,
    IOptions<EmailOptions> emailOptions,
    IHostEnvironment environment,
    ILogger<EmailOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await ProcessOne(stoppingToken))
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Email outbox processing failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    [SuppressMessage("Security", "S5332:EnableSsl should be set to true", Justification = "TLS is enforced outside Development; the local Papercut relay only accepts plaintext SMTP.")]
    private async Task<bool> ProcessOne(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PipelineDbContext>();
        var now = DateTimeOffset.UtcNow;
        var item = await db.EmailOutbox.AsNoTracking()
            .Where(email => email.SentAt == null && email.NextAttemptAt <= now &&
                (email.LockedUntil == null || email.LockedUntil < now))
            .OrderBy(email => email.CreatedAt).FirstOrDefaultAsync(ct);
        if (item is null) return false;

        var locked = await db.EmailOutbox.Where(email => email.Id == item.Id && email.SentAt == null &&
                email.NextAttemptAt <= now && (email.LockedUntil == null || email.LockedUntil < now))
            .ExecuteUpdateAsync(setters => setters.SetProperty(email => email.LockedUntil, now.AddMinutes(2)), ct);
        if (locked == 0) return true;

        try
        {
            var settings = emailOptions.Value;
            using var message = new MailMessage(settings.From, item.To)
            {
                Subject = item.Subject,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8
            };
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(item.Body, Encoding.UTF8, MediaTypeNames.Text.Plain));
            // shortcut: rows queued before templates existed have no HtmlBody; drop this fallback once they have drained.
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
                item.HtmlBody ?? AccountEmailLayout.ToHtml(item.Subject, item.Body), Encoding.UTF8, MediaTypeNames.Text.Html));
            using var client = new SmtpClient(settings.SmtpHost, settings.SmtpPort) { EnableSsl = true };
            if (environment.IsDevelopment())
            {
                // Papercut's local development listener is plaintext.
                client.EnableSsl = false;
            }
            if (!string.IsNullOrWhiteSpace(settings.Username))
                client.Credentials = new NetworkCredential(settings.Username, settings.Password);
            await client.SendMailAsync(message, ct);
            await db.EmailOutbox.Where(email => email.Id == item.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(email => email.SentAt, DateTimeOffset.UtcNow)
                    .SetProperty(email => email.LockedUntil, (DateTimeOffset?)null)
                    .SetProperty(email => email.LastError, (string?)null), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var attempts = item.AttemptCount + 1;
            var delaySeconds = Math.Min(3600, 30 * Math.Pow(2, Math.Min(attempts - 1, 7)));
            logger.LogWarning(exception, "Email delivery failed for outbox item {EmailId}; retry {Attempt}.", item.Id, attempts);
            await db.EmailOutbox.Where(email => email.Id == item.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(email => email.AttemptCount, attempts)
                    .SetProperty(email => email.NextAttemptAt, DateTimeOffset.UtcNow.AddSeconds(delaySeconds))
                    .SetProperty(email => email.LockedUntil, (DateTimeOffset?)null)
                    .SetProperty(email => email.LastError, exception.Message.Length > 2000 ? exception.Message[..2000] : exception.Message), ct);
        }
        return true;
    }
}
