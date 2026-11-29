namespace PipelineBuilder.Application.Contracts;

public sealed record AccountSession(bool Authenticated, string? Email, string[] Roles);
public sealed record AccountRecord(Guid Id, string Email, string[] Roles, DateTimeOffset? LockoutEnd, bool EmailConfirmed,
    bool? ActivationEmailQueued = null);
public sealed record AuditEventRecord(Guid Id, DateTimeOffset OccurredAt, string Actor, string Action, string Target,
    string RequestUrl, int StatusCode);
public sealed record AuditEventInput(DateTimeOffset OccurredAt, string ActorId, string Actor, string Action, string Target,
    string RequestUrl, int StatusCode);

public static class PipelineRoles
{
    public const string Viewer = "pipeline.viewer";
    public const string Operator = "pipeline.operator";
    public const string Admin = "pipeline.admin";
    public static string[] All => [Viewer, Operator, Admin];
}
