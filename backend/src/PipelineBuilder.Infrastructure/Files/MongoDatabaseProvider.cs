using System.Globalization;
using System.Runtime.CompilerServices;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

internal static class MongoDatabaseProvider
{
    private const int DiscoverySampleRows = 100;
    private const int CommandTimeoutSeconds = 60;

    public static async Task<ColumnRecord[]> Discover(MongoDataProvider provider,
        IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        using var client = await CreateClient(provider, secrets, ct);
        var collection = client.GetDatabase(provider.Database).GetCollection<BsonDocument>(provider.Collection);
        await EnsureCollectionExists(client.GetDatabase(provider.Database), provider.Collection, provider.Id, ct);
        using var cursor = await Aggregate(collection, provider.Query, ct);
        List<BsonDocument> samples = [];
        while (samples.Count < DiscoverySampleRows && await cursor.MoveNextAsync(ct))
        {
            foreach (var document in cursor.Current)
            {
                samples.Add(document);
                if (samples.Count == DiscoverySampleRows) break;
            }
        }
        if (samples.Count == 0) throw new PipelineDataException("MongoDB aggregation returned no documents to sample.", provider.Id);
        var names = samples.SelectMany(document => document.Names).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length is < 1 or > 200 || names.Any(string.IsNullOrWhiteSpace))
            throw new PipelineDataException("MongoDB aggregation must return 1 to 200 uniquely named top-level fields.", provider.Id);
        return names.Select(name => InferColumn(name, samples)).ToArray();
    }

    public static async IAsyncEnumerable<Dictionary<string, object?>> Read(MongoDataProvider provider,
        IReadOnlyDictionary<string, string> secrets, [EnumeratorCancellation] CancellationToken ct)
    {
        using var client = await CreateClient(provider, secrets, ct);
        var database = client.GetDatabase(provider.Database);
        await EnsureCollectionExists(database, provider.Collection, provider.Id, ct);
        var collection = database.GetCollection<BsonDocument>(provider.Collection);
        using var cursor = await Aggregate(collection, provider.Query, ct);
        var schema = provider.Schema.ToDictionary(column => column.Name, StringComparer.Ordinal);
        long rowNumber = 0;
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var document in cursor.Current)
            {
                ct.ThrowIfCancellationRequested();
                var unconfirmed = document.Names.FirstOrDefault(name => !schema.ContainsKey(name));
                if (unconfirmed is not null)
                    throw new PipelineDataException($"MongoDB result contains unconfirmed field '{unconfirmed}'.", provider.Id);

                rowNumber++;
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var column in provider.Schema)
                {
                    var value = document.TryGetValue(column.Name, out var item) && !item.IsBsonNull ? ToText(item, column.Type) : null;
                    row[column.Name] = RowConversion.Convert(value, column, null, rowNumber, provider.Id);
                }
                yield return row;
            }
        }
    }

    public static async Task<long> Write(MongoDataProvider provider, Column[] schema, IAsyncEnumerable<PipelineRow> rows,
        int batchSize, IReadOnlyDictionary<string, string> secrets, Func<CancellationToken, Task<bool>> isCancelled,
        CancellationToken ct)
    {
        using var client = await CreateClient(provider, secrets, ct);
        var database = client.GetDatabase(provider.Database);
        await EnsureCollectionExists(database, provider.Collection, provider.Id, ct);
        var collection = database.GetCollection<BsonDocument>(provider.Collection);
        if (provider.WriteMode == ProviderSettings.MongoWriteUpsert)
            await ValidateUniqueKey(collection, provider, ct);

        long written = 0;
        await foreach (var batch in RowsByBatch(rows, batchSize, ct))
        {
            var requests = new List<WriteModel<BsonDocument>>();
            foreach (var row in batch)
            {
                if (row.IsBoundary) continue;
                var document = ToDocument(provider, schema, row.Values);
                if (provider.WriteMode == ProviderSettings.MongoWriteUpsert)
                {
                    var filter = new BsonDocument(provider.KeyColumns!.Select(key => new BsonElement(key, document[key])));
                    var updates = new BsonDocument("$set", new BsonDocument(document.Where(element =>
                        !provider.KeyColumns.Contains(element.Name, StringComparer.Ordinal))));
                    requests.Add(new UpdateOneModel<BsonDocument>(filter, updates) { IsUpsert = true });
                }
                else requests.Add(new InsertOneModel<BsonDocument>(document));
            }

            if (requests.Count == 0)
            {
                foreach (var boundary in batch.Where(row => row.IsBoundary && row.Settlement is not null))
                    await boundary.Settlement!(ct);
                continue;
            }

            using var session = await client.StartSessionAsync(cancellationToken: ct);
            session.StartTransaction();
            try
            {
                var result = await collection.BulkWriteAsync(session, requests, new BulkWriteOptions { IsOrdered = true }, ct);
                if (await isCancelled(ct)) throw new OperationCanceledException("Run cancelled.", ct);
                await session.CommitTransactionAsync(ct);
                written += result.InsertedCount + result.MatchedCount + result.Upserts.Count;
                foreach (var boundary in batch.Where(row => row.IsBoundary && row.Settlement is not null))
                    await boundary.Settlement!(ct);
            }
            catch
            {
                if (session.IsInTransaction) await session.AbortTransactionAsync(ct);
                throw;
            }
        }
        return written;
    }

    private static async Task<MongoClient> CreateClient(MongoDataProvider provider,
        IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        var connectionUri = PipelineSecretResolver.ResolveExpression(provider.ConnectionUri, secrets, provider.Id)
            ?? throw new PipelineDataException("MongoDB connection URI is required.", provider.Id);
        MongoUrl url;
        try { url = new MongoUrl(connectionUri); }
        catch (Exception ex) when (ex is MongoConfigurationException or ArgumentException)
        {
            throw new PipelineDataException("MongoDB connection URI is invalid.", provider.Id, ex);
        }

        if (connectionUri.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase) || url.Servers is null || url.Servers.Count() != 1)
            throw new PipelineDataException("MongoDB requires a single explicit host; SRV and multi-host URIs are not supported.", provider.Id);
        foreach (var server in url.Servers)
            await DatabaseHostGuard.Validate(server.Host, "MongoDB", provider.Id, ct);

        var settings = MongoClientSettings.FromUrl(url);
        settings.DirectConnection = true;
        settings.UseTls = !provider.DisableTls;
        settings.AllowInsecureTls = false;
        settings.ConnectTimeout = TimeSpan.FromSeconds(15);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(15);
        settings.ApplicationName = "PipelineBuilder";
        return new MongoClient(settings);
    }

    private static async Task<IAsyncCursor<BsonDocument>> Aggregate(IMongoCollection<BsonDocument> collection, string query,
        CancellationToken ct)
    {
        try
        {
            var pipeline = ParsePipeline(query);
            return await collection.AggregateAsync(pipeline,
                new AggregateOptions { MaxTime = TimeSpan.FromSeconds(CommandTimeoutSeconds) }, ct);
        }
        catch (PipelineDataException) { throw; }
        catch (Exception ex) when (ex is BsonException or MongoException or FormatException or InvalidOperationException)
        {
            throw new PipelineDataException("MongoDB aggregation pipeline is invalid or failed.", inner: ex);
        }
    }

    internal static PipelineDefinition<BsonDocument, BsonDocument> ParsePipeline(string query)
    {
        var stages = BsonSerializer.Deserialize<BsonArray>(query);
        PipelineDefinition<BsonDocument, BsonDocument> pipeline = new EmptyPipelineDefinition<BsonDocument>();
        foreach (var item in stages)
        {
            if (!item.IsBsonDocument || item.AsBsonDocument.ElementCount != 1 ||
                item.AsBsonDocument.GetElement(0).Name is "$out" or "$merge" or "$changeStream")
                throw new PipelineDataException("MongoDB source pipelines cannot contain write or change-stream stages.");
            pipeline = pipeline.AppendStage(new BsonDocumentPipelineStageDefinition<BsonDocument, BsonDocument>(item.AsBsonDocument));
        }
        return pipeline;
    }

    private static async Task EnsureCollectionExists(IMongoDatabase database, string collectionName, string blockId,
        CancellationToken ct)
    {
        using var cursor = await database.ListCollectionNamesAsync(
            new ListCollectionNamesOptions { Filter = new BsonDocument("name", collectionName) }, ct);
        if (!await cursor.MoveNextAsync(ct) || !cursor.Current.Contains(collectionName, StringComparer.Ordinal))
            throw new PipelineDataException($"MongoDB collection '{collectionName}' does not exist.", blockId);
    }

    private static async Task ValidateUniqueKey(IMongoCollection<BsonDocument> collection, MongoDataProvider provider,
        CancellationToken ct)
    {
        if (provider.KeyColumns is not { Length: > 0 }) throw new PipelineDataException("MongoDB upsert needs key fields.", provider.Id);
        if (provider.KeyColumns.SequenceEqual(["_id"], StringComparer.Ordinal)) return;
        using var cursor = await collection.Indexes.ListAsync(ct);
        while (await cursor.MoveNextAsync(ct))
        {
            foreach (var index in cursor.Current)
            {
                if (!index.TryGetValue("unique", out var unique) || !unique.ToBoolean() ||
                    !index.TryGetValue("key", out var key) || !key.IsBsonDocument) continue;
                if (key.AsBsonDocument.Names.ToHashSet(StringComparer.Ordinal).SetEquals(provider.KeyColumns)) return;
            }
        }
        throw new PipelineDataException("MongoDB upsert key fields must be backed by a unique index.", provider.Id);
    }

    private static ColumnRecord InferColumn(string name, List<BsonDocument> documents)
    {
        var values = documents.Select(document => document.TryGetValue(name, out var value) ? value : BsonNull.Value).ToArray();
        var nullable = values.Any(value => value.IsBsonNull);
        var types = values.Where(value => !value.IsBsonNull).Select(value => value.BsonType).Distinct().ToArray();
        var type = types.Length == 0 ? ColumnTypeRecord.String : InferType(types, values);
        var scale = type == ColumnTypeRecord.Decimal
            ? values.Where(value => !value.IsBsonNull).Select(value => DecimalScale(value.ToString() ?? "")).DefaultIfEmpty(0).Max()
            : 2;
        return new(name, type, nullable || types.Length == 0, 28, Math.Clamp(scale, 0, 28));
    }

    private static ColumnTypeRecord InferType(BsonType[] types, BsonValue[] values)
    {
        if (types.All(type => type == BsonType.Boolean)) return ColumnTypeRecord.Boolean;
        if (types.All(type => type is BsonType.Int32 or BsonType.Int64)) return ColumnTypeRecord.Int64;
        if (types.All(type => type is BsonType.Int32 or BsonType.Int64 or BsonType.Decimal128) &&
            values.Where(value => !value.IsBsonNull).All(value => decimal.TryParse(value.ToString(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out _))) return ColumnTypeRecord.Decimal;
        if (types.All(type => type is BsonType.Int32 or BsonType.Int64 or BsonType.Double)) return ColumnTypeRecord.Double;
        if (types.All(type => type == BsonType.DateTime)) return ColumnTypeRecord.Timestamp;
        if (types.All(type => type is BsonType.String or BsonType.ObjectId or BsonType.Document or BsonType.Array))
            return ColumnTypeRecord.String;
        return ColumnTypeRecord.String;
    }

    private static int DecimalScale(string value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? (decimal.GetBits(number)[3] >> 16) & 0x7f : 0;

    private static string? ToText(BsonValue value, ColumnType type)
    {
        if (value.IsBsonNull) return null;
        if (value.BsonType is BsonType.Document or BsonType.Array)
            return value.ToJson(new JsonWriterSettings { OutputMode = JsonOutputMode.RelaxedExtendedJson });
        if (type == ColumnType.Timestamp && value.BsonType == BsonType.DateTime)
            return value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        if (type == ColumnType.Boolean && value.BsonType == BsonType.Boolean)
            return value.AsBoolean ? "true" : "false";
        return value.ToString();
    }

    private static BsonDocument ToDocument(MongoDataProvider provider, Column[] schema, Dictionary<string, object?> row)
    {
        BsonDocument document = [];
        foreach (var column in schema)
        {
            if (!row.TryGetValue(column.Name, out var value))
                throw new PipelineDataException($"Output row is missing column '{column.Name}'.", provider.Id);
            if (value is null && !column.Nullable)
                throw new PipelineDataException($"Output row has null in required column '{column.Name}'.", provider.Id);
            if (provider.WriteMode == ProviderSettings.MongoWriteUpsert &&
                provider.KeyColumns!.Contains(column.Name, StringComparer.Ordinal) && value is null)
                throw new PipelineDataException($"MongoDB upsert key '{column.Name}' cannot be null.", provider.Id);
            document[column.Name] = ToBsonValue(value, column);
        }
        return document;
    }

    private static BsonValue ToBsonValue(object? value, Column column)
    {
        if (value is null) return BsonNull.Value;
        return column.Type switch
        {
            ColumnType.String => BsonString.Create(value.ToString()),
            ColumnType.Boolean => BsonBoolean.Create((bool)value),
            ColumnType.Int64 => BsonInt64.Create((long)value),
            ColumnType.Decimal => BsonDecimal128.Create(Decimal128.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)),
            ColumnType.Double => BsonDouble.Create((double)value),
            ColumnType.Date => new BsonDateTime(value is DateOnly date ? date.ToDateTime(TimeOnly.MinValue) : (DateTime)value),
            ColumnType.Timestamp => new BsonDateTime(DateTime.SpecifyKind((DateTime)value, DateTimeKind.Utc)),
            _ => throw new PipelineDataException($"Unsupported MongoDB output type '{column.Type}'.")
        };
    }

    private static async IAsyncEnumerable<List<PipelineRow>> RowsByBatch(IAsyncEnumerable<PipelineRow> rows, int batchSize,
        [EnumeratorCancellation] CancellationToken ct)
    {
        List<PipelineRow> batch = [];
        long? batchNumber = null;
        await foreach (var row in rows.WithCancellation(ct))
        {
            if (row.IsBoundary)
            {
                batch.Add(row);
                yield return batch;
                batch = [];
                batchNumber = null;
                continue;
            }
            if (batch.Count > 0 && batchNumber != row.BatchNumber)
            {
                yield return batch;
                batch = [];
            }
            batchNumber = row.BatchNumber;
            batch.Add(row);
            if (batchSize == 0 && row.BatchNumber == 0 && batch.Count >= PipelineRow.BatchSize)
            {
                yield return batch;
                batch = [];
            }
        }
        if (batch.Count > 0) yield return batch;
    }
}
