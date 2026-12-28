using System.Text;
using LiveClaude.Abstractions;
using LiveClaude.Cli.Cli;
using LiveClaude.Cli.Cli.Commands;
using LiveClaude.TgCli.Tui;

namespace LiveClaude.TgCli;

public static class Program
{
    public static async Task<int> Main(string[] rawArgs)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        try
        {
            _ = PlatformLoader.Current;
        }
        catch (PlatformNotAvailableException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 69;
        }

        var args = CliArgs.Parse(rawArgs);
        var command = args.Positional(0)?.ToLowerInvariant();

        if (args.HasFlag("version") || args.HasFlag("v") || command == "version")
        {
            var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "2.3.7";
            Console.WriteLine($"LiveClaude.TgCli v{version} ({PlatformLoader.Current.DisplayName}, Terminal.Gui)");
            return 0;
        }

        if (args.Help && command is null)
        {
            PrintHelp();
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (command is null or "tui" or "ui")
                return;
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            return command switch
            {
                null or "tui" or "ui" => await TgTuiApp.RunAsync(args.InProcess, cts.Token),
                "help" => PrintHelp(),
                "ps" or "status" or "dashboard" or "list" => await InstanceCommands.ListAsync(args, cts.Token),
                "start" or "stop" or "restart" => await InstanceCommands.ControlAsync(command, args, cts.Token),
                "session" or "sessions" => await SessionCommands.RunAsync(args, cts.Token),
                "terminal" or "term" => await TerminalCommands.RunAsync(args, cts.Token),
                "logs" or "log" => await LogsCommands.RunAsync(args, cts.Token),
                "env" or "environments" => await EnvironmentsCommands.RunAsync(args, cts.Token),
                "host" or "service" => await HostCommands.RunAsync(rawArgs, args, cts.Token),
                "settings" or "config" => await SettingsCommands.RunSettingsAsync(args, cts.Token),
                "product" or "products" => await SettingsCommands.RunProductAsync(args, cts.Token),
                _ => UnknownCommand(command)
            };
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (Exception ex)
        {
            if (args.Json)
                CliOutput.WriteJson(new { error = ex.Message });
            else
                CliOutput.Error(ex.Message);
            return 1;
        }
    }

    private static int UnknownCommand(string command)
    {
        CliOutput.Error($"Unknown command '{command}'. Run 'LiveClaude.TgCli --help' for usage.");
        return 64;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("""
            LiveClaude Terminal.Gui CLI & Interactive TUI

            Usage:
              LiveClaude.TgCli [tui] [--in-process]              Launch Terminal.Gui interactive TUI
              LiveClaude.TgCli <command> [subcommand] [options]  Run a CLI command

            Global options:
              --json         Output JSON instead of tables
              --in-process   Run an in-process supervisor if no background service is running
              --yes, -y      Skip confirmation prompts
              --help, -h     Show this help
            """);
        return 0;
    }
}
