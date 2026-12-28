using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.Cli.Cli.Commands;

public static class SettingsCommands
{
    public static async Task<int> RunSettingsAsync(CliArgs args, CancellationToken ct)
    {
        var sub = args.Positional(1)?.ToLowerInvariant();
        return sub switch
        {
            "show" or null => await ShowAsync(args, ct),
            "set" => await SetAsync(args, ct),
            _ => Unknown("settings", sub)
        };
    }

    public static async Task<int> RunProductAsync(CliArgs args, CancellationToken ct)
    {
        var sub = args.Positional(1)?.ToLowerInvariant();
        return sub switch
        {
            "list" or "ls" or null => await ListProductsAsync(args, ct),
            "set" => await SetProductAsync(args, ct),
            "install-cli" or "install" => await InstallCliAsync(args, ct),
            _ => Unknown("product", sub)
        };
    }

    private static int Unknown(string group, string sub)
    {
        CliOutput.Error($"Unknown {group} subcommand '{sub}'.");
        return 64;
    }

    private static async Task<int> ShowAsync(CliArgs args, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);

        if (args.Json)
        {
            CliOutput.WriteJson(new
            {
                config.HealthCheckSeconds,
                config.LogTailLines,
                config.LogMaxSizeMb,
                config.UsePseudoConsole,
                config.GracefulStopSeconds,
                config.Backoff,
                config.Theme,
                config.Products
            });
            return 0;
        }

        var rows = new List<string[]>
        {
            new[] { "health-check-seconds", config.HealthCheckSeconds.ToString() },
            new[] { "log-tail-lines", config.LogTailLines.ToString() },
            new[] { "log-max-size-mb", config.LogMaxSizeMb.ToString() },
            new[] { "use-pseudo-console", config.UsePseudoConsole.ToString() },
            new[] { "graceful-stop-seconds", config.GracefulStopSeconds.ToString() },
            new[] { "backoff.initial-seconds", config.Backoff.InitialSeconds.ToString() },
            new[] { "backoff.max-seconds", config.Backoff.MaxSeconds.ToString() },
            new[] { "backoff.multiplier", config.Backoff.Multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            new[] { "backoff.reset-after-healthy-seconds", config.Backoff.ResetAfterHealthySeconds.ToString() },
            new[] { "backoff.max-restarts", config.Backoff.MaxRestarts.ToString() },
            new[] { "track-environments", config.Products.Claude.TrackEnvironments.ToString() },
            new[] { "theme.preset", config.Theme.PresetName }
        };

        CliOutput.WriteTable(new[] { "Key", "Value" }, rows);
        return 0;
    }

    private static async Task<int> SetAsync(CliArgs args, CancellationToken ct)
    {
        var key = args.Positional(2)?.ToLowerInvariant();
        var value = args.Positional(3);
        if (string.IsNullOrWhiteSpace(key) || value is null)
        {
            CliOutput.Error("Usage: LiveClaude.Cli settings set <key> <value>");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = (await conn.Api.GetConfigAsync(ct)).Clone();

        switch (key)
        {
            case "health-check-seconds": config.HealthCheckSeconds = int.Parse(value); break;
            case "log-tail-lines": config.LogTailLines = int.Parse(value); break;
            case "log-max-size-mb": config.LogMaxSizeMb = int.Parse(value); break;
            case "use-pseudo-console": config.UsePseudoConsole = bool.Parse(value); break;
            case "graceful-stop-seconds": config.GracefulStopSeconds = int.Parse(value); break;
            case "backoff.initial-seconds": config.Backoff.InitialSeconds = int.Parse(value); break;
            case "backoff.max-seconds": config.Backoff.MaxSeconds = int.Parse(value); break;
            case "backoff.multiplier": config.Backoff.Multiplier = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
            case "backoff.reset-after-healthy-seconds": config.Backoff.ResetAfterHealthySeconds = int.Parse(value); break;
            case "backoff.max-restarts": config.Backoff.MaxRestarts = int.Parse(value); break;
            case "track-environments": config.Products.Claude.TrackEnvironments = bool.Parse(value); break;
            case "theme.preset": config.Theme.PresetName = value; break;
            default:
                CliOutput.Error($"Unknown setting key '{key}'.");
                return 64;
        }

        await conn.Api.SaveSettingsAsync(config, ct);
        if (args.Json)
            CliOutput.WriteJson(new { key, value });
        else
            CliOutput.Success($"Updated {key} = {value}");

        return 0;
    }

    private static async Task<int> ListProductsAsync(CliArgs args, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = await conn.Api.GetConfigAsync(ct);

        var items = ProductHost.All.Select(p =>
        {
            var settings = config.Products.ForProduct(p.Id)!;
            return new
            {
                p.Id,
                p.DisplayName,
                Source = settings.EffectiveSource.ToString(),
                ConfiguredPath = settings.Path,
                ResolvedExecutable = p.ResolveExecutable(config),
                Installs = p.ListInstalls(config)
            };
        }).ToList();

        if (args.Json)
        {
            CliOutput.WriteJson(items);
            return 0;
        }

        var rows = items.Select(i => new[]
        {
            i.Id,
            i.DisplayName,
            i.Source,
            i.ResolvedExecutable ?? "(not found)",
            i.Installs.FirstOrDefault()?.Version ?? "—"
        }).ToList();

        CliOutput.WriteTable(new[] { "ID", "Product", "Source", "Executable", "Version" }, rows);
        return 0;
    }

    private static async Task<int> SetProductAsync(CliArgs args, CancellationToken ct)
    {
        var id = args.Positional(2);
        if (string.IsNullOrWhiteSpace(id))
        {
            CliOutput.Error("Usage: LiveClaude.Cli product set <claude|cursor|antigravity|codex> [--source automatic|managed|external] [--path <exe>]");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: args.InProcess, ct);
        var config = (await conn.Api.GetConfigAsync(ct)).Clone();
        var settings = config.Products.ForProduct(id);
        if (settings is null)
        {
            CliOutput.Error($"Unknown product '{id}'.");
            return 64;
        }

        if (args.Option("source") is { } src && Enum.TryParse<CliSource>(src, true, out var parsed))
            settings.Source = parsed;
        if (args.Option("path") is { } path)
            settings.Path = string.IsNullOrWhiteSpace(path) ? null : path;

        await conn.Api.SaveSettingsAsync(config, ct);
        CliOutput.Success($"Updated product '{id}' (source={settings.EffectiveSource}, path={settings.Path ?? "auto"}).");
        return 0;
    }

    private static async Task<int> InstallCliAsync(CliArgs args, CancellationToken ct)
    {
        var id = args.Positional(2) ?? ProductIds.Claude;
        var product = ProductHost.TryGet(id);
        if (product is null || !ManagedCli.IsAvailable(id))
        {
            CliOutput.Error($"Managed CLI is not available for '{id}'.");
            return 1;
        }

        var config = new LiveClaude.Core.Config.ConfigStore().Load();
        var lastLine = "";
        var error = await ManagedCli.EnsureAvailableAsync(product, config, report: null, progress =>
        {
            if (args.Json)
                return;
            var pct = progress.ProgressPercent is { } p ? $" {p:0}%" : "";
            var line = $"[{progress.Phase}]{pct} {progress.Message}";
            if (line != lastLine)
            {
                Console.WriteLine(line);
                lastLine = line;
            }
        }, ct, update: true);

        var installed = product.ListInstalls(config).FirstOrDefault(i => i.Source.Contains("Managed", StringComparison.OrdinalIgnoreCase))
                        ?? product.ListInstalls(config).FirstOrDefault();
        if (args.Json)
            CliOutput.WriteJson(new { productId = id, installed = error is null, error, result = installed });
        else if (error is null)
            CliOutput.Success($"Installed {id} CLI ({installed?.Version ?? "latest"}) at {installed?.Path ?? product.ResolveExecutable(config)}");
        else
            CliOutput.Error(error);

        return error is null ? 0 : 1;
    }
}
