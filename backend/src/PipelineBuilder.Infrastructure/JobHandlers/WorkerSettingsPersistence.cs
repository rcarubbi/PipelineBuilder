using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Persistence;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed class WorkerSettingsPersistence(PipelineDbContext db) : IWorkerSettingsPersistence
{
    public async Task<PipelineWorkerSettingsOutput> Load(CancellationToken ct)
    {
        var row = await db.RunnerSettings.SingleOrDefaultAsync(entity => entity.Id == 1, ct);
        if (row is null)
        {
            row = new RunnerSettingsEntity { Id = 1 };
            db.RunnerSettings.Add(row);
            await db.SaveChangesAsync(ct);
        }
        return new(row.RegularCapacity, row.LongRunningCapacity);
    }

    public async Task Save(int regularCapacity, int longRunningCapacity, CancellationToken ct)
    {
        var row = await db.RunnerSettings.SingleOrDefaultAsync(entity => entity.Id == 1, ct);
        if (row is null) db.RunnerSettings.Add(new RunnerSettingsEntity { Id = 1, RegularCapacity = regularCapacity, LongRunningCapacity = longRunningCapacity });
        else { row.RegularCapacity = regularCapacity; row.LongRunningCapacity = longRunningCapacity; }
        await db.SaveChangesAsync(ct);
    }
}
