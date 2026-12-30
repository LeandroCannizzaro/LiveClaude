using System.Text.Json;
using System.Text.Json.Nodes;
using LiveClaude.Abstractions;
using LiveClaude.Core.Ipc;
using LiveClaude.Core.Model;

namespace LiveClaude.Core.Products;

/// <summary>
/// Result of attempting to automatically accept workspace trust for a supervised instance.
/// </summary>
public sealed record WorkspaceTrustResult(bool Accepted, bool NeedsInteractiveTerminal, string Message);

/// <summary>
/// Shared helper used by the Desktop App, LiveClaude.Cli, and LiveClaude.TgCli to accept workspace
/// trust after explicit user confirmation — sending Enter to the live PTY prompt and, where
/// supported (Claude Code, Codex), persisting trust in the product's local config.
/// </summary>
public static class WorkspaceTrust
{
    public static async Task<WorkspaceTrustResult> AcceptAsync(
        ISupervisorApi api,
        InstanceSnapshot instance,
        CancellationToken ct = default)
    {
        var persisted = TryPersistTrust(instance.ProductId, instance.Directory);

        if (instance.ProcessId is not null)
        {
            try
            {
                await api.SendInputAsync(instance.Id, "\r", ct).ConfigureAwait(false);
                return new WorkspaceTrustResult(
                    Accepted: true,
                    NeedsInteractiveTerminal: false,
                    Message: $"Accepted workspace trust for '{instance.Directory}'.");
            }
            catch
            {
                // Fall through to restart or interactive terminal.
            }
        }

        if (persisted)
        {
            try
            {
                await api.RestartInstanceAsync(instance.Id, ct).ConfigureAwait(false);
                return new WorkspaceTrustResult(
                    Accepted: true,
                    NeedsInteractiveTerminal: false,
                    Message: $"Saved workspace trust for '{instance.Directory}' and restarted '{instance.Name}'.");
            }
            catch
            {
                // Fall through to interactive terminal.
            }
        }

        return new WorkspaceTrustResult(
            Accepted: false,
            NeedsInteractiveTerminal: true,
            Message: $"Open the Terminal tab to accept workspace trust in '{instance.Directory}'.");
    }

    private static bool TryPersistTrust(string productId, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return false;

        if (string.Equals(productId, ProductIds.Claude, StringComparison.OrdinalIgnoreCase))
            return TryPersistClaudeTrust(directory);

        if (string.Equals(productId, ProductIds.Codex, StringComparison.OrdinalIgnoreCase))
            return TryPersistCodexTrust(directory);

        return false;
    }

    private static bool TryPersistClaudeTrust(string directory)
    {
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var configPath = Path.Combine(home, ".claude.json");
            JsonObject root;

            if (File.Exists(configPath))
            {
                var parsed = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
                if (parsed is null)
                    return false;
                root = parsed;
            }
            else
            {
                root = new JsonObject();
            }

            if (root["projects"] is not JsonObject projects)
            {
                projects = new JsonObject();
                root["projects"] = projects;
            }

            var normalized = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (projects[normalized] is not JsonObject entry)
            {
                entry = new JsonObject();
                projects[normalized] = entry;
            }

            entry["hasTrustDialogAccepted"] = true;

            var tmp = configPath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, configPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryPersistCodexTrust(string directory)
    {
        try
        {
            var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrWhiteSpace(codexHome))
                codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

            Directory.CreateDirectory(codexHome);
            var configPath = Path.Combine(codexHome, "config.toml");
            var normalized = Path.GetFullPath(directory).Replace("\\", "\\\\");
            var header = $"[projects.\"{normalized}\"]";
            var existing = File.Exists(configPath) ? File.ReadAllText(configPath) : "";
            if (existing.Contains(header, StringComparison.OrdinalIgnoreCase))
                return true;

            var addition = $"{Environment.NewLine}{header}{Environment.NewLine}trust_level = \"trusted\"{Environment.NewLine}";
            File.AppendAllText(configPath, addition);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
