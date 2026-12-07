namespace PipelineBuilder.Infrastructure.Persistence;

public sealed class PipelineAlertOptions
{
    public const string SectionName = "PipelineAlerts";

    public string Recipients { get; set; } = "";
}
