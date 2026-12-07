using ErrorOr;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record GetPipelineWorkerSettingsInput : IInput;
public sealed record UpdatePipelineWorkerSettingsInput(int RegularCapacity, int LongRunningCapacity) : IInput;
public sealed record PipelineWorkerSettingsOutput(int RegularCapacity, int LongRunningCapacity);

public interface IPipelineWorkerSettings
{
    (int RegularCapacity, int LongRunningCapacity) Current { get; }
    void Update(int regularCapacity, int longRunningCapacity);
}

public sealed class GetPipelineWorkerSettingsQuery(IPipelineWorkerSettings settings, IWorkerSettingsPersistence persistence) : IUseCase<GetPipelineWorkerSettingsInput, PipelineWorkerSettingsOutput>
{
    public async Task<ErrorOr<PipelineWorkerSettingsOutput>> Handle(GetPipelineWorkerSettingsInput input, CancellationToken ct)
    {
        var current = settings.Current;
        var stored = await persistence.Load(ct);
        if (stored.RegularCapacity != current.RegularCapacity || stored.LongRunningCapacity != current.LongRunningCapacity)
            settings.Update(stored.RegularCapacity, stored.LongRunningCapacity);
        return new PipelineWorkerSettingsOutput(stored.RegularCapacity, stored.LongRunningCapacity);
    }
}

public sealed class UpdatePipelineWorkerSettingsCommand(IPipelineWorkerSettings settings, IWorkerSettingsPersistence persistence)
    : IUseCase<UpdatePipelineWorkerSettingsInput, PipelineWorkerSettingsOutput>
{
    public async Task<ErrorOr<PipelineWorkerSettingsOutput>> Handle(UpdatePipelineWorkerSettingsInput input, CancellationToken ct)
    {
        if (input.RegularCapacity is < 1 or > 64 || input.LongRunningCapacity is < 1 or > 64)
            return Error.Validation(ConfigurationErrorCodes.RunnerCapacity, "Runner capacities must be between 1 and 64.");
        await persistence.Save(input.RegularCapacity, input.LongRunningCapacity, ct);
        settings.Update(input.RegularCapacity, input.LongRunningCapacity);
        return new PipelineWorkerSettingsOutput(input.RegularCapacity, input.LongRunningCapacity);
    }
}

public interface IWorkerSettingsPersistence
{
    Task<PipelineWorkerSettingsOutput> Load(CancellationToken ct);
    Task Save(int regularCapacity, int longRunningCapacity, CancellationToken ct);
}
