using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NetArchTest.Rules;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Domain.Pipelines;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Presentation.Controllers;
using PipelineBuilder.Presentation;
using PipelineBuilder.Presentation.Middleware;
using PipelineBuilder.Presentation.Commands;
using Shouldly;

namespace PipelineBuilder.Architecture.Tests;

[TestClass]
public sealed class ArchitectureTests
{
    [TestMethod]
    public void Dependencies_When_InspectingLayers_Then_PointInward()
    {
        Types.InAssembly(typeof(PipelineDefinition).Assembly).ShouldNot().HaveDependencyOnAny("PipelineBuilder.Application", "PipelineBuilder.Infrastructure", "PipelineBuilder.Presentation").GetResult().IsSuccessful.ShouldBeTrue();
        Types.InAssembly(typeof(IInput).Assembly).ShouldNot().HaveDependencyOnAny("PipelineBuilder.Infrastructure", "PipelineBuilder.Presentation").GetResult().IsSuccessful.ShouldBeTrue();
        Types.InAssembly(typeof(PipelineDbContext).Assembly).ShouldNot().HaveDependencyOn("PipelineBuilder.Presentation").GetResult().IsSuccessful.ShouldBeTrue();
        Types.InAssembly(typeof(PipelinesController).Assembly).That().ResideInNamespace("PipelineBuilder.Presentation.Controllers")
            .ShouldNot().HaveDependencyOnAny("PipelineBuilder.Domain", "PipelineBuilder.Infrastructure").GetResult().IsSuccessful.ShouldBeTrue();
    }

    [TestMethod]
    public void UseCases_When_InspectingHandlers_Then_HaveNamedContracts()
    {
        var handlers = typeof(IInput).Assembly.GetTypes().Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IUseCase<,>))).ToArray();

        handlers.ShouldNotBeEmpty();
        handlers.ShouldAllBe(t => t.Name.EndsWith("Command", StringComparison.Ordinal) || t.Name.EndsWith("Query", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Presentation_When_InspectingControllers_Then_UsesSharedBaseAndMethodUseCases()
    {
        var controllers = typeof(PipelinesController).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && type.Namespace == typeof(PipelinesController).Namespace &&
                typeof(ControllerBase).IsAssignableFrom(type) && type != typeof(ApiController)).ToArray();

        controllers.ShouldNotBeEmpty();
        controllers.ShouldAllBe(type => typeof(ApiController).IsAssignableFrom(type));
        controllers.SelectMany(type => type.GetConstructors()).SelectMany(constructor => constructor.GetParameters())
            .ShouldNotContain(parameter => parameter.ParameterType.IsGenericType &&
                parameter.ParameterType.GetGenericTypeDefinition() == typeof(IUseCase<,>));
    }

    [TestMethod]
    public void Application_When_InspectingPorts_Then_HasNoServiceInterfaces()
    {
        typeof(IInput).Assembly.GetTypes().Where(type => type.IsInterface)
            .ShouldNotContain(type => type.Name.EndsWith("Service", StringComparison.Ordinal));
    }

    [TestMethod]
    public void MaintenanceCommandLine_WhenParsingMaintenanceFlags_ThenLeavesHostArgumentsForWebApplication()
    {
        var commands = new MaintenanceCommandLine();
        var parsed = commands.Root.Parse(["--create-admin", "--environment", "Development"]);

        parsed.Errors.ShouldBeEmpty();
        parsed.GetValue(commands.CreateAdminOption).ShouldBeTrue();
        parsed.GetValue(commands.ResetPasswordOption).ShouldBeFalse();
        parsed.UnmatchedTokens.ShouldBe(["--environment", "Development"]);
    }

    [TestMethod]
    public async Task AuthorizationPolicies_WhenCheckingRoleMatrix_ThenGrantOnlyExpectedCapabilities()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPresentation(new ConfigurationBuilder().Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();

        async Task<bool> Allowed(string role, string policy)
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, "test-user"), new Claim(ClaimTypes.Role, role)], "test"));
            return (await authorization.AuthorizeAsync(principal, policy)).Succeeded;
        }

        (await Allowed(PipelineRoles.Viewer, "PipelineRead")).ShouldBeTrue();
        (await Allowed(PipelineRoles.Viewer, "PipelineOperator")).ShouldBeFalse();
        (await Allowed(PipelineRoles.Viewer, "PipelineAdmin")).ShouldBeFalse();
        (await Allowed(PipelineRoles.Operator, "PipelineRead")).ShouldBeTrue();
        (await Allowed(PipelineRoles.Operator, "PipelineOperator")).ShouldBeTrue();
        (await Allowed(PipelineRoles.Operator, "PipelineAdmin")).ShouldBeFalse();
        (await Allowed(PipelineRoles.Admin, "PipelineRead")).ShouldBeTrue();
        (await Allowed(PipelineRoles.Admin, "PipelineOperator")).ShouldBeTrue();
        (await Allowed(PipelineRoles.Admin, "PipelineAdmin")).ShouldBeTrue();
    }

    [TestMethod]
    public void ApiActions_WhenCheckingAuthorizationMetadata_ThenUseLeastPrivilegePolicies()
    {
        static string? Policy(Type controller, string action)
        {
            var method = controller.GetMethod(action)!;
            return method.GetCustomAttributes(typeof(AuthorizeAttribute), true)
                .Cast<AuthorizeAttribute>().FirstOrDefault()?.Policy ??
                controller.GetCustomAttributes(typeof(AuthorizeAttribute), true)
                    .Cast<AuthorizeAttribute>().FirstOrDefault()?.Policy;
        }

        Policy(typeof(PipelinesController), nameof(PipelinesController.List)).ShouldBe("PipelineRead");
        Policy(typeof(PipelinesController), nameof(PipelinesController.Save)).ShouldBe("PipelineOperator");
        Policy(typeof(PipelinesController), nameof(PipelinesController.Delete)).ShouldBe("PipelineAdmin");
        Policy(typeof(RunsController), nameof(RunsController.Get)).ShouldBe("PipelineRead");
        Policy(typeof(RunsController), nameof(RunsController.Start)).ShouldBe("PipelineOperator");
        Policy(typeof(RunsController), nameof(RunsController.Retry)).ShouldBe("PipelineOperator");
        Policy(typeof(SchedulesController), nameof(SchedulesController.List)).ShouldBe("PipelineRead");
        Policy(typeof(SchedulesController), nameof(SchedulesController.Save)).ShouldBe("PipelineAdmin");
        Policy(typeof(AccountsController), nameof(AccountsController.List)).ShouldBe("PipelineAdmin");

        typeof(AuthenticationController).GetMethod(nameof(AuthenticationController.ChangePassword))!
            .GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
            .Any(attribute => attribute.Policy is null).ShouldBeTrue();
    }

    [TestMethod]
    public void Cookies_WhenDevelopmentUsesHttp_ThenNamesAreBrowserAcceptedAndSecurePolicyFollowsRequest()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPresentation(new ConfigurationBuilder().Build(), new TestEnvironment("Development"));
        using var provider = services.BuildServiceProvider();

        var antiforgery = provider.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;
        var session = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);

        antiforgery.Cookie.Name.ShouldBe("PipelineBuilder-CSRF-Dev");
        antiforgery.Cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.SameAsRequest);
        session.Cookie.Name.ShouldBe("PipelineBuilder-Dev");
        session.Cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.SameAsRequest);
    }

    [TestMethod]
    public void Cookies_WhenProduction_ThenUseHostPrefixAndAlwaysSecure()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPresentation(new ConfigurationBuilder().Build(), new TestEnvironment());
        using var provider = services.BuildServiceProvider();

        var antiforgery = provider.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;
        var session = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);

        antiforgery.Cookie.Name.ShouldBe("__Host-PipelineBuilder-CSRF");
        antiforgery.Cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.Always);
        session.Cookie.Name.ShouldBe("__Host-PipelineBuilder");
        session.Cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.Always);
    }

    [TestMethod]
    public async Task CsrfValidation_WhenTickerQNegotiatesInDevelopment_ThenAllowsOnlyTheNegotiationPost()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddAntiforgery();
        using var provider = services.BuildServiceProvider();
        var builder = new ApplicationBuilder(provider);
        builder.UseCsrfValidation(new TestEnvironment("Development"));
        builder.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });
        var pipeline = builder.Build();

        var negotiate = new DefaultHttpContext { RequestServices = provider };
        negotiate.Request.Method = "POST";
        negotiate.Request.Path = "/tickerq-dashboard/ticker-notification-hub/negotiate";
        await pipeline(negotiate);

        var apiPost = new DefaultHttpContext { RequestServices = provider };
        apiPost.Request.Method = "POST";
        apiPost.Request.Path = "/api/v1/runs";
        await pipeline(apiPost);

        negotiate.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
        apiPost.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
    }

    [TestMethod]
    public void ApiModelBinding_WhenPayloadIsMalformed_ThenReturnsValidationProblemDetails()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPresentation(new ConfigurationBuilder().Build(), new TestEnvironment());
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>>()
            .Value.InvalidModelStateResponseFactory;
        var modelState = new ModelStateDictionary();
        modelState.AddModelError("$.document.definition.steps[0]", "The JSON value could not be converted.");
        var actionContext = new ActionContext(new DefaultHttpContext(), new(), new ControllerActionDescriptor(), modelState);

        var result = factory(actionContext).ShouldBeOfType<BadRequestObjectResult>();

        var problem = result.Value.ShouldBeOfType<ValidationProblemDetails>();
        problem.Status.ShouldBe(StatusCodes.Status400BadRequest);
        problem.Title.ShouldBe("The request payload is invalid.");
        problem.Errors["$.document.definition.steps[0]"].ShouldContain("The JSON value could not be converted.");
    }

    private sealed class TestEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public TestEnvironment(string environmentName = "Production") => EnvironmentName = environmentName;
        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "PipelineBuilder";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
