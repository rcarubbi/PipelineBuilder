namespace PipelineBuilder.Application.Contracts;

public sealed record AccountSession(bool Authenticated, string? Email, string[] Roles);
public sealed record AccountIdentity(Guid Id, string Email, string[] Roles);
public sealed record AccountRecord(Guid Id, string Email, string[] Roles, DateTimeOffset? LockoutEnd, bool EmailConfirmed,
    bool? ActivationEmailQueued = null);
public sealed record AuditEventRecord(Guid Id, DateTimeOffset OccurredAt, string Actor, string Action, string Target,
    string RequestUrl, int StatusCode);
public sealed record AuditEventInput(DateTimeOffset OccurredAt, string ActorId, string Actor, string Action, string Target,
    string RequestUrl, int StatusCode);

public static class AccountErrorCodes
{
    public const string Activation = "Account.Activation";
    public const string Reset = "Account.Reset";
    public const string NotFound = "Account.NotFound";
    public const string Password = "Account.Password";
    public const string Role = "Account.Role";
    public const string RoleSetup = "Account.RoleSetup";
    public const string Invalid = "Account.Invalid";
    public const string RoleAssignment = "Account.RoleAssignment";
    public const string DeleteSelf = "Account.DeleteSelf";
    public const string LastAdministrator = "Account.LastAdministrator";
    public const string Delete = "Account.Delete";
    public const string InitialAdminExists = "Account.InitialAdminExists";
}

public static class PipelineErrorCodes
{
    public const string NotFound = "Pipeline.NotFound";
    public const string Revision = "Pipeline.Revision";
    public const string ActiveRuns = "Pipeline.ActiveRuns";
    public const string HasTriggers = "Pipeline.HasTriggers";
    public const string Name = "Pipeline.Name";
}

public static class RunErrorCodes
{
    public const string NotFound = "Run.NotFound";
    public const string AlreadyActive = "Run.AlreadyActive";
    public const string DuplicateTrigger = "Run.DuplicateTrigger";
    public const string NotRetryable = "Run.NotRetryable";
    public const string RetryActive = "Run.RetryActive";
    public const string SnapshotUnavailable = "Run.SnapshotUnavailable";
    public const string Cancel = "Run.Cancel";
    public const string Stop = "Run.Stop";
}

public static class ScheduleErrorCodes
{
    public const string NotFound = "Schedule.NotFound";
    public const string Revision = "Schedule.Revision";
    public const string Alias = "Schedule.Alias";
    public const string HasTriggers = "Schedule.HasTriggers";
}

public static class TriggerErrorCodes
{
    public const string Id = "Triggers.Id";
    public const string Cycle = "Triggers.Cycle";
}

public static class ConfigurationErrorCodes
{
    public const string Environment = "Environment";
    public const string RunnerCapacity = "Runner.Capacity";
    public const string CsvDiscovery = "Csv.Discovery";
}

public static class PipelineRoles
{
    public const string Viewer = "pipeline.viewer";
    public const string Operator = "pipeline.operator";
    public const string Admin = "pipeline.admin";
    public static string[] All => [Viewer, Operator, Admin];
}
