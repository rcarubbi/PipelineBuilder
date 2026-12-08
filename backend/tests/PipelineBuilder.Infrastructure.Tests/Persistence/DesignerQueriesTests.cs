using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Infrastructure.Files;
using PipelineBuilder.Infrastructure.Email;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Infrastructure.Settings;
using Shouldly;
using Testcontainers.PostgreSql;
using Polly;

namespace PipelineBuilder.Infrastructure.Tests.Persistence;

[TestClass]
[TestCategory("Docker")]
public sealed class DesignerQueriesTests
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private DesignerQueries _sut = null!;
    private PipelineDbContext _db = null!;
    private readonly CancellationToken _ct = new CancellationTokenSource().Token;

    [TestInitialize]
    public async Task Initialize()
    {
        await _postgres.StartAsync(_ct);
        _db = new(new DbContextOptionsBuilder<PipelineDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
        await _db.Database.EnsureCreatedAsync(_ct);
        CreateSut();
    }
    private void CreateSut() => _sut = new(_db);

    [TestMethod]
    public async Task GetPipeline_When_DocumentContainsJoin_Then_PreservesEnvironmentAndCanStartRun()
    {
        var pipelineId = Guid.NewGuid();
        var definition = new DefinitionRecord(1, [
            TestSteps.CsvIn("input", "trades.csv", [new("account", ColumnTypeRecord.Int64)]),
            TestSteps.Join("join", "accounts.csv", "csv",
                [new("account_id", ColumnTypeRecord.Int64), new("region", ColumnTypeRecord.String)],
                [new("account", "account_id")],
                [new("region", new("region", ColumnTypeRecord.String, true))]),
            TestSteps.CsvOut("output", "joined.csv")
        ]);
        var document = new DocumentRecord("Join persistence", definition, JsonSerializer.SerializeToElement(new { }),
            new() { ["development"] = new() });
        var repository = new PipelineRepository(_db);
        await repository.Save(pipelineId, 0, document, _ct);

        var loaded = (await _sut.GetPipeline(pipelineId, _ct))!;
        loaded.Document.Environments.Keys.ShouldBe(["development"]);
        loaded.Document.Definition.Steps.OfType<JoinRecord>().ShouldHaveSingleItem();

        var snapshot = RunSnapshotFactory.Create(loaded, "development", RunTriggers.Manual);
        snapshot.IsError.ShouldBeFalse();
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_db is not null) await _db.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [TestMethod]
    public async Task GetRuns_When_HistoryHasMixedResults_Then_ReturnsNewestFirstWithSummaryAndReason()
    {
        var repository = new PipelineRepository(_db);
        var pipelineId = Guid.NewGuid();
        var definition = new DefinitionRecord(1, [TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "out.parquet")]);
        var environment = Guid.NewGuid().ToString("N");
        var document = new DocumentRecord("History test", definition, JsonSerializer.SerializeToElement(new { }), new() { [environment] = new() });
        List<Guid> ids = [];
        var createdAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await using (var transaction = await new UnitOfWork(_db).Begin(_ct))
        {
            await repository.Save(pipelineId, 0, document, _ct);
            for (var i = 0; i < 3; i++)
            {
                var run = await repository.Enqueue(pipelineId, 1,
                    new(definition, environment, new() { ["PRIVATE"] = "not-exposed-in-history" }, "1.0.0"), _ct);
                run.IsError.ShouldBeFalse();
                ids.Add(run.Value.Id);
                var timestamp = createdAt.AddSeconds(i);
                await _db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Runs\" SET \"CreatedAt\" = {timestamp} WHERE \"Id\" = {run.Value.Id}", _ct);
            }
            await transaction.Commit(_ct);
        }
        var successful = ids[0];
        await _db.Runs.Where(run => run.Id == successful)
            .ExecuteUpdateAsync(set => set.SetProperty(run => run.Status, "Succeeded")
                .SetProperty(run => run.FinishedAt, DateTimeOffset.UtcNow)
                .SetProperty(run => run.RowsRead, 3L).SetProperty(run => run.RowsWritten, 2L), _ct);
        var failed = ids[1];
        await _db.Runs.Where(run => run.Id == failed)
            .ExecuteUpdateAsync(set => set.SetProperty(run => run.Status, "Failed")
                .SetProperty(run => run.FinishedAt, DateTimeOffset.UtcNow)
                .SetProperty(run => run.Error, "Record 2 has an invalid age.")
                .SetProperty(run => run.BlockId, "csv"), _ct);

        var firstPage = await _sut.GetRuns(0, 2, null, _ct);
        var secondPage = await _sut.GetRuns(2, 2, null, _ct);

        (await _sut.CountRuns(null, _ct)).ShouldBe(3);
        (await _sut.CountRuns(pipelineId, _ct)).ShouldBe(3);
        (await _sut.CountPipelines(_ct)).ShouldBe(1);
        firstPage.Select(r => r.Id).ShouldBe([ids[2], ids[1]]);
        firstPage[0].Status.ShouldBe("Queued");
        firstPage[1].Status.ShouldBe("Failed");
        firstPage[1].Error.ShouldBe("Record 2 has an invalid age.");
        firstPage[1].BlockId.ShouldBe("csv");
        firstPage[1].FinishedAt.ShouldNotBeNull();
        firstPage.Select(run => run.PipelineName).ShouldAllBe(name => name == "History test");
        secondPage.Single().Id.ShouldBe(ids[0]);
        secondPage[0].RowsRead.ShouldBe(3);
        secondPage[0].RowsWritten.ShouldBe(2);
        (await _sut.GetRuns(3, 2, null, _ct)).ShouldBeEmpty();

        await _db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Runs\" SET \"CreatedAt\" = {createdAt}", _ct);
        var tiedRuns = await _sut.GetRuns(0, 3, null, _ct);
        tiedRuns.Select(r => r.Id.ToString()).ShouldBe(ids.Select(id => id.ToString()).OrderByDescending(id => id, StringComparer.Ordinal).ToArray());

        await _db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Pipelines\" SET \"IsDeleted\" = TRUE WHERE \"Id\" = {pipelineId}", _ct);
        (await _sut.GetPipelineName(pipelineId, _ct)).ShouldBe("History test");
        (await _sut.GetRuns(0, 1, null, _ct)).Single().PipelineName.ShouldBe("History test");
    }

    [TestMethod]
    public async Task Execute_When_RunDirectoryContainsAnotherFile_Then_PublishesOnlyFinalizedOutput()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "input"));
        Directory.CreateDirectory(Path.Combine(root, "output"));
        try
        {
            var existing = Path.Combine(root, "output/existing.parquet");
            await File.WriteAllTextAsync(existing, "preserve existing file", _ct);
            using var host = new HostBuilder().UseContentRoot(root).Build();
            var paths = FilePaths(host);
            var catalog = new ManagedFileCatalog(_db, paths);
            var runId = await QueueFileRun(root);
            await File.WriteAllTextAsync(paths.ManagedOutput(runId, "leftover.tmp"), "not a result", _ct);

            await ExecuteFileRun(paths, catalog);

            var logged = (await _sut.GetRuns(0, 25, null, _ct)).Single();
            logged.Id.ShouldBe(runId);
            logged.Status.ShouldBe("Succeeded");
            logged.FinishedAt.ShouldNotBeNull();
            (await File.ReadAllTextAsync(existing, _ct)).ShouldBe("preserve existing file");
            var published = Path.Combine(root, "output", "runs", runId.ToString("N"), "existing.parquet");
            File.Exists(published).ShouldBeTrue();
            var download = (await catalog.GetOutput(runId, "existing.parquet", _ct)).ShouldNotBeNull();
            download.Path.ShouldBe(published);
            var output = (await catalog.ListOutputs(_ct)).Single();
            output.FileName.ShouldBe("existing.parquet");
            output.Size.ShouldBe(new FileInfo(published).Length);
            (await catalog.GetOutput(runId, "leftover.tmp", _ct)).ShouldBeNull();
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task Execute_When_CatalogInsertFails_Then_FinalizedFileStaysUnlistedAndRunFails()
    {
        var root = Directory.CreateTempSubdirectory("pipeline-output-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "input"));
            using var host = new HostBuilder().UseContentRoot(root).Build();
            var paths = FilePaths(host);
            var catalog = new ManagedFileCatalog(_db, paths);
            var runId = await QueueFileRun(root);
            await _db.Database.ExecuteSqlRawAsync(
                """ALTER TABLE "ManagedInputs" ADD CONSTRAINT "RejectRunOutput" CHECK ("RunId" IS NULL)""", _ct);

            await ExecuteFileRun(paths, catalog);

            (await _sut.GetRuns(0, 25, null, _ct)).Single().Status.ShouldBe("Failed");
            File.Exists(paths.ManagedOutput(runId, "existing.parquet")).ShouldBeTrue();
            (await catalog.ListOutputs(_ct)).ShouldBeEmpty();
            (await catalog.GetOutput(runId, "existing.parquet", _ct)).ShouldBeNull();
        }
        finally { Directory.Delete(root, true); }
    }

    private static ServerPaths FilePaths(IHost host) =>
        new(Options.Create(new PipelineFileOptions { InputRoot = "input", OutputRoot = "output" }), host.Services.GetRequiredService<IHostEnvironment>());

    private async Task<Guid> QueueFileRun(string root)
    {
        await File.WriteAllTextAsync(Path.Combine(root, "input/in.csv"), "age\n32\n", _ct);
        var repository = new PipelineRepository(_db);
        var pipelineId = Guid.NewGuid();
        var definition = new DefinitionRecord(1, [TestSteps.CsvIn("csv", "in.csv", [new("age", ColumnTypeRecord.Int64)]), TestSteps.ParquetOut("out", "existing.parquet")]);
        var document = new DocumentRecord("File output", definition, JsonSerializer.SerializeToElement(new { }), new() { ["test"] = new() });
        await using var transaction = await new UnitOfWork(_db).Begin(_ct);
        await repository.Save(pipelineId, 0, document, _ct);
        var started = await new StartRunCommand(_sut, new RunAdmission(repository)).Handle(new(pipelineId, 1, "test"), _ct);
        var run = started.Value.Run;
        run.Status.ShouldBe("Queued");
        await transaction.Commit(_ct);
        return run.Id;
    }

    private sealed class NoStopSubscriptions : IRunStopSubscriptions
    {
        public Task Open(ClaimedRunRecord run, IReadOnlyDictionary<string, string> secrets, CancellationToken ct) => Task.CompletedTask;
        public Task Close(Guid runId) => Task.CompletedTask;
    }

    private async Task ExecuteFileRun(ServerPaths paths, ManagedFileCatalog catalog)
    {
        using var apiHttpClient = new HttpClient();
        var files = new PipelineFiles(paths, ResiliencePipeline.Empty, new PipelineApiClient(apiHttpClient, Options.Create(new PipelineApiOptions())));
        var repository = new PipelineRepository(_db);
        await new ExecuteNextRunCommand(repository, new RunAdmission(repository), _sut, files, catalog, new UnitOfWork(_db),
             new RunFailureAlertPublisher(_db, Options.Create(new PipelineAlertOptions()),
                  Options.Create(new EmailOptions { FrontendUrl = "https://designer.example.test" }), new FluidEmailRenderer()),
            new NoStopSubscriptions(), new PipelineSecretRepository(_db, new PipelineSecretProtector(Options.Create(
                new PipelineSecretsOptions { EncryptionKey = Convert.ToBase64String(new byte[32]) }))),
            NullLogger<ExecuteNextRunCommand>.Instance).Handle(new(), _ct);
    }
}
