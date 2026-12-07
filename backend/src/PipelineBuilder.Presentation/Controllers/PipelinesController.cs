using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using PipelineBuilder.Presentation.Models;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Pipelines)]
public sealed class PipelinesController : ApiController
{
    [HttpPost("import")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<PipelineResponse>> Import(DocumentModel request,
        [FromServices] IUseCase<ImportPipelineInput, ImportPipelineOutput> import, CancellationToken ct)
    {
        var result = await import.Handle(new(request.MapTo()), ct);
        if (result.IsError) return Respond(result, output => PipelineResponse.MapFrom(output.Pipeline));
        return Created($"/api/v1/pipelines/{result.Value.Pipeline.Id}", PipelineResponse.MapFrom(result.Value.Pipeline));
    }

    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public async Task<ActionResult<PipelineListResponse>> List(
        [FromServices] IUseCase<ListPipelinesInput, ListPipelinesOutput> list, CancellationToken ct, [FromQuery] int page = 1) =>
        Respond(await list.Handle(new(page), ct), output => new PipelineListResponse(output.Pipelines.Select(PipelineSummaryResponse.MapFrom).ToArray(), output.Page, output.HasMore, output.TotalCount));

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineAdmin)]
    public async Task<ActionResult<DeletePipelineResponse>> Delete(Guid id, [FromQuery] int revision,
        [FromServices] IUseCase<DeletePipelineInput, DeletePipelineOutput> delete, CancellationToken ct) =>
        Respond(await delete.Handle(new(id, revision), ct), output => new DeletePipelineResponse(output.Deleted));

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<PipelineResponse>> Save(Guid id, SavePipelineRequest request,
        [FromServices] IUseCase<SavePipelineInput, SavePipelineOutput> save, CancellationToken ct) =>
        Respond(await save.Handle(new(id, request.ExpectedRevision, request.Document.MapTo()), ct), output => PipelineResponse.MapFrom(output.Pipeline));

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<PipelineResponse>> Get(Guid id,
        [FromServices] IUseCase<GetPipelineInput, GetPipelineOutput> get, CancellationToken ct) =>
        Respond(await get.Handle(new(id), ct), output => PipelineResponse.MapFrom(output.Pipeline));

    [HttpPost("validate")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<AnalysisResponse>> Validate(DefinitionModel request,
        [FromServices] IUseCase<ValidatePipelineInput, ValidatePipelineOutput> validate, CancellationToken ct) =>
        Respond(await validate.Handle(new(request.MapTo()), ct), output => AnalysisResponse.MapFrom(output.Analysis));

    [HttpPost("validate-environment")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<ValidateEnvironmentResponse>> ValidateEnvironment(ValidateEnvironmentRequest request,
        [FromServices] IUseCase<ValidateEnvironmentInput, ValidateEnvironmentOutput> validateEnvironment, CancellationToken ct) =>
        Respond(await validateEnvironment.Handle(new(request.Document.MapTo(), request.Environment), ct),
            output => new ValidateEnvironmentResponse(output.Valid));
}
