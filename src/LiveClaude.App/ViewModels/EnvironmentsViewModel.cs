using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using LiveClaude.Core.Claude;
using LiveClaude.Core.Config;
using LiveClaude.Core.Logging;
using LiveClaude.Core.Model;

namespace LiveClaude.App.ViewModels;

public sealed class EnvironmentViewModel : ObservableObject
{
    private bool _isSelected;
    private string? _lastError;

    public EnvironmentViewModel(RemoteEnvironment environment, EnvironmentClassification classification)
    {
        Environment = environment;
        Usage = classification.Usage;
        InstanceName = classification.OwnerName;
        Note = classification.ProtectionNote;
    }

    public RemoteEnvironment Environment { get; }

    public EnvironmentUsage Usage { get; }

    public string? InstanceName { get; }

    /// <summary>Why this row cannot be deleted, spelled out instead of just greying the box.</summary>
    public string? Note { get; }

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    public string Id => Environment.Id;

    public string Name => Environment.Name;

    public string Directory => Environment.Directory ?? "—";

    public string Machine => Environment.MachineName ?? "—";

    public string Created => Environment.CreatedUtc?.ToLocalTime().ToString("dd MMM HH:mm") ?? "—";

    public string Branch => string.IsNullOrWhiteSpace(Environment.Branch) ? "" : $"branch {Environment.Branch}";

    public string UsageText => Usage switch
    {
        EnvironmentUsage.InUse => InstanceName is null ? "live — protected" : $"live — {InstanceName}",
        EnvironmentUsage.Stale => "stale — no server for this directory",
        _ => Environment.IsBridge ? "not tracked by LiveClaude" : "not a Remote Control bridge"
    };

    public IBrush UsageBrush => Usage switch
    {
        EnvironmentUsage.InUse => new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)),
        EnvironmentUsage.Stale => new ImmutableSolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
        _ => new ImmutableSolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80))
    };

    /// <summary>A live environment can never be selected: deleting it would cut the running server loose.</summary>
    public bool CanSelect => Usage != EnvironmentUsage.InUse;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (CanSelect)
                SetProperty(ref _isSelected, value);
        }
    }

    /// <summary>Why the last delete of this environment failed, shown on the row itself.</summary>
    public string? LastError
    {
        get => _lastError;
        set
        {
            if (SetProperty(ref _lastError, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);
}

/// <summary>
/// Lists the bridge environments registered on the account and removes the dead ones. Each
/// <c>claude remote-control</c> process registers one and nothing cleans it up, so the session
/// picker ends up showing the same project several times over.
/// </summary>
public sealed class EnvironmentsViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<InstanceSnapshot>> _instances;
    private readonly Func<IReadOnlyList<SessionConfig>> _sessions;
    private readonly Func<string, Task> _stopInstanceAsync;
    private readonly RollingLogWriter _log;
    private readonly Dictionary<string, string> _lastErrors = new(StringComparer.Ordinal);

    private readonly Func<Task>? _signInAsync;

    private string _statusMessage = "Not loaded yet.";
    private string _failureSummary = "";
    private string _failureTitle = "Something went wrong";
    private bool _busy;
    private bool _isDeleting;
    private double _batchProgress;
    private bool _showUnrelated;
    private bool _needsSignIn;
    private Task? _refreshInFlight;
    private CancellationTokenSource? _deleteCts;

    public EnvironmentsViewModel(
        Func<IReadOnlyList<InstanceSnapshot>> instances,
        Func<IReadOnlyList<SessionConfig>> sessions,
        Func<string, Task> stopInstanceAsync,
        Func<Task>? signInAsync = null)
    {
        _instances = instances;
        _sessions = sessions;
        _stopInstanceAsync = stopInstanceAsync;
        _signInAsync = signInAsync;

        ConfigStore.EnsureDirectories();
        _log = new RollingLogWriter(Path.Combine(ConfigStore.LogDirectory, "environments.log"), maxSizeMb: 4);

        RefreshCommand = new RelayCommand(_ => RefreshAsync());
        SignInCommand = new RelayCommand(_ => SignInAsync());
        SelectStaleCommand = new RelayCommand(_ =>
        {
            foreach (var item in Items)
                item.IsSelected = item.Usage == EnvironmentUsage.Stale;
            UpdateCounts();
        });

        // The everyday case: one directory, several registrations, only the newest worth keeping.
        SelectDuplicatesCommand = new RelayCommand(_ =>
        {
            foreach (var item in Items)
                item.IsSelected = false;

            var duplicates = EnvironmentClassifier
                .FindDuplicates(Items.Select(i => i.Environment), _instances())
                .Select(e => e.Id)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var item in Items.Where(i => duplicates.Contains(i.Id)))
                item.IsSelected = true;

            UpdateCounts();
            StatusMessage = SelectedCount == 0
                ? "No duplicates: every directory has a single environment."
                : $"Selected {SelectedCount} duplicate(s); the newest (or live) one per directory is kept.";
        });

        ClearSelectionCommand = new RelayCommand(_ =>
        {
            foreach (var item in Items)
                item.IsSelected = false;
            UpdateCounts();
        });

        DeleteSelectedCommand = new RelayCommand(_ => DeleteSelectedAsync());
        CancelDeleteCommand = new RelayCommand(_ => _deleteCts?.Cancel());
        OpenLogCommand = new RelayCommand(_ => ShellViewModel.OpenUrl(_log.Path));
    }

    public ObservableCollection<EnvironmentViewModel> Items { get; } = new();

    public RelayCommand RefreshCommand { get; }
    public RelayCommand SignInCommand { get; }
    public RelayCommand SelectStaleCommand { get; }
    public RelayCommand SelectDuplicatesCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand DeleteSelectedCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }
    public RelayCommand OpenLogCommand { get; }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>What went wrong on the last delete, shown above the list rather than hidden in a log.</summary>
    public string FailureSummary
    {
        get => _failureSummary;
        private set
        {
            if (SetProperty(ref _failureSummary, value))
                OnPropertyChanged(nameof(HasFailures));
        }
    }

    public string FailureTitle
    {
        get => _failureTitle;
        private set => SetProperty(ref _failureTitle, value);
    }

    public bool NeedsSignIn
    {
        get => _needsSignIn;
        private set => SetProperty(ref _needsSignIn, value);
    }

    public bool HasFailures => !string.IsNullOrWhiteSpace(FailureSummary);

    public bool Busy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    public bool IsDeleting
    {
        get => _isDeleting;
        private set => SetProperty(ref _isDeleting, value);
    }

    public double BatchProgress
    {
        get => _batchProgress;
        private set => SetProperty(ref _batchProgress, value);
    }

    /// <summary>
    /// Bridge environments are always listed — they are the ones that pile up. Cloud and default
    /// environments have nothing to do with Remote Control, so they stay hidden unless asked for.
    /// </summary>
    public bool ShowUnrelated
    {
        get => _showUnrelated;
        set
        {
            if (SetProperty(ref _showUnrelated, value))
                _ = RefreshAsync();
        }
    }

    public Task RefreshAsync()
    {
        if (_refreshInFlight is not null)
            return _refreshInFlight;

        _refreshInFlight = RunRefreshAsync();
        return _refreshInFlight;
    }

    private async Task RunRefreshAsync()
    {
        Busy = true;
        StatusMessage = Items.Count > 0 ? "Refreshing environments…" : "Loading environments…";
        try
        {
            using var client = new EnvironmentsClient(log: Log);
            var environments = await client.ListAsync();

            var instances = _instances();
            var sessions = _sessions();

            Items.Clear();

            // Group by directory so the duplicates of one project sit together, newest first.
            var ordered = environments
                .OrderBy(e => e.Directory ?? "￿", StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(e => e.CreatedUtc ?? DateTimeOffset.MinValue)
                .ToList();

            foreach (var environment in ordered)
            {
                if (!environment.IsBridge && !ShowUnrelated)
                    continue;

                var classification = EnvironmentClassifier.Describe(environment, instances, sessions);
                var item = new EnvironmentViewModel(environment, classification);

                // Keep the explanation of a failed delete visible across a refresh.
                if (_lastErrors.TryGetValue(environment.Id, out var error))
                    item.LastError = error;

                item.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(EnvironmentViewModel.IsSelected))
                        UpdateCounts();
                };

                Items.Add(item);
            }

            // Environments that are gone no longer need their error kept around.
            foreach (var id in _lastErrors.Keys.Where(id => Items.All(i => i.Id != id)).ToList())
                _lastErrors.Remove(id);

            UpdateCounts();
            ClearFailure();
            var hidden = ordered.Count - Items.Count;
            StatusMessage = Items.Count == 0
                ? (hidden > 0
                    ? $"No Remote Control environments; {hidden} other environment(s) hidden."
                    : "No environments found on your account.")
                : (hidden > 0
                    ? $"{Items.Count} Remote Control environment(s); {hidden} other environment(s) hidden."
                    : $"{Items.Count} environment(s).");
        }
        catch (EnvironmentsApiException ex)
        {
            var hasPrevious = Items.Count > 0;
            StatusMessage = hasPrevious
                ? $"Showing {Items.Count} previous environment(s) — refresh failed."
                : ex.Message;
            SetFailure(
                Decorate(ex),
                ex.NeedsSignIn,
                ex.NeedsSignIn
                    ? "Sign-in required"
                    : hasPrevious
                        ? "Could not refresh (showing previous data)"
                        : "Could not load environments");
        }
        catch (Exception ex)
        {
            var hasPrevious = Items.Count > 0;
            var detail = $"Could not reach the environments API: {ex.Message}";
            StatusMessage = hasPrevious
                ? $"Showing {Items.Count} previous environment(s) — refresh failed."
                : detail;
            SetFailure(
                detail,
                needsSignIn: false,
                title: hasPrevious ? "Could not refresh (showing previous data)" : "Could not load environments");
            Log($"LIST failed: {ex}");
        }
        finally
        {
            Busy = false;
            _refreshInFlight = null;
        }
    }

    private async Task SignInAsync()
    {
        if (_signInAsync is null)
            return;

        // Opens the embedded terminal; the user finishes login there, then clicks Refresh.
        await _signInAsync();
        StatusMessage = "Sign-in started in the Terminal tab. When it finishes, click Refresh.";
    }

    private async Task DeleteSelectedAsync()
    {
        if (Busy)
            return;

        var selected = Items.Where(i => i.IsSelected && i.CanSelect).ToList();

        if (selected.Count == 0)
        {
            StatusMessage = "Nothing selected.";
            return;
        }

        var names = string.Join(Environment.NewLine, selected.Take(12).Select(i => $"  • {i.Name}"));
        if (selected.Count > 12)
            names += $"{Environment.NewLine}  … and {selected.Count - 12} more";

        var question =
            $"Permanently delete {selected.Count} environment(s) from your Claude account?{Environment.NewLine}{Environment.NewLine}{names}" +
            $"{Environment.NewLine}{Environment.NewLine}This cannot be undone. Servers running right now are never included. " +
            "If one still has session records attached, or a matching server keeps restarting in the background, this " +
            "stops it and forces the delete automatically.";

        if (!await Dialogs.ConfirmAsync(question, "Delete environments"))
            return;

        Busy = true;
        IsDeleting = true;
        BatchProgress = 0;
        _deleteCts = new CancellationTokenSource();
        var ct = _deleteCts.Token;
        var deleted = 0;
        var failures = new List<string>();
        var needsSignIn = false;
        var cancelled = false;
        var total = selected.Count;

        Log($"--- delete run: {total} environment(s)");

        try
        {
            using var client = new EnvironmentsClient(log: Log);
            var instances = _instances();

            for (var i = 0; i < total; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var item = selected[i];
                var step = i + 1;
                StatusMessage = $"Preparing {step} of {total}: {item.Name}…";
                await StopMatchingInstanceAsync(item, instances, () =>
                    StatusMessage = $"Stopping linked session for {step} of {total}: {item.Name}…");

                StatusMessage = $"Deleting {step} of {total}: {item.Name}…";
                try
                {
                    await DeleteWithAutoForceAsync(client, item);
                    deleted++;
                    _lastErrors.Remove(item.Id);
                    item.LastError = null;
                    item.IsSelected = false;
                    Items.Remove(item);
                    UpdateCounts();
                }
                catch (EnvironmentsApiException ex)
                {
                    var detail = Decorate(ex);
                    failures.Add($"{item.Name}: {detail}");
                    _lastErrors[item.Id] = detail;
                    item.LastError = detail;
                    if (ex.NeedsSignIn)
                        needsSignIn = true;
                }
                catch (Exception ex)
                {
                    var detail = ex.Message;
                    failures.Add($"{item.Name}: {detail}");
                    _lastErrors[item.Id] = detail;
                    item.LastError = detail;
                    Log($"DELETE {item.Id} threw: {ex}");
                }

                BatchProgress = step * 100.0 / total;
            }
        }
        finally
        {
            IsDeleting = false;
            Busy = false;
            _deleteCts.Dispose();
            _deleteCts = null;
        }

        Log($"--- delete run finished: {deleted} deleted, {failures.Count} failed, cancelled={cancelled}.");

        var attempted = selected.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        StatusMessage = "Updating environment list…";
        await RefreshAsync();

        // A server that is still running registers again within seconds, which looks exactly like
        // "the delete did nothing". Say so instead of leaving the user guessing.
        var reappeared = Items.Where(i => attempted.Contains(i.Id)).ToList();

        if (deleted > 0 && reappeared.Count > 0)
        {
            var note = $"Deleted {deleted}, but {reappeared.Count} came back: a server is still running for that " +
                       "directory and registers again after every delete. Stop the session in the Dashboard first.";
            failures.Insert(0, note);
            Log($"[warning] {reappeared.Count} environment(s) re-registered right after deletion.");
        }

        if (failures.Count == 0 && !cancelled)
            ClearFailure();
        else if (failures.Count > 0)
            SetFailure(
                string.Join(Environment.NewLine, failures),
                needsSignIn,
                needsSignIn
                    ? "Sign-in required"
                    : deleted > 0
                        ? $"Deleted {deleted} of {total}; {failures.Count} failed (retry will only attempt remaining items)"
                        : "The last delete did not finish");

        StatusMessage = cancelled
            ? $"Cancelled after deleting {deleted} of {total}. Remaining items stay selected."
            : failures.Count == 0
                ? $"Deleted {deleted} of {total} environment(s)."
                : $"Deleted {deleted} of {total}, {failures.Count} failed — retry will skip completed items. Full log: {_log.Path}";

        UpdateCounts();
    }

    private async Task StopMatchingInstanceAsync(EnvironmentViewModel item, IReadOnlyList<InstanceSnapshot> instances, Action? onStopping = null)
    {
        var directory = item.Environment.Directory;
        if (string.IsNullOrWhiteSpace(directory))
            return;

        var owner = instances.FirstOrDefault(i =>
            i.State is not (InstanceState.Stopped or InstanceState.Disabled) &&
            EnvironmentClassifier.SamePath(i.Directory, directory));

        if (owner is null)
            return;

        try
        {
            onStopping?.Invoke();
            await _stopInstanceAsync(owner.Id);
            Log($"stopped '{owner.Name}' ({owner.Id}) before deleting {item.Name}, so it cannot re-register");
        }
        catch (Exception ex)
        {
            Log($"could not stop '{owner.Name}' before deleting {item.Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Deletes without force first, and immediately retries with force when the API says the
    /// environment still has session records — one click, not a normal delete followed by a
    /// separate force button once it fails.
    /// </summary>
    private async Task DeleteWithAutoForceAsync(EnvironmentsClient client, EnvironmentViewModel item)
    {
        try
        {
            await client.DeleteAsync(item.Id, force: false);
        }
        catch (EnvironmentsApiException ex) when (ex.RequiresForce)
        {
            Log($"{item.Name} needs force ({Decorate(ex)}); retrying with force=true");
            await client.DeleteAsync(item.Id, force: true);
        }
    }

    private static string Decorate(EnvironmentsApiException ex) =>
        ex.RequestId is null ? ex.Message : $"{ex.Message} (request-id {ex.RequestId})";

    private void ClearFailure()
    {
        FailureSummary = "";
        NeedsSignIn = false;
        FailureTitle = "Something went wrong";
    }

    private void SetFailure(string summary, bool needsSignIn, string title)
    {
        FailureSummary = summary;
        NeedsSignIn = needsSignIn;
        FailureTitle = title;
    }

    private void Log(string line) => _log.Write(line);

    public int StaleCount => Items.Count(i => i.Usage == EnvironmentUsage.Stale);

    public int SelectedCount => Items.Count(i => i.IsSelected);

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(StaleCount));
        OnPropertyChanged(nameof(SelectedCount));
    }
}
