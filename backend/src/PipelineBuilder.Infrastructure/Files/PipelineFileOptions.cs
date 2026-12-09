using System.ComponentModel.DataAnnotations;

namespace PipelineBuilder.Infrastructure.Files;

public sealed class PipelineFileOptions
{
    public const string SectionName = "Files";

    [Required] public string InputRoot { get; set; } = "../../../data/input";
    [Required] public string OutputRoot { get; set; } = "../../../data/output";
    public string? DatabaseRoot { get; set; }
}
