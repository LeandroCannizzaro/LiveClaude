using LiveClaude.Service;

namespace LiveClaude.Cli.Cli.Commands;

public static class HostCommands
{
    public static async Task<int> RunAsync(string[] rawArgs, CliArgs args, CancellationToken ct)
    {
        var sub = args.Positional(1)?.ToLowerInvariant();
        if (sub is null or "status")
            return await SupervisorCli.RunAsync(["status"]);

        var verb = sub switch
        {
            "install" => "install-autostart",
            "uninstall" or "remove" => "uninstall-autostart",
            "start" => "start-autostart",
            "stop" => "stop-autostart",
            _ => null
        };

        if (verb is null)
        {
            CliOutput.Error($"Unknown host subcommand '{sub}'. Use status|install|uninstall|start|stop.");
            return 64;
        }

        // Forward remaining flags (--scope, --user, --account, --password, --no-boot, --no-start-before-sign-in, etc.)
        var forwarded = new List<string> { verb };
        for (var i = 2; i < rawArgs.Length; i++)
        {
            if (rawArgs[i] is "--json" or "--in-process")
                continue;
            forwarded.Add(rawArgs[i]);
        }

        return await SupervisorCli.RunAsync(forwarded.ToArray());
    }
}
