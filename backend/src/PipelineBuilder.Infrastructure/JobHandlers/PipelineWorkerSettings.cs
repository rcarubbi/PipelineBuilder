using PipelineBuilder.Application.UseCases.Runs;

namespace PipelineBuilder.Infrastructure.JobHandlers;

public sealed class PipelineWorkerSettings : IPipelineWorkerSettings
{
    private readonly Lock _gate = new();
    private int _regularCapacity = 2;
    private int _longRunningCapacity = 3;

    public (int RegularCapacity, int LongRunningCapacity) Current
    {
        get { lock (_gate) return (_regularCapacity, _longRunningCapacity); }
    }

    public void Update(int regularCapacity, int longRunningCapacity)
    {
        if (regularCapacity is < 1 or > 64 || longRunningCapacity is < 1 or > 64)
            throw new ArgumentOutOfRangeException(nameof(regularCapacity), "Runner capacities must be between 1 and 64.");
        lock (_gate)
        {
            _regularCapacity = regularCapacity;
            _longRunningCapacity = longRunningCapacity;
        }
    }
}
