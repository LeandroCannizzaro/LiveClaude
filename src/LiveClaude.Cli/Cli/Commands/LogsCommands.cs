using LiveClaude.Core.Config;

namespace LiveClaude.Cli.Cli.Commands;

public static class LogsCommands
{
    public static async Task<int> RunAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(1);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli logs <id|name|supervisor> [--lines N] [--follow]");
            return 64;
        }

        var linesCount = args.IntOption("lines") ?? 100;
        var follow = args.HasFlag("follow") || args.HasFlag("f");

        if (string.Equals(target, "supervisor", StringComparison.OrdinalIgnoreCase))
        {
            var logPath = Path.Combine(ConfigStore.LogDirectory, "supervisor.log");
            return await TailFileAsync(logPath, linesCount, follow, args.Json, ct);
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var status = await conn.Api.GetStatusAsync(ct);
        var matches = InstanceCommands.ResolveTargets(status.Instances, target);
        if (matches.Count == 0)
        {
            CliOutput.Error($"No session matches '{target}'.");
            return 1;
        }

        var inst = matches[0];
        var lines = await conn.Api.GetLogTailAsync(inst.Id, linesCount, ct);

        if (args.Json)
        {
            CliOutput.WriteJson(new { inst.Id, inst.Name, Lines = lines });
            return 0;
        }

        foreach (var line in lines)
            Console.WriteLine(line);

        if (!follow)
            return 0;

        var seen = lines.Count;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(1000, ct);
            var next = await conn.Api.GetLogTailAsync(inst.Id, linesCount + 50, ct);
            for (var i = seen; i < next.Count; i++)
                Console.WriteLine(next[i]);
            seen = next.Count;
        }

        return 0;
    }

    private static async Task<int> TailFileAsync(string path, int linesCount, bool follow, bool json, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            CliOutput.Warn($"Log file not found: {path}");
            return 0;
        }

        var all = await File.ReadAllLinesAsync(path, ct);
        var tail = all.Skip(Math.Max(0, all.Length - linesCount)).ToList();

        if (json)
        {
            CliOutput.WriteJson(new { Path = path, Lines = tail });
            return 0;
        }

        foreach (var line in tail)
            Console.WriteLine(line);

        if (!follow)
            return 0;

        var seen = all.Length;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(1000, ct);
            var current = await File.ReadAllLinesAsync(path, ct);
            for (var i = seen; i < current.Length; i++)
                Console.WriteLine(current[i]);
            seen = current.Length;
        }

        return 0;
    }
}
