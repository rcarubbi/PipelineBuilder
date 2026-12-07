namespace PipelineBuilder.Infrastructure.Settings;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public string FrontendUrl { get; set; } = "";
    public string From { get; set; } = "noreply@localhost";
    public string SmtpHost { get; set; } = "localhost";
    public int SmtpPort { get; set; } = 2525;
    public string? Username { get; set; }
    public string? Password { get; set; }
}
