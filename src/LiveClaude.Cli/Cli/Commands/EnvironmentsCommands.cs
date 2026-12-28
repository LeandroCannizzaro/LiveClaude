using LiveClaude.Core.Claude;
using LiveClaude.Core.Config;
using LiveClaude.Core.Logging;
using LiveClaude.Core.Model;

namespace LiveClaude.Cli.Cli.Commands;

public static class EnvironmentsCommands
{
    public static async Task<int> RunAsync(CliArgs args, CancellationToken ct)
    {
        var sub = args.Positional(1)?.ToLowerInvariant();
        return sub switch
        {
            "list" or "ls" or null => await ListAsync(args, ct),
            "delete" or "rm" => await DeleteAsync(args, ct),
            "clean-stale" => await CleanAsync(args, staleOnly: true, ct),
            "clean-duplicates" => await CleanAsync(args, staleOnly: false, ct),
            _ => Unknown(sub)
        };
    }

    private static int Unknown(string sub)
    {
        CliOutput.Error($"Unknown env subcommand '{sub}'.");
        return 64;
    }

    private static async Task<(IReadOnlyList<RemoteEnvironment> Envs, IReadOnlyList<InstanceSnapshot> Instances, IReadOnlyList<SessionConfig> Sessions)>
        LoadAsync(CliArgs args, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var status = await conn.Api.GetStatusAsync(ct);
        var config = await conn.Api.GetConfigAsync(ct);

        ConfigStore.EnsureDirectories();
        using var log = new RollingLogWriter(Path.Combine(ConfigStore.LogDirectory, "environments.log"), maxSizeMb: 4);
        using var client = new EnvironmentsClient(log: line => log.Write(line));
        var envs = await client.ListAsync(ct);

        return (envs, status.Instances, config.Sessions);
    }

    private static async Task<int> ListAsync(CliArgs args, CancellationToken ct)
    {
        var includeAll = args.HasFlag("all");
        var (envs, instances, sessions) = await LoadAsync(args, ct);

        var filtered = includeAll ? envs : envs.Where(e => e.IsBridge).ToList();
        var classified = filtered.Select(e => new
        {
            Env = e,
            Classification = EnvironmentClassifier.Describe(e, instances, sessions)
        }).ToList();

        if (args.Json)
        {
            CliOutput.WriteJson(classified.Select(x => new
            {
                x.Env.Id,
                x.Env.Name,
                x.Env.Directory,
                x.Env.MachineName,
                x.Env.Branch,
                x.Env.IsBridge,
                x.Env.CreatedUtc,
                Usage = x.Classification.Usage.ToString(),
                x.Classification.OwnerName,
                x.Classification.ProtectionNote
            }));
            return 0;
        }

        if (classified.Count == 0)
        {
            CliOutput.Info("No environments found.");
            return 0;
        }

        var headers = new[] { "ID", "Usage", "Name", "Directory", "Machine", "Created" };
        var rows = classified.Select(x => new[]
        {
            InstanceCommands.ShortId(x.Env.Id),
            x.Classification.Usage switch
            {
                EnvironmentUsage.InUse => $"live ({x.Classification.OwnerName ?? "protected"})",
                EnvironmentUsage.Stale => "stale",
                _ => x.Env.IsBridge ? "untracked" : "non-bridge"
            },
            x.Env.Name,
            x.Env.Directory ?? "—",
            x.Env.MachineName ?? "—",
            x.Env.CreatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—"
        }).ToList();

        CliOutput.WriteTable(headers, rows);
        return 0;
    }

    private static async Task<int> DeleteAsync(CliArgs args, CancellationToken ct)
    {
        var ids = args.Positionals.Skip(2).ToList();
        if (ids.Count == 0)
        {
            CliOutput.Error("Usage: LiveClaude.Cli env delete <id...> [--force] [--yes]");
            return 64;
        }

        var force = args.HasFlag("force");
        var (envs, instances, sessions) = await LoadAsync(args, ct);

        var targets = new List<RemoteEnvironment>();
        foreach (var id in ids)
        {
            var match = envs.FirstOrDefault(e =>
                string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) ||
                e.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                CliOutput.Warn($"Environment '{id}' not found.");
                continue;
            }

            var classification = EnvironmentClassifier.Describe(match, instances, sessions);
            if (classification.Usage == EnvironmentUsage.InUse)
            {
                CliOutput.Error($"Skipping live environment '{match.Id}': {classification.ProtectionNote}");
                continue;
            }
            targets.Add(match);
        }

        return await DeleteBatchAsync(targets, force, args.Yes, args.Json, ct);
    }

    private static async Task<int> CleanAsync(CliArgs args, bool staleOnly, CancellationToken ct)
    {
        var force = args.HasFlag("force");
        var (envs, instances, sessions) = await LoadAsync(args, ct);
        var bridges = envs.Where(e => e.IsBridge).ToList();

        var targets = staleOnly
            ? bridges.Where(e => EnvironmentClassifier.Classify(e, instances, sessions) == EnvironmentUsage.Stale).ToList()
            : EnvironmentClassifier.FindDuplicates(bridges, instances)
                .Where(e => EnvironmentClassifier.Classify(e, instances, sessions) != EnvironmentUsage.InUse)
                .ToList();

        if (targets.Count == 0)
        {
            CliOutput.Info(staleOnly ? "No stale environments to clean." : "No duplicate environments to clean.");
            return 0;
        }

        return await DeleteBatchAsync(targets, force, args.Yes, args.Json, ct);
    }

    private static async Task<int> DeleteBatchAsync(
        IReadOnlyList<RemoteEnvironment> targets,
        bool force,
        bool assumeYes,
        bool json,
        CancellationToken ct)
    {
        if (targets.Count == 0)
            return 1;

        if (!assumeYes)
        {
            Console.Write($"Delete {targets.Count} environment(s){(force ? " (force=true)" : "")}? [y/N] ");
            var answer = Console.ReadLine()?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
        }

        ConfigStore.EnsureDirectories();
        using var log = new RollingLogWriter(Path.Combine(ConfigStore.LogDirectory, "environments.log"), maxSizeMb: 4);
        using var client = new EnvironmentsClient(log: line => log.Write(line));

        var deleted = new List<string>();
        var failed = new List<object>();

        foreach (var env in targets)
        {
            try
            {
                await client.DeleteAsync(env.Id, force, ct);
                deleted.Add(env.Id);
                if (!json)
                    CliOutput.Success($"Deleted {env.Id} ({env.Directory ?? env.Name})");
            }
            catch (EnvironmentsApiException ex)
            {
                failed.Add(new { env.Id, ex.StatusCode, ex.RequestId, ex.RequiresForce, ex.Message });
                if (!json)
                    CliOutput.Error($"Failed {env.Id}: {ex.Message}" + (ex.RequiresForce ? " (retry with --force)" : ""));
            }
        }

        if (json)
            CliOutput.WriteJson(new { deleted, failed });

        return failed.Count == 0 ? 0 : 1;
    }
}
