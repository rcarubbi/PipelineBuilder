namespace PipelineBuilder.Presentation;

public sealed class AuthenticationOptions
{
    public const string SectionName = "Authentication";
    public const string LocalMode = "Local";
    public const string JwtMode = "Jwt";

    public string Mode { get; set; } = LocalMode;
    public bool UsesJwt => string.Equals(Mode, JwtMode, StringComparison.OrdinalIgnoreCase);
}
