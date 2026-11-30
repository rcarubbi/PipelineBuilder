using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.Persistence;

namespace PipelineBuilder.Infrastructure.Files;

public sealed class ManagedFileCatalog(PipelineDbContext db, ServerPaths paths) : IManagedFileCatalog
{
    public async Task<ManagedInputRecord[]> ListInputs(CancellationToken ct) =>
        await db.ManagedInputs.AsNoTracking().OrderByDescending(file => file.CreatedAt)
            .Select(file => new ManagedInputRecord(file.Id, file.Name, file.PipelineId, file.Size, file.CreatedAt, file.RunId)).ToArrayAsync(ct);

    public async Task<ManagedInputRecord> Upload(Stream content, string name, Guid? pipelineId, CancellationToken ct)
    {
        if (pipelineId.HasValue && !await db.Pipelines.AnyAsync(pipeline => pipeline.Id == pipelineId && !pipeline.IsDeleted, ct))
            throw new KeyNotFoundException("Pipeline not found.");
        var id = Guid.NewGuid();
        var destination = paths.ManagedInput(id, Path.GetExtension(name), pipelineId);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + ".upload";
        try
        {
            await using (var target = System.IO.File.Create(temporary)) await content.CopyToAsync(target, ct);
            System.IO.File.Move(temporary, destination);
            var record = new ManagedInputEntity { Id = id, PipelineId = pipelineId, Name = name, Size = new FileInfo(destination).Length, CreatedAt = DateTimeOffset.UtcNow };
            db.ManagedInputs.Add(record);
            await db.SaveChangesAsync(ct);
            return new(record.Id, record.Name, record.PipelineId, record.Size, record.CreatedAt, record.RunId);
        }
        catch
        {
            if (System.IO.File.Exists(destination)) System.IO.File.Delete(destination);
            throw;
        }
        finally { if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
    }

    public async Task<ManagedFileDownload?> GetInput(Guid id, CancellationToken ct)
    {
        var file = await db.ManagedInputs.AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == id, ct);
        if (file is null) return null;
        var path = paths.ManagedInput(file.Id, Path.GetExtension(file.Name), file.PipelineId);
        return System.IO.File.Exists(path) ? new(path, file.Name) : null;
    }

    public async Task<bool> Delete(Guid id, CancellationToken ct)
    {
        var file = await db.ManagedInputs.SingleOrDefaultAsync(entry => entry.Id == id, ct);
        if (file is null) return false;
        var path = paths.ManagedInput(file.Id, Path.GetExtension(file.Name), file.PipelineId);
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        if (file.RunId.HasValue)
        {
            var runOutput = Path.Combine(paths.OutputDirectory, file.RunId.Value.ToString("N"), file.Name);
            if (System.IO.File.Exists(runOutput)) System.IO.File.Delete(runOutput);
        }
        db.ManagedInputs.Remove(file);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task PublishOutputs(Guid runId, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == runId, ct);
        if (run is null) return;
        var sourceDirectory = Path.Combine(paths.OutputDirectory, runId.ToString("N"));
        if (!Directory.Exists(sourceDirectory)) return;
        foreach (var source in Directory.EnumerateFiles(sourceDirectory))
        {
            ct.ThrowIfCancellationRequested();
            var id = Guid.NewGuid();
            var name = Path.GetFileName(source);
            var destination = paths.ManagedInput(id, Path.GetExtension(name), run.PipelineId);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            System.IO.File.Copy(source, destination);
            db.ManagedInputs.Add(new ManagedInputEntity {
                Id = id, PipelineId = run.PipelineId, RunId = runId, Name = name,
                Size = new FileInfo(destination).Length, CreatedAt = run.FinishedAt ?? DateTimeOffset.UtcNow
            });
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<ManagedOutputRecord[]> ListOutputs(CancellationToken ct)
    {
        var entries = await ListInputs(ct);
        var pipelineNames = await db.Pipelines.AsNoTracking().ToDictionaryAsync(pipeline => pipeline.Id,
            pipeline => pipeline.Document, ct);
        return entries.Where(file => file.RunId.HasValue).Select(file => new ManagedOutputRecord(
            file.RunId!.Value, file.PipelineId!.Value, GetPipelineName(pipelineNames.GetValueOrDefault(file.PipelineId!.Value)),
            file.CreatedAt, file.Name, file.Size)).ToArray();
    }

    private static string GetPipelineName(string? document)
    {
        try { return System.Text.Json.JsonDocument.Parse(document ?? "{}").RootElement.GetProperty("name").GetString() ?? "Pipeline"; }
        catch { return "Pipeline"; }
    }

    public async Task<ManagedFileDownload?> GetOutput(Guid runId, string fileName, CancellationToken ct)
    {
        var entry = await db.ManagedInputs.AsNoTracking().FirstOrDefaultAsync(file =>
            file.RunId == runId && file.Name == fileName, ct);
        return entry is null ? null : await GetInput(entry.Id, ct);
    }
}
