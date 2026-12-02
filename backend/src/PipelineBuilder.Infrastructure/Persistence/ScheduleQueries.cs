using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class ScheduleQueries(PipelineDbContext db) : IScheduleQueries
{
    public Task<ScheduleRecord[]> GetSchedules(CancellationToken ct) => Load(db.Schedules.AsNoTracking(), ct);

    public async Task<ScheduleRecord?> GetSchedule(Guid id, CancellationToken ct) =>
        (await Load(db.Schedules.AsNoTracking().Where(s => s.Id == id), ct)).SingleOrDefault();

    public async Task<ScheduleRecord?> GetScheduleByAlias(string alias, CancellationToken ct)
    {
        var normalized = ScheduleEntity.Normalize(alias);
        return (await Load(db.Schedules.AsNoTracking().Where(s => s.NormalizedAlias == normalized), ct)).SingleOrDefault();
    }

    private async Task<ScheduleRecord[]> Load(IQueryable<ScheduleEntity> query, CancellationToken ct)
    {
        var schedules = await query.OrderBy(s => s.NormalizedAlias).ToArrayAsync(ct);
        var pipelines = await db.Pipelines.AsNoTracking().Where(p => !p.IsDeleted).ToArrayAsync(ct);
        var triggerSubscriptions = pipelines.SelectMany(p =>
        {
            var document = StoredJson.DeserializeDocument(p.Document);
            if (document.Name == "Invalid pipeline document") return [];
            var name = document.Name;
            return (document.Triggers ?? []).OfType<ScheduleTriggerRecord>()
                .SelectMany(trigger => trigger.Environments.Select(environment => new
                {
                    Alias = ScheduleEntity.Normalize(trigger.Schedule),
                    Subscription = new ScheduledPipelineRecord(p.Id, name, environment)
                }));
        }).ToLookup(item => item.Alias, item => item.Subscription);
        return schedules.Select(s => new ScheduleRecord(s.Id, s.Alias, s.CronExpression, s.IsEnabled, s.Revision,
            triggerSubscriptions[ScheduleEntity.Normalize(s.Alias)]
                .OrderBy(p => p.PipelineName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Environment, StringComparer.OrdinalIgnoreCase).ToArray(), s.LastFiredAt)).ToArray();
    }
}
