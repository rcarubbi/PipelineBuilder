using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelineBuilder.Application;
using PipelineBuilder.Cli.Commands;
using PipelineBuilder.Infrastructure;

// Same environment variable as the API host, so both read one deployment configuration.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    EnvironmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
});
// Infrastructure registers MVC services for the API host; skip build-time validation they would fail here.
builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = false }));
builder.Services.AddApplication().AddInfrastructure(builder.Configuration, builder.Environment);
using var host = builder.Build();

return await new AdminCommandLine(host.Services.GetRequiredService<IServiceScopeFactory>()).Root.Parse(args).InvokeAsync();
