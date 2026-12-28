using LiveClaude.Core.Ipc;
using LiveClaude.Core.Model;

namespace LiveClaude.Cli.Cli.Commands;

public static class InstanceCommands
{
    public static async Task<int> ListAsync(CliArgs args, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var status = await conn.Api.GetStatusAsync(ct);

        if (args.Json)
        {
            CliOutput.WriteJson(status);
            return 0;
        }

        Console.WriteLine($"Supervisor: {status.Host} ({status.Platform}, v{status.Version})");
        if (!string.IsNullOrWhiteSpace(status.ClaudePath))
            Console.WriteLine($"Claude CLI: {status.ClaudePath} ({status.ClaudeVersion ?? "unknown"})");
        Console.WriteLine();

        if (status.Instances.Count == 0)
        {
            CliOutput.Info("No sessions configured.");
            return 0;
        }

        var headers = new[] { "ID", "Name", "Product", "State", "PID", "Uptime", "Restarts", "Directory", "URL / Detail" };
        var rows = status.Instances.Select(i => new[]
        {
            ShortId(i.Id),
            i.Name,
            i.ProductDisplayName,
            CliOutput.FormatState(i.State),
            i.ProcessId?.ToString() ?? "—",
            CliOutput.FormatUptime(i.StartedUtc),
            i.RestartCount.ToString(),
            i.Directory,
            i.SessionUrl ?? i.LastError ?? i.AttentionReason ?? i.StatusDetail ?? ""
        }).ToList();

        CliOutput.WriteTable(headers, rows);
        return 0;
    }

    public static async Task<int> ControlAsync(string action, CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(1);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error($"Missing target: liveclaude-cli {action} <id|name|all>");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: args.InProcess, forceInProcess: args.InProcess, ct);
        var status = await conn.Api.GetStatusAsync(ct);

        var matches = ResolveTargets(status.Instances, target);
        if (matches.Count == 0)
        {
            CliOutput.Error($"No session matches '{target}'.");
            return 1;
        }

        foreach (var inst in matches)
        {
            switch (action)
            {
                case "start":
                    await conn.Api.StartInstanceAsync(inst.Id, ct);
                    break;
                case "stop":
                    await conn.Api.StopInstanceAsync(inst.Id, ct);
                    break;
                case "restart":
                    await conn.Api.RestartInstanceAsync(inst.Id, ct);
                    break;
            }
        }

        if (args.Json)
        {
            CliOutput.WriteJson(new { action, targets = matches.Select(m => new { m.Id, m.Name }) });
        }
        else
        {
            foreach (var inst in matches)
                CliOutput.Success($"{action}: {inst.Name} ({ShortId(inst.Id)})");
        }

        return 0;
    }

    public static IReadOnlyList<InstanceSnapshot> ResolveTargets(IReadOnlyList<InstanceSnapshot> instances, string target)
    {
        if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase))
            return instances;

        var exact = instances.FirstOrDefault(i =>
            string.Equals(i.Id, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(i.Name, target, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return new[] { exact };

        return instances.Where(i =>
            i.Id.StartsWith(target, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static string ShortId(string id) => id.Length > 8 ? id[..8] : id;
}
