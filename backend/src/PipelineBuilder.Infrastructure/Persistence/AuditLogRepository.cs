using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

internal sealed class AuditLogRepository(PipelineDbContext db) : IAuditLogRepository
{
    public async Task Record(AuditEventInput entry, CancellationToken ct)
    {
        db.AuditEvents.Add(new AuditEventEntity
        {
            Id = Guid.NewGuid(),
            OccurredAt = entry.OccurredAt,
            ActorId = entry.ActorId,
            Actor = entry.Actor,
            Action = entry.Action,
            Target = entry.Target,
            RequestUrl = entry.RequestUrl,
            StatusCode = entry.StatusCode
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<AuditEventRecord[]> GetRecent(int count, CancellationToken ct)
    {
        var entries = await db.AuditEvents.AsNoTracking().OrderByDescending(entry => entry.OccurredAt)
            .Take(count).ToArrayAsync(ct);
        return entries.Select(entry => entry.MapTo()).ToArray();
    }
}
