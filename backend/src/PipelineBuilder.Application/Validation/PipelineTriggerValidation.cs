using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.Validation;

public static class PipelineTriggerValidation
{
    public static ErrorOr<PipelineTriggerRecord[]> Normalize(DocumentRecord document)
    {
        var triggers = document.Triggers ?? [];
        if (triggers.Any(trigger => string.IsNullOrWhiteSpace(trigger.Id)) ||
            triggers.Select(trigger => trigger.Id).Distinct(StringComparer.Ordinal).Count() != triggers.Length)
            return Error.Validation("Triggers.Id", "Trigger block IDs must be nonempty and unique.");

        var fileWatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var trigger in triggers)
        {
            switch (trigger)
            {
                case ScheduleTriggerRecord schedule when !string.IsNullOrWhiteSpace(schedule.Schedule):
                    if (!ValidEnvironments(schedule.Environments, document))
                        return Error.Validation(schedule.Id, "Choose one or more environments defined by this pipeline.");
                    break;
                case FileTriggerRecord file when !string.IsNullOrWhiteSpace(file.Path) && (file.Change is "added" or "updated"):
                    var normalizedPath = file.Path.Replace('\\', '/').Trim('/').ToLowerInvariant();
                    if (!fileWatches.Add($"{file.Change}:{normalizedPath}"))
                        return Error.Validation(file.Id, $"File trigger '{file.Path}' for '{file.Change}' is duplicated.");
                    if (!ValidEnvironments(file.Environments, document))
                        return Error.Validation(file.Id, "Choose one or more environments defined by this pipeline.");
                    break;
                case PipelineCompletionTriggerRecord pipeline
                    when Guid.TryParse(pipeline.SourcePipelineId, out _) &&
                         !string.IsNullOrWhiteSpace(pipeline.SourceEnvironment) &&
                         (pipeline.Result is "Success" or "Error"):
                    if (!ValidEnvironments(pipeline.Environments, document))
                        return Error.Validation(pipeline.Id, "Choose one or more environments defined by this pipeline.");
                    break;
                case RabbitMqStartTriggerRecord start:
                    if (start.Provider is not RabbitMqProviderRecord startProvider || string.IsNullOrWhiteSpace(startProvider.Queue))
                        return Error.Validation(start.Id, "Connect a RabbitMQ provider with a control queue to every Start trigger.");
                    if (!ValidRabbitMqSettings(startProvider))
                        return Error.Validation(start.Id, "RabbitMQ needs a host, port, username, virtual host and ${secret.NAME} password.");
                    if (!ValidEnvironments(start.Environments, document))
                        return Error.Validation(start.Id, "Choose one or more environments defined by this pipeline.");
                    break;
                case RabbitMqStopTriggerRecord stop:
                    if (stop.Provider is not RabbitMqProviderRecord stopProvider ||
                        string.IsNullOrWhiteSpace(stopProvider.Exchange) || string.IsNullOrWhiteSpace(stopProvider.RoutingKey))
                        return Error.Validation(stop.Id, "Connect a RabbitMQ provider with an exchange and routing key to every Stop trigger.");
                    if (!ValidRabbitMqSettings(stopProvider))
                        return Error.Validation(stop.Id, "RabbitMQ needs a host, port, username, virtual host and ${secret.NAME} password.");
                    if (!ValidEnvironments(stop.Environments, document))
                        return Error.Validation(stop.Id, "Choose one or more environments defined by this pipeline.");
                    break;
                default:
                    return Error.Validation(trigger.Id, "Trigger configuration is incomplete or unsupported.");
            }
        }
        return triggers;
    }

    public static async Task<ErrorOr<bool>> ValidateReferences(Guid pipelineId, DocumentRecord document,
        IScheduleQueries schedules, IDesignerQueries queries, CancellationToken ct)
    {
        foreach (var trigger in document.Triggers ?? [])
        {
            if (trigger is ScheduleTriggerRecord schedule &&
                await schedules.GetScheduleByAlias(schedule.Schedule, ct) is null)
                return Error.Validation(schedule.Id, $"Schedule '{schedule.Schedule}' no longer exists.");
            if (trigger is not PipelineCompletionTriggerRecord completion) continue;
            if (!Guid.TryParse(completion.SourcePipelineId, out var sourceId))
                return Error.Validation(completion.Id, "Select a valid source pipeline.");
            if (sourceId == pipelineId)
                return Error.Validation(completion.Id, "A pipeline cannot trigger itself.");
            var source = await queries.GetPipeline(sourceId, ct);
            if (source is null) return Error.Validation(completion.Id, "The source pipeline no longer exists.");
            if (completion.SourceEnvironment != "Any" && !source.Document.Environments.ContainsKey(completion.SourceEnvironment))
                return Error.Validation(completion.Id, "The source pipeline does not define the selected environment.");
        }

        var count = await queries.CountPipelines(ct);
        var definitions = new Dictionary<Guid, DocumentRecord> { [pipelineId] = document };
        const int pageSize = 100;
        for (var skip = 0; skip < count; skip += pageSize)
        {
            foreach (var summaryId in (await queries.GetPipelines(skip, pageSize, ct)).Select(summary => summary.Id))
            {
                if (summaryId == pipelineId) continue;
                if (await queries.GetPipeline(summaryId, ct) is { } saved) definitions[saved.Id] = saved.Document;
            }
        }

        var visiting = new HashSet<Guid>();
        var visited = new HashSet<Guid>();
        bool HasCycle(Guid current)
        {
            if (!visiting.Add(current)) return true;
            if (visited.Contains(current)) { visiting.Remove(current); return false; }
            if (definitions.TryGetValue(current, out var definition))
            {
                foreach (var dependency in (definition.Triggers ?? []).OfType<PipelineCompletionTriggerRecord>())
                    if (Guid.TryParse(dependency.SourcePipelineId, out var sourceId) && HasCycle(sourceId)) return true;
            }
            visiting.Remove(current);
            visited.Add(current);
            return false;
        }
        if (HasCycle(pipelineId))
            return Error.Validation("Triggers.Cycle", "Pipeline completion triggers cannot form a dependency cycle.");
        return true;
    }

    private static bool ValidEnvironments(string[]? environments, DocumentRecord document) =>
        environments is { Length: > 0 } &&
        environments.Distinct(StringComparer.Ordinal).Count() == environments.Length &&
        environments.All(environment => document.Environments.ContainsKey(environment));

    private static bool ValidRabbitMqSettings(RabbitMqProviderRecord provider) =>
        !string.IsNullOrWhiteSpace(provider.Host) &&
        (provider.Port.Contains("${", StringComparison.Ordinal) || int.TryParse(provider.Port, out var parsedPort) && parsedPort is >= 1 and <= 65535) &&
        !string.IsNullOrWhiteSpace(provider.Username) && !string.IsNullOrWhiteSpace(provider.VirtualHost) &&
        (string.IsNullOrEmpty(provider.Password) ||
         provider.Password.StartsWith("${secret.", StringComparison.Ordinal) && provider.Password.EndsWith('}'));
}
