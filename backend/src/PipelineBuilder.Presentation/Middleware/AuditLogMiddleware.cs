using System.Security.Claims;
using Microsoft.AspNetCore.Routing;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Audit;

namespace PipelineBuilder.Presentation.Middleware;

public sealed class AuditLogMiddleware(RequestDelegate next, ILogger<AuditLogMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, IUseCase<RecordAuditEventInput, RecordAuditEventOutput> recordAudit)
    {
        try
        {
            await next(context);
        }
        finally
        {
            if (ShouldAudit(context))
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? "";
                var target = string.Join(", ", context.Request.RouteValues
                    .Where(pair => pair.Key is "id" or "pipelineId" or "scheduleId" or "runId" or "alias" or "environment" or "name")
                    .Select(pair => $"{pair.Key}={pair.Value}"));
                var actorId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.User.FindFirstValue("sub")
                    ?? "unknown";
                var actor = context.User.FindFirstValue(ClaimTypes.Email)
                    ?? context.User.Identity?.Name
                    ?? actorId;

                try
                {
                    var result = await recordAudit.Handle(new(new AuditEventInput(DateTimeOffset.UtcNow, actorId, actor,
                            $"{context.Request.Method} {route}", target,
                            $"{context.Request.PathBase}{context.Request.Path}{context.Request.QueryString}",
                            context.Response.StatusCode)), CancellationToken.None);
                    if (result.IsError) logger.LogError("Could not persist audit event for {Method} {Route}: {Errors}.",
                        context.Request.Method, route, string.Join("; ", result.Errors.Select(error => error.Description)));
                }
                catch (Exception exception)
                {
                    // Keep the completed action response intact; surface audit-storage failures to operations.
                    logger.LogError(exception, "Could not persist audit event for {Method} {Route}.", context.Request.Method, route);
                }
            }
        }
    }

    private static bool ShouldAudit(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            context.Response.StatusCode is < 200 or >= 300 ||
            context.GetEndpoint() is not RouteEndpoint endpoint)
            return false;

        var method = context.Request.Method;
        if (method is not ("POST" or "PUT" or "PATCH" or "DELETE")) return false;

        var route = endpoint.RoutePattern.RawText ?? "";
        return !route.EndsWith("/pipelines/validate", StringComparison.OrdinalIgnoreCase)
            && !route.EndsWith("/pipelines/validate-environment", StringComparison.OrdinalIgnoreCase)
            && !route.EndsWith("/schemas/discover", StringComparison.OrdinalIgnoreCase)
            && !route.EndsWith("/schedules/preview", StringComparison.OrdinalIgnoreCase);
    }
}
