using ErrorOr;
using FluentValidation;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Application.UseCases.Runs;

public sealed record StartRunInput(Guid PipelineId, int Revision, string Environment, string? TriggeredBy = null) : ITransactionalInput;
public sealed record StartRunOutput(RunRecord Run);
public sealed class StartRunCommand(IDesignerQueries queries, RunAdmission admission) : IUseCase<StartRunInput, StartRunOutput>
{
    public async Task<ErrorOr<StartRunOutput>> Handle(StartRunInput input, CancellationToken ct)
    {
        var pipeline = await queries.GetPipeline(input.PipelineId, ct);
        if (pipeline is null) return Error.NotFound(PipelineErrorCodes.NotFound, "Pipeline not found.");
        if (pipeline.Revision != input.Revision) return Error.Conflict(PipelineErrorCodes.Revision, "The saved pipeline has changed. Reload before running.");
        var result = await admission.QueueManual(pipeline, input.Environment, input.TriggeredBy, ct);
        return result.IsError ? result.Errors : new StartRunOutput(result.Value);
    }
}
public sealed class StartRunValidator : AbstractValidator<StartRunInput>
{
    public StartRunValidator()
    {
        RuleFor(x => x.PipelineId).NotEmpty();
        RuleFor(x => x.Revision).GreaterThan(0);
        RuleFor(x => x.Environment).NotEmpty();
    }
}
