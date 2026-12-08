using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Pipelines;
using PipelineBuilder.Presentation.Models;

namespace PipelineBuilder.Presentation.Controllers;

[Route($"{ApiRoutes.Pipelines}/{{pipelineId:guid}}/environments/{{environment}}/secrets")]
[Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
public sealed class PipelineSecretsController : ApiController
{
    [HttpGet]
    public async Task<ActionResult<PipelineSecretListResponse>> List(Guid pipelineId, string environment,
        [FromServices] IUseCase<ListPipelineSecretsInput, ListPipelineSecretsOutput> list, CancellationToken ct) =>
        Respond(await list.Handle(new(pipelineId, environment), ct),
            output => new PipelineSecretListResponse(output.Secrets.Select(PipelineSecretResponse.MapFrom).ToArray()));

    [HttpPut("{name}")]
    public async Task<ActionResult<SetPipelineSecretResponse>> Set(Guid pipelineId, string environment, string name,
        SetPipelineSecretRequest request,
        [FromServices] IUseCase<SetPipelineSecretInput, SetPipelineSecretOutput> set, CancellationToken ct) =>
        Respond(await set.Handle(new(pipelineId, environment, name, request.Value), ct), output => new SetPipelineSecretResponse(output.Saved));

    [HttpDelete("{name}")]
    public async Task<ActionResult<DeletePipelineSecretResponse>> Delete(Guid pipelineId, string environment, string name,
        [FromServices] IUseCase<DeletePipelineSecretInput, DeletePipelineSecretOutput> delete, CancellationToken ct) =>
        Respond(await delete.Handle(new(pipelineId, environment, name), ct), output => new DeletePipelineSecretResponse(output.Deleted));
}
