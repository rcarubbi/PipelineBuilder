using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Infrastructure.Persistence;
using Shouldly;
using Testcontainers.PostgreSql;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
[TestCategory("Docker")]
public sealed class ScheduleRepositoryTests
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private ScheduleRepository _sut = null!;
    private PipelineDbContext _db = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;

    [TestInitialize]
    public async Task Initialize()
    {
        await _postgres.StartAsync(_ct);
        _db = new(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
        await _db.Initialize(_ct);
        CreateSut();
    }
    private void CreateSut() => _sut = new(_db);

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_db is not null) await _db.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private async Task<T> InTransaction<T>(Func<Task<T>> action)
    {
        await using var transaction = await new UnitOfWork(_db).Begin(_ct);
        var result = await action();
        await transaction.Commit(_ct);
        return result;
    }

    private async Task<Guid> CreatePipeline(string name)
    {
        var document = new DocumentRecord(name, new(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "out.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        var saved = await InTransaction(() => new PipelineRepository(_db).Save(Guid.NewGuid(), 0, document, _ct));
        return saved.Value.Id;
    }

    [TestMethod]
    public async Task Save_When_AliasDiffersOnlyByCase_Then_RejectsDuplicate()
    {
        (await InTransaction(() => _sut.Save(Guid.NewGuid(), 0, "Nightly", "0 2 * * *", true, _ct))).Value.ShouldBe(1);

        var duplicate = await InTransaction(() => _sut.Save(Guid.NewGuid(), 0, "NIGHTLY", "0 3 * * *", true, _ct));

        duplicate.FirstError.Code.ShouldBe("Schedule.Alias");
        (await new ScheduleQueries(_db).GetSchedules(_ct)).ShouldHaveSingleItem().CronExpression.ShouldBe("0 2 * * *");
    }

    [TestMethod]
    public async Task Save_When_RevisionStale_Then_KeepsSavedSchedule()
    {
        var id = Guid.NewGuid();
        await InTransaction(() => _sut.Save(id, 0, "hourly", "0 * * * *", true, _ct));

        var stale = await InTransaction(() => _sut.Save(id, 0, "hourly", "30 * * * *", false, _ct));

        stale.FirstError.Code.ShouldBe("Schedule.Revision");
        (await new ScheduleQueries(_db).GetSchedule(id, _ct))!.CronExpression.ShouldBe("0 * * * *");
    }

    [TestMethod]
    public async Task GetSchedules_When_TriggersReferenceSchedule_Then_ListsReadOnlySubscriptions()
    {
        var id = Guid.NewGuid();
        await InTransaction(() => _sut.Save(id, 0, "Daily", "0 8 * * *", true, _ct));
        var document = new DocumentRecord("Customers",
            new(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "out.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() },
            [new ScheduleTriggerRecord("schedule-block", "Daily", ["test"])]);
        var saved = await InTransaction(() => new PipelineRepository(_db).Save(Guid.NewGuid(), 0, document, _ct));

        var schedule = (await new ScheduleQueries(_db).GetScheduleByAlias("dAiLy", _ct))!;

        schedule.IsActive.ShouldBeTrue();
        schedule.Pipelines.ShouldHaveSingleItem().ShouldBe(new ScheduledPipelineRecord(saved.Value.Id, "Customers", "test"));
    }

    [TestMethod]
    public async Task GetSchedules_When_StoredDocumentContainsRemovedPlayTrigger_Then_StartupScheduleSyncCanLoadIt()
    {
        var document = new DocumentRecord("Legacy draft",
            new(1, [new CsvRecord("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), new ParquetRecord("out", "out.parquet")]),
            JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        var saved = await InTransaction(() => new PipelineRepository(_db).Save(Guid.NewGuid(), 0, document, _ct));
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Pipelines\" SET \"Document\" = jsonb_set(\"Document\", '{{triggers}}', '[{{\"type\":\"play\",\"id\":\"trigger-play\"}}]'::jsonb) WHERE \"Id\" = {saved.Value.Id}",
            _ct);

        var schedules = await new ScheduleQueries(_db).GetSchedules(_ct);

        schedules.ShouldBeEmpty();

        var loaded = await new DesignerQueries(_db).GetPipeline(saved.Value.Id, _ct);
        loaded.ShouldNotBeNull();
        loaded.Document.Triggers.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task GetSchedules_When_StoredDocumentContainsMalformedTrigger_Then_SkipsTriggerAndContinues()
    {
        var validPipeline = await CreatePipeline("Valid");
        var invalidPipeline = await CreatePipeline("Invalid trigger");
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Pipelines\" SET \"Document\" = jsonb_set(\"Document\", '{{triggers}}', '[{{\"type\":\"future\",\"id\":\"bad-trigger\"}}]'::jsonb) WHERE \"Id\" = {invalidPipeline}",
            _ct);

        var schedules = await new ScheduleQueries(_db).GetSchedules(_ct);
        var pipeline = (await new DesignerQueries(_db).GetPipeline(validPipeline, _ct))!;
        var invalid = await new DesignerQueries(_db).GetPipeline(invalidPipeline, _ct);

        schedules.ShouldBeEmpty();
        pipeline.Document.Name.ShouldBe("Valid");
        invalid.ShouldNotBeNull();
        invalid.Document.Name.ShouldBe("Invalid trigger");
        invalid.Document.Triggers.ShouldBeEmpty();
    }

    [TestMethod]
    public async Task GetSchedules_When_StoredTriggerArrayContainsMalformedAndUnknownItems_Then_ContinuesStartupSync()
    {
        var id = Guid.NewGuid();
        await InTransaction(() => _sut.Save(id, 0, "nightly", "0 8 * * *", true, _ct));
        var pipelineId = await CreatePipeline("Mixed triggers");
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Pipelines\" SET \"Document\" = jsonb_set(\"Document\", '{{triggers}}', '[null, {{\"type\":\"future\",\"id\":\"future\"}}, {{\"type\":\"schedule\",\"id\":\"bad\",\"schedule\":\"nightly\",\"environments\":[]}}, {{\"type\":\"schedule\",\"id\":\"valid\",\"schedule\":\"nightly\",\"environments\":[\"test\"]}}]'::jsonb) WHERE \"Id\" = {pipelineId}",
            _ct);

        var schedule = await new ScheduleQueries(_db).GetScheduleByAlias("nightly", _ct);

        schedule.ShouldNotBeNull();
        schedule.Pipelines.ShouldHaveSingleItem().ShouldBe(new ScheduledPipelineRecord(pipelineId, "Mixed triggers", "test"));
    }

    [TestMethod]
    public async Task GetSchedules_WhenStoredPipelineJsonCannotDeserialize_ThenSkipsItsTriggersAndContinues()
    {
        var id = Guid.NewGuid();
        await InTransaction(() => _sut.Save(id, 0, "nightly", "0 8 * * *", true, _ct));
        await CreatePipeline("Valid subscription");
        var invalidId = await CreatePipeline("Invalid payload");
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Pipelines\" SET \"Document\" = jsonb_set(\"Document\", '{{definition}}', '{{}}'::jsonb) WHERE \"Id\" = {invalidId}",
            _ct);

        var schedule = await new ScheduleQueries(_db).GetScheduleByAlias("nightly", _ct);
        var invalid = await new DesignerQueries(_db).GetPipeline(invalidId, _ct);

        schedule.ShouldNotBeNull();
        schedule.Pipelines.ShouldBeEmpty();
        invalid.ShouldNotBeNull();
        invalid.Document.Name.ShouldBe("Invalid pipeline document");
    }

    [TestMethod]
    public async Task RecordRejected_When_ScheduledAttemptFails_Then_AppearsInHistoryWithTrigger()
    {
        var pipeline = await CreatePipeline("Customers");

        await InTransaction(() => new PipelineRepository(_db).RecordRejected(pipeline, 1, "test", "Scheduled: daily", "Missing environment variable 'INPUT'.", _ct));

        var run = (await new DesignerQueries(_db).GetRuns(0, 25, pipeline, _ct)).Single();
        run.Status.ShouldBe("Failed");
        run.Trigger.ShouldBe("Scheduled: daily");
        run.Error.ShouldBe("Missing environment variable 'INPUT'.");
        (await new DesignerQueries(_db).HasActiveRun(pipeline, "test", _ct)).ShouldBeFalse();
    }

    [TestMethod]
    public async Task Initialize_When_UpgradingDatabaseWithoutScheduleTables_Then_AddsThemIdempotently()
    {
        await _db.Database.ExecuteSqlRawAsync("""
            DROP TABLE IF EXISTS "Schedules";
            DROP TABLE IF EXISTS "RunSteps";
            DROP TABLE IF EXISTS "FileTriggerObservations";
            ALTER TABLE "Runs" DROP COLUMN IF EXISTS "Trigger";
            ALTER TABLE "Runs" DROP COLUMN IF EXISTS "TriggeredBy";
            ALTER TABLE "ManagedInputs" DROP COLUMN IF EXISTS "RunId";
            DROP TABLE IF EXISTS "AuditEvents";
            DROP TABLE IF EXISTS "EmailOutbox";
            DROP TABLE IF EXISTS "AspNetRoleClaims", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserRoles", "AspNetUserTokens", "AspNetRoles", "AspNetUsers";
            DROP TABLE IF EXISTS "__EFMigrationsHistory";
            """, _ct);

        await _db.Initialize(_ct);
        await _db.Initialize(_ct);

        (await InTransaction(() => _sut.Save(Guid.NewGuid(), 0, "after-upgrade", "0 8 * * *", true, _ct))).IsError.ShouldBeFalse();
    }
}
