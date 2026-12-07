using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.Validation;

public static class PipelineTriggerValidation
{
    private static readonly IReadOnlyDictionary<Type,
        Func<PipelineTriggerRecord, DocumentRecord, HashSet<string>, Error?>> Normalizers =
        new Dictionary<Type, Func<PipelineTriggerRecord, DocumentRecord, HashSet<string>, Error?>>
        {
            [typeof(ScheduleTriggerRecord)] = PipelineTriggerRules.ValidateSchedule,
            [typeof(FileTriggerRecord)] = PipelineTriggerRules.ValidateFile,
            [typeof(PipelineCompletionTriggerRecord)] = PipelineTriggerRules.ValidateCompletion,
            [typeof(RabbitMqStartTriggerRecord)] = PipelineTriggerRules.ValidateMessageStart,
            [typeof(RabbitMqStopTriggerRecord)] = PipelineTriggerRules.ValidateMessageStop
        };

    private static readonly IReadOnlyDictionary<Type,
        Func<PipelineTriggerRecord, Guid, IScheduleQueries, IDesignerQueries, CancellationToken, Task<Error?>>> ReferenceValidators =
        new Dictionary<Type, Func<PipelineTriggerRecord, Guid, IScheduleQueries, IDesignerQueries, CancellationToken, Task<Error?>>>
        {
            [typeof(ScheduleTriggerRecord)] = PipelineTriggerRules.ValidateScheduleReference,
            [typeof(PipelineCompletionTriggerRecord)] = PipelineTriggerRules.ValidateCompletionReference
        };

    public static ErrorOr<PipelineTriggerRecord[]> Normalize(DocumentRecord document)
    {
        var triggers = document.Triggers ?? [];
        if (triggers.Any(trigger => string.IsNullOrWhiteSpace(trigger.Id)) ||
            triggers.Select(trigger => trigger.Id).Distinct(StringComparer.Ordinal).Count() != triggers.Length)
            return Error.Validation(TriggerErrorCodes.Id, "Trigger block IDs must be nonempty and unique.");

        var fileWatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var trigger in triggers)
        {
            if (!Normalizers.TryGetValue(trigger.GetType(), out var normalize))
                return Error.Validation(trigger.Id, "Trigger configuration is incomplete or unsupported.");
            if (normalize(trigger, document, fileWatches) is { } error) return error;
        }
        return triggers;
    }

    public static async Task<ErrorOr<bool>> ValidateReferences(Guid pipelineId, DocumentRecord document,
        IScheduleQueries schedules, IDesignerQueries queries, CancellationToken ct)
    {
        foreach (var trigger in document.Triggers ?? [])
        {
            if (!ReferenceValidators.TryGetValue(trigger.GetType(), out var validate)) continue;
            if (await validate(trigger, pipelineId, schedules, queries, ct) is { } error) return error;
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
            return Error.Validation(TriggerErrorCodes.Cycle, "Pipeline completion triggers cannot form a dependency cycle.");
        return true;
    }


}
