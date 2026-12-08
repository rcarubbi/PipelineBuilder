using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineSecretRepository(PipelineDbContext db, PipelineSecretProtector protector) : IPipelineSecretRepository
{
    public Task<string[]> ListNames(Guid pipelineId, string environment, CancellationToken ct) => db.PipelineSecrets.AsNoTracking()
        .Where(secret => secret.PipelineId == pipelineId && secret.Environment == environment)
        .OrderBy(secret => secret.Name).Select(secret => secret.Name).ToArrayAsync(ct);

    public async Task<Dictionary<string, string>> GetValues(Guid pipelineId, string environment, IReadOnlyCollection<string> names,
        CancellationToken ct)
    {
        if (names.Count == 0) return new(StringComparer.Ordinal);
        var wanted = names.Distinct(StringComparer.Ordinal).ToArray();
        var stored = await db.PipelineSecrets.AsNoTracking()
            .Where(secret => secret.PipelineId == pipelineId && secret.Environment == environment && wanted.Contains(secret.Name))
            .Select(secret => new { secret.Name, secret.EncryptedValue }).ToArrayAsync(ct);
        return stored.ToDictionary(secret => secret.Name,
            secret => protector.Unprotect(pipelineId, environment, secret.Name, secret.EncryptedValue), StringComparer.Ordinal);
    }

    public async Task Set(Guid pipelineId, string environment, string name, string value, CancellationToken ct)
    {
        var secret = await db.PipelineSecrets.SingleOrDefaultAsync(item => item.PipelineId == pipelineId &&
            item.Environment == environment && item.Name == name, ct);
        var encrypted = protector.Protect(pipelineId, environment, name, value);
        if (secret is null)
            db.PipelineSecrets.Add(new PipelineSecretEntity
            {
                PipelineId = pipelineId, Environment = environment, Name = name, EncryptedValue = encrypted
            });
        else secret.EncryptedValue = encrypted;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> Delete(Guid pipelineId, string environment, string name, CancellationToken ct) =>
        await db.PipelineSecrets.Where(secret => secret.PipelineId == pipelineId && secret.Environment == environment && secret.Name == name)
            .ExecuteDeleteAsync(ct) > 0;

    public async Task DeleteEnvironments(Guid pipelineId, IReadOnlyCollection<string> environments, CancellationToken ct)
    {
        if (environments.Count == 0) return;
        await db.PipelineSecrets.Where(secret => secret.PipelineId == pipelineId && environments.Contains(secret.Environment))
            .ExecuteDeleteAsync(ct);
    }

    public async Task DeleteAll(Guid pipelineId, CancellationToken ct) =>
        await db.PipelineSecrets.Where(secret => secret.PipelineId == pipelineId).ExecuteDeleteAsync(ct);
}
