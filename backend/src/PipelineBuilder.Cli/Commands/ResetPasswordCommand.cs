using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;

namespace PipelineBuilder.Cli.Commands;

internal static class ResetPasswordCommand
{
    public static Command Create(IServiceScopeFactory scopes)
    {
        var command = new Command("reset-password", "Reset an account password directly.");
        command.SetAction((_, ct) => ExecuteAsync(scopes, ct));
        return command;
    }

    public static async Task<int> ExecuteAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        Console.Write("Account email: ");
        var email = Console.ReadLine()?.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            await Console.Error.WriteLineAsync("Account email is required.");
            return 2;
        }

        var password = ConsolePasswordPrompt.Read("New password: ");
        await using var scope = scopes.CreateAsyncScope();
        var reset = scope.ServiceProvider.GetRequiredService<IUseCase<ResetAccountPasswordInput, ResetAccountPasswordOutput>>();
        var result = await reset.Handle(new(email, password), ct);
        if (result.IsError)
        {
            await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, result.Errors.Select(error => error.Description)));
            return 1;
        }
        await Console.Out.WriteLineAsync("Password reset. Sign in with the new password.");
        return 0;
    }
}
