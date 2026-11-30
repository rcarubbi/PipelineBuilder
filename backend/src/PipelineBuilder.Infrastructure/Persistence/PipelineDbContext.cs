using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineDbContext(DbContextOptions<PipelineDbContext> options)
    : IdentityDbContext<PipelineUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<PipelineEntity> Pipelines => Set<PipelineEntity>();
    public DbSet<RunEntity> Runs => Set<RunEntity>();
    internal DbSet<RunStepEntity> RunSteps => Set<RunStepEntity>();
    internal DbSet<ScheduleEntity> Schedules => Set<ScheduleEntity>();
    internal DbSet<ScheduledPipelineEntity> ScheduledPipelines => Set<ScheduledPipelineEntity>();
    internal DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();
    internal DbSet<EmailOutboxEntity> EmailOutbox => Set<EmailOutboxEntity>();
    public DbSet<ManagedInputEntity> ManagedInputs => Set<ManagedInputEntity>();

    public Task Initialize(CancellationToken ct) => Database.MigrateAsync(ct);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        var pipeline = modelBuilder.Entity<PipelineEntity>();
        pipeline.ToTable("Pipelines");
        pipeline.HasKey(p => p.Id);
        pipeline.Property(p => p.Document).HasColumnType("jsonb");
        var run = modelBuilder.Entity<RunEntity>();
        run.ToTable("Runs");
        run.HasKey(r => r.Id);
        run.Property(r => r.Snapshot).HasColumnType("jsonb");
        run.Property(r => r.RowsRejected).HasDefaultValue(0L);
        run.HasIndex(r => new { r.Status, r.CreatedAt });
        run.HasOne<PipelineEntity>().WithMany().HasForeignKey(r => r.PipelineId).OnDelete(DeleteBehavior.Restrict);
        var runStep = modelBuilder.Entity<RunStepEntity>();
        runStep.ToTable("RunSteps");
        runStep.HasKey(step => new { step.RunId, step.StepId });
        runStep.HasOne<RunEntity>().WithMany().HasForeignKey(step => step.RunId).OnDelete(DeleteBehavior.Cascade);
        var schedule = modelBuilder.Entity<ScheduleEntity>();
        schedule.ToTable("Schedules");
        schedule.HasKey(s => s.Id);
        schedule.HasIndex(s => s.NormalizedAlias).IsUnique();
        schedule.Property(s => s.LastFiredAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        var link = modelBuilder.Entity<ScheduledPipelineEntity>();
        link.ToTable("ScheduledPipelines");
        link.HasKey(l => new { l.ScheduleId, l.PipelineId, l.Environment });
        link.HasIndex(l => l.PipelineId);
        link.Property(l => l.AttachedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        link.HasOne<ScheduleEntity>().WithMany().HasForeignKey(l => l.ScheduleId).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<PipelineEntity>().WithMany().HasForeignKey(l => l.PipelineId).OnDelete(DeleteBehavior.Restrict);
        var audit = modelBuilder.Entity<AuditEventEntity>();
        audit.ToTable("AuditEvents");
        audit.HasKey(entry => entry.Id);
        audit.HasIndex(entry => entry.OccurredAt);
        var email = modelBuilder.Entity<EmailOutboxEntity>();
        email.ToTable("EmailOutbox");
        email.HasKey(entry => entry.Id);
        email.HasIndex(entry => new { entry.SentAt, entry.NextAttemptAt });
        email.Property(entry => entry.DedupeKey).HasMaxLength(500);
        email.HasIndex(entry => entry.DedupeKey).IsUnique();
        email.Property(entry => entry.To).HasMaxLength(320);
        email.Property(entry => entry.Subject).HasMaxLength(998);
        email.Property(entry => entry.LastError).HasMaxLength(2000);
        var managedInput = modelBuilder.Entity<ManagedInputEntity>();
        managedInput.ToTable("ManagedInputs");
        managedInput.HasKey(entry => entry.Id);
        managedInput.HasIndex(entry => new { entry.PipelineId, entry.CreatedAt });
        managedInput.Property(entry => entry.Name).HasMaxLength(255);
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
    public SavedPipelineRecord MapTo() => new(Id, Revision, JsonSerializer.Deserialize<DocumentRecord>(Document, StoredJson.Options)!);
}

public sealed class RunEntity
{
    public Guid Id { get; set; }
    public Guid PipelineId { get; set; }
    public int Revision { get; set; }
    public string Environment { get; set; } = "";
    public string Snapshot { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public string Trigger { get; set; } = RunTriggers.Manual;
    public string? TriggeredBy { get; set; }
    public bool CancellationRequested { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public long RowsRead { get; set; }
    public long RowsWritten { get; set; }
    public long RowsRejected { get; set; }
    public string? Error { get; set; }
    public string? BlockId { get; set; }
    public RunRecord MapTo() => new(Id, PipelineId, Revision, Environment, Status, CreatedAt, StartedAt, FinishedAt,
        RowsRead, RowsWritten, Error, BlockId, Trigger, TriggeredBy: TriggeredBy, RowsRejected: RowsRejected);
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

internal sealed class ScheduledPipelineEntity
{
    public Guid ScheduleId { get; set; }
    public Guid PipelineId { get; set; }
    public string Environment { get; set; } = "";
    public DateTimeOffset AttachedAt { get; set; }
}

internal static class StoredJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        AllowOutOfOrderMetadataProperties = true
    };
}
