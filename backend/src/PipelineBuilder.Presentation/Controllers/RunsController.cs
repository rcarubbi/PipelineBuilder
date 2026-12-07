using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Runs;
using PipelineBuilder.Presentation.Models;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Runs)]
public sealed class RunsController : ApiController
{
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<RunHistoryResponse>> History(
        [FromServices] IUseCase<GetRunHistoryInput, GetRunHistoryOutput> history, CancellationToken ct,
        [FromQuery] int page = 1, [FromQuery] Guid? pipelineId = null,
        [FromQuery] int pageSize = GetRunHistoryQuery.DefaultPageSize) =>
        Respond(await history.Handle(new(page, pipelineId, pageSize), ct), output => new RunHistoryResponse(
            output.Runs.Select(RunResponse.MapFrom).ToArray(), output.Page, output.HasMore, output.TotalCount, output.PipelineName));

    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<RunResponse>> Start(StartRunRequest request,
        [FromServices] IUseCase<StartRunInput, StartRunOutput> start, CancellationToken ct)
    {
        var triggeredBy = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        var result = await start.Handle(new(request.PipelineId, request.Revision, request.Environment, triggeredBy), ct);
        if (result.IsError) return Respond(result, output => RunResponse.MapFrom(output.Run));
        return Accepted($"/api/v1/runs/{result.Value.Run.Id}", RunResponse.MapFrom(result.Value.Run));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<RunResponse>> Get(Guid id,
        [FromServices] IUseCase<GetRunInput, GetRunOutput> get, CancellationToken ct) =>
        Respond(await get.Handle(new(id), ct), RunResponse.MapFrom);

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<object>> Cancel(Guid id,
        [FromServices] IUseCase<CancelRunInput, CancelRunOutput> cancel, CancellationToken ct) =>
        Respond(await cancel.Handle(new(id), ct), output => (object)new { output.CancellationRequested });

    [HttpPost("{id:guid}/stop")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<object>> Stop(Guid id,
        [FromServices] IUseCase<StopRunInput, StopRunOutput> stop, CancellationToken ct) =>
        Respond(await stop.Handle(new(id), ct), output => (object)new { output.StopRequested });

    [HttpGet("settings")]
    [Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
    public async Task<ActionResult<PipelineWorkerSettingsOutput>> Settings(
        [FromServices] IUseCase<GetPipelineWorkerSettingsInput, PipelineWorkerSettingsOutput> getWorkerSettings,
        CancellationToken ct) => Respond(await getWorkerSettings.Handle(new(), ct), output => output);

    [HttpPut("settings")]
    [Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
    public async Task<ActionResult<PipelineWorkerSettingsOutput>> UpdateSettings(UpdatePipelineWorkerSettingsInput request,
        [FromServices] IUseCase<UpdatePipelineWorkerSettingsInput, PipelineWorkerSettingsOutput> updateWorkerSettings,
        CancellationToken ct) => Respond(await updateWorkerSettings.Handle(request, ct), output => output);

    [HttpPost("{id:guid}/retry")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<RunResponse>> Retry(Guid id,
        [FromServices] IUseCase<RetryRunInput, RetryRunOutput> retry, CancellationToken ct)
    {
        var triggeredBy = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        var result = await retry.Handle(new(id, triggeredBy), ct);
        if (result.IsError) return Respond(result, output => RunResponse.MapFrom(output.Run));
        return Accepted($"/api/v1/runs/{result.Value.Run.Id}", RunResponse.MapFrom(result.Value.Run));
    }
}
