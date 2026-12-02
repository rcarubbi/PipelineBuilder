using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.OpenApi;
using Asp.Versioning;
using TickerQ.Dashboard.Controllers;
using PipelineBuilder.Presentation.Middleware;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using System.Threading.RateLimiting;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Presentation;

public static class DependencyInjection
{
    public static IServiceCollection AddPresentation(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddControllers().ConfigureApiBehaviorOptions(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var errors = context.ModelState
                    .Where(entry => entry.Value?.Errors.Count > 0)
                    .ToDictionary(
                        entry => entry.Key,
                        entry => entry.Value!.Errors.Select(error =>
                            string.IsNullOrWhiteSpace(error.ErrorMessage) ? "The value is invalid." : error.ErrorMessage).ToArray());
                return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(new Microsoft.AspNetCore.Mvc.ValidationProblemDetails(errors)
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "The request payload is invalid."
                });
            };
        }).AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
            options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip;
            options.JsonSerializerOptions.RespectRequiredConstructorParameters = true;
            options.JsonSerializerOptions.RespectNullableAnnotations = true;
            options.JsonSerializerOptions.AllowOutOfOrderMetadataProperties = true;
            options.JsonSerializerOptions.MaxDepth = 48;
        });
        services.AddApiVersioning(options =>
        {
            options.ReportApiVersions = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        }).AddMvc(options => options.Conventions.Controller<TickerQController>().IsApiVersionNeutral()).AddApiExplorer(options =>
        {
            options.GroupNameFormat = "'v'V";
            options.SubstituteApiVersionInUrl = true;
        });
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Pipeline Builder API",
                Version = "v1"
            });
            var jwtMode = string.Equals(configuration["Authentication:Mode"], "Jwt", StringComparison.OrdinalIgnoreCase);
            options.AddSecurityDefinition(jwtMode ? "Bearer" : "Basic", new OpenApiSecurityScheme
            {
                Name = null,
                Type = SecuritySchemeType.Http,
                Scheme = jwtMode ? "bearer" : "basic",
                Description = jwtMode
                    ? "Enter a bearer access token."
                    : "Enter your local account email as username and password."
            });
            var schemeId = jwtMode ? "Bearer" : "Basic";
            options.AddSecurityRequirement(document =>
                new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(schemeId, document)] = [] });
        });
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context => context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = environment.IsDevelopment()
                ? "PipelineBuilder-CSRF-Dev"
                : "__Host-PipelineBuilder-CSRF";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
        });
        var authMode = configuration["Authentication:Mode"];
        if (string.Equals(authMode, "Jwt", StringComparison.OrdinalIgnoreCase))
        {
            var authority = configuration["Authentication:Authority"];
            var audience = configuration["Authentication:Audience"];
            if (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience))
                throw new InvalidOperationException("Configure Authentication:Authority and Authentication:Audience when Authentication:Mode is Jwt.");
            if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Authentication:Authority must be an HTTPS issuer.");
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.Authority = authority;
                    options.Audience = audience;
                    options.RequireHttpsMetadata = true;
                    options.TokenValidationParameters.RoleClaimType = configuration["Authentication:RoleClaimType"] ?? "role";
                });
        }
        else if (authMode is null or "Local")
        {
            services.AddAuthentication(options =>
                {
                    options.DefaultScheme = "LocalOrSwaggerBasic";
                    options.DefaultChallengeScheme = "LocalOrSwaggerBasic";
                })
                .AddPolicyScheme("LocalOrSwaggerBasic", "Local cookie or Swagger Basic", options =>
                    options.ForwardDefaultSelector = context =>
                        context.Request.Headers.Authorization.ToString().StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
                            ? "SwaggerBasic"
                            : IdentityConstants.ApplicationScheme)
                .AddIdentityCookies();
            services.AddAuthentication()
                .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, SwaggerBasicAuthenticationHandler>("SwaggerBasic", _ => { });
            services.ConfigureApplicationCookie(options =>
            {
                options.Cookie.Name = environment.IsDevelopment()
                    ? "PipelineBuilder-Dev"
                    : "__Host-PipelineBuilder";
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = environment.IsDevelopment()
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.Path = "/";
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
        }
        else throw new InvalidOperationException("Authentication:Mode must be Local or Jwt.");

        services.AddAuthorizationBuilder()
            .AddPolicy("PipelineRead", policy => policy.RequireAuthenticatedUser()
                .RequireRole(PipelineRoles.Viewer, PipelineRoles.Operator, PipelineRoles.Admin))
            .AddPolicy("PipelineOperator", policy => policy.RequireAuthenticatedUser()
                .RequireRole(PipelineRoles.Operator, PipelineRoles.Admin))
            .AddPolicy("PipelineAdmin", policy => policy.RequireAuthenticatedUser().RequireRole(PipelineRoles.Admin));
        services.AddRateLimiter(options => options.AddPolicy("password-reset", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 3,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                })));
        services.AddSingleton(new AuthenticationMode(string.Equals(authMode, "Jwt", StringComparison.OrdinalIgnoreCase)));
        return services;
    }

    public sealed record AuthenticationMode(bool UsesJwt);
}
