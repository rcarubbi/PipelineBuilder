using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Presentation.Models;

namespace PipelineBuilder.Presentation.Controllers;

[Route("api/v{version:apiVersion}/runs")]
public sealed class RunsController(IUseCase<StartRunInput, StartRunOutput> start, IUseCase<GetRunInput, GetRunOutput> get,
    IUseCase<CancelRunInput, CancelRunOutput> cancel, IUseCase<GetRunHistoryInput, GetRunHistoryOutput> history,
    IUseCase<RetryRunInput, RetryRunOutput> retry, IUseCase<StopRunInput, StopRunOutput> stop,
    IUseCase<GetPipelineWorkerSettingsInput, PipelineWorkerSettingsOutput> getWorkerSettings,
    IUseCase<UpdatePipelineWorkerSettingsInput, PipelineWorkerSettingsOutput> updateWorkerSettings) : ApiController
{
    [HttpGet]
    [Authorize(Policy = "PipelineRead")]
    public async Task<ActionResult<RunHistoryResponse>> History(CancellationToken ct, [FromQuery] int page = 1, [FromQuery] Guid? pipelineId = null,
        [FromQuery] int pageSize = GetRunHistoryQuery.DefaultPageSize) =>
        Respond(await history.Handle(new(page, pipelineId, pageSize), ct), output => new RunHistoryResponse(output.Runs.Select(RunResponse.MapFrom).ToArray(),
            output.Page, output.HasMore, output.TotalCount, output.PipelineName));

    [HttpPost]
    [Authorize(Policy = "PipelineOperator")]
    public async Task<ActionResult<RunResponse>> Start(StartRunRequest request, CancellationToken ct)
    {
        var triggeredBy = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        var result = await start.Handle(new(request.PipelineId, request.Revision, request.Environment, triggeredBy), ct);
        if (result.IsError) return Respond(result, output => RunResponse.MapFrom(output.Run));
        return Accepted($"/api/v1/runs/{result.Value.Run.Id}", RunResponse.MapFrom(result.Value.Run));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "PipelineRead")]
    public async Task<ActionResult<RunResponse>> Get(Guid id, CancellationToken ct) =>
        Respond(await get.Handle(new(id), ct), RunResponse.MapFrom);

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = "PipelineOperator")]
    public async Task<ActionResult<object>> Cancel(Guid id, CancellationToken ct) =>
        Respond(await cancel.Handle(new(id), ct), output => (object)new { output.CancellationRequested });

    [HttpPost("{id:guid}/stop")]
    [Authorize(Policy = "PipelineOperator")]
    public async Task<ActionResult<object>> Stop(Guid id, CancellationToken ct) =>
        Respond(await stop.Handle(new(id), ct), output => (object)new { output.StopRequested });

    [HttpGet("settings")]
    [Authorize(Policy = "PipelineAdmin")]
    public async Task<ActionResult<PipelineWorkerSettingsOutput>> Settings(CancellationToken ct) =>
        Respond(await getWorkerSettings.Handle(new(), ct), output => output);

    [HttpPut("settings")]
    [Authorize(Policy = "PipelineAdmin")]
    public async Task<ActionResult<PipelineWorkerSettingsOutput>> UpdateSettings(UpdatePipelineWorkerSettingsInput request, CancellationToken ct) =>
        Respond(await updateWorkerSettings.Handle(request, ct), output => output);

    [HttpPost("{id:guid}/retry")]
    [Authorize(Policy = "PipelineOperator")]
    public async Task<ActionResult<RunResponse>> Retry(Guid id, CancellationToken ct)
    {
        var triggeredBy = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        var result = await retry.Handle(new(id, triggeredBy), ct);
        if (result.IsError) return Respond(result, output => RunResponse.MapFrom(output.Run));
        return Accepted($"/api/v1/runs/{result.Value.Run.Id}", RunResponse.MapFrom(result.Value.Run));
    }
}
