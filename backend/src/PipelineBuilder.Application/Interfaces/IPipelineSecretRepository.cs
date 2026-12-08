namespace PipelineBuilder.Application.Interfaces;

public interface IPipelineSecretRepository
{
    Task<string[]> ListNames(Guid pipelineId, string environment, CancellationToken ct);
    Task<Dictionary<string, string>> GetValues(Guid pipelineId, string environment, IReadOnlyCollection<string> names, CancellationToken ct);
    Task Set(Guid pipelineId, string environment, string name, string value, CancellationToken ct);
    Task<bool> Delete(Guid pipelineId, string environment, string name, CancellationToken ct);
    Task DeleteEnvironments(Guid pipelineId, IReadOnlyCollection<string> environments, CancellationToken ct);
    Task DeleteAll(Guid pipelineId, CancellationToken ct);
}
