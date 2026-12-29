using System.Runtime.InteropServices;
using System.Text;
using LiveClaude.Abstractions;
using LiveClaude.Cli.Cli;
using LiveClaude.Cli.Cli.Commands;
using LiveClaude.Cli.Tui;

namespace LiveClaude.Cli;

public static class Program
{
    public static async Task<int> Main(string[] rawArgs)
    {
        EnableWindowsVirtualTerminal();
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
            var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "2.3.5";
            Console.WriteLine($"LiveClaude.Cli v{version} ({PlatformLoader.Current.DisplayName})");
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
            if (!args.Json && command is not null and not "tui" and not "ui" and not "update" and not "help" and not "version")
            {
                if (UpdateCommands.GetCachedNoticeAndRefreshInBackground() is { } notice)
                    CliOutput.Warn(notice);
            }

            return command switch
            {
                null or "tui" or "ui" => await TuiApp.RunAsync(args.InProcess, cts.Token),
                "help" => PrintHelp(),
                "update" => await UpdateCommands.RunAsync(args, cts.Token),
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
        CliOutput.Error($"Unknown command '{command}'. Run 'LiveClaude.Cli --help' for usage.");
        return 64;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("""
            LiveClaude CLI & Interactive TUI

            Usage:
              LiveClaude.Cli [tui] [--in-process]              Launch interactive character-based TUI
              LiveClaude.Cli <command> [subcommand] [options]  Run a CLI command

            Global options:
              --json         Output JSON instead of tables
              --in-process   Run an in-process supervisor if no background service is running
              --yes, -y      Skip confirmation prompts
              --help, -h     Show this help

            Commands:
              ps | status                       List supervised instances and supervisor status
              start | stop | restart <target>   Control an instance (<id|name|all>)

              session list                      List configured sessions
              session show <id|name>            Show session configuration as JSON
              session add --dir <path> [...]    Create a new session
              session edit <id|name> [...]      Update an existing session
              session remove <id|name>          Delete a session
              session preview <id|name>         Show the exact CLI command that will run
              session trust <dir|id|name>       Open interactive CLI in directory to accept trust
              session login <product>           Run product interactive login flow

              terminal attach <id|name>         Attach to a running instance's PTY (Ctrl+] to detach)
              terminal open <dir>               Open local interactive CLI in directory

              logs <id|name|supervisor>         Show logs (--lines N, --follow)

              env list [--all]                  List Anthropic bridge environments
              env delete <id...> [--force]      Delete specific environments
              env clean-stale [--force]         Delete stale environments
              env clean-duplicates [--force]    Delete duplicate environments

              host status                       Show autostart host status (user & system)
              host install [--scope user|system] [--user <acct>] [--password <pw>]
              host uninstall [--scope user|system]
              host start | stop [--scope user|system]

              settings show                     Show general supervisor settings
              settings set <key> <value>        Update a setting
              product list                      List agent products and detected CLIs
              product set <id> [--source ...]   Configure product CLI source/path
              product install-cli <id>          Install/update managed CLI

              update [--check] [--yes]          Check for or install a LiveClaude update
            """);
        return 0;
    }

    private static void EnableWindowsVirtualTerminal()
    {
        if (!OperatingSystem.IsWindows())
            return;

        EnableVtOnHandle(-11); // STD_OUTPUT_HANDLE
        EnableVtOnHandle(-12); // STD_ERROR_HANDLE
    }

    private static void EnableVtOnHandle(int stdHandleId)
    {
        const uint enableVirtualTerminalProcessing = 0x0004;
        var handle = GetStdHandle(stdHandleId);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return;
        if (GetConsoleMode(handle, out var mode))
            SetConsoleMode(handle, mode | enableVirtualTerminalProcessing);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}
