using PipelineBuilder.Application;
using PipelineBuilder.Infrastructure;
using PipelineBuilder.Presentation;
using Serilog;
using TickerQ.DependencyInjection;
using TickerQ.Utilities.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PipelineBuilder.Infrastructure.Persistence;
using PipelineBuilder.Application.Interfaces;
using System.Text;

var createAdmin = args.Length > 0 && args[0] == "--create-admin";
var resetPassword = args.Length > 0 && args[0] == "--reset-password";
var builder = WebApplication.CreateBuilder(createAdmin || resetPassword ? args.Skip(1).ToArray() : args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration).WriteTo.Console());
builder.Services.AddPresentation(builder.Configuration, builder.Environment).AddApplication().AddInfrastructure(builder.Configuration, builder.Environment);
var app = builder.Build();
if (createAdmin)
{
    await using var scope = app.Services.CreateAsyncScope();
    var services = scope.ServiceProvider;
    var db = services.GetRequiredService<PipelineDbContext>();
    await db.Initialize(CancellationToken.None);
    Console.Write("Administrator email: ");
    var email = Console.ReadLine()?.Trim();
    if (string.IsNullOrWhiteSpace(email)) throw new InvalidOperationException("Administrator email is required.");
    Console.Write("Administrator password: ");
    var password = ReadPassword();
    Console.WriteLine();
    var result = await services.GetRequiredService<IAccountService>().CreateInitialAdmin(email, password, CancellationToken.None);
    if (result.IsError)
        throw new InvalidOperationException(string.Join(Environment.NewLine, result.Errors.Select(error => error.Description)));
    Console.WriteLine("Initial administrator created.");
    return;
}
if (resetPassword)
{
    await using var scope = app.Services.CreateAsyncScope();
    var services = scope.ServiceProvider;
    await services.GetRequiredService<PipelineDbContext>().Initialize(CancellationToken.None);
    Console.Write("Account email: ");
    var email = Console.ReadLine()?.Trim();
    if (string.IsNullOrWhiteSpace(email)) throw new InvalidOperationException("Account email is required.");
    var users = services.GetRequiredService<UserManager<PipelineUser>>();
    var user = await users.FindByEmailAsync(email);
    if (user is null) throw new InvalidOperationException("No account exists with that email.");
    Console.Write("New password: ");
    var password = ReadPassword();
    Console.WriteLine();
    var token = await users.GeneratePasswordResetTokenAsync(user);
    var result = await users.ResetPasswordAsync(user, token, password);
    if (!result.Succeeded)
        throw new InvalidOperationException(string.Join(Environment.NewLine, result.Errors.Select(error => error.Description)));
    Console.WriteLine("Password reset. Sign in with the new password.");
    return;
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
app.UseCors("Designer");
app.UseAuthentication();
if (!app.Services.GetRequiredService<PipelineBuilder.Presentation.DependencyInjection.AuthenticationMode>().UsesJwt)
{
    app.Use(async (context, next) =>
    {
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) ||
            HttpMethods.IsOptions(context.Request.Method) || HttpMethods.IsTrace(context.Request.Method) ||
            context.Request.Headers.Authorization.ToString().StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            await next();
            return;
        }
        try
        {
            await context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>()
                .ValidateRequestAsync(context);
            await next();
        }
        catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { title = "A valid CSRF token is required." });
        }
    });
}
app.UseAuthorization();
app.UseMiddleware<PipelineBuilder.Presentation.Middleware.AuditLogMiddleware>();
app.MapControllers();
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });
app.UseTickerQ(TickerQStartMode.Manual);
await app.RunAsync();

static string ReadPassword()
{
    var password = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace && password.Length > 0) password.Length--;
        else if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
    }
    return password.ToString();
}

public partial class Program
{
    private Program() { }
}
