using ErrorOr;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class ScheduleRepository(PipelineDbContext db) : IScheduleRepository
{
    private const string UniqueViolation = "23505";

    public async Task<ErrorOr<int>> Save(Guid id, int expectedRevision, string alias, string cronExpression, bool isEnabled, CancellationToken ct)
    {
        await Lock(id, ct);
        var entity = await db.Schedules.SingleOrDefaultAsync(s => s.Id == id, ct);
        if ((entity?.Revision ?? 0) != expectedRevision) return Error.Conflict(ScheduleErrorCodes.Revision, "Schedule changed. Reload before saving.");
        var normalized = ScheduleEntity.Normalize(alias);
        if (await db.Schedules.AnyAsync(s => s.NormalizedAlias == normalized && s.Id != id, ct)) return AliasTaken(alias);
        if (entity is null)
        {
            entity = new ScheduleEntity { Id = id, LastFiredAt = DateTimeOffset.UtcNow };
            db.Schedules.Add(entity);
        }
        else if (entity.CronExpression != cronExpression || entity.IsEnabled != isEnabled)
            entity.LastFiredAt = DateTimeOffset.UtcNow;
        entity.Alias = alias;
        entity.NormalizedAlias = normalized;
        entity.CronExpression = cronExpression;
        entity.IsEnabled = isEnabled;
        entity.Revision++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: UniqueViolation }) { return AliasTaken(alias); }
        return entity.Revision;
    }

    public async Task<ErrorOr<bool>> Delete(Guid id, int expectedRevision, CancellationToken ct)
    {
        await Lock(id, ct);
        var entity = await db.Schedules.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (entity is null) return Error.NotFound(ScheduleErrorCodes.NotFound, "Schedule not found.");
        if (entity.Revision != expectedRevision) return Error.Conflict(ScheduleErrorCodes.Revision, "Schedule changed. Reload before deleting.");
        db.Schedules.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public Task LockForTrigger(Guid scheduleId, CancellationToken ct) => Lock(scheduleId, ct);

    public async Task SetLastFiredAt(Guid scheduleId, DateTimeOffset occurrence, CancellationToken ct)
    {
        var schedule = await db.Schedules.SingleOrDefaultAsync(entry => entry.Id == scheduleId, ct);
        if (schedule is null || occurrence <= schedule.LastFiredAt) return;
        schedule.LastFiredAt = occurrence;
        await db.SaveChangesAsync(ct);
    }

    private Task Lock(Guid scheduleId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"schedule:" + scheduleId}))", ct);

    private static Error AliasTaken(string alias) => Error.Conflict(ScheduleErrorCodes.Alias, $"A schedule named '{alias}' already exists.");
}
