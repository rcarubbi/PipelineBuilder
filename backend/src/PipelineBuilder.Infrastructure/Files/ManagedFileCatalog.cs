using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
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
        var inputPath = paths.ManagedInput(file.Id, Path.GetExtension(file.Name), file.PipelineId);
        var path = file.RunId is { } runId ? paths.ManagedOutput(runId, file.Name) : inputPath;
        if (file.RunId.HasValue && !System.IO.File.Exists(path)) path = inputPath;
        return System.IO.File.Exists(path) ? new(path, file.Name) : null;
    }

    public async Task<bool> Delete(Guid id, CancellationToken ct)
    {
        var file = await db.ManagedInputs.SingleOrDefaultAsync(entry => entry.Id == id, ct);
        if (file is null) return false;
        var inputPath = paths.ManagedInput(file.Id, Path.GetExtension(file.Name), file.PipelineId);
        var outputPath = file.RunId is { } runId ? paths.ManagedOutput(runId, file.Name) : null;
        if (System.IO.File.Exists(inputPath)) System.IO.File.Delete(inputPath);
        if (outputPath is not null && System.IO.File.Exists(outputPath)) System.IO.File.Delete(outputPath);
        db.ManagedInputs.Remove(file);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task PublishOutput(Guid runId, FinalizedRunOutput output, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var lockKey = $"run-output|{runId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", ct);
        // An untracked insert keeps a failed catalog entry out of the context if
        // the caller rolls back and records the failure in a new transaction.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ManagedInputs" ("Id", "PipelineId", "RunId", "Name", "Size", "CreatedAt")
            SELECT {Guid.NewGuid()}, run."PipelineId", run."Id", {output.Name}, {output.Size}, {DateTimeOffset.UtcNow}
            FROM "Runs" AS run
            WHERE run."Id" = {runId} AND NOT EXISTS (
                SELECT 1 FROM "ManagedInputs" AS file WHERE file."RunId" = run."Id" AND file."Name" = {output.Name}
            )
            """, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task<ManagedOutputRecord[]> ListOutputs(CancellationToken ct)
    {
        var entries = await ListInputs(ct);
        var pipelineNames = await db.Pipelines.AsNoTracking().ToDictionaryAsync(pipeline => pipeline.Id,
            pipeline => pipeline.Document, ct);
        return entries.Where(file => file.RunId.HasValue && file.PipelineId.HasValue).Select(file => new ManagedOutputRecord(
            file.RunId.GetValueOrDefault(), file.PipelineId.GetValueOrDefault(),
            GetPipelineName(pipelineNames.GetValueOrDefault(file.PipelineId.GetValueOrDefault())),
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
