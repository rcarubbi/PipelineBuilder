using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Application.UseCases.Accounts;

namespace PipelineBuilder.Cli.Commands;

internal static class CreateAdminCommand
{
    public static Command Create(IServiceScopeFactory scopes)
    {
        var command = new Command("create-admin", "Create the first administrator account.");
        command.SetAction((_, ct) => ExecuteAsync(scopes, ct));
        return command;
    }

    public static async Task<int> ExecuteAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        Console.Write("Administrator email: ");
        var email = Console.ReadLine()?.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            await Console.Error.WriteLineAsync("Administrator email is required.");
            return 2;
        }

        var password = ConsolePasswordPrompt.Read("Administrator password: ");
        await using var scope = scopes.CreateAsyncScope();
        var create = scope.ServiceProvider.GetRequiredService<IUseCase<CreateInitialAdminInput, CreateInitialAdminOutput>>();
        var result = await create.Handle(new(email, password), ct);
        if (result.IsError)
        {
            await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, result.Errors.Select(error => error.Description)));
            return 1;
        }
        await Console.Out.WriteLineAsync("Initial administrator created.");
        return 0;
    }
}
