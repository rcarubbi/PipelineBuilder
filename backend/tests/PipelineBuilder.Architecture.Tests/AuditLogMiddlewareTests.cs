using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Presentation.Middleware;
using Shouldly;

namespace PipelineBuilder.Architecture.Tests;

[TestClass]
public sealed class AuditLogMiddlewareTests
{
    [TestMethod]
    public async Task Invoke_WhenAuthenticatedDeleteSucceeds_ThenRecordsActorActionAndTarget()
    {
        var audit = new RecordingAuditLogService();
        var context = CreateContext(audit, "DELETE", "/api/v{version}/users/{id}", authenticated: true);
        context.Request.RouteValues["id"] = "user-123";
        context.Request.Path = "/api/v1/users/user-123";
        context.Request.QueryString = new QueryString("?source=admin");
        var middleware = new AuditLogMiddleware(_ =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        }, NullLogger<AuditLogMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        var record = audit.LastEntry;
        record.ShouldNotBeNull();
        record.ActorId.ShouldBe("actor-1");
        record.Actor.ShouldBe("admin@example.test");
        record.Action.ShouldBe("DELETE /api/v{version}/users/{id}");
        record.Target.ShouldBe("id=user-123");
        record.RequestUrl.ShouldBe("/api/v1/users/user-123?source=admin");
        record.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [TestMethod]
    public async Task Invoke_WhenRequestIsReadOnlyOrPreview_ThenDoesNotRecord()
    {
        var audit = new RecordingAuditLogService();
        foreach (var (method, route) in new[]
        {
            ("GET", "/api/v{version}/users"),
            ("POST", "/api/v{version}/schedules/preview"),
            ("POST", "/api/v{version}/pipelines/validate")
        })
        {
            var context = CreateContext(audit, method, route, authenticated: true);
            context.Response.StatusCode = StatusCodes.Status200OK;
            await new AuditLogMiddleware(_ => Task.CompletedTask, NullLogger<AuditLogMiddleware>.Instance).InvokeAsync(context);
        }

        audit.RecordCount.ShouldBe(0);
    }

    [TestMethod]
    public async Task Invoke_WhenMutationFailsOrIsAnonymous_ThenDoesNotRecord()
    {
        var audit = new RecordingAuditLogService();
        foreach (var (authenticated, status) in new[] { (true, 400), (false, 200) })
        {
            var context = CreateContext(audit, "POST", "/api/v{version}/pipelines/import", authenticated);
            context.Response.StatusCode = status;
            await new AuditLogMiddleware(_ => Task.CompletedTask, NullLogger<AuditLogMiddleware>.Instance).InvokeAsync(context);
        }

        audit.RecordCount.ShouldBe(0);
    }

    private static DefaultHttpContext CreateContext(RecordingAuditLogService audit, string method, string route, bool authenticated)
    {
        var services = new ServiceCollection().AddSingleton<IAuditLogService>(audit).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = method;
        context.User = authenticated
            ? new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, "actor-1"),
                new Claim(ClaimTypes.Email, "admin@example.test")
            ], "test"))
            : new ClaimsPrincipal(new ClaimsIdentity());
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0,
            EndpointMetadataCollection.Empty, "test"));
        return context;
    }

    private sealed class RecordingAuditLogService : IAuditLogService
    {
        public AuditEventInput? LastEntry { get; private set; }
        public int RecordCount { get; private set; }
        public Task Record(AuditEventInput entry, CancellationToken ct) { LastEntry = entry; RecordCount++; return Task.CompletedTask; }
        public Task<AuditEventRecord[]> GetRecent(int count, CancellationToken ct) => Task.FromResult(Array.Empty<AuditEventRecord>());
    }
}
