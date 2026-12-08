using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using Testcontainers.PostgreSql;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
[TestCategory("Docker")]
public sealed class PipelineSecretRepositoryTests
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private PipelineDbContext _db = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token;

    [TestInitialize]
    public async Task Initialize()
    {
        await _postgres.StartAsync(_ct);
        _db = new PipelineDbContext(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
        await _db.Initialize(_ct);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [TestMethod]
    public async Task Set_WhenEnvironmentScoped_ThenStoresCiphertextAndDeletesOnlyRequestedEnvironment()
    {
        var pipelineId = Guid.NewGuid();
        _db.Pipelines.Add(new PipelineEntity { Id = pipelineId, Revision = 1, Document = "{}" });
        await _db.SaveChangesAsync(_ct);
        var protector = new PipelineSecretProtector(Options.Create(new PipelineSecretsOptions
        {
            EncryptionKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        }));
        var repository = new PipelineSecretRepository(_db, protector);
        const string devValue = "dev-private-value";
        const string prodValue = "production-private-value";

        await repository.Set(pipelineId, "development", "DB_PASSWORD", devValue, _ct);
        await repository.Set(pipelineId, "production", "DB_PASSWORD", prodValue, _ct);
        var stored = await _db.PipelineSecrets.AsNoTracking().SingleAsync(secret => secret.PipelineId == pipelineId && secret.Environment == "development", _ct);

        stored.EncryptedValue.ShouldNotBe(Encoding.UTF8.GetBytes(devValue));
        (await repository.GetValues(pipelineId, "development", ["DB_PASSWORD"], _ct))["DB_PASSWORD"].ShouldBe(devValue);
        (await repository.GetValues(pipelineId, "production", ["DB_PASSWORD"], _ct))["DB_PASSWORD"].ShouldBe(prodValue);
        (await repository.ListNames(pipelineId, "production", _ct)).ShouldBe(["DB_PASSWORD"]);

        await repository.DeleteEnvironments(pipelineId, ["development"], _ct);

        (await repository.ListNames(pipelineId, "development", _ct)).ShouldBeEmpty();
        (await repository.ListNames(pipelineId, "production", _ct)).ShouldBe(["DB_PASSWORD"]);
        await repository.DeleteAll(pipelineId, _ct);
        (await repository.ListNames(pipelineId, "production", _ct)).ShouldBeEmpty();
    }
}
