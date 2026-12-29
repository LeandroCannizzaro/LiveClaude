using System.Net.Http;
using System.Text.Json;
using LiveClaude.Core.Config;
using LiveClaude.Core.Updates;

namespace LiveClaude.Cli.Cli.Commands;

/// <summary>
/// Shared self-update check and installer command for both LiveClaude.Cli and LiveClaude.TgCli.
/// </summary>
public static class UpdateCommands
{
    private sealed record CachedUpdateCheck(DateTimeOffset CheckedUtc, string LatestVersion);

    private static string CachePath => Path.Combine(ConfigStore.LogDirectory, "update-check.json");

    public static async Task<AvailableUpdate?> CheckAvailableAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(5) };
            var kind = InstallKindDetector.Detect();
            var checker = new UpdateChecker(http, UpdateChecker.ManifestUrl(), UpdateVersions.Current(), kind);
            var available = await checker.CheckAsync(ct).ConfigureAwait(false);
            SaveCache(available?.Version.ToString(3) ?? UpdateVersions.Current().ToString(3));
            return available;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns a short notice if a newer version is already known in the local cache, and kicks off
    /// a background refresh when the cache is stale (older than 1 hour).
    /// </summary>
    public static string? GetCachedNoticeAndRefreshInBackground()
    {
        string? notice = null;
        var shouldRefresh = true;
        var current = UpdateVersions.Current();

        try
        {
            if (File.Exists(CachePath))
            {
                var cached = JsonSerializer.Deserialize<CachedUpdateCheck>(File.ReadAllText(CachePath));
                if (cached is not null)
                {
                    var age = DateTimeOffset.UtcNow - cached.CheckedUtc;
                    shouldRefresh = age > TimeSpan.FromHours(1);
                    if (age < TimeSpan.FromHours(24) &&
                        UpdateVersions.TryParse(cached.LatestVersion) is { } latest &&
                        latest > current)
                    {
                        notice = $"Update required: v{latest.ToString(3)} available (current v{current.ToString(3)}). Run 'update' to install.";
                    }
                }
            }
        }
        catch { /* best effort */ }

        if (shouldRefresh)
            _ = Task.Run(() => CheckAvailableAsync(TimeSpan.FromSeconds(4)), CancellationToken.None);

        return notice;
    }

    public static async Task<int> RunAsync(CliArgs args, CancellationToken ct)
    {
        var checkOnly = args.HasFlag("check");
        var current = UpdateVersions.Current();
        var kind = InstallKindDetector.Detect();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var checker = new UpdateChecker(http, UpdateChecker.ManifestUrl(), current, kind);
        var available = await checker.CheckAsync(ct);
        SaveCache(available?.Version.ToString(3) ?? current.ToString(3));

        if (available is null)
        {
            if (args.Json)
                CliOutput.WriteJson(new { current = current.ToString(3), updateAvailable = false });
            else
                CliOutput.Success($"LiveClaude is up to date (v{current.ToString(3)}).");
            return 0;
        }

        var latest = available.Version.ToString(3);
        if (checkOnly)
        {
            if (args.Json)
            {
                CliOutput.WriteJson(new
                {
                    current = current.ToString(3),
                    latest,
                    updateAvailable = true,
                    installKind = kind.ToString(),
                    packageUrl = available.Package?.Url.ToString(),
                    notesUrl = UpdateChecker.ReleaseNotesUrl().ToString()
                });
            }
            else
            {
                CliOutput.Warn($"Update required: v{latest} is available (current v{current.ToString(3)}).");
                Console.WriteLine($"Release notes: {UpdateChecker.ReleaseNotesUrl()}");
                Console.WriteLine("Run 'update' without --check to download and install.");
            }
            return 0;
        }

        if (kind == InstallKind.None || available.Package is null)
        {
            var url = available.Manifest.NotesUrl?.ToString() ?? UpdateChecker.ReleaseNotesUrl().ToString();
            if (args.Json)
                CliOutput.WriteJson(new { current = current.ToString(3), latest, updateAvailable = true, manual = true, url });
            else
            {
                CliOutput.Warn($"Update v{latest} is available, but automatic installation is not available for this build ({kind}).");
                Console.WriteLine($"Download manually: {url}");
            }
            return 0;
        }

        if (!args.Yes && !args.Json)
        {
            Console.Write($"Download and install LiveClaude v{latest} (current v{current.ToString(3)})? [y/N] ");
            var answer = Console.ReadLine()?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
                return 1;
        }

        var dir = UpdateInstaller.DownloadDirectory(available.Version);
        var lastPct = -1;
        var progress = new Progress<double>(ratio =>
        {
            if (args.Json) return;
            var pct = (int)Math.Round(ratio * 100);
            if (pct / 10 != lastPct / 10)
            {
                lastPct = pct;
                Console.WriteLine($"Downloading v{latest}: {pct}%");
            }
        });

        var packagePath = await UpdateInstaller.DownloadAsync(http, available.Package, dir, progress, ct);
        var exe = Environment.ProcessPath ?? AppContext.BaseDirectory;
        var log = Path.Combine(ConfigStore.LogDirectory, $"update-{latest}.log");
        UpdateInstaller.Launch(kind, packagePath, AppContext.BaseDirectory, exe, Environment.ProcessId, log);

        if (args.Json)
            CliOutput.WriteJson(new { current = current.ToString(3), latest, installing = true, log });
        else
            CliOutput.Success($"Installer launched for LiveClaude v{latest}. Exiting…");

        return 0;
    }

    public static async Task<bool> InstallFromTuiAsync(AvailableUpdate update, Action<string> onStatus, CancellationToken ct)
    {
        var kind = InstallKindDetector.Detect();
        if (kind == InstallKind.None || update.Package is null)
        {
            onStatus($"v{update.Version.ToString(3)} available — install manually from GitHub Releases.");
            return false;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var dir = UpdateInstaller.DownloadDirectory(update.Version);
        onStatus($"Downloading v{update.Version.ToString(3)}…");
        var progress = new Progress<double>(ratio =>
        {
            onStatus($"Downloading v{update.Version.ToString(3)}: {Math.Round(ratio * 100):F0}%");
        });

        var packagePath = await UpdateInstaller.DownloadAsync(http, update.Package, dir, progress, ct);
        var exe = Environment.ProcessPath ?? AppContext.BaseDirectory;
        var log = Path.Combine(ConfigStore.LogDirectory, $"update-{update.Version.ToString(3)}.log");
        onStatus($"Launching installer for v{update.Version.ToString(3)}…");
        UpdateInstaller.Launch(kind, packagePath, AppContext.BaseDirectory, exe, Environment.ProcessId, log);
        return true;
    }

    private static void SaveCache(string latestVersion)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.LogDirectory);
            var json = JsonSerializer.Serialize(new CachedUpdateCheck(DateTimeOffset.UtcNow, latestVersion));
            File.WriteAllText(CachePath, json);
        }
        catch { /* best effort */ }
    }
}
