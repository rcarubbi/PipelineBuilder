using ErrorOr;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Schedules;

public sealed record SyncScheduleTriggersInput : IInput;
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "S2094:Classes should not be empty",
    Justification = "The use-case contract requires a distinct success result with no payload.")]
public sealed record SyncScheduleTriggersOutput;
/// <summary>Rebuilds scheduler registrations from persisted schedules, for example after a process restart.</summary>
public sealed class SyncScheduleTriggersCommand(IScheduleQueries queries, IScheduleTriggers triggers) : IUseCase<SyncScheduleTriggersInput, SyncScheduleTriggersOutput>
{
    public async Task<ErrorOr<SyncScheduleTriggersOutput>> Handle(SyncScheduleTriggersInput input, CancellationToken ct)
    {
        var schedules = await queries.GetSchedules(ct);
        foreach (var schedule in schedules) await triggers.Apply(schedule, ct);
        return new SyncScheduleTriggersOutput();
    }
}
