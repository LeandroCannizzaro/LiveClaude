using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using LiveClaude.Abstractions;
using LiveClaude.App.Services;
using LiveClaude.Core.Config;
using LiveClaude.Core.Ipc;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Core.Supervision;
using LiveClaude.Core.Updates;

namespace LiveClaude.App.ViewModels;

/// <summary>
/// The application's single view model: owns the connection to the supervisor (service, scheduled
/// task or in-process), the instance list, the session editor and the settings.
/// </summary>
public sealed class ShellViewModel : ObservableObject, IAsyncDisposable
{
    private readonly DispatcherTimer _ticker;

    private ISupervisorApi? _api;
    private Supervisor? _localSupervisor;
    private AppConfig _config = new();
    private InstanceViewModel? _selectedInstance;
    private string _connectionText = "Connecting…";
    private string _claudeInfo = "";
    private bool _isConnected;
    private int _selectedTabIndex;
    private AvailableUpdate? _availableUpdate;
    private bool _isCheckingUpdates;
    private bool _isInstallingUpdate;
    private double _updateProgress;
    private bool _isUpdateProgressIndeterminate;
    private string _updateStatusText = "";
    private bool _isRefreshing;
    private Task? _refreshInFlight;
    private bool _refreshRequestedAgain;
    private readonly HashSet<string> _trustPromptedIds = new(StringComparer.OrdinalIgnoreCase);

    public ShellViewModel()
    {
        Editor = new SessionEditorViewModel(() => _config);
        Editor.LoadNew();
        Hosting = new HostingViewModel();
        Theme = new ThemeEditorViewModel();
        Login = new InteractiveLoginHost(
            () => _config,
            (directory, arguments, executable, environment) =>
                MainWindow.Current?.OpenInteractiveTerminal(directory, arguments, executable, environment));

        Environments = new EnvironmentsViewModel(
            () => Instances.Select(i => i.Snapshot).ToList(),
            () => _config.Sessions,
            id => _api?.StopInstanceAsync(id) ?? Task.CompletedTask,
            () => Login.StartLoginAsync(ProductIds.Claude));

        RefreshCommand = new RelayCommand(_ => RefreshAsync());
        ReconnectCommand = new RelayCommand(_ => ConnectAsync(force: true));
        StartCommand = new RelayCommand(p => WithInstance(p, "start", "Start requested…", id => _api!.StartInstanceAsync(id)), allowConcurrent: true);
        StopCommand = new RelayCommand(p => WithInstance(p, "stop", "Stopping…", id => _api!.StopInstanceAsync(id)), allowConcurrent: true);
        RestartCommand = new RelayCommand(p => WithInstance(p, "restart", "Restarting — stopping…", id => _api!.RestartInstanceAsync(id)), allowConcurrent: true);
        SignInCommand = new RelayCommand(p => SignInAsync(p), allowConcurrent: true);
        TrustCommand = new RelayCommand(p => TrustInstanceAsync(p as InstanceViewModel), allowConcurrent: true);
        NewSessionCommand = new RelayCommand(_ =>
        {
            Editor.LoadNew();
            SelectedTabIndex = 1;
        });
        EditSessionCommand = new RelayCommand(p =>
        {
            if (p is InstanceViewModel vm && vm.Config is not null)
                Editor.LoadFrom(vm.Config);
            SelectedTabIndex = 1;
        });
        SaveSessionCommand = new RelayCommand(_ => SaveSessionAsync());
        DeleteSessionCommand = new RelayCommand(_ => DeleteSessionAsync());
        OpenSessionUrlCommand = new RelayCommand(p =>
        {
            if (p is string url && !string.IsNullOrWhiteSpace(url))
                OpenUrl(url);
        });
        OpenLogFolderCommand = new RelayCommand(_ => OpenUrl(ConfigStore.LogDirectory));
        OpenConfigCommand = new RelayCommand(_ => OpenUrl(new ConfigStore().Path));
        SaveSettingsCommand = new RelayCommand(_ => SaveSettingsAsync());
        UpdateCommand = new RelayCommand(_ => HandleUpdateButtonAsync());

        _ticker = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _ticker.Tick += (_, _) =>
        {
            foreach (var instance in Instances)
                instance.Update(instance.Snapshot, instance.Config);
        };
        _ticker.Start();
    }

    public ObservableCollection<InstanceViewModel> Instances { get; } = new();

    public SessionEditorViewModel Editor { get; }

    public HostingViewModel Hosting { get; }

    public ThemeEditorViewModel Theme { get; }

    public EnvironmentsViewModel Environments { get; }

    /// <summary>Product-agnostic interactive sign-in host.</summary>
    public InteractiveLoginHost Login { get; }

    /// <summary>Shown next to the LiveClaude title in the header.</summary>
    public string AppVersion => $"(v{Views.AppInfo.Version})";

    public bool HasUpdateAvailable => _availableUpdate is not null;

    public bool IsInstallingUpdate
    {
        get => _isInstallingUpdate;
        private set
        {
            if (SetProperty(ref _isInstallingUpdate, value))
                OnPropertyChanged(nameof(UpdateButtonText));
        }
    }

    public double UpdateProgress
    {
        get => _updateProgress;
        private set => SetProperty(ref _updateProgress, value);
    }

    public bool IsUpdateProgressIndeterminate
    {
        get => _isUpdateProgressIndeterminate;
        private set => SetProperty(ref _isUpdateProgressIndeterminate, value);
    }

    public string UpdateButtonText => _isInstallingUpdate
        ? "Updating…"
        : (_availableUpdate is not null
            ? $"Update to v{_availableUpdate.Version.ToString(3)}"
            : (_isCheckingUpdates ? "Checking…" : "Check updates"));

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public ISupervisorApi? Api => _api;

    public AppConfig Config => _config;

    public InstanceViewModel? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (SetProperty(ref _selectedInstance, value) && value?.Config is not null)
                Editor.LoadFrom(value.Config);
        }
    }

    public string ConnectionText
    {
        get => _connectionText;
        private set => SetProperty(ref _connectionText, value);
    }

    public string ClaudeInfo
    {
        get => _claudeInfo;
        private set => SetProperty(ref _claudeInfo, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set => SetProperty(ref _isConnected, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
                OnPropertyChanged(nameof(RefreshButtonText));
        }
    }

    public string RefreshButtonText => IsRefreshing ? "Refreshing…" : "Refresh";

    public OperationState SessionOperation { get; } = new();

    public OperationState SettingsOperation { get; } = new();

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    #region Settings surface

    public IReadOnlyList<CliSource> CliSources { get; } = Enum.GetValues<CliSource>();

    public CliSource ClaudeCliSource
    {
        get => _config.Products.Claude.EffectiveSource;
        set => SetCliSource(_config.Products.Claude, value);
    }

    public CliSource CursorCliSource
    {
        get => _config.Products.Cursor.EffectiveSource;
        set => SetCliSource(_config.Products.Cursor, value);
    }

    public CliSource AntigravityCliSource
    {
        get => _config.Products.Antigravity.EffectiveSource;
        set => SetCliSource(_config.Products.Antigravity, value);
    }

    public CliSource CodexCliSource
    {
        get => _config.Products.Codex.EffectiveSource;
        set => SetCliSource(_config.Products.Codex, value);
    }

    private void SetCliSource(CliProductSettings settings, CliSource source,
        [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        settings.Source = source;
        if (source == CliSource.Automatic)
        {
            settings.Path = null;
            OnPropertyChanged(nameof(ClaudePath));
            OnPropertyChanged(nameof(CursorPath));
            OnPropertyChanged(nameof(AntigravityPath));
            OnPropertyChanged(nameof(CodexPath));
        }

        OnPropertyChanged(propertyName);
    }

    public string ClaudePath
    {
        get => _config.Products.Claude.Path ?? "";
        set
        {
            var settings = _config.Products.Claude;
            settings.Path = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (settings.Path is not null)
                settings.Source = CliSource.External;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ClaudeCliSource));
        }
    }

    public string CursorPath
    {
        get => _config.Products.Cursor.Path ?? "";
        set
        {
            var settings = _config.Products.Cursor;
            settings.Path = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (settings.Path is not null)
                settings.Source = CliSource.External;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CursorCliSource));
        }
    }

    public string CursorApiKeyPath
    {
        get => _config.Products.Cursor.ApiKeyPath ?? "";
        set
        {
            _config.Products.Cursor.ApiKeyPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            OnPropertyChanged();
        }
    }

    public string CursorAuthTokenFile
    {
        get => _config.Products.Cursor.AuthTokenFile ?? "";
        set
        {
            _config.Products.Cursor.AuthTokenFile = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            OnPropertyChanged();
        }
    }

    public bool CursorAutoPatchWindowsSqlite
    {
        get => _config.Products.Cursor.AutoPatchWindowsSqlite;
        set { _config.Products.Cursor.AutoPatchWindowsSqlite = value; OnPropertyChanged(); }
    }

    public string CodexPath
    {
        get => _config.Products.Codex.Path ?? "";
        set
        {
            var settings = _config.Products.Codex;
            settings.Path = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (settings.Path is not null)
                settings.Source = CliSource.External;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CodexCliSource));
        }
    }

    public bool CodexDeviceLogin
    {
        get => _config.Products.Codex.DeviceLogin;
        set { _config.Products.Codex.DeviceLogin = value; OnPropertyChanged(); }
    }


    public string AntigravityPath
    {
        get => _config.Products.Antigravity.Path ?? "";
        set
        {
            var settings = _config.Products.Antigravity;
            settings.Path = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (settings.Path is not null)
                settings.Source = CliSource.External;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AntigravityCliSource));
        }
    }

    public int BackoffInitialSeconds
    {
        get => _config.Backoff.InitialSeconds;
        set { _config.Backoff.InitialSeconds = Math.Max(1, value); OnPropertyChanged(); }
    }

    public int BackoffMaxSeconds
    {
        get => _config.Backoff.MaxSeconds;
        set { _config.Backoff.MaxSeconds = Math.Max(1, value); OnPropertyChanged(); }
    }

    public int BackoffMaxRestarts
    {
        get => _config.Backoff.MaxRestarts;
        set { _config.Backoff.MaxRestarts = Math.Max(0, value); OnPropertyChanged(); }
    }

    public int LogMaxSizeMb
    {
        get => _config.LogMaxSizeMb;
        set { _config.LogMaxSizeMb = Math.Clamp(value, 1, 512); OnPropertyChanged(); }
    }

    public int HealthCheckSeconds
    {
        get => _config.HealthCheckSeconds;
        set { _config.HealthCheckSeconds = Math.Clamp(value, 5, 3600); OnPropertyChanged(); }
    }

    public int LogTailLines
    {
        get => _config.LogTailLines;
        set { _config.LogTailLines = Math.Clamp(value, 100, 10000); OnPropertyChanged(); }
    }

    public bool UsePseudoConsole
    {
        get => _config.UsePseudoConsole;
        set { _config.UsePseudoConsole = value; OnPropertyChanged(); }
    }

    public double BackoffMultiplier
    {
        get => _config.Backoff.Multiplier;
        set { _config.Backoff.Multiplier = Math.Clamp(value, 1.0, 10.0); OnPropertyChanged(); }
    }

    public int BackoffResetAfterHealthySeconds
    {
        get => _config.Backoff.ResetAfterHealthySeconds;
        set { _config.Backoff.ResetAfterHealthySeconds = Math.Clamp(value, 10, 3600); OnPropertyChanged(); }
    }

    public int GracefulStopSeconds
    {
        get => _config.GracefulStopSeconds;
        set { _config.GracefulStopSeconds = Math.Clamp(value, 1, 120); OnPropertyChanged(); }
    }

    public bool TrackEnvironments
    {
        get => _config.Products.Claude.TrackEnvironments;
        set { _config.Products.Claude.TrackEnvironments = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowEnvironmentsTab)); }
    }

    /// <summary>Environments API is Claude-only; hide the tab when nothing Claude-related is configured.</summary>
    public bool ShowEnvironmentsTab =>
        _config.Products.Claude.TrackEnvironments ||
        _config.Sessions.Any(s => string.Equals(s.ProductId, ProductIds.Claude, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<DiscoveredCli> DetectedClaudeInstalls { get; private set; } = [];

    public IReadOnlyList<DiscoveredCli> DetectedCursorInstalls { get; private set; } = [];

    public IReadOnlyList<DiscoveredCli> DetectedCodexInstalls { get; private set; } = [];

    public IReadOnlyList<DiscoveredCli> DetectedAntigravityInstalls { get; private set; } = [];

    #endregion

    #region Commands

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand RestartCommand { get; }
    public RelayCommand NewSessionCommand { get; }
    public RelayCommand EditSessionCommand { get; }
    public RelayCommand SaveSessionCommand { get; }
    public RelayCommand DeleteSessionCommand { get; }
    public RelayCommand OpenSessionUrlCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand OpenConfigCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand SignInCommand { get; }
    public RelayCommand TrustCommand { get; }
    public RelayCommand UpdateCommand { get; }

    #endregion

    /// <summary>Connects to a running supervisor, falling back to an in-process one.</summary>
    public async Task ConnectAsync(bool force = false, Action<string, double?>? onProgress = null)
    {
        if (_api is not null && force)
        {
            await _api.DisposeAsync();
            _api = null;

            if (_localSupervisor is not null)
            {
                await _localSupervisor.DisposeAsync();
                _localSupervisor = null;
            }
        }

        if (_api is not null)
            return;

        ConfigStore.EnsureDirectories();
        onProgress?.Invoke("Connecting to supervisor…", 15);

        var client = new IpcSupervisorClient();
        if (await client.TryConnectAsync(TimeSpan.FromSeconds(2)))
        {
            _api = client;
            client.StartAutoReconnect(TimeSpan.FromSeconds(10));
        }
        else
        {
            await client.DisposeAsync();
            onProgress?.Invoke("Starting local supervisor…", 35);

            _localSupervisor = new Supervisor(new ConfigStore(), host: "in-process (app)");
            await _localSupervisor.StartAsync();
            _api = new LocalSupervisorApi(_localSupervisor);
        }

        _api.StatusChanged += OnStatusChanged;
        _api.CliInstallProgress += OnCliInstallProgress;
        _api.ConnectionChanged += connected => Dispatcher.UIThread.Post(() =>
        {
            IsConnected = connected;
            if (!connected)
            {
                ConnectionText = "Supervisor disconnected — reconnecting…";
                foreach (var instance in Instances)
                    instance.OnConnectionLost();
            }
            else
            {
                ConnectionText = "Reconnected — refreshing…";
                _ = RefreshAsync();
            }
        });

        IsConnected = true;
        onProgress?.Invoke("Loading sessions and status…", 65);
        await RefreshAsync();
        onProgress?.Invoke("Checking autostart host…", 85);
        await Hosting.RefreshAsync();
        onProgress?.Invoke("Ready", 100);

        _ = CheckForUpdatesAsync(userInitiated: false);
    }

    private void OnCliInstallProgress(CliInstallProgress progress) => Dispatcher.UIThread.Post(() =>
    {
        foreach (var instance in Instances)
            instance.ApplyCliProgress(progress);
    });

    public async Task TrustInstanceAsync(InstanceViewModel? instance)
    {
        if (instance is null || _api is null)
            return;

        var confirmed = await Dialogs.ConfirmAsync(
            $"The directory '{instance.Directory}' is not trusted by {instance.ProductBadge} yet.\n\n" +
            "Do you want LiveClaude to trust this directory and continue?",
            "Trust directory");

        if (!confirmed)
            return;

        var result = await WorkspaceTrust.AcceptAsync(_api, instance.Snapshot);
        if (result.NeedsInteractiveTerminal)
        {
            await Dialogs.ShowInfoAsync(
                $"Automatic trust could not be completed for {instance.ProductBadge}. " +
                "The Terminal tab will open so you can confirm workspace trust directly.",
                "Trust directory");
            MainWindow.Current?.AttachTerminal(instance.Id);
        }
        else
        {
            _ = RefreshAsync();
        }
    }

    /// <summary>
    /// Starts interactive login for a product id, instance, or defaults to Claude.
    /// </summary>
    public Task SignInAsync(object? parameter = null)
    {
        return parameter switch
        {
            InstanceViewModel instance => Login.StartLoginAsync(instance.ProductId, instance.Directory),
            string productId when !string.IsNullOrWhiteSpace(productId) => Login.StartLoginAsync(productId),
            _ => Login.StartLoginAsync(ProductIds.Claude)
        };
    }

    /// <summary>
    /// Names the supervisor's host the way this platform calls it. The supervisor reports the kind it
    /// was registered as ("task", "systemd-user", "launch-daemon"), and the matching provider knows
    /// the words for it.
    /// </summary>
    private static string DescribeHost(string host)
    {
        var platform = PlatformLoader.Current;

        if (string.Equals(host, platform.UserAutostart.Kind, StringComparison.OrdinalIgnoreCase))
            return $"Supervised by the {platform.UserAutostart.DisplayName.ToLowerInvariant()}";

        if (platform.SystemAutostart is { } system &&
            string.Equals(host, system.Kind, StringComparison.OrdinalIgnoreCase))
        {
            return $"Supervised by the {system.DisplayName.ToLowerInvariant()}";
        }

        return "Supervised by this app (no autostart host running)";
    }

    /// <summary>Where the configuration file lives, which differs per platform.</summary>
    public string ConfigPath => new ConfigStore().Path;

    /// <summary>
    /// The Logs tab's subheading. Written here rather than in the markup because it names the log
    /// directory, and that is %ProgramData% on Windows, XDG state on Linux and ~/Library/Logs on macOS.
    /// </summary>
    public string LogsDescription =>
        "Everything the supervised server printed, with escape sequences stripped. " +
        $"Full files live under {ConfigStore.LogDirectory}.";

    public void RefreshCliInstalls() => _ = RefreshCliInstallsAsync();

    public async Task RefreshCliInstallsAsync()
    {
        var configSnapshot = _config;
        var (claude, cursor, codex, antigravity) = await Task.Run(() => (
            ProductHost.TryGet(ProductIds.Claude)?.ListInstalls(configSnapshot) ?? [],
            ProductHost.TryGet(ProductIds.Cursor)?.ListInstalls(configSnapshot) ?? [],
            ProductHost.TryGet(ProductIds.Codex)?.ListInstalls(configSnapshot) ?? [],
            ProductHost.TryGet(ProductIds.Antigravity)?.ListInstalls(configSnapshot) ?? []));

        DetectedClaudeInstalls = claude;
        DetectedCursorInstalls = cursor;
        DetectedCodexInstalls = codex;
        DetectedAntigravityInstalls = antigravity;
        OnPropertyChanged(nameof(DetectedClaudeInstalls));
        OnPropertyChanged(nameof(DetectedCursorInstalls));
        OnPropertyChanged(nameof(DetectedCodexInstalls));
        OnPropertyChanged(nameof(DetectedAntigravityInstalls));
    }

    public Task RefreshAsync()
    {
        if (_api is null)
            return Task.CompletedTask;

        if (_refreshInFlight is not null)
        {
            _refreshRequestedAgain = true;
            return _refreshInFlight;
        }

        _refreshInFlight = RunRefreshLoopAsync();
        return _refreshInFlight;
    }

    private async Task RunRefreshLoopAsync()
    {
        IsRefreshing = true;
        try
        {
            do
            {
                _refreshRequestedAgain = false;
                if (_api is null)
                    break;

                _config = await _api.GetConfigAsync();
                await RefreshCliInstallsAsync();

                var status = await _api.GetStatusAsync();
                OnStatusChanged(status);

                OnPropertyChanged(nameof(ClaudeCliSource));
                OnPropertyChanged(nameof(CursorCliSource));
                OnPropertyChanged(nameof(AntigravityCliSource));
                OnPropertyChanged(nameof(CodexCliSource));
                OnPropertyChanged(nameof(ClaudePath));
                OnPropertyChanged(nameof(CursorPath));
                OnPropertyChanged(nameof(CursorApiKeyPath));
                OnPropertyChanged(nameof(CursorAuthTokenFile));
                OnPropertyChanged(nameof(CursorAutoPatchWindowsSqlite));
                OnPropertyChanged(nameof(CodexPath));
                OnPropertyChanged(nameof(CodexDeviceLogin));
                OnPropertyChanged(nameof(AntigravityPath));
                OnPropertyChanged(nameof(BackoffInitialSeconds));
                OnPropertyChanged(nameof(BackoffMaxSeconds));
                OnPropertyChanged(nameof(BackoffMaxRestarts));
                OnPropertyChanged(nameof(LogMaxSizeMb));
                OnPropertyChanged(nameof(HealthCheckSeconds));
                OnPropertyChanged(nameof(LogTailLines));
                OnPropertyChanged(nameof(UsePseudoConsole));
                OnPropertyChanged(nameof(BackoffMultiplier));
                OnPropertyChanged(nameof(BackoffResetAfterHealthySeconds));
                OnPropertyChanged(nameof(GracefulStopSeconds));
                OnPropertyChanged(nameof(TrackEnvironments));
                OnPropertyChanged(nameof(ShowEnvironmentsTab));
                Theme.LoadFrom(_config.Theme);
            }
            while (_refreshRequestedAgain);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            ConnectionText = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            IsRefreshing = false;
            _refreshInFlight = null;
        }
    }

    private void OnStatusChanged(SupervisorStatus status) => Dispatcher.UIThread.Post(() =>
    {
        ConnectionText = DescribeHost(status.Host);

        // Lets a hosting card say "running" even when the OS will not let us read its registration
        // back — a task registered by another administrator, a launchd domain we may not print.
        Hosting.ConnectedSupervisorHost = status.Host;

        ClaudeInfo = status.ClaudePath is null
            ? "Claude CLI not found — set the path in Settings"
            : $"{status.ClaudePath}  ({status.ClaudeVersion ?? "version unknown"})";

        var byId = _config.Sessions.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var snapshot in status.Instances)
        {
            byId.TryGetValue(snapshot.Id, out var config);
            var existing = Instances.FirstOrDefault(i => i.Id == snapshot.Id);

            if (existing is null)
            {
                existing = new InstanceViewModel(snapshot, config);
                Instances.Add(existing);
            }
            else
            {
                existing.Update(snapshot, config);
            }

            if (existing.NeedsTrust)
            {
                if (_trustPromptedIds.Add(existing.Id))
                    _ = TrustInstanceAsync(existing);
            }
            else
            {
                _trustPromptedIds.Remove(existing.Id);
            }
        }

        foreach (var stale in Instances.Where(i => status.Instances.All(s => s.Id != i.Id)).ToList())
            Instances.Remove(stale);

        if (SelectedInstance is null)
            SelectedInstance = Instances.FirstOrDefault();
    });

    private async Task SaveSessionAsync()
    {
        if (_api is null || SessionOperation.IsBusy)
            return;

        var session = Editor.ToConfig();
        var name = string.IsNullOrWhiteSpace(session.Name) ? "session" : session.Name;
        var gen = SessionOperation.Begin("save", session.Id, $"Validating '{name}'…", OperationStatus.Running);

        try
        {
            var error = session.Validate()
                        ?? ProductHost.TryGet(session.ProductId)?.Validate(session, _config);
            if (error is null && session.ProductId == ProductIds.Codex && !session.Codex.UseNativeRemoteControl &&
                _config.Sessions.Any(s => s.Id != session.Id && s.Enabled && session.Enabled &&
                                          s.ProductId == ProductIds.Codex && !s.Codex.UseNativeRemoteControl &&
                                          s.Codex.Port == session.Codex.Port))
                error = "Another enabled Codex session uses this port.";

            if (error is not null)
            {
                SessionOperation.Fail(gen, error);
                await Dialogs.ShowWarningAsync(error, "Session not saved");
                return;
            }

            SessionOperation.Advance(gen, OperationStatus.Running, $"Saving '{name}' and applying to supervisor…");
            var saved = await _api.UpsertSessionAsync(session);
            Editor.LoadFrom(saved);
            await RefreshAsync();
            SessionOperation.Complete(gen, $"Saved '{saved.Name}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            SessionOperation.Fail(gen, $"Could not save '{name}': {ex.Message}");
            await Dialogs.ShowWarningAsync(ex.Message, "Session not saved");
        }
    }

    private async Task DeleteSessionAsync()
    {
        if (_api is null || Editor.IsNew || SessionOperation.IsBusy)
            return;

        var name = string.IsNullOrWhiteSpace(Editor.Name) ? "session" : Editor.Name;
        var confirmed = await Dialogs.ConfirmAsync(
            $"Remove '{name}' from LiveClaude?\n\nThe Remote Control server stops; nothing is deleted on disk.",
            "Remove session");

        if (!confirmed)
            return;

        var gen = SessionOperation.Begin("delete", Editor.Id, $"Removing '{name}' and stopping server…", OperationStatus.Running);
        try
        {
            await _api.DeleteSessionAsync(Editor.Id);
            Editor.LoadNew();
            await RefreshAsync();
            SessionOperation.Complete(gen, $"Removed '{name}'.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            SessionOperation.Fail(gen, $"Could not remove '{name}': {ex.Message}");
            await Dialogs.ShowWarningAsync(ex.Message, "Session not removed");
        }
    }

    private async Task SaveSettingsAsync()
    {
        if (_api is null || SettingsOperation.IsBusy)
            return;

        var gen = SettingsOperation.Begin("saveSettings", "settings", "Saving settings and applying to supervisor…", OperationStatus.Running);
        try
        {
            _config.Theme = Theme.ToSettings();
            await _api.SaveSettingsAsync(_config);
            SettingsOperation.Advance(gen, OperationStatus.Running, "Detecting CLI executables…");
            await RefreshAsync();
            SettingsOperation.Complete(gen, "Settings saved and applied.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            SettingsOperation.Fail(gen, $"Could not save settings: {ex.Message}");
            await Dialogs.ShowWarningAsync(ex.Message, "Settings not saved");
        }
    }

    public async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (_isCheckingUpdates || _isInstallingUpdate)
            return;

        _isCheckingUpdates = true;
        if (userInitiated)
            UpdateStatusText = "Checking for updates…";
        OnPropertyChanged(nameof(UpdateButtonText));

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var kind = InstallKindDetector.Detect();
            var checker = new UpdateChecker(http, UpdateChecker.ManifestUrl(), UpdateVersions.Current(), kind);
            _availableUpdate = await checker.CheckAsync();
            OnPropertyChanged(nameof(HasUpdateAvailable));
            OnPropertyChanged(nameof(UpdateButtonText));

            if (_availableUpdate is not null)
            {
                UpdateStatusText = $"v{_availableUpdate.Version.ToString(3)} available";
            }
            else if (userInitiated)
            {
                UpdateStatusText = "Up to date";
                await Dialogs.ShowInfoAsync(
                    $"You are running the latest version (v{Views.AppInfo.Version}).",
                    "Check for updates");
            }
        }
        catch (Exception ex) when (userInitiated)
        {
            await Dialogs.ShowWarningAsync($"Could not check for updates.\n\n{ex.Message}", "Update check");
        }
        catch
        {
            // Background startup check is best-effort.
        }
        finally
        {
            _isCheckingUpdates = false;
            OnPropertyChanged(nameof(UpdateButtonText));
        }
    }

    private async Task HandleUpdateButtonAsync()
    {
        if (_availableUpdate is null)
        {
            await CheckForUpdatesAsync(userInitiated: true);
            return;
        }

        if (_isInstallingUpdate)
            return;

        var update = _availableUpdate;
        var kind = InstallKindDetector.Detect();
        if (kind == InstallKind.None || update.Package is null)
        {
            var notes = update.Manifest.NotesUrl?.ToString()
                        ?? UpdateChecker.ReleaseNotesUrl(UpdateChecker.ManifestUrl()).ToString();
            UpdateStatusText = $"Manual update required: download v{update.Version.ToString(3)} from release notes";
            var open = await Dialogs.ConfirmAsync(
                $"Version v{update.Version.ToString(3)} is available, but this copy is not an installed package.\n\nOpen the release notes in your browser?",
                "Update available");
            if (open)
                OpenUrl(notes);
            return;
        }

        var confirm = await Dialogs.ConfirmAsync(
            $"Download and install LiveClaude v{update.Version.ToString(3)} now?\n\nThe application will close briefly during the update and restart automatically.",
            "Install update");
        if (!confirm)
            return;

        IsInstallingUpdate = true;
        IsUpdateProgressIndeterminate = false;
        UpdateProgress = 0;
        UpdateStatusText = "Downloading update (0%)…";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var dir = UpdateInstaller.DownloadDirectory(update.Version);
            var lastPercent = -1;
            var progress = new Progress<double>(ratio =>
            {
                var pct = (int)Math.Clamp(Math.Round(ratio * 100.0), 0, 100);
                UpdateProgress = ratio * 100.0;
                if (pct != lastPercent)
                {
                    lastPercent = pct;
                    UpdateStatusText = pct >= 100
                        ? "Verifying download (SHA-256)…"
                        : $"Downloading update ({pct}%)…";
                }
            });

            var packagePath = await UpdateInstaller.DownloadAsync(http, update.Package, dir, progress);

            IsUpdateProgressIndeterminate = true;
            UpdateStatusText = "Launching installer — closing LiveClaude…";
            await Task.Delay(150);

            var exeName = OperatingSystem.IsWindows() ? "LiveClaude.exe" : "LiveClaude";
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, exeName);
            var log = Path.Combine(ConfigStore.LogDirectory, $"update-{update.Version.ToString(3)}.log");
            UpdateInstaller.Launch(kind, packagePath, AppContext.BaseDirectory, exe, Environment.ProcessId, log);

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
        }
        catch (Exception ex)
        {
            IsInstallingUpdate = false;
            IsUpdateProgressIndeterminate = false;
            UpdateProgress = 0;
            UpdateStatusText = "";
            await Dialogs.ShowWarningAsync($"Update failed.\n\n{ex.Message}", "Update failed");
        }
    }

    private async Task WithInstance(object? parameter, string operationKind, string initialMessage, Func<string, Task> action)
    {
        var id = parameter as string ?? (parameter as InstanceViewModel)?.Id ?? SelectedInstance?.Id;
        if (id is null || _api is null)
            return;

        var instance = Instances.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        if (instance is null || instance.Operation.IsBusy)
            return;

        var allowed = operationKind switch
        {
            "start" => instance.CanStart,
            "stop" => instance.CanStop,
            "restart" => instance.CanRestart,
            _ => true
        };
        if (!allowed)
            return;

        var gen = instance.Operation.Begin(operationKind, id, initialMessage, OperationStatus.Requested);
        try
        {
            await action(id);

            if (instance.Operation.IsCurrent(gen) && instance.Operation.Status == OperationStatus.Requested)
            {
                var nextMessage = operationKind switch
                {
                    "start" => "Starting…",
                    "stop" => "Stopping…",
                    "restart" => "Restarting…",
                    _ => initialMessage
                };
                instance.Operation.Advance(gen, OperationStatus.Running, nextMessage);
            }

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            instance.Operation.Fail(gen, ex.Message);
        }
    }

    /// <summary>
    /// Opens a path in the file manager or a URL in the browser. Which program that is belongs to the
    /// platform: Explorer, the desktop's own handler, or Finder.
    /// </summary>
    public static void OpenUrl(string target)
    {
        try
        {
            if (Directory.Exists(target) || File.Exists(target))
                PlatformLoader.Current.Shell.Reveal(target);
            else
                PlatformLoader.Current.Shell.OpenUrl(target);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _ = Dialogs.ShowWarningAsync($"Could not open '{target}'.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _ticker.Stop();

        if (_api is not null)
            await _api.DisposeAsync();

        if (_localSupervisor is not null)
        {
            await _localSupervisor.StopAllAsync();
            await _localSupervisor.DisposeAsync();
        }
    }
}
