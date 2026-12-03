using Microsoft.AspNetCore.Antiforgery;

namespace PipelineBuilder.Presentation.Middleware;

public static class CsrfValidationMiddleware
{
    public static IApplicationBuilder UseCsrfValidation(this IApplicationBuilder app, IHostEnvironment environment)
    {
        app.Use(async (context, next) =>
        {
            // shortcut: TickerQ 2.5.3 uses this fixed negotiate route; update if its hub path changes.
            if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) ||
                HttpMethods.IsOptions(context.Request.Method) || HttpMethods.IsTrace(context.Request.Method) ||
                context.Request.Headers.Authorization.ToString().StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) ||
                (environment.IsDevelopment() && HttpMethods.IsPost(context.Request.Method) &&
                 context.Request.Path.Equals("/tickerq-dashboard/ticker-notification-hub/negotiate")))
            {
                await next();
                return;
            }
            try
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
                await next();
            }
            catch (AntiforgeryValidationException)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { title = "A valid CSRF token is required." });
            }
        });
        return app;
    }
}
