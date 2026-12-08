namespace PipelineBuilder.Application.Contracts;

public sealed record PipelineSecretRecord(string Name, bool Configured, string[] ReferencedBy);

public static class PipelineSecretErrorCodes
{
    public const string InUse = "PipelineSecret.InUse";
}
