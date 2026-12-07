using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.Validation;

internal static class PipelineTriggerRules
{
    public static Error? ValidateSchedule(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> _) =>
        trigger is ScheduleTriggerRecord { Schedule.Length: > 0 } schedule && ValidEnvironments(schedule.Environments, document)
            ? null
            : Error.Validation(trigger.Id, "Choose one or more environments defined by this pipeline and configure a schedule.");

    public static Error? ValidateFile(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> watches)
    {
        if (trigger is not FileTriggerRecord file || string.IsNullOrWhiteSpace(file.Path) ||
            file.Change is not (FileChangeTypes.Added or FileChangeTypes.Updated))
            return Error.Validation(trigger.Id, "Configure a file path and choose Added or Updated.");
        var normalizedPath = file.Path.Replace('\\', '/').Trim('/').ToLowerInvariant();
        if (!watches.Add($"{file.Change}:{normalizedPath}"))
            return Error.Validation(file.Id, $"File trigger '{file.Path}' for '{file.Change}' is duplicated.");
        return ValidEnvironments(file.Environments, document)
            ? null
            : Error.Validation(file.Id, "Choose one or more environments defined by this pipeline.");
    }

    public static Error? ValidateCompletion(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> unusedWatches)
    {
        if (trigger is not PipelineCompletionTriggerRecord completion ||
            !Guid.TryParse(completion.SourcePipelineId, out _) || string.IsNullOrWhiteSpace(completion.SourceEnvironment) ||
            completion.Result is not (PipelineTriggerValues.Success or PipelineTriggerValues.Error))
            return Error.Validation(trigger.Id, "Choose a source pipeline, source environment and completion result.");
        _ = unusedWatches;
        return ValidEnvironments(completion.Environments, document)
            ? null
            : Error.Validation(completion.Id, "Choose one or more environments defined by this pipeline.");
    }

    public static Error? ValidateMessageStart(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> _)
    {
        if (trigger is not RabbitMqStartTriggerRecord start ||
            start.Provider is not RabbitMqProviderRecord provider || string.IsNullOrWhiteSpace(provider.Queue))
            return Error.Validation(trigger.Id, "Connect a message provider with a control queue to every Start trigger.");
        if (!ValidMessageSettings(provider))
            return Error.Validation(start.Id, "Message provider needs a host, valid port, username, virtual host and secret password.");
        return ValidEnvironments(start.Environments, document)
            ? null
            : Error.Validation(start.Id, "Choose one or more environments defined by this pipeline.");
    }

    public static Error? ValidateMessageStop(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> _)
    {
        if (trigger is not RabbitMqStopTriggerRecord stop || stop.Provider is not RabbitMqProviderRecord provider ||
            string.IsNullOrWhiteSpace(provider.Exchange) || string.IsNullOrWhiteSpace(provider.RoutingKey))
            return Error.Validation(trigger.Id, "Connect a message provider with an exchange and routing key to every Stop trigger.");
        if (!ValidMessageSettings(provider))
            return Error.Validation(stop.Id, "Message provider needs a host, valid port, username, virtual host and secret password.");
        return ValidEnvironments(stop.Environments, document)
            ? null
            : Error.Validation(stop.Id, "Choose one or more environments defined by this pipeline.");
    }

    public static async Task<Error?> ValidateScheduleReference(PipelineTriggerRecord trigger, Guid unusedPipelineId,
        IScheduleQueries schedules, IDesignerQueries unusedQueries, CancellationToken ct)
    {
        _ = unusedPipelineId;
        _ = unusedQueries;
        var schedule = (ScheduleTriggerRecord)trigger;
        return await schedules.GetScheduleByAlias(schedule.Schedule, ct) is null
            ? Error.Validation(schedule.Id, $"Schedule '{schedule.Schedule}' no longer exists.")
            : null;
    }

    public static async Task<Error?> ValidateCompletionReference(PipelineTriggerRecord trigger, Guid pipelineId,
        IScheduleQueries unusedSchedules, IDesignerQueries queries, CancellationToken ct)
    {
        _ = unusedSchedules;
        var completion = (PipelineCompletionTriggerRecord)trigger;
        if (!Guid.TryParse(completion.SourcePipelineId, out var sourceId))
            return Error.Validation(completion.Id, "Select a valid source pipeline.");
        if (sourceId == pipelineId) return Error.Validation(completion.Id, "A pipeline cannot trigger itself.");
        var source = await queries.GetPipeline(sourceId, ct);
        if (source is null) return Error.Validation(completion.Id, "The source pipeline no longer exists.");
        return completion.SourceEnvironment != PipelineTriggerValues.AnyEnvironment &&
               !source.Document.Environments.ContainsKey(completion.SourceEnvironment)
            ? Error.Validation(completion.Id, "The source pipeline does not define the selected environment.")
            : null;
    }

    private static bool ValidEnvironments(string[]? environments, DocumentRecord document) =>
        environments is { Length: > 0 } && environments.Distinct(StringComparer.Ordinal).Count() == environments.Length &&
        environments.All(environment => document.Environments.ContainsKey(environment));

    private static bool ValidMessageSettings(RabbitMqProviderRecord provider) =>
        !string.IsNullOrWhiteSpace(provider.Host) &&
        (DataProviderRecordRules.HasVariable(provider.Port) || DataProviderRecordRules.ValidPort(provider.Port)) &&
        !string.IsNullOrWhiteSpace(provider.Username) && !string.IsNullOrWhiteSpace(provider.VirtualHost) &&
        (string.IsNullOrEmpty(provider.Password) || DataProviderRecordRules.IsSecretReference(provider.Password));
}
