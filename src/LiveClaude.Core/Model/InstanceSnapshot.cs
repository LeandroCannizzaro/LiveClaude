using System.Text.Json.Serialization;
using LiveClaude.Abstractions;

namespace LiveClaude.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InstanceState
{
    /// <summary>Entry exists but is switched off in the configuration.</summary>
    Disabled,

    /// <summary>Not running, no restart pending.</summary>
    Stopped,

    /// <summary>Preparing the CLI or waiting for the server to report itself ready.</summary>
    Starting,

    /// <summary>Waiting for the server to exit gracefully.</summary>
    Stopping,

    /// <summary>Remote Control server is up.</summary>
    Running,

    /// <summary>Waiting for a human: workspace trust or the Remote Control confirmation prompt.</summary>
    NeedsAttention,

    /// <summary>Crashed, waiting out the restart backoff.</summary>
    Backoff,

    /// <summary>Gave up after MaxRestarts, or the configuration is invalid.</summary>
    Failed
}

/// <summary>One entry from <c>git worktree list</c>: a checkout and the branch it has out.</summary>
public sealed class WorktreeInfo
{
    public string Path { get; set; } = "";

    /// <summary>Branch name, or null when the worktree is on a detached HEAD.</summary>
    public string? Branch { get; set; }
}

/// <summary>Point-in-time view of one supervised instance, shipped to the desktop app over IPC.</summary>
public sealed class InstanceSnapshot
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Directory { get; set; } = "";

    /// <summary>Product id (<c>claude</c>, <c>cursor</c>, …).</summary>
    public string ProductId { get; set; } = "claude";

    /// <summary>Human-readable product name for badges.</summary>
    public string ProductDisplayName { get; set; } = "Claude Code";

    public InstanceState State { get; set; } = InstanceState.Stopped;
    public int? ProcessId { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? LastExitUtc { get; set; }
    public int? LastExitCode { get; set; }
    public int RestartCount { get; set; }
    public DateTimeOffset? NextRetryUtc { get; set; }

    /// <summary>Session URL reported by the CLI, when it could be parsed from the output.</summary>
    public string? SessionUrl { get; set; }

    /// <summary>
    /// The bridge environment this server registered on Anthropic's side, resolved after startup.
    /// Knowing it is what lets the Environments tab tell a live entry from a leftover.
    /// </summary>
    public string? EnvironmentId { get; set; }

    /// <summary>Last non-empty output line, with ANSI escapes stripped.</summary>
    public string? LastOutput { get; set; }

    /// <summary>Why the instance needs a human, when <see cref="State"/> is NeedsAttention.</summary>
    public string? AttentionReason { get; set; }

    /// <summary>
    /// Structured attention cause (login, trust, …). Lets the UI offer Sign in without parsing
    /// <see cref="AttentionReason"/> text.
    /// </summary>
    public OutputSignal AttentionSignal { get; set; } = OutputSignal.None;

    public string? LastError { get; set; }

    /// <summary>Current operation phase or progress detail (e.g. CLI download or graceful stop).</summary>
    public string? StatusDetail { get; set; }

    /// <summary>Optional 0..100 progress percentage when an operation has a known total.</summary>
    public double? ProgressPercent { get; set; }

    /// <summary>
    /// Result of <c>git worktree list</c> for <see cref="Directory"/>, refreshed periodically while
    /// the instance runs. Empty when the directory is not a git repository; one entry for a plain
    /// repository with no linked worktrees.
    /// </summary>
    public List<WorktreeInfo> Worktrees { get; set; } = new();

    public TimeSpan? Uptime => StartedUtc is { } s && State is InstanceState.Running or InstanceState.Starting or InstanceState.Stopping or InstanceState.NeedsAttention
        ? DateTimeOffset.UtcNow - s
        : null;
}
