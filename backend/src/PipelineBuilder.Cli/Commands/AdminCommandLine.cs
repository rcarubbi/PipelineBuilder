using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;

namespace PipelineBuilder.Cli.Commands;

public sealed class AdminCommandLine
{
    public RootCommand Root { get; }

    public AdminCommandLine(IServiceScopeFactory scopes)
    {
        Root = new("Pipeline Builder administrative commands.")
        {
            CreateAdminCommand.Create(scopes),
            ResetPasswordCommand.Create(scopes)
        };
    }
}
