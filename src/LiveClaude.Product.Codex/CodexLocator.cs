using System.Runtime.InteropServices;

namespace LiveClaude.Product.Codex;

internal static class CodexLocator
{
    public static IEnumerable<(string Path, string Source)> Find(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            if (IsExecutable(configuredPath))
                yield return (Path.GetFullPath(configuredPath), "configured");
            yield break;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var directories = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => (Directory: dir, Source: "PATH"))
            .Concat(OperatingSystem.IsWindows()
                ? [(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"), "npm"),
                   (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"), "WinGet")]
                : [(Path.Combine(home, ".local", "bin"), "home"), ("/opt/homebrew/bin", "Homebrew"), ("/usr/local/bin", "system")]);

        var names = OperatingSystem.IsWindows() ? WindowsExecutablePaths() : ["codex"];
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var (directory, source) in directories)
        {
            if (!Path.IsPathFullyQualified(directory))
                continue;
            foreach (var name in names)
            {
                var candidate = Path.GetFullPath(Path.Combine(directory, name));
                if (seen.Add(candidate) && IsExecutable(candidate))
                    yield return (candidate, source);
            }
        }
    }

    private static bool IsExecutable(string path)
    {
        if (!File.Exists(path))
            return false;
        if (OperatingSystem.IsWindows())
            return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

        try
        {
            return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string[] WindowsExecutablePaths()
    {
        var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var package = arm ? "codex-win32-arm64" : "codex-win32-x64";
        var target = arm ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
        return
        [
            "codex.exe",
            Path.Combine("node_modules", "@openai", "codex", "node_modules", "@openai", package, "vendor", target, "bin", "codex.exe"),
            Path.Combine("node_modules", "@openai", package, "vendor", target, "bin", "codex.exe")
        ];
    }
}
