using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Providers;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineDbContext(DbContextOptions<PipelineDbContext> options)
    : IdentityDbContext<PipelineUser, IdentityRole<Guid>, Guid>(options)
{
    public const string ConnectionStringName = "Pipelines";

    public DbSet<PipelineEntity> Pipelines => Set<PipelineEntity>();
    public DbSet<RunEntity> Runs => Set<RunEntity>();
    internal DbSet<RunStepEntity> RunSteps => Set<RunStepEntity>();
    internal DbSet<ScheduleEntity> Schedules => Set<ScheduleEntity>();
    internal DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();
    internal DbSet<PipelineSecretEntity> PipelineSecrets => Set<PipelineSecretEntity>();
    internal DbSet<EmailOutboxEntity> EmailOutbox => Set<EmailOutboxEntity>();
    internal DbSet<FileTriggerObservationEntity> FileTriggerObservations => Set<FileTriggerObservationEntity>();
    public DbSet<ManagedInputEntity> ManagedInputs => Set<ManagedInputEntity>();
    internal DbSet<RunnerSettingsEntity> RunnerSettings => Set<RunnerSettingsEntity>();

    public Task Initialize(CancellationToken ct) => Database.MigrateAsync(ct);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        var pipeline = builder.Entity<PipelineEntity>();
        pipeline.ToTable("Pipelines");
        pipeline.HasKey(p => p.Id);
        pipeline.Property(p => p.Document).HasColumnType("jsonb");
        var run = builder.Entity<RunEntity>();
        run.ToTable("Runs");
        run.HasKey(r => r.Id);
        run.Property(r => r.Snapshot).HasColumnType("jsonb");
        run.Property(r => r.RowsRejected).HasDefaultValue(0L);
        run.Property(r => r.InterruptionRequested).HasDefaultValue(false);
        run.Property(r => r.StopState).HasDefaultValue(RunStopStates.None);
        run.HasIndex(r => new { r.Status, r.StopState });
        run.HasIndex(r => new { r.Status, r.CreatedAt });
        run.HasOne<PipelineEntity>().WithMany().HasForeignKey(r => r.PipelineId).OnDelete(DeleteBehavior.Restrict);
        run.HasOne<RunEntity>().WithMany().HasForeignKey(r => r.ParentRunId).OnDelete(DeleteBehavior.Restrict);
        var runStep = builder.Entity<RunStepEntity>();
        runStep.ToTable("RunSteps");
        runStep.HasKey(step => new { step.RunId, step.StepId });
        runStep.HasOne<RunEntity>().WithMany().HasForeignKey(step => step.RunId).OnDelete(DeleteBehavior.Cascade);
        var schedule = builder.Entity<ScheduleEntity>();
        schedule.ToTable("Schedules");
        schedule.HasKey(s => s.Id);
        schedule.HasIndex(s => s.NormalizedAlias).IsUnique();
        schedule.Property(s => s.LastFiredAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        var audit = builder.Entity<AuditEventEntity>();
        audit.ToTable("AuditEvents");
        audit.HasKey(entry => entry.Id);
        audit.HasIndex(entry => entry.OccurredAt);
        var email = builder.Entity<EmailOutboxEntity>();
        email.ToTable("EmailOutbox");
        email.HasKey(entry => entry.Id);
        email.HasIndex(entry => new { entry.SentAt, entry.NextAttemptAt });
        email.Property(entry => entry.DedupeKey).HasMaxLength(500);
        email.HasIndex(entry => entry.DedupeKey).IsUnique();
        email.Property(entry => entry.To).HasMaxLength(320);
        email.Property(entry => entry.Subject).HasMaxLength(998);
        email.Property(entry => entry.LastError).HasMaxLength(2000);
        var fileTrigger = builder.Entity<FileTriggerObservationEntity>();
        fileTrigger.ToTable("FileTriggerObservations");
        fileTrigger.HasKey(entry => new { entry.PipelineId, entry.TriggerId, entry.Environment });
        fileTrigger.Property(entry => entry.TriggerId).HasMaxLength(128);
        fileTrigger.Property(entry => entry.Environment).HasMaxLength(128);
        fileTrigger.Property(entry => entry.Path).HasMaxLength(1000);
        fileTrigger.Property(entry => entry.Change).HasMaxLength(16);
        fileTrigger.Property(entry => entry.Fingerprint).HasMaxLength(200);
        var managedInput = builder.Entity<ManagedInputEntity>();
        managedInput.ToTable("ManagedInputs");
        managedInput.HasKey(entry => entry.Id);
        managedInput.HasIndex(entry => new { entry.PipelineId, entry.CreatedAt });
        managedInput.Property(entry => entry.Name).HasMaxLength(255);
        var pipelineSecret = builder.Entity<PipelineSecretEntity>();
        pipelineSecret.ToTable("PipelineSecrets");
        pipelineSecret.HasKey(secret => new { secret.PipelineId, secret.Environment, secret.Name });
        pipelineSecret.Property(secret => secret.Environment).HasMaxLength(128);
        pipelineSecret.Property(secret => secret.Name).HasMaxLength(128);
        pipelineSecret.Property(secret => secret.EncryptedValue).HasColumnType("bytea");
        pipelineSecret.HasOne<PipelineEntity>().WithMany().HasForeignKey(secret => secret.PipelineId).OnDelete(DeleteBehavior.Cascade);
        var runnerSettings = builder.Entity<RunnerSettingsEntity>();
        runnerSettings.ToTable("RunnerSettings");
        runnerSettings.HasKey(settings => settings.Id);
        runnerSettings.Property(settings => settings.RegularCapacity).HasDefaultValue(2);
        runnerSettings.Property(settings => settings.LongRunningCapacity).HasDefaultValue(3);
    }
}

public sealed class ManagedInputEntity
{
    public Guid Id { get; set; }
    public Guid? PipelineId { get; set; }
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? RunId { get; set; }
}

internal sealed class PipelineSecretEntity
{
    public Guid PipelineId { get; set; }
    public string Environment { get; set; } = "";
    public string Name { get; set; } = "";
    public byte[] EncryptedValue { get; set; } = [];
}

internal sealed class RunnerSettingsEntity
{
    public int Id { get; set; }
    public int RegularCapacity { get; set; } = 2;
    public int LongRunningCapacity { get; set; } = 3;
}

internal sealed class AuditEventEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string ActorId { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string RequestUrl { get; set; } = "";
    public int StatusCode { get; set; }
    public AuditEventRecord MapTo() => new(Id, OccurredAt, Actor, Action, Target, RequestUrl, StatusCode);
}

internal sealed class EmailOutboxEntity
{
    public Guid Id { get; set; }
    public string To { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public string? HtmlBody { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public int AttemptCount { get; set; }
    public string? LastError { get; set; }
    public string? DedupeKey { get; set; }
}

internal sealed class RunStepEntity
{
    public Guid RunId { get; set; }
    public string StepId { get; set; } = "";
    public string StepType { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Error { get; set; }
    public StepExecutionLogRecord MapTo() => new(StepId, StepType, Status, StartedAt, FinishedAt, Error);
}

public sealed class PipelineEntity
{
    public Guid Id { get; set; }
    public int Revision { get; set; }
    public bool IsDeleted { get; set; }
    public string Document { get; set; } = "";
    public SavedPipelineRecord MapTo() => new(Id, Revision, StoredJson.DeserializeDocument(Document));
}

public sealed class RunEntity
{
    public Guid Id { get; set; }
    public Guid PipelineId { get; set; }
    public int Revision { get; set; }
    public string Environment { get; set; } = "";
    public string Snapshot { get; set; } = "";
    public string Status { get; set; } = RunStatuses.Queued;
    public string Trigger { get; set; } = RunTriggers.Manual;
    public string? TriggeredBy { get; set; }
    public Guid? ParentRunId { get; set; }
    public bool CancellationRequested { get; set; }
    public bool InterruptionRequested { get; set; }
    public string StopState { get; set; } = RunStopStates.None;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public long RowsRead { get; set; }
    public long RowsWritten { get; set; }
    public long RowsRejected { get; set; }
    public string? Error { get; set; }
    public string? BlockId { get; set; }
    public RunRecord MapTo() => new(Id, PipelineId, Revision, Environment, Status, CreatedAt, StartedAt, FinishedAt,
        RowsRead, RowsWritten, Error, BlockId, Trigger, TriggeredBy: TriggeredBy, RowsRejected: RowsRejected,
        ParentRunId: ParentRunId, StopState: StopState);
}

internal sealed class FileTriggerObservationEntity
{
    public Guid PipelineId { get; set; }
    public string TriggerId { get; set; } = "";
    public string Environment { get; set; } = "";
    public string Path { get; set; } = "";
    public string Change { get; set; } = "";
    public string? Fingerprint { get; set; }
    public long Sequence { get; set; }
}

internal sealed class ScheduleEntity
{
    public Guid Id { get; set; }
    public string Alias { get; set; } = "";
    public string NormalizedAlias { get; set; } = "";
    public string CronExpression { get; set; } = "";
    public bool IsEnabled { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset LastFiredAt { get; set; }
    public static string Normalize(string alias) => alias.Trim().ToUpperInvariant();
}

internal static class StoredJson
{
    private static readonly HashSet<string> StepKinds = ContractDiscriminators.Of<StepRecord>();

    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        AllowOutOfOrderMetadataProperties = true
    };

    public static DocumentRecord DeserializeDocument(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Deserialize<DocumentRecord>(NormalizeDocument(document.RootElement), Options)!;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return InvalidDocument();
        }
    }

    private static byte[] NormalizeDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return SerializeInvalidDocument();
        var jsonOptions = new JsonSerializerOptions(Options) { MaxDepth = 48 };
        if (JsonSerializer.SerializeToUtf8Bytes(root).Length > 1_048_576) return SerializeInvalidDocument();
        var triggers = root.TryGetProperty("triggers", out var value) ? value : default;
        var supported = triggers.ValueKind == JsonValueKind.Array
            ? triggers.EnumerateArray().Where(IsSupportedTrigger).ToArray()
            : [];
        var hasValidName = root.TryGetProperty("name", out var name) &&
                           name.ValueKind == JsonValueKind.String &&
                           !string.IsNullOrWhiteSpace(name.GetString());
        var hasValidDefinition = root.TryGetProperty("definition", out var definition) &&
                                 definition.ValueKind == JsonValueKind.Object &&
                                 definition.TryGetProperty("formatVersion", out var formatVersion) &&
                                 formatVersion.TryGetInt32(out var versionNumber) && versionNumber == 1 &&
                                 definition.TryGetProperty("steps", out var steps) &&
                                 steps.ValueKind == JsonValueKind.Array &&
                                 steps.EnumerateArray().All(IsSupportedStep);
        var hasValidEnvironments = root.TryGetProperty("environments", out var environments) &&
                                   environments.ValueKind == JsonValueKind.Object;
        var hasValidWorkspace = root.TryGetProperty("workspace", out var workspace) &&
                                workspace.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

        if (!hasValidName || !hasValidDefinition || !hasValidEnvironments || !hasValidWorkspace)
            return SerializeInvalidDocument();
        if (triggers.ValueKind == JsonValueKind.Array && supported.Length == triggers.GetArrayLength())
            return JsonSerializer.SerializeToUtf8Bytes(root, jsonOptions);

        using var normalized = new MemoryStream();
        using (var writer = new Utf8JsonWriter(normalized))
        {
            writer.WriteStartObject();
            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals("triggers"))
                {
                    writer.WritePropertyName("triggers");
                    writer.WriteStartArray();
                    foreach (var trigger in supported) trigger.WriteTo(writer);
                    writer.WriteEndArray();
                }
                else
                {
                    property.WriteTo(writer);
                }
            }
            if (!root.TryGetProperty("triggers", out _))
            {
                writer.WritePropertyName("triggers");
                writer.WriteStartArray();
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        if (normalized.Length > 1_048_576) return SerializeInvalidDocument();
        try
        {
            using var normalizedDocument = JsonDocument.Parse(normalized.ToArray(), new JsonDocumentOptions { MaxDepth = 48 });
            return JsonSerializer.SerializeToUtf8Bytes(normalizedDocument.RootElement, jsonOptions);
        }
        catch (JsonException)
        {
            return SerializeInvalidDocument();
        }
    }

    private static byte[] SerializeInvalidDocument()
    {
        return JsonSerializer.SerializeToUtf8Bytes(InvalidDocument(), Options);
    }

    private static DocumentRecord InvalidDocument() => new(
        "Invalid pipeline document",
        new DefinitionRecord(1, []),
        JsonDocument.Parse("{}").RootElement.Clone(),
        new Dictionary<string, Dictionary<string, string>>(),
        []);

    private static bool IsSupportedStep(JsonElement step)
    {
        if (step.ValueKind != JsonValueKind.Object ||
            !step.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
            return false;
        if (type.GetString() is "read" or "write")
            return step.TryGetProperty("provider", out var provider) && IsSupportedProvider(provider) &&
                   (!step.TryGetProperty("criteria", out var criteria) || criteria.ValueKind == JsonValueKind.Null ||
                    IsSupportedCriteria(criteria, 0));
        if (type.GetString() is "lookup" or "join")
            return step.TryGetProperty("provider", out var referenceProvider) && IsSupportedProvider(referenceProvider);
        return StepKinds.Contains(type.GetString()!);
    }

    private static bool IsSupportedProvider(JsonElement provider) => provider.ValueKind == JsonValueKind.Object &&
        provider.TryGetProperty("providerType", out var type) && type.ValueKind == JsonValueKind.String &&
        (type.GetString() == ProviderTypes.Plugin || DataProviderModules.All.Any(module => module.Kind == type.GetString()));

    private static bool IsSupportedTrigger(JsonElement trigger)
    {
        if (trigger.ValueKind != JsonValueKind.Object ||
            !trigger.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
            return false;
        return type.GetString() switch
        {
            "schedule" => HasString(trigger, "id") && HasString(trigger, "schedule") && HasStringArray(trigger, "environments"),
            "file" => HasString(trigger, "id") && HasString(trigger, "path") &&
                      HasString(trigger, "change") && HasStringArray(trigger, "environments"),
            "pipeline" => HasString(trigger, "id") && HasString(trigger, "sourcePipelineId") &&
                          HasString(trigger, "sourceEnvironment") && HasString(trigger, "result") &&
                          HasStringArray(trigger, "environments"),
            "reactiveStart" or "reactiveStop" => HasString(trigger, "id") && HasStringArray(trigger, "environments") &&
                trigger.TryGetProperty("provider", out var messageProvider) && IsSupportedProvider(messageProvider),
            _ => false,
        };
    }

    private static bool HasString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String;

    private static bool HasStringArray(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array &&
        value.EnumerateArray().All(element => element.ValueKind == JsonValueKind.String);

    private static bool IsSupportedCriteria(JsonElement criteria, int depth)
    {
        if (depth >= 12 || criteria.ValueKind != JsonValueKind.Object ||
            !criteria.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
            return false;
        return kind.GetString() switch
        {
            "row" => criteria.TryGetProperty("predicate", out var predicate) && IsSupportedPredicate(predicate),
            "endOfInput" or "manualStop" => true,
            "logical" => criteria.TryGetProperty("operator", out var op) && op.ValueKind == JsonValueKind.String &&
                         criteria.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array &&
                         children.EnumerateArray().All(child => IsSupportedCriteria(child, depth + 1)),
            _ => false
        };
    }

    private static bool IsSupportedPredicate(JsonElement predicate)
    {
        if (predicate.ValueKind != JsonValueKind.Object || !predicate.TryGetProperty("kind", out var kind) ||
            kind.ValueKind != JsonValueKind.String) return false;
        return kind.GetString() switch
        {
            "compare" => HasString(predicate, "column") && HasString(predicate, "operator") && HasString(predicate, "value"),
            "null" => HasString(predicate, "column") &&
                      predicate.TryGetProperty("isNull", out var isNull) && isNull.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "logical" => HasString(predicate, "operator") && predicate.TryGetProperty("children", out var children) &&
                         children.ValueKind == JsonValueKind.Array && children.EnumerateArray().All(IsSupportedPredicate),
            _ => false
        };
    }
}
