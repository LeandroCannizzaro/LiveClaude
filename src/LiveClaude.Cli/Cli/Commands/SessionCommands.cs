using System.Diagnostics;
using LiveClaude.Abstractions;
using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.Cli.Cli.Commands;

public static class SessionCommands
{
    public static async Task<int> RunAsync(CliArgs args, CancellationToken ct)
    {
        var sub = args.Positional(1)?.ToLowerInvariant();
        return sub switch
        {
            "list" or "ls" or null => await ListAsync(args, ct),
            "show" => await ShowAsync(args, ct),
            "add" => await AddAsync(args, ct),
            "edit" => await EditAsync(args, ct),
            "remove" or "rm" or "delete" => await RemoveAsync(args, ct),
            "preview" => await PreviewAsync(args, ct),
            "trust" => await TrustAsync(args, ct),
            "login" => await LoginAsync(args, ct),
            _ => Unknown(sub)
        };
    }

    private static int Unknown(string sub)
    {
        CliOutput.Error($"Unknown session subcommand '{sub}'.");
        return 64;
    }

    private static async Task<int> ListAsync(CliArgs args, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);

        if (args.Json)
        {
            CliOutput.WriteJson(config.Sessions);
            return 0;
        }

        if (config.Sessions.Count == 0)
        {
            CliOutput.Info("No sessions configured.");
            return 0;
        }

        var headers = new[] { "ID", "Name", "Product", "Enabled", "AutoStart", "Directory" };
        var rows = config.Sessions.Select(s => new[]
        {
            InstanceCommands.ShortId(s.Id),
            s.Name,
            ProductHost.TryGet(s.ProductId)?.DisplayName ?? s.ProductId,
            s.Enabled ? "yes" : "no",
            s.AutoStart ? "yes" : "no",
            s.Directory
        }).ToList();

        CliOutput.WriteTable(headers, rows);
        return 0;
    }

    private static async Task<int> ShowAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(2);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli session show <id|name>");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);
        var session = FindSession(config.Sessions, target);
        if (session is null)
        {
            CliOutput.Error($"Session '{target}' not found.");
            return 1;
        }

        if (args.Json)
        {
            CliOutput.WriteJson(session);
            return 0;
        }

        CliOutput.WriteJson(session);
        return 0;
    }

    private static async Task<int> AddAsync(CliArgs args, CancellationToken ct)
    {
        var dir = args.Option("dir") ?? args.Option("directory") ?? args.Positional(2);
        if (string.IsNullOrWhiteSpace(dir))
        {
            CliOutput.Error("Usage: LiveClaude.Cli session add --dir <path> [--name <name>] [--product claude|cursor|antigravity|codex] ...");
            return 64;
        }

        var fullDir = Path.GetFullPath(dir);
        var session = new SessionConfig
        {
            Directory = fullDir,
            Name = args.Option("name") ?? Path.GetFileName(fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            ProductId = args.Option("product") ?? ProductIds.Claude
        };
        ApplyOptions(session, args);

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var saved = await conn.Api.UpsertSessionAsync(session, ct);

        if (args.Json)
            CliOutput.WriteJson(saved);
        else
            CliOutput.Success($"Session '{saved.Name}' ({InstanceCommands.ShortId(saved.Id)}) saved.");

        return 0;
    }

    private static async Task<int> EditAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(2);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli session edit <id|name> [--name ...] [--dir ...] ...");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);
        var existing = FindSession(config.Sessions, target);
        if (existing is null)
        {
            CliOutput.Error($"Session '{target}' not found.");
            return 1;
        }

        var updated = existing.Clone();
        ApplyOptions(updated, args);

        var saved = await conn.Api.UpsertSessionAsync(updated, ct);
        if (args.Json)
            CliOutput.WriteJson(saved);
        else
            CliOutput.Success($"Session '{saved.Name}' ({InstanceCommands.ShortId(saved.Id)}) updated.");

        return 0;
    }

    private static async Task<int> RemoveAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(2);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli session remove <id|name> [--yes]");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);
        var existing = FindSession(config.Sessions, target);
        if (existing is null)
        {
            CliOutput.Error($"Session '{target}' not found.");
            return 1;
        }

        if (!args.Yes && !Confirm($"Remove session '{existing.Name}' ({InstanceCommands.ShortId(existing.Id)})?"))
            return 1;

        await conn.Api.DeleteSessionAsync(existing.Id, ct);
        if (args.Json)
            CliOutput.WriteJson(new { deleted = existing.Id, name = existing.Name });
        else
            CliOutput.Success($"Removed session '{existing.Name}'.");

        return 0;
    }

    private static async Task<int> PreviewAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(2);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli session preview <id|name>");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);
        var session = FindSession(config.Sessions, target);
        if (session is null)
        {
            CliOutput.Error($"Session '{target}' not found.");
            return 1;
        }

        var product = ProductHost.Get(session.ProductId);
        var plan = product.BuildLaunch(session, config, new LaunchContext(LastStopUtc: session.ContinuePrevious ? DateTimeOffset.UtcNow : null));
        var command = CliOutput.FormatCommand(plan.ExecutablePath, plan.Arguments);

        if (args.Json)
            CliOutput.WriteJson(new { plan.ExecutablePath, plan.Arguments, plan.WorkingDirectory, Command = command });
        else
            Console.WriteLine(command);

        return 0;
    }

    private static async Task<int> TrustAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(2);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli session trust <dir|id|name> [--product claude|codex]");
            return 64;
        }

        var config = new ConfigStore().Load();
        var session = FindSession(config.Sessions, target);
        var dir = session?.Directory ?? Path.GetFullPath(target);
        var productId = args.Option("product") ?? session?.ProductId ?? ProductIds.Claude;

        if (!Directory.Exists(dir))
        {
            CliOutput.Error($"Directory does not exist: {dir}");
            return 1;
        }

        var product = ProductHost.Get(productId);
        var exe = product.ResolveExecutable(config);
        if (string.IsNullOrWhiteSpace(exe))
        {
            CliOutput.Error($"No executable found for {product.DisplayName}.");
            return 1;
        }

        var trustPlan = product is IInteractiveAgentProduct interactive
            ? interactive.BuildInteractiveLaunch(session ?? new SessionConfig { ProductId = productId, Directory = dir }, config)
            : new LaunchPlan(exe, Array.Empty<string>(), dir, new Dictionary<string, string>());

        return await RunInteractiveProcessAsync(trustPlan, ct);
    }

    private static async Task<int> LoginAsync(CliArgs args, CancellationToken ct)
    {
        var productId = args.Positional(2) ?? args.Option("product") ?? ProductIds.Claude;
        var config = new ConfigStore().Load();
        var product = ProductHost.Get(productId);
        var auth = product.AsAuth();
        if (auth is null)
        {
            CliOutput.Error($"{product.DisplayName} does not expose an interactive login flow.");
            return 1;
        }

        var exe = product.ResolveExecutable(config);
        if (string.IsNullOrWhiteSpace(exe))
        {
            CliOutput.Error($"No executable found for {product.DisplayName}.");
            return 1;
        }

        var plan = auth.BuildLoginLaunch(config, Environment.CurrentDirectory);
        if (plan is null)
        {
            CliOutput.Error($"Could not build login command for {product.DisplayName}.");
            return 1;
        }
        return await RunInteractiveProcessAsync(plan, ct);
    }

    private static async Task<int> RunInteractiveProcessAsync(LaunchPlan plan, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = plan.ExecutablePath,
            WorkingDirectory = Directory.Exists(plan.WorkingDirectory) ? plan.WorkingDirectory : Environment.CurrentDirectory,
            UseShellExecute = false
        };
        foreach (var arg in plan.Arguments)
            psi.ArgumentList.Add(arg);
        foreach (var kv in plan.Environment)
            psi.Environment[kv.Key] = kv.Value;

        using var process = Process.Start(psi);
        if (process is null)
            return 1;

        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }

    public static SessionConfig? FindSession(IReadOnlyList<SessionConfig> sessions, string target) =>
        sessions.FirstOrDefault(s =>
            string.Equals(s.Id, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Name, target, StringComparison.OrdinalIgnoreCase)) ??
        sessions.FirstOrDefault(s => s.Id.StartsWith(target, StringComparison.OrdinalIgnoreCase));

    private static void ApplyOptions(SessionConfig s, CliArgs args)
    {
        if (args.Option("name") is { } name) s.Name = name;
        if ((args.Option("dir") ?? args.Option("directory")) is { } dir) s.Directory = Path.GetFullPath(dir);
        if (args.Option("product") is { } prod) s.ProductId = prod.ToLowerInvariant();
        if (args.BoolOption("enabled") is { } enabled) s.Enabled = enabled;
        if (args.BoolOption("autostart") is { } auto) s.AutoStart = auto;

        if (args.Option("spawn") is { } spawn && Enum.TryParse<SpawnMode>(spawn, true, out var sm))
            s.Spawn = sm;
        if (args.Option("permission-mode") is { } perm && Enum.TryParse<PermissionMode>(perm, true, out var pm))
            s.PermissionMode = pm;
        if (args.IntOption("capacity") is { } cap) s.Capacity = Math.Clamp(cap, 1, 32);
        if (args.BoolOption("create-session") is { } create) s.CreateSessionInDir = create;
        if (args.BoolOption("sandbox") is { } sandbox) s.Sandbox = sandbox;
        if (args.BoolOption("verbose") is { } verbose) s.Verbose = verbose;
        if (args.Option("model") is { } model) s.Model = string.IsNullOrWhiteSpace(model) ? null : model;
        if (args.Option("session-name-prefix") is { } prefix) s.SessionNamePrefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix;
        if (args.BoolOption("continue") is { } cont) s.ContinuePrevious = cont;
        if (args.Option("session-id") is { } sid) s.SessionId = string.IsNullOrWhiteSpace(sid) ? null : sid;
        if (args.Option("extra-args") is { } extra) s.ExtraArgs = extra;

        // Codex options
        if (args.BoolOption("codex-remote-control") is { } codexRc) s.Codex.UseNativeRemoteControl = codexRc;
        if (args.IntOption("codex-port") is { } codexPort) s.Codex.Port = codexPort;
        if (args.BoolOption("codex-worktree") is { } codexWt) s.Codex.UseLocalWorktree = codexWt;
    }

    private static bool Confirm(string prompt)
    {
        Console.Write($"{prompt} [y/N] ");
        var answer = Console.ReadLine()?.Trim();
        return string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase);
    }
}
