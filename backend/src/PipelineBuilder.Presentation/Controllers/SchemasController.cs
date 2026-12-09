using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Files;
using PipelineBuilder.Presentation.Models;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.Schemas)]
public sealed class SchemasController : ApiController
{
    [HttpPost("discover")]
    [Authorize(Policy = AuthorizationPolicies.PipelineOperator)]
    public async Task<ActionResult<DiscoverSchemaResponse>> Discover(DiscoverSchemaRequest request,
        [FromServices] IUseCase<DiscoverSchemaInput, DiscoverSchemaOutput> discover, CancellationToken ct) =>
        Respond(await discover.Handle(new(request.Path, request.Delimiter, request.HasHeader, request.Format, request.Sheet,
            request.Api, request.Postgres, request.PipelineId, request.Environment, request.SqlServer, request.Sqlite, request.Oracle, request.Mongo), ct),
            output => new DiscoverSchemaResponse(output.Schema.Select(ColumnModel.MapFrom).ToArray(), output.SampleLimit, output.DataPaths));
}
