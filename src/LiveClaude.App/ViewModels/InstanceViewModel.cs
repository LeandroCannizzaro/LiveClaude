using Avalonia.Media;
using Avalonia.Media.Immutable;
using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.App.ViewModels;

public sealed class InstanceViewModel : ObservableObject
{
    private InstanceSnapshot _snapshot;
    private SessionConfig? _config;

    public InstanceViewModel(InstanceSnapshot snapshot, SessionConfig? config)
    {
        _snapshot = snapshot;
        _config = config;
        Operation.PropertyChanged += (_, _) => NotifyOperationChanged();
    }

    public OperationState Operation { get; } = new();

    public string Id => _snapshot.Id;

    public InstanceSnapshot Snapshot => _snapshot;

    public SessionConfig? Config => _config;

    public string Name => _snapshot.Name;

    public string Directory => _snapshot.Directory;

    public string ProductId => _snapshot.ProductId;

    /// <summary>True when the supervisor is blocked on interactive product sign-in.</summary>
    public bool NeedsSignIn =>
        _snapshot.State == InstanceState.NeedsAttention &&
        _snapshot.AttentionSignal == OutputSignal.LoginRequired &&
        AgentProductExtensions.TryGetAuth(_snapshot.ProductId) is { SupportsInteractiveLogin: true };

    public bool NeedsTrust =>
        _snapshot.State == InstanceState.NeedsAttention &&
        _snapshot.AttentionSignal == OutputSignal.TrustPrompt;

    public InstanceState State => _snapshot.State;

    public bool IsOperationInProgress => Operation.IsBusy;

    public bool HasOperationProgress => Operation.IsBusy || _snapshot.State is InstanceState.Starting or InstanceState.Stopping;

    public double? OperationProgressPercent => Operation.ProgressPercent ?? _snapshot.ProgressPercent;

    public double OperationProgressValue => OperationProgressPercent ?? 0.0;

    public bool IsProgressIndeterminate => HasOperationProgress && !OperationProgressPercent.HasValue;

    public string StateText
    {
        get
        {
            if (Operation.IsBusy)
                return Operation.Message;

            return _snapshot.State switch
            {
                InstanceState.Running => "Running",
                InstanceState.Starting => !string.IsNullOrWhiteSpace(_snapshot.StatusDetail)
                    ? _snapshot.StatusDetail
                    : "Starting…",
                InstanceState.Stopping => !string.IsNullOrWhiteSpace(_snapshot.StatusDetail)
                    ? _snapshot.StatusDetail
                    : "Stopping…",
                InstanceState.NeedsAttention => NeedsSignIn ? "Sign-in required" : NeedsTrust ? "Trust required" : "Needs attention",
                InstanceState.Backoff => _snapshot.NextRetryUtc is { } retry
                    ? $"Waiting to retry in {Math.Max(0, (retry - DateTimeOffset.UtcNow).TotalSeconds):F0}s"
                    : "Waiting to retry",
                InstanceState.Failed => "Failed",
                InstanceState.Disabled => "Disabled",
                _ => "Stopped"
            };
        }
    }

    public IBrush StateBrush
    {
        get
        {
            if (Operation.IsBusy)
            {
                return Operation.OperationKind == "stop"
                    ? new ImmutableSolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C))
                    : new ImmutableSolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA));
            }

            return _snapshot.State switch
            {
                InstanceState.Running => new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)),
                InstanceState.Starting => new ImmutableSolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)),
                InstanceState.Stopping => new ImmutableSolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C)),
                InstanceState.NeedsAttention => new ImmutableSolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
                InstanceState.Backoff => new ImmutableSolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
                InstanceState.Failed => new ImmutableSolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)),
                _ => new ImmutableSolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80))
            };
        }
    }

    public string ProductBadge =>
        string.IsNullOrWhiteSpace(_snapshot.ProductDisplayName)
            ? _snapshot.ProductId
            : _snapshot.ProductDisplayName;

    public string Details
    {
        get
        {
            var parts = new List<string>();

            parts.Add(ProductBadge);

            if (_snapshot.ProcessId is { } pid)
                parts.Add($"pid {pid}");

            if (_snapshot.Uptime is { } uptime)
                parts.Add($"up {Format(uptime)}");

            if (_snapshot.RestartCount > 0)
                parts.Add($"{_snapshot.RestartCount} restart(s)");

            if (_config is not null &&
                string.Equals(_config.ProductId, "claude", StringComparison.OrdinalIgnoreCase))
            {
                var spawn = _config.Spawn switch
                {
                    SpawnMode.Worktree => "worktree",
                    SpawnMode.Session => "session",
                    _ => "same-dir"
                };

                parts.Add($"{spawn} · capacity {_config.Capacity} · {_config.PermissionMode}");
            }
            else if (_config is not null &&
                     string.Equals(_config.ProductId, "cursor", StringComparison.OrdinalIgnoreCase))
            {
                var dirs = 1 + _config.Cursor.ExtraWorkerDirs.Count;
                parts.Add($"{dirs} worker-dir(s)");
            }
            else if (_config is not null &&
                     string.Equals(_config.ProductId, "antigravity", StringComparison.OrdinalIgnoreCase))
            {
                var mode = string.IsNullOrWhiteSpace(_config.Antigravity.Mode) ? "default" : _config.Antigravity.Mode;
                parts.Add(string.IsNullOrWhiteSpace(_config.Antigravity.Model)
                    ? $"remote-control · {mode}"
                    : $"remote-control · {mode} · {_config.Antigravity.Model}");
            }

            else if (_config is { ProductId: ProductIds.Codex } codex)
            {
                parts.Add(codex.Codex.UseNativeRemoteControl ? "Codex Remote Control" : $"CLI remote preview · localhost:{codex.Codex.Port}");
            }

            return string.Join("   ·   ", parts);
        }
    }

    public string? SessionUrl => ProductId == ProductIds.Codex ? null : _snapshot.SessionUrl;

    public bool HasSessionUrl => !string.IsNullOrWhiteSpace(SessionUrl);

    public bool CanAttachServerTerminal => ProductId != ProductIds.Codex;

    public string? Message => Operation.HasError
        ? Operation.Message
        : _snapshot.AttentionReason ?? _snapshot.LastError ?? _snapshot.LastOutput;

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public bool ShowLogsAction =>
        Operation.HasError ||
        _snapshot.State is InstanceState.Failed or InstanceState.Backoff or InstanceState.NeedsAttention ||
        !string.IsNullOrWhiteSpace(_snapshot.LastError);

    public IReadOnlyList<WorktreeInfo> Worktrees => _snapshot.Worktrees;

    public int BranchCount => Worktrees
        .Select(w => w.Branch)
        .Where(b => !string.IsNullOrEmpty(b))
        .Distinct(StringComparer.Ordinal)
        .Count();

    /// <summary>A plain single-branch checkout carries nothing worth showing.</summary>
    public bool HasMultipleWorktrees => Worktrees.Count > 1;

    public string WorktreeSummary =>
        $"{Worktrees.Count} worktrees · {BranchCount} branch{(BranchCount == 1 ? "" : "es")}";

    public bool CanStart => !Operation.IsBusy &&
                            (_snapshot.State is InstanceState.Stopped or InstanceState.Failed or InstanceState.Disabled ||
                             (ProductId == ProductIds.Codex && NeedsSignIn));

    public bool CanStop => !Operation.IsBusy &&
                           _snapshot.State is not InstanceState.Stopped and not InstanceState.Disabled and not InstanceState.Stopping;

    public bool CanRestart => !Operation.IsBusy &&
                              _snapshot.State is not InstanceState.Disabled and not InstanceState.Stopping;

    public void ApplyCliProgress(CliInstallProgress progress)
    {
        if (!string.Equals(progress.ProductId, ProductId, StringComparison.OrdinalIgnoreCase))
            return;

        if (_snapshot.State != InstanceState.Starting &&
            !(Operation.IsBusy && Operation.OperationKind is "start" or "restart"))
            return;

        _snapshot.StatusDetail = progress.Phase == CliInstallPhase.Available ? null : progress.Message;
        _snapshot.ProgressPercent = progress.Phase == CliInstallPhase.Downloading ? progress.ProgressPercent : null;

        if (Operation.IsBusy && Operation.OperationKind is "start" or "restart")
        {
            var text = progress.Phase == CliInstallPhase.Available ? "Starting…" : progress.Message;
            Operation.Advance(Operation.Generation, OperationStatus.Running, text, _snapshot.ProgressPercent);
        }

        NotifyOperationChanged();
    }

    public void OnConnectionLost()
    {
        if (Operation.IsBusy)
            Operation.Fail(Operation.Generation, "Connection to supervisor lost — reconnecting…");
    }

    private void NotifyOperationChanged()
    {
        OnPropertyChanged(nameof(IsOperationInProgress));
        OnPropertyChanged(nameof(HasOperationProgress));
        OnPropertyChanged(nameof(OperationProgressPercent));
        OnPropertyChanged(nameof(OperationProgressValue));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateBrush));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(ShowLogsAction));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanRestart));
    }

    public void Update(InstanceSnapshot snapshot, SessionConfig? config)
    {
        _snapshot = snapshot;
        _config = config;

        if (Operation.IsBusy)
        {
            switch (Operation.OperationKind)
            {
                case "start":
                    if (snapshot.State is InstanceState.Running or InstanceState.NeedsAttention or InstanceState.Failed or InstanceState.Backoff)
                        Operation.Clear();
                    else if (snapshot.State == InstanceState.Starting)
                        Operation.Advance(
                            Operation.Generation,
                            OperationStatus.Running,
                            !string.IsNullOrWhiteSpace(snapshot.StatusDetail) ? snapshot.StatusDetail : "Starting…",
                            snapshot.ProgressPercent);
                    break;

                case "stop":
                    if (snapshot.State is InstanceState.Stopped or InstanceState.Disabled)
                        Operation.Clear();
                    else if (snapshot.State == InstanceState.Stopping)
                        Operation.Advance(Operation.Generation, OperationStatus.Running, "Stopping…");
                    break;

                case "restart":
                    if (snapshot.State == InstanceState.Stopping)
                        Operation.Advance(Operation.Generation, OperationStatus.Running, "Restarting — stopping…");
                    else if (snapshot.State == InstanceState.Starting)
                        Operation.Advance(
                            Operation.Generation,
                            OperationStatus.Running,
                            !string.IsNullOrWhiteSpace(snapshot.StatusDetail) ? snapshot.StatusDetail : "Restarting — starting…",
                            snapshot.ProgressPercent);
                    else if (snapshot.State is InstanceState.Running or InstanceState.NeedsAttention or InstanceState.Failed or InstanceState.Backoff)
                        Operation.Clear();
                    break;
            }
        }

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Directory));
        OnPropertyChanged(nameof(ProductBadge));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateBrush));
        OnPropertyChanged(nameof(IsOperationInProgress));
        OnPropertyChanged(nameof(HasOperationProgress));
        OnPropertyChanged(nameof(OperationProgressPercent));
        OnPropertyChanged(nameof(OperationProgressValue));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(SessionUrl));
        OnPropertyChanged(nameof(HasSessionUrl));
        OnPropertyChanged(nameof(CanAttachServerTerminal));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(ShowLogsAction));
        OnPropertyChanged(nameof(Worktrees));
        OnPropertyChanged(nameof(BranchCount));
        OnPropertyChanged(nameof(HasMultipleWorktrees));
        OnPropertyChanged(nameof(WorktreeSummary));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanRestart));
        OnPropertyChanged(nameof(ProductId));
        OnPropertyChanged(nameof(NeedsSignIn));
        OnPropertyChanged(nameof(NeedsTrust));
        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(Config));
    }

    private static string Format(TimeSpan value) =>
        value.TotalDays >= 1 ? $"{value.Days}d {value.Hours}h"
        : value.TotalHours >= 1 ? $"{value.Hours}h {value.Minutes}m"
        : value.TotalMinutes >= 1 ? $"{value.Minutes}m {value.Seconds}s"
        : $"{value.Seconds}s";

    public override string ToString() => Name;
}
