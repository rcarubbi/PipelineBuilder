using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Domain.Pipelines;
using Shouldly;
using Testcontainers.MongoDb;

namespace PipelineBuilder.Infrastructure.Tests.Files;

public sealed partial class PipelineFilesTests
{
    [TestMethod]
    [TestCategory("Docker")]
    public async Task Mongo_WhenDiscoveringAndUpserting_ThenPreservesExistingFields()
    {
        await using var container = new MongoDbBuilder("mongo:7.0").WithReplicaSet("rs0").Build();
        await container.StartAsync(_ct);
        var host = container.Hostname;
        var previous = Environment.GetEnvironmentVariable("PipelineDatabase__AllowedHosts");
        Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", host);
        try
        {
            using var client = new MongoClient(container.GetConnectionString());
            var database = client.GetDatabase("pipeline_test");
            await database.CreateCollectionAsync("customers", cancellationToken: _ct);
            var collection = database.GetCollection<BsonDocument>("customers");
            await collection.InsertOneAsync(new BsonDocument { { "_id", 1L }, { "name", "Old" }, { "other", "keep" } }, cancellationToken: _ct);
            var secrets = new Dictionary<string, string> { ["MONGO_URI"] = container.GetConnectionString() };
            var provider = new MongoDataProvider("mongo", "${secret.MONGO_URI}", "pipeline_test", "customers", "[]", [], DisableTls: true);
            var schema = await _sut.DiscoverMongo(provider, secrets, _ct);
            await File.WriteAllTextAsync(Path.Combine(_root, "input", "mongo.csv"), "_id,name\n1,Updated\n2,New\n", _ct);
            var definition = new DefinitionRecord(1, [
                new ReadRecord("read", new CsvProviderRecord("csv", "mongo.csv",
                    [new("_id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)])),
                new WriteRecord("write", new MongoProviderRecord("destination", "${secret.MONGO_URI}", "pipeline_test", "customers",
                    "[]", [], "Upsert", ["_id"], true))
            ]);

            var result = await _sut.Execute(Guid.Empty, definition, secrets, _ => Task.FromResult(false), null, null, _ct);

            schema.Select(column => column.Name).ShouldContain("other");
            result.RowsWritten.ShouldBe(2);
            var existing = await collection.Find(new BsonDocument("_id", 1L)).SingleAsync(_ct);
            existing["name"].AsString.ShouldBe("Updated");
            existing["other"].AsString.ShouldBe("keep");
            (await collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: _ct)).ShouldBe(2);

            var readSchema = await _sut.DiscoverMongo(provider with { Query = "[{\"$project\":{\"_id\":1,\"name\":1}}]" }, secrets, _ct);
            var readDefinition = new DefinitionRecord(1, [
                new ReadRecord("mongo-read", new MongoProviderRecord("mongo-source", "${secret.MONGO_URI}", "pipeline_test", "customers",
                    "[{\"$project\":{\"_id\":1,\"name\":1}},{\"$sort\":{\"_id\":1}}]", readSchema, DisableTls: true)),
                new WriteRecord("csv-write", new CsvProviderRecord("csv-destination", "mongo-read.csv", []))
            ]);
            var readResult = await _sut.Execute(Guid.Empty, readDefinition, secrets, _ => Task.FromResult(false), null, null, _ct);
            readResult.RowsRead.ShouldBe(2);
            (await File.ReadAllTextAsync(Path.Combine(_root, "output", "mongo-read.csv"), _ct))
                .Replace("\r\n", "\n").ShouldBe("_id,name\n1,Updated\n2,New\n");

            await File.WriteAllTextAsync(Path.Combine(_root, "input", "mongo-conflict.csv"), "_id,name\n3,Transient\n1,Conflict\n", _ct);
            var conflictDefinition = new DefinitionRecord(1, [
                new ReadRecord("conflict-read", new CsvProviderRecord("conflict-source", "mongo-conflict.csv",
                    [new("_id", ColumnTypeRecord.Int64), new("name", ColumnTypeRecord.String)])),
                new WriteRecord("conflict-write", new MongoProviderRecord("mongo-destination", "${secret.MONGO_URI}", "pipeline_test",
                    "customers", "[]", [], DisableTls: true))
            ]);
            await Should.ThrowAsync<MongoBulkWriteException<BsonDocument>>(() =>
                _sut.Execute(Guid.Empty, conflictDefinition, secrets, _ => Task.FromResult(false), null, null, _ct));
            (await collection.CountDocumentsAsync(new BsonDocument("_id", 3L), cancellationToken: _ct)).ShouldBe(0);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PipelineDatabase__AllowedHosts", previous);
        }
    }
}
