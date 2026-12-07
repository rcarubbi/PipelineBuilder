using System.CommandLine;
using Microsoft.Extensions.Options;
using PipelineBuilder.Application;
using PipelineBuilder.Infrastructure;
using PipelineBuilder.Presentation;
using PipelineBuilder.Presentation.Commands;
using PipelineBuilder.Presentation.Middleware;
using Serilog;
using TickerQ.DependencyInjection;
using TickerQ.Utilities.Enums;

var commandLine = new MaintenanceCommandLine();
IServiceScopeFactory? scopes = null;
commandLine.Root.SetAction(async (parseResult, ct) =>
{
    var createAdmin = parseResult.GetValue(commandLine.CreateAdminOption);
    var resetPassword = parseResult.GetValue(commandLine.ResetPasswordOption);
    if (createAdmin && resetPassword)
    {
        await Console.Error.WriteLineAsync("Choose either --create-admin or --reset-password.");
        return 2;
    }
    if (createAdmin) return await CreateAdminCommand.ExecuteAsync(scopes!, ct);
    if (resetPassword) return await ResetPasswordCommand.ExecuteAsync(scopes!, ct);
    return 0;
});

var parsedArgs = commandLine.Root.Parse(args);
var isMaintenanceCommand = parsedArgs.GetValue(commandLine.CreateAdminOption) || parsedArgs.GetValue(commandLine.ResetPasswordOption);
var builder = CreateWebApplicationBuilder(isMaintenanceCommand ? parsedArgs.UnmatchedTokens.ToArray() : args);
var app = builder.Build();
if (isMaintenanceCommand)
{
    scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
    return await parsedArgs.InvokeAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseRouting();
app.UseRateLimiter();
app.UseCors(CorsPolicyNames.Designer);
app.UseAuthentication();
if (!app.Services.GetRequiredService<IOptions<AuthenticationOptions>>().Value.UsesJwt)
    app.UseCsrfValidation(app.Environment);
app.UseAuthorization();
app.UseMiddleware<AuditLogMiddleware>();
app.MapControllers();
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });
app.UseTickerQ(TickerQStartMode.Manual);
await app.RunAsync();
return 0;

static WebApplicationBuilder CreateWebApplicationBuilder(string[] args)
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration).WriteTo.Console());
    builder.Services.AddPresentation(builder.Configuration, builder.Environment)
        .AddApplication()
        .AddInfrastructure(builder.Configuration, builder.Environment);
    return builder;
}

public partial class Program
{
    private Program() { }
}
