using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Schedules;
using PipelineBuilder.Presentation.Models;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Schedules)]
public sealed class SchedulesController : ApiController
{
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<ScheduleListResponse>> List(
        [FromServices] IUseCase<ListSchedulesInput, ListSchedulesOutput> list, CancellationToken ct) =>
        Respond(await list.Handle(new(), ct), output => new ScheduleListResponse(output.Schedules.Select(ScheduleResponse.MapFrom).ToArray()));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
    public async Task<ActionResult<ScheduleResponse>> Save(Guid id, SaveScheduleRequest request,
        [FromServices] IUseCase<SaveScheduleInput, SaveScheduleOutput> save, CancellationToken ct) =>
        Respond(await save.Handle(new(id, request.ExpectedRevision, request.Alias, request.CronExpression, request.IsEnabled), ct),
            output => ScheduleResponse.MapFrom(output.Schedule, []));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
    public async Task<ActionResult<DeleteScheduleResponse>> Delete(Guid id, [FromQuery] int revision,
        [FromServices] IUseCase<DeleteScheduleInput, DeleteScheduleOutput> delete, CancellationToken ct) =>
        Respond(await delete.Handle(new(id, revision), ct), output => new DeleteScheduleResponse(output.Deleted));

    [HttpPost("preview")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<PreviewScheduleResponse>> Preview(PreviewScheduleRequest request,
        [FromServices] IUseCase<PreviewScheduleInput, PreviewScheduleOutput> preview, CancellationToken ct) =>
        Respond(await preview.Handle(new(request.CronExpression), ct), output => new PreviewScheduleResponse(output.NextRuns));
}
