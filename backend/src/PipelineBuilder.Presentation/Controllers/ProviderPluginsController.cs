using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Presentation.Controllers;

[Route(ApiRoutes.ProviderPlugins)]
public sealed class ProviderPluginsController(IProviderPluginFrontendCatalog plugins) : ApiController
{
    [HttpGet("frontend")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public ActionResult<ProviderPluginFrontendKindRecord[]> ListFrontendKinds() => Ok(plugins.ListKinds());

    [HttpGet("{moduleId}/frontend/{**path}")]
    [Authorize(Policy = AuthorizationPolicies.PipelineRead)]
    public ActionResult GetFrontendFile(string moduleId, string path)
    {
        var file = plugins.GetFile(moduleId, path);
        if (file is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, file.ContentType);
    }
}
