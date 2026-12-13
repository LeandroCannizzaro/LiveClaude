using System.Text.Json.Serialization;
using LiveClaude.Core.Products;

namespace LiveClaude.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter<CliSource>))]
public enum CliSource
{
    Automatic,
    Managed,
    External
}

public abstract class CliProductSettings
{
    public string? Path { get; set; }
    public CliSource Source { get; set; }

    // Existing configurations with an explicit path already opted into an external CLI.
    [JsonIgnore]
    public CliSource EffectiveSource => Source == CliSource.Automatic && !string.IsNullOrWhiteSpace(Path)
        ? CliSource.External
        : Source;
}

/// <summary>Per-product settings under <see cref="AppConfig.Products"/>.</summary>
public sealed class ProductsConfig
{
    public ClaudeProductSettings Claude { get; set; } = new();
    public CursorProductSettings Cursor { get; set; } = new();
    public AntigravityProductSettings Antigravity { get; set; } = new();
    public CodexProductSettings Codex { get; set; } = new();

    public CliProductSettings? ForProduct(string productId) => productId switch
    {
        ProductIds.Claude => Claude,
        ProductIds.Cursor => Cursor,
        ProductIds.Antigravity => Antigravity,
        ProductIds.Codex => Codex,
        _ => null
    };

    public ProductsConfig Clone() => new()
    {
        Claude = Claude.Clone(),
        Cursor = Cursor.Clone(),
        Antigravity = Antigravity.Clone(),
        Codex = Codex.Clone()
    };
}

public sealed class ClaudeProductSettings : CliProductSettings
{
    /// <summary>
    /// Ask the API which bridge environment a server registered, so the Environments tab can tell
    /// the live one from the leftovers. Turn off to keep LiveClaude entirely offline for Claude.
    /// </summary>
    public bool TrackEnvironments { get; set; } = true;

    public ClaudeProductSettings Clone() => new()
    {
        Source = Source,
        Path = Path,
        TrackEnvironments = TrackEnvironments

    };
}

public sealed class CursorProductSettings : CliProductSettings
{
    /// <summary>Optional path to a file containing a personal user API key.</summary>
    public string? ApiKeyPath { get; set; }

    /// <summary>Optional path to a file containing a user-scoped auth token.</summary>
    public string? AuthTokenFile { get; set; }

    /// <summary>
    /// Prefer the existing <c>agent login</c> session when no API key / token file is configured.
    /// </summary>
    public bool PreferExistingLogin { get; set; } = true;

    /// <summary>
    /// On Windows, automatically replace a mismatched <c>better_sqlite3.node</c> before starting a
    /// worker. No-op on Linux/macOS.
    /// </summary>
    public bool AutoPatchWindowsSqlite { get; set; } = true;

    public CursorProductSettings Clone() => new()
    {
        Source = Source,
        Path = Path,
        ApiKeyPath = ApiKeyPath,
        AuthTokenFile = AuthTokenFile,
        PreferExistingLogin = PreferExistingLogin,
        AutoPatchWindowsSqlite = AutoPatchWindowsSqlite

    };
}

/// <summary>Cursor-specific options on a supervised session.</summary>
public sealed class CursorSessionOptions
{
    /// <summary>
    /// Additional <c>--worker-dir</c> roots beyond <see cref="SessionConfig.Directory"/> (the primary
    /// assignment identity). Each path must exist.
    /// </summary>
    public List<string> ExtraWorkerDirs { get; set; } = new();

    public bool Verbose { get; set; }

    public bool Debug { get; set; }

    /// <summary>Per-session API key file; falls back to <see cref="CursorProductSettings.ApiKeyPath"/>.</summary>
    public string? ApiKeyPath { get; set; }

    /// <summary>Per-session auth token file; falls back to product settings.</summary>
    public string? AuthTokenFile { get; set; }

    /// <summary>
    /// When true and no usable credentials are found, the first launch runs <c>agent login</c> in the
    /// terminal so the user can sign in interactively (same idea as Claude trust prompts).
    /// </summary>
    public bool RunLoginInTerminal { get; set; }

    public CursorSessionOptions Clone() => new()
    {
        ExtraWorkerDirs = ExtraWorkerDirs.ToList(),
        Verbose = Verbose,
        Debug = Debug,
        ApiKeyPath = ApiKeyPath,
        AuthTokenFile = AuthTokenFile,
        RunLoginInTerminal = RunLoginInTerminal
    };
}

public sealed class AntigravityProductSettings : CliProductSettings
{
    public AntigravityProductSettings Clone() => new()
    {
        Source = Source,
        Path = Path

    };
}

/// <summary>Antigravity CLI (<c>agy --remote-control</c>) options on a supervised session.</summary>
public sealed class AntigravitySessionOptions
{
    /// <summary>Optional agent execution mode (<c>accept-edits</c>, <c>auto</c>, <c>plan</c>).</summary>
    public string? Mode { get; set; }

    /// <summary>Optional model override (<c>--model</c>).</summary>
    public string? Model { get; set; }

    /// <summary>Optional reasoning effort (<c>low</c>, <c>medium</c>, <c>high</c>, <c>xhigh</c>, <c>max</c>).</summary>
    public string? Effort { get; set; }

    /// <summary>Optional agent name (<c>--agent</c>).</summary>
    public string? Agent { get; set; }

    /// <summary>Optional project ID or name (<c>--project</c>).</summary>
    public string? Project { get; set; }

    /// <summary>Additional workspace directories (<c>--add-dir</c>, repeatable).</summary>
    public List<string> ExtraDirs { get; set; } = new();

    public bool Sandbox { get; set; }

    public bool DangerouslySkipPermissions { get; set; }

    /// <summary>Continue the most recent conversation (<c>--continue</c>).</summary>
    public bool ContinuePrevious { get; set; } = true;

    /// <summary>Resume a specific conversation by ID (<c>--conversation</c>). Wins over <see cref="ContinuePrevious"/>.</summary>
    public string? ConversationId { get; set; }

    public AntigravitySessionOptions Clone() => new()
    {
        Mode = Mode,
        Model = Model,
        Effort = Effort,
        Agent = Agent,
        Project = Project,
        ExtraDirs = ExtraDirs.ToList(),
        Sandbox = Sandbox,
        DangerouslySkipPermissions = DangerouslySkipPermissions,
        ContinuePrevious = ContinuePrevious,
        ConversationId = ConversationId
    };
}
