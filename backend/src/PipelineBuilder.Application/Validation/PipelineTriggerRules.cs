using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.Providers;
using PipelineBuilder.PluginSdk;

namespace PipelineBuilder.Application.Validation;

internal static class PipelineTriggerRules
{
    private static readonly IReadOnlyDictionary<Type, Func<DataProviderRecord, bool, string?>> ReactiveProviderRules =
        new Dictionary<Type, Func<DataProviderRecord, bool, string?>>
        {
            [typeof(RabbitMqProviderRecord)] = (provider, start) => ValidateRabbit((RabbitMqProviderRecord)provider, start),
            [typeof(KafkaProviderRecord)] = (provider, _) => ValidKafkaSettings((KafkaProviderRecord)provider)
                ? null : "Configure Kafka bootstrap servers, topic, security and initial offset.",
            [typeof(PluginProviderRecord)] = (provider, _) => ValidPluginTrigger((PluginProviderRecord)provider)
                ? null : "Configure a valid plugin trigger provider."
        };

    public static Error? ValidateSchedule(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> _) =>
        trigger is ScheduleTriggerRecord { Schedule.Length: > 0 } schedule && ValidEnvironments(schedule.Environments, document)
            ? null
            : Error.Validation(trigger.Id, "Choose one or more environments defined by this pipeline and configure a schedule.");

    public static Error? ValidateFile(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> watches)
    {
        if (trigger is not FileTriggerRecord file ||
            file.PathExpression is null && string.IsNullOrWhiteSpace(file.Path) ||
            file.Change is not (FileChangeTypes.Added or FileChangeTypes.Updated))
            return Error.Validation(trigger.Id, "Configure a file path and choose Added or Updated.");
        if (file.PathExpression is not null) return ValidEnvironments(file.Environments, document)
            ? null : Error.Validation(file.Id, "Choose one or more environments defined by this pipeline.");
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
        if (trigger is not ReactiveStartTriggerRecord start)
            return Error.Validation(trigger.Id, "Connect a message provider with a control queue to every Start trigger.");
        if (ValidateReactiveProvider(start.Provider, true) is { } error)
            return Error.Validation(start.Id, error);
        if (!ValidEnvironments(start.Environments, document))
            return Error.Validation(start.Id, "Choose one or more environments defined by this pipeline.");
        return ValidateResolvedKafkaSecurity(start.Id, start.Provider, start.Environments, document);
    }

    public static Error? ValidateMessageStop(PipelineTriggerRecord trigger, DocumentRecord document, HashSet<string> _)
    {
        if (trigger is not ReactiveStopTriggerRecord stop)
            return Error.Validation(trigger.Id, "Connect a message provider with an exchange and routing key to every Stop trigger.");
        if (ValidateReactiveProvider(stop.Provider, false) is { } error)
            return Error.Validation(stop.Id, error);
        if (!ValidEnvironments(stop.Environments, document))
            return Error.Validation(stop.Id, "Choose one or more environments defined by this pipeline.");
        return ValidateResolvedKafkaSecurity(stop.Id, stop.Provider, stop.Environments, document);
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

    private static string? ValidateReactiveProvider(DataProviderRecord? provider, bool start) =>
        provider is not null && ReactiveProviderRules.TryGetValue(provider.GetType(), out var validate)
            ? validate(provider, start)
            : "Connect a supported message provider to the trigger.";

    private static string? ValidateRabbit(RabbitMqProviderRecord provider, bool start)
    {
        if (start ? string.IsNullOrWhiteSpace(provider.Queue) :
            string.IsNullOrWhiteSpace(provider.Exchange) || string.IsNullOrWhiteSpace(provider.RoutingKey))
            return start ? "Connect a message provider with a control queue to every Start trigger." :
                "Connect a message provider with an exchange and routing key to every Stop trigger.";
        return ValidMessageSettings(provider) ? null :
            "Message provider needs a host, valid port, username, virtual host and secret password.";
    }

    private static Error? ValidateResolvedKafkaSecurity(string triggerId, DataProviderRecord provider,
        string[] environments, DocumentRecord document)
    {
        if (provider is not KafkaProviderRecord kafka) return null;
        foreach (var environment in environments)
        {
            try
            {
                var resolver = new TextResolver(environment, document.Environments[environment]);
                if (!ValidKafkaSettings(kafka with
                    {
                        SecurityProtocol = resolver.Text(kafka.SecurityProtocol),
                        SaslMechanism = resolver.Text(kafka.SaslMechanism),
                        Username = resolver.Text(kafka.Username),
                        Password = resolver.Text(kafka.Password)
                    }, false))
                    return Error.Validation(triggerId, $"Configure valid Kafka security settings for environment '{environment}'.");
            }
            catch (PipelineDataException)
            {
                return Error.Validation(triggerId, $"Resolve Kafka security settings for environment '{environment}'.");
            }
        }
        return null;
    }

    private static bool ValidKafkaSettings(KafkaProviderRecord provider, bool allowVariables = true) =>
        !string.IsNullOrWhiteSpace(provider.BootstrapServers) && !string.IsNullOrWhiteSpace(provider.Topic) &&
        (DataProviderRecordRules.HasVariable(provider.InitialOffset) || provider.InitialOffset is "Latest" or "Earliest") &&
        ((allowVariables && DataProviderRecordRules.HasVariable(provider.SecurityProtocol)) || provider.SecurityProtocol is "Plaintext" or "Ssl" or "SaslPlaintext" or "SaslSsl") &&
        (string.IsNullOrEmpty(provider.Password) || DataProviderRecordRules.IsSecretReference(provider.Password) || (allowVariables && DataProviderRecordRules.HasVariable(provider.Password))) &&
        (provider.SecurityProtocol is not ("SaslPlaintext" or "SaslSsl") ||
            (((allowVariables && DataProviderRecordRules.HasVariable(provider.SaslMechanism)) || provider.SaslMechanism is "Plain" or "ScramSha256" or "ScramSha512") &&
             !string.IsNullOrWhiteSpace(provider.Username) &&
              (DataProviderRecordRules.IsSecretReference(provider.Password) || (allowVariables && DataProviderRecordRules.HasVariable(provider.Password)))));

    private static bool ValidPluginTrigger(PluginProviderRecord provider) => !string.IsNullOrWhiteSpace(provider.ModuleId) &&
        !string.IsNullOrWhiteSpace(provider.KindId) &&
        provider.ConfigVersion > 0 && provider.Config.ValueKind != System.Text.Json.JsonValueKind.Undefined;
}
