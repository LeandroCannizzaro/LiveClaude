using System.Collections.Concurrent;
using LiveClaude.Abstractions;
using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LiveClaude.Core.Supervision;

/// <summary>Describes who is currently supervising: a system service, a user-session host, or the app.</summary>
public sealed class SupervisorStatus
{
    public string Host { get; set; } = "";
    public string Version { get; set; } = "";
    public string? ClaudePath { get; set; }
    public string? ClaudeVersion { get; set; }
    public bool PseudoConsoleSupported { get; set; }

    /// <summary>The operating system the supervisor runs on, as the platform assembly describes it.</summary>
    public string Platform { get; set; } = "";

    /// <summary>
    /// True when the supervisor process owns a console and that breaks terminal capture. Only
    /// Windows has this rule: it gives the console to every child, the pseudo console is then
    /// ignored and no output can be captured, so the host has to be a windowless process.
    /// </summary>
    public bool HostOwnsConsole { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public List<InstanceSnapshot> Instances { get; set; } = new();
}

/// <summary>
/// Owns every supervised instance and keeps them in sync with the configuration file. Hosted by
/// whatever the platform registers for autostart, or in-process by the desktop app.
/// </summary>
public sealed class Supervisor : IAsyncDisposable
{
    private readonly ConfigStore _store;
    private readonly ILogger<Supervisor> _logger;
    private readonly ConcurrentDictionary<string, SupervisedInstance> _instances = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _reconcileLock = new(1, 1);
    private readonly object _configWriteGate = new();

    private AppConfig _config;

    public Supervisor(ConfigStore? store = null, ILogger<Supervisor>? logger = null, string host = "app")
    {
        _store = store ?? new ConfigStore();
        _logger = logger ?? NullLogger<Supervisor>.Instance;
        _config = _store.Load();
        Host = host;
        StartedUtc = DateTimeOffset.UtcNow;
        ManagedCli.ProgressChanged += OnManagedCliProgress;
    }

    public string Host { get; }

    public DateTimeOffset StartedUtc { get; }

    public ConfigStore Store => _store;

    public AppConfig Config => _config;

    public event Action<SupervisorStatus>? StatusChanged;

    public event Action<string, string>? TerminalOutput;

    public event Action<CliInstallProgress>? CliInstallProgress;

    private void OnManagedCliProgress(CliInstallProgress progress) =>
        CliInstallProgress?.Invoke(progress);

    public SupervisorStatus GetStatus()
    {
        var claude = ProductHost.TryGet(ProductIds.Claude);
        var claudePath = claude?.ResolveExecutable(_config);
        var claudeVersion = claudePath is null
            ? null
            : claude?.ListInstalls(_config).FirstOrDefault(i =>
                string.Equals(i.Path, claudePath, StringComparison.OrdinalIgnoreCase))?.Version;

        return new SupervisorStatus
        {
            Host = Host,
            Version = typeof(Supervisor).Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
            ClaudePath = claudePath,
            ClaudeVersion = claudeVersion,
            Platform = PlatformLoader.Current.DisplayName,
            PseudoConsoleSupported = PlatformLoader.Current.Pty.IsSupported,
            HostOwnsConsole = PlatformLoader.Current.Pty.HostOwnsConsole,
            StartedUtc = StartedUtc,
            Instances = _instances.Values
                .Select(i => i.Snapshot())
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    /// <summary>Loads the configuration, creates every instance and starts the ones marked auto-start.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ConfigStore.EnsureDirectories();
        _config = _store.Load();

        foreach (var product in ProductHost.All)
        {
            var path = product.ResolveExecutable(_config);
            var used = _config.Sessions.Any(s => string.Equals(product.Id, s.ProductId, StringComparison.OrdinalIgnoreCase));

            // A missing CLI only matters for a product some session actually runs.
            if (path is null && !used)
                _logger.LogInformation("{Product} CLI not found (no session uses it).", product.DisplayName);
            else if (path is null && ManagedCli.IsAvailable(product.Id) &&
                     _config.Products.ForProduct(product.Id)?.EffectiveSource != CliSource.External)
                _logger.LogInformation("The managed {Product} CLI will be installed when a session needs it.", product.DisplayName);
            else if (path is null)
                _logger.LogWarning("{Product} CLI not found. Set the path in Settings → Products.", product.DisplayName);
            else
                _logger.LogInformation("Using {Product} CLI at {Path}.", product.DisplayName, path);
        }

        await ReconcileAsync(_config, startAutoStart: true, ct).ConfigureAwait(false);
    }

    public async Task StopAllAsync()
    {
        foreach (var instance in _instances.Values)
            await instance.StopAsync().ConfigureAwait(false);

        RaiseStatus();
    }

    /// <summary>Applies a configuration: adds, updates and removes instances, restarting what changed.</summary>
    public async Task ReconcileAsync(AppConfig config, bool startAutoStart = false, CancellationToken ct = default)
    {
        await _reconcileLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _config = config;

            foreach (var session in config.Sessions)
            {
                if (_instances.TryGetValue(session.Id, out var existing))
                {
                    existing.UpdateRuntime(config);
                    var needsRestart = existing.UpdateConfig(session);

                    if (!session.Enabled)
                        await existing.StopAsync().ConfigureAwait(false);
                    else if (needsRestart && existing.IsRunning)
                        await existing.RestartAsync().ConfigureAwait(false);
                    else if (startAutoStart && existing.ShouldStartWithSupervisor && !existing.IsRunning)
                        await existing.StartAsync().ConfigureAwait(false);
                }
                else
                {
                    var instance = new SupervisedInstance(session, config, _logger);
                    instance.Changed += _ => RaiseStatus();
                    instance.Output += (id, data) => TerminalOutput?.Invoke(id, data);
                    _instances[session.Id] = instance;

                    if (startAutoStart && instance.ShouldStartWithSupervisor)
                        await instance.StartAsync().ConfigureAwait(false);
                }
            }

            var removed = _instances.Keys
                .Where(id => config.Sessions.All(s => !string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            foreach (var id in removed)
            {
                if (_instances.TryRemove(id, out var instance))
                    await instance.DisposeAsync().ConfigureAwait(false);
            }

            RaiseStatus();
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    public async Task<SessionConfig> UpsertSessionAsync(SessionConfig session, CancellationToken ct = default)
    {
        AppConfig config;
        lock (_configWriteGate)
        {
            config = _store.Load();
            var index = config.Sessions.FindIndex(s => string.Equals(s.Id, session.Id, StringComparison.OrdinalIgnoreCase));
            if (ProductHost.TryGet(session.ProductId) is ISessionProvisioning provisioning)
            {
                session = session.Clone();
                var previous = index >= 0 ? config.Sessions[index] : null;
                provisioning.PrepareSession(session, previous, Path.GetDirectoryName(Path.GetFullPath(_store.Path))!);
            }

            if (index >= 0)
                config.Sessions[index] = session;
            else
                config.Sessions.Add(session);
            _store.Save(config);
        }
        await ReconcileAsync(config, startAutoStart: false, ct).ConfigureAwait(false);
        return session;
    }

    public async Task DeleteSessionAsync(string id, CancellationToken ct = default)
    {
        var config = _store.Load();
        config.Sessions.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        _store.Save(config);

        if (_instances.TryRemove(id, out var instance))
            await instance.DisposeAsync().ConfigureAwait(false);

        new InstanceStateStore().Delete(id);
        await ReconcileAsync(config, startAutoStart: false, ct).ConfigureAwait(false);
    }

    public async Task SaveSettingsAsync(AppConfig config, CancellationToken ct = default)
    {
        var current = _store.Load();
        current.Products = config.Products.Clone();
        current.HealthCheckSeconds = config.HealthCheckSeconds;
        current.LogTailLines = config.LogTailLines;
        current.LogMaxSizeMb = config.LogMaxSizeMb;
        current.UsePseudoConsole = config.UsePseudoConsole;
        current.GracefulStopSeconds = config.GracefulStopSeconds;
        current.Backoff = config.Backoff;
        current.Theme = (config.Theme ?? new ThemeSettings()).Clone();
        current.Version = ConfigMigration.CurrentVersion;
        _store.Save(current);
        await ReconcileAsync(current, startAutoStart: false, ct).ConfigureAwait(false);
    }

    public Task StartInstanceAsync(string id) =>
        ApplyRunRequestAsync(id, true, instance => instance.StartAsync());

    public Task StopInstanceAsync(string id) =>
        ApplyRunRequestAsync(id, false, instance => instance.StopAsync());

    public Task RestartInstanceAsync(string id) =>
        ApplyRunRequestAsync(id, true, instance => instance.RestartAsync());

    private async Task ApplyRunRequestAsync(string id, bool running, Func<SupervisedInstance, Task> apply)
    {
        SupervisedInstance? instance;
        await _reconcileLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_instances.TryGetValue(id, out instance))
            {
                if (!running || instance.Config.Enabled)
                    instance.RememberRunRequest(running);
            }
        }
        finally
        {
            _reconcileLock.Release();
        }

        if (instance is not null)
            await instance.RunCommandAsync(() => apply(instance)).ConfigureAwait(false);
    }

    public void SendInput(string id, string text)
    {
        if (_instances.TryGetValue(id, out var instance))
            instance.WriteInput(text);
    }

    public void Resize(string id, int columns, int rows)
    {
        if (_instances.TryGetValue(id, out var instance))
            instance.Resize((short)columns, (short)rows);
    }

    public IReadOnlyList<string> GetLogTail(string id, int lines) =>
        _instances.TryGetValue(id, out var instance) ? instance.LogTail(lines) : [];

    /// <summary>Terminal bytes buffered for this instance, so a client that attaches sees the current screen.</summary>
    public string GetRecentTerminalOutput(string id) =>
        _instances.TryGetValue(id, out var instance) ? instance.RecentTerminalOutput : "";

    private void RaiseStatus() => StatusChanged?.Invoke(GetStatus());

    public async ValueTask DisposeAsync()
    {
        ManagedCli.ProgressChanged -= OnManagedCliProgress;

        foreach (var instance in _instances.Values)
            await instance.DisposeAsync().ConfigureAwait(false);

        _instances.Clear();
        _reconcileLock.Dispose();
    }
}
