using System.CommandLine;

namespace PipelineBuilder.Presentation.Commands;

public sealed class MaintenanceCommandLine
{
    public Option<bool> CreateAdminOption { get; } = CreateAdminCommand.CreateOption();
    public Option<bool> ResetPasswordOption { get; } = ResetPasswordCommand.CreateOption();
    public RootCommand Root { get; }

    public MaintenanceCommandLine()
    {
        Root = new("Pipeline Builder server and maintenance commands.")
        {
            CreateAdminOption,
            ResetPasswordOption
        };
        Root.TreatUnmatchedTokensAsErrors = false;
    }
}
