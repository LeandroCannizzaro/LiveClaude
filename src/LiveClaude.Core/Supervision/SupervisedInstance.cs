using System.Text;
using LiveClaude.Abstractions;
using LiveClaude.Core.Claude;
using LiveClaude.Core.Config;
using LiveClaude.Core.Logging;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using Microsoft.Extensions.Logging;

namespace LiveClaude.Core.Supervision;

/// <summary>
/// One supervised agent process: owns its pseudo console, restarts it with backoff when it dies,
/// and exposes both the live terminal stream and a stripped log tail. Product-specific launch and
/// output interpretation come from <see cref="IAgentProduct"/>.
/// </summary>
public sealed class SupervisedInstance : IAsyncDisposable
{
    private readonly ILogger _logger;
    private readonly InstanceStateStore _stateStore;
    private readonly RollingLogWriter _log;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly Queue<string> _tail = new();
    private readonly StringBuilder _recentOutput = new();

    private AppConfig _appConfig;
    private SessionConfig _config;
    private IAgentProduct _product;
    private IOutputInterpreter _interpreter;
    private BackoffPolicy _backoff;
    private PersistedInstanceState _state;

    private CancellationTokenSource? _loopCts;
    private Task? _loop;
    private IPtyProcess? _pty;
    private short _columns = 140;
    private short _rows = 40;

    // Snapshot fields
    private InstanceState _stateValue = InstanceState.Stopped;
    private DateTimeOffset? _startedUtc;
    private DateTimeOffset? _lastExitUtc;
    private int? _lastExitCode;
    private DateTimeOffset? _nextRetryUtc;
    private string? _sessionUrl;
    private string? _lastOutput;
    private string? _attentionReason;
    private OutputSignal _attentionSignal = OutputSignal.None;
    private string? _lastError;
    private string? _statusDetail;
    private double? _progressPercent;
    private int _restartCount;
    private string? _environmentId;
    private int _environmentLookupStarted;
    private List<WorktreeInfo> _worktrees = new();

    public SupervisedInstance(
        SessionConfig config,
        AppConfig appConfig,
        ILogger logger,
        InstanceStateStore? stateStore = null)
    {
        _config = config;
        _appConfig = appConfig;
        _product = ProductHost.Get(config.ProductId);
        _interpreter = _product.CreateOutputInterpreter();
        _logger = logger;
        _stateStore = stateStore ?? new InstanceStateStore();
        _state = _stateStore.Load(config.Id);
        _backoff = new BackoffPolicy(appConfig.Backoff);
        _log = new RollingLogWriter(
            Path.Combine(ConfigStore.LogDirectory, $"{Sanitize(config.Name)}-{config.Id[..6]}.log"),
            appConfig.LogMaxSizeMb);

        if (!config.Enabled)
            _stateValue = InstanceState.Disabled;
    }

    public string Id => _config.Id;

    public SessionConfig Config
    {
        get { lock (_gate) return _config; }
    }

    public bool IsRunning => _loop is { IsCompleted: false };

    internal bool ShouldStartWithSupervisor
    {
        get { lock (_gate) return _config.Enabled && (_state.RequestedRunning ?? _config.AutoStart); }
    }

    internal void RememberRunRequest(bool? running)
    {
        lock (_gate)
        {
            if (_state.RequestedRunning == running)
                return;
            var previous = _state.RequestedRunning;
            _state.RequestedRunning = running;
            try { _stateStore.SaveRequired(_config.Id, _state); }
            catch
            {
                _state.RequestedRunning = previous;
                throw;
            }
        }
    }

    /// <summary>Raised whenever the snapshot changes in a way the UI should see.</summary>
    public event Action<SupervisedInstance>? Changed;

    /// <summary>Raw pseudo-console output, escape sequences included, for the embedded terminal.</summary>
    public event Action<string, string>? Output;

    public InstanceSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new InstanceSnapshot
            {
                Id = _config.Id,
                Name = _config.Name,
                Directory = _config.Directory,
                ProductId = _config.ProductId,
                ProductDisplayName = _product.DisplayName,
                State = _stateValue,
                ProcessId = _pty is { HasExited: false } p ? p.ProcessId : null,
                StartedUtc = _startedUtc,
                LastExitUtc = _lastExitUtc,
                LastExitCode = _lastExitCode,
                RestartCount = _restartCount,
                NextRetryUtc = _nextRetryUtc,
                SessionUrl = _sessionUrl ?? _state.LastSessionUrl,
                EnvironmentId = _environmentId,
                LastOutput = _lastOutput,
                AttentionReason = _attentionReason,
                AttentionSignal = _attentionSignal,
                LastError = _lastError,
                StatusDetail = _statusDetail,
                ProgressPercent = _progressPercent,
                Worktrees = _worktrees
            };
        }
    }

    public IReadOnlyList<string> LogTail(int lines)
    {
        lock (_gate)
        {
            if (_tail.Count >= lines)
                return _tail.TakeLast(lines).ToArray();
        }

        return _log.Tail(lines);
    }

    /// <summary>The recent raw terminal bytes, replayed to a client that attaches mid-session.</summary>
    public string RecentTerminalOutput
    {
        get { lock (_gate) return _recentOutput.ToString(); }
    }

    public void UpdateRuntime(AppConfig appConfig)
    {
        lock (_gate)
        {
            _appConfig = appConfig;
            _backoff = new BackoffPolicy(appConfig.Backoff);
        }
    }

    /// <summary>Applies a new configuration. Returns true when the change requires a restart.</summary>
    public bool UpdateConfig(SessionConfig config)
    {
        lock (_gate)
        {
            var needsRestart = RequiresRestart(_config, config);
            if (_config.AutoStart != config.AutoStart)
                RememberRunRequest(null);
            _config = config;
            _product = ProductHost.Get(config.ProductId);
            _interpreter = _product.CreateOutputInterpreter();
            if (!config.Enabled)
                _stateValue = InstanceState.Disabled;
            else if (_stateValue == InstanceState.Disabled)
                _stateValue = InstanceState.Stopped;
            return needsRestart;
        }
    }

    internal async Task RunCommandAsync(Func<Task> command)
    {
        await _commandLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await command().ConfigureAwait(false);
        }
        finally
        {
            _commandLock.Release();
        }
    }

    public Task StartAsync()
    {
        lock (_gate)
        {
            if (_loop is { IsCompleted: false })
                return Task.CompletedTask;

            if (!_config.Enabled)
            {
                _stateValue = InstanceState.Disabled;
                _statusDetail = null;
                _progressPercent = null;
                Notify();
                return Task.CompletedTask;
            }

            _stateValue = InstanceState.Starting;
            _nextRetryUtc = null;
            _lastError = null;
            _attentionSignal = OutputSignal.None;
            _attentionReason = null;
            _statusDetail = "Starting…";
            _progressPercent = null;

            _loopCts = new CancellationTokenSource();
            _loop = Task.Run(() => RunLoopAsync(_loopCts.Token));
        }

        Notify();
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;

        lock (_gate)
        {
            cts = _loopCts;
            loop = _loop;
            if (loop is { IsCompleted: false })
            {
                _stateValue = InstanceState.Stopping;
                _statusDetail = "Stopping gracefully…";
                _progressPercent = null;
            }
        }

        if (loop is { IsCompleted: false })
            Notify();

        // Cancelling makes the run loop stop the server with Ctrl+C (see ShutdownAsync) instead of
        // killing it, so the CLI deregisters its bridge environment on the way out.
        cts?.Cancel();

        if (loop is not null)
        {
            var budget = TimeSpan.FromSeconds(Math.Max(5, _appConfig.GracefulStopSeconds) + 8);
            try
            {
                await loop.WaitAsync(budget).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                _logger.LogWarning("Instance {Name} did not stop within {Seconds}s.", _config.Name, budget.TotalSeconds);
                lock (_gate)
                    _pty?.Kill();
            }
        }

        lock (_gate)
        {
            _loop = null;
            _loopCts?.Dispose();
            _loopCts = null;
            _stateValue = _config.Enabled ? InstanceState.Stopped : InstanceState.Disabled;
            _nextRetryUtc = null;
            _attentionReason = null;
            _attentionSignal = OutputSignal.None;
            _statusDetail = null;
            _progressPercent = null;
        }

        Notify();
    }

    public async Task RestartAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _backoff.Reset();
        await StartAsync().ConfigureAwait(false);
    }

    public void WriteInput(string text)
    {
        IPtyProcess? pty;
        lock (_gate)
            pty = _pty;

        try
        {
            pty?.Write(text);
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Writing to {Name} failed.", _config.Name);
        }
    }

    public void Resize(short columns, short rows)
    {
        lock (_gate)
        {
            _columns = columns;
            _rows = rows;
            _pty?.Resize(columns, rows);
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var validationError = Config.Validate()
                                  ?? _product.Validate(Config, _appConfig);
            if (validationError is not null)
            {
                SetFailed(validationError);
                return;
            }

            int exitCode;

            try
            {
                exitCode = await RunOnceAsync(ct).ConfigureAwait(false);
            }
            catch (ProductStartException ex)
            {
                if (ex.Signal == OutputSignal.None)
                {
                    SetFailed(ex.Message);
                }
                else
                {
                    lock (_gate)
                    {
                        _stateValue = InstanceState.NeedsAttention;
                        _attentionSignal = ex.Signal;
                        _attentionReason = ex.Message;
                        _statusDetail = null;
                        _progressPercent = null;
                    }

                    Notify();
                }

                return;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Write($"[supervisor] launch failed: {ex.Message}");
                _logger.LogError(ex, "Launching instance {Name} failed.", Config.Name);
                lock (_gate)
                {
                    _lastError = ex.Message;
                    _stateValue = InstanceState.Backoff;
                    _statusDetail = null;
                    _progressPercent = null;
                }
                exitCode = -1;
            }

            TimeSpan uptime;
            lock (_gate)
            {
                uptime = _startedUtc is { } startedAt ? DateTimeOffset.UtcNow - startedAt : TimeSpan.Zero;
                _lastExitUtc = DateTimeOffset.UtcNow;
                _lastExitCode = exitCode;
                _startedUtc = null;
                _state.LastStopUtc = DateTimeOffset.UtcNow;
                _state.LastSessionUrl = _sessionUrl ?? _state.LastSessionUrl;
                _stateStore.Save(_config.Id, _state);
            }

            if (ct.IsCancellationRequested)
                break;

            var delay = _backoff.OnExit(uptime);
            _restartCount++;
            _log.Write($"[supervisor] exited with code {exitCode} after {uptime.TotalSeconds:F0}s; restarting in {delay.TotalSeconds:F0}s (attempt {_backoff.ConsecutiveFailures}).");

            if (_backoff.GiveUp)
            {
                SetFailed($"Gave up after {_backoff.ConsecutiveFailures} failed restarts. Check the logs.");
                return;
            }

            lock (_gate)
            {
                _stateValue = InstanceState.Backoff;
                _nextRetryUtc = DateTimeOffset.UtcNow + delay;
                _statusDetail = null;
                _progressPercent = null;
            }

            Notify();

            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        lock (_gate)
        {
            _stateValue = Config.Enabled ? InstanceState.Stopped : InstanceState.Disabled;
            _nextRetryUtc = null;
            _statusDetail = null;
            _progressPercent = null;
        }

        Notify();
    }

    private async Task EnsureCliAsync(IAgentProduct product, AppConfig appConfig, CancellationToken ct)
    {
        var error = await ManagedCli.EnsureAvailableAsync(
            product,
            appConfig,
            message => _log.Write($"[supervisor] {message}"),
            progress =>
            {
                lock (_gate)
                {
                    if (_stateValue != InstanceState.Stopping)
                        _stateValue = InstanceState.Starting;
                    _lastError = null;
                    _attentionSignal = OutputSignal.None;
                    _attentionReason = null;
                    _statusDetail = progress.Phase == CliInstallPhase.Available ? $"Starting {product.DisplayName}…" : progress.Message;
                    _progressPercent = progress.Phase == CliInstallPhase.Downloading ? progress.ProgressPercent : null;
                }

                Notify();
            },
            ct).ConfigureAwait(false);

        if (error is not null)
        {
            _log.Write($"[supervisor] {error}");
            throw new ProductStartException(error);
        }

        lock (_gate)
        {
            if (_stateValue == InstanceState.Starting)
            {
                _statusDetail = $"Starting {product.DisplayName}…";
                _progressPercent = null;
            }
        }
        Notify();
    }

    private async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var config = Config;
        var product = _product;
        var appConfig = _appConfig;

        await EnsureCliAsync(product, appConfig, ct).ConfigureAwait(false);
        try
        {
            await product.EnsureReadyAsync(config, appConfig, _logger, ct).ConfigureAwait(false);
        }
        catch (CliCompatibilityException) when (
            appConfig.Products.ForProduct(product.Id)?.EffectiveSource == CliSource.Automatic &&
            ManagedCli.IsAvailable(product.Id) &&
            product.ResolveExecutable(appConfig) is { } executable &&
            !ManagedCli.IsManaged(product.Id, executable))
        {
            _log.Write($"[supervisor] {product.DisplayName} CLI at {executable} is incompatible. Switching to the managed CLI.");
            appConfig = appConfig.Clone();
            appConfig.Products.ForProduct(product.Id)!.Source = CliSource.Managed;
            await EnsureCliAsync(product, appConfig, ct).ConfigureAwait(false);
            await product.EnsureReadyAsync(config, appConfig, _logger, ct).ConfigureAwait(false);
        }

        var plan = product.BuildLaunch(config, appConfig, new LaunchContext(_state.LastStopUtc));
        plan = ManagedCli.PrepareLaunch(product.Id, plan);
        var commandLine = PlatformLoader.Current.Processes.FormatCommandLine(plan.ExecutablePath, plan.Arguments);

        _log.Write($"[supervisor] starting ({product.Id}): {commandLine} (cwd: {plan.WorkingDirectory})");

        var pty = PlatformLoader.Current.Pty.Start(new PtyOptions
        {
            ExecutablePath = plan.ExecutablePath,
            Arguments = plan.Arguments,
            WorkingDirectory = plan.WorkingDirectory,
            Environment = plan.Environment,
            Columns = _columns,
            Rows = _rows
        });

        lock (_gate)
        {
            _pty = pty;
            _startedUtc = DateTimeOffset.UtcNow;
            _stateValue = InstanceState.Starting;
            _attentionReason = null;
            _attentionSignal = OutputSignal.None;
            _lastError = null;
            _sessionUrl = null;
            _environmentId = null;
            _environmentLookupStarted = 0;
            _worktrees = new();
            _recentOutput.Clear();
            _interpreter = product.CreateOutputInterpreter();
        }

        Notify();

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var runToken = runCts.Token;
        if (product.SupportsEnvironments && appConfig.TrackEnvironments &&
            Interlocked.Exchange(ref _environmentLookupStarted, 1) == 0)
        {
            var startedUtc = DateTimeOffset.UtcNow;
            _ = Task.Run(() => ResolveEnvironmentAsync(startedUtc, runToken), CancellationToken.None);
        }

        if (product.SupportsWorktrees)
            _ = Task.Run(() => WatchWorktreesAsync(runToken), CancellationToken.None);

        var reader = Task.Run(() => PumpOutputAsync(pty), CancellationToken.None);

        try
        {
            if (product is IProductReadiness readiness && readiness.UsesReadinessProbe(config))
                await VerifyReadinessAsync(readiness, config, pty, ct).ConfigureAwait(false);

            var exitCode = await pty.Exited.WaitAsync(ct).ConfigureAwait(false);
            await reader.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None).ConfigureAwait(false);
            return exitCode;
        }
        catch (OperationCanceledException)
        {
            await ShutdownAsync(pty).ConfigureAwait(false);
            throw;
        }
        catch (TimeoutException)
        {
            if (pty.HasExited)
                return await pty.Exited.ConfigureAwait(false);

            await ShutdownAsync(pty).ConfigureAwait(false);
            throw;
        }
        catch (ProductStartException)
        {
            await ShutdownAsync(pty).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await runCts.CancelAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _pty = null;
            }

            pty.Dispose();
        }
    }

    private async Task VerifyReadinessAsync(IProductReadiness readiness, SessionConfig config, IPtyProcess pty, CancellationToken ct)
    {
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var probe = readiness.WaitUntilReadyAsync(config, probeCts.Token);
        if (await Task.WhenAny(probe, pty.Exited).ConfigureAwait(false) == pty.Exited)
        {
            await probeCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await probe.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The process exited before the endpoint was available.
            }

            return;
        }

        await probe.ConfigureAwait(false);
        if (pty.HasExited)
            return;

        lock (_gate)
        {
            _stateValue = InstanceState.Running;
            _statusDetail = null;
            _progressPercent = null;
        }
        Notify();
    }

    /// <summary>
    /// Stops a server the way a person would: Ctrl+C, wait, and only then terminate. The CLI uses
    /// that window to deregister its bridge environment; a hard kill leaves it behind, which is what
    /// fills the session picker with dead entries for the same directory.
    /// </summary>
    private async Task ShutdownAsync(IPtyProcess pty)
    {
        if (pty.HasExited)
            return;

        var budget = TimeSpan.FromSeconds(Math.Max(1, _appConfig.GracefulStopSeconds));
        _log.Write($"[supervisor] stopping: Ctrl+C, then up to {budget.TotalSeconds:F0}s to shut down cleanly.");

        pty.SendInterrupt();

        try
        {
            await pty.Exited.WaitAsync(budget, CancellationToken.None).ConfigureAwait(false);
            _log.Write("[supervisor] the server stopped on its own.");
            return;
        }
        catch (TimeoutException)
        {
            _log.Write("[supervisor] no exit within the grace period; terminating. The bridge environment may be left behind.");
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // fall through to the kill below
        }

        pty.Kill();
    }

    /// <summary>
    /// Finds the bridge environment this run registered, so the Environments tab can name it.
    ///
    /// Best effort, and retried: the registration can take a while, and the API can be briefly
    /// unavailable. Protection in the UI never depends on this succeeding — a directory with a
    /// running server is protected on its own — but a resolved id makes the reason precise.
    /// </summary>
    private async Task ResolveEnvironmentAsync(DateTimeOffset startedUtc, CancellationToken ct)
    {
        if (!_appConfig.TrackEnvironments)
            return;

        TimeSpan[] attempts = [TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

        foreach (var delay in attempts)
        {
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Nothing to resolve once the server is gone.
            lock (_gate)
            {
                if (_pty is null || _pty.HasExited)
                    return;
            }

            try
            {
                using var client = new EnvironmentsClient(log: line => _log.Write($"[environments] {line}"));
                var environments = await client.ListAsync(ct).ConfigureAwait(false);

                var directory = Config.Directory;
                var match = environments
                    .Where(e => e.IsBridge && !e.IsArchived && EnvironmentClassifier.SamePath(e.Directory, directory))
                    .Where(e => e.CreatedUtc is null || e.CreatedUtc >= startedUtc.AddMinutes(-1))
                    .OrderByDescending(e => e.CreatedUtc ?? DateTimeOffset.MinValue)
                    .FirstOrDefault();

                if (match is null)
                    continue;

                lock (_gate)
                {
                    _environmentId = match.Id;
                    _state.LastEnvironmentId = match.Id;
                    _stateStore.Save(_config.Id, _state);
                }

                _log.Write($"[supervisor] registered bridge environment {match.Id} ({match.Name}).");
                Notify();
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Write($"[supervisor] could not resolve the bridge environment: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Keeps <see cref="_worktrees"/> in sync with <c>git worktree list</c> for as long as the
    /// instance runs, so the dashboard reflects worktrees a remote session creates or removes on
    /// demand rather than only what existed when the server started.
    /// </summary>
    private async Task WatchWorktreesAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _appConfig.HealthCheckSeconds));

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var worktrees = await GitWorktrees.ListAsync(Config.Directory, ct).ConfigureAwait(false);

                bool changed;
                lock (_gate)
                {
                    changed = !WorktreesEqual(_worktrees, worktrees);
                    _worktrees = worktrees;
                }

                if (changed)
                    Notify();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.Write($"[supervisor] could not list git worktrees: {ex.Message}");
            }

            try
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static bool WorktreesEqual(IReadOnlyList<WorktreeInfo> a, IReadOnlyList<WorktreeInfo> b)
    {
        if (a.Count != b.Count)
            return false;

        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Path, b[i].Path, StringComparison.Ordinal) ||
                !string.Equals(a[i].Branch, b[i].Branch, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private async Task PumpOutputAsync(IPtyProcess pty)
    {
        var buffer = new byte[8192];
        var decoder = Encoding.UTF8.GetDecoder();
        var chars = new char[8192 * 2];

        try
        {
            while (true)
            {
                var read = await pty.Output.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                if (read <= 0)
                    break;

                var count = decoder.GetChars(buffer, 0, read, chars, 0);
                if (count == 0)
                    continue;

                var chunk = new string(chars, 0, count);
                HandleChunk(chunk);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // pipe closed together with the process
        }
    }

    private void HandleChunk(string chunk)
    {
        var stateChanged = false;

        if (_interpreter.AllowRawTerminalOutput)
        {
            Output?.Invoke(Id, chunk);
            lock (_gate)
            {
                _recentOutput.Append(chunk);
                if (_recentOutput.Length > 64 * 1024)
                    _recentOutput.Remove(0, _recentOutput.Length - 64 * 1024);
            }
        }

        foreach (var line in _interpreter.ToLogLines(chunk))
        {
            _log.Write(line);
            lock (_gate)
            {
                _tail.Enqueue(line);
                while (_tail.Count > Math.Max(50, _appConfig.LogTailLines))
                    _tail.Dequeue();
                _lastOutput = line;
            }

            stateChanged = true;
        }

        var url = _interpreter.FindSessionUrl(chunk);
        if (url is not null)
        {
            lock (_gate)
            {
                _sessionUrl = url;
                _state.LastSessionUrl = url;
                _stateStore.Save(_config.Id, _state);
            }

            stateChanged = true;
        }

        switch (_interpreter.Classify(chunk))
        {
            case OutputSignal.Ready:
                lock (_gate)
                {
                    if (_stateValue is InstanceState.Starting or InstanceState.NeedsAttention)
                    {
                        _stateValue = InstanceState.Running;
                        _attentionReason = null;
                        _attentionSignal = OutputSignal.None;
                        _statusDetail = null;
                        _progressPercent = null;
                        stateChanged = true;
                    }
                }

                break;

            case OutputSignal.TrustPrompt:
            case OutputSignal.RemoteControlConfirmation:
            case OutputSignal.LoginRequired:
                lock (_gate)
                {
                    var signal = _interpreter.Classify(chunk);
                    _stateValue = InstanceState.NeedsAttention;
                    _attentionSignal = signal;
                    _attentionReason = _interpreter.Describe(signal);
                    _statusDetail = null;
                    _progressPercent = null;
                    stateChanged = true;
                }

                break;

            case OutputSignal.FolderInUse:
                lock (_gate)
                {
                    _lastError = _interpreter.Describe(OutputSignal.FolderInUse);
                    stateChanged = true;
                }

                break;

            case OutputSignal.FatalError:
                lock (_gate)
                {
                    _lastError = _lastOutput;
                    stateChanged = true;
                }

                break;
        }

        if (stateChanged)
            Notify();
    }

    private void SetFailed(string reason)
    {
        lock (_gate)
        {
            _stateValue = InstanceState.Failed;
            _lastError = reason;
            _nextRetryUtc = null;
            _statusDetail = null;
            _progressPercent = null;
        }

        _log.Write($"[supervisor] failed: {reason}");
        _logger.LogError("Instance {Name} failed: {Reason}", Config.Name, reason);
        Notify();
    }

    private void Notify() => Changed?.Invoke(this);

    private static bool RequiresRestart(SessionConfig a, SessionConfig b) =>
        !string.Equals(a.ProductId, b.ProductId, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(a.Directory, b.Directory, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(a.Name, b.Name, StringComparison.Ordinal) ||
        a.Spawn != b.Spawn ||
        a.PermissionMode != b.PermissionMode ||
        a.Capacity != b.Capacity ||
        a.CreateSessionInDir != b.CreateSessionInDir ||
        a.Sandbox != b.Sandbox ||
        a.Verbose != b.Verbose ||
        a.Model != b.Model ||
        a.SessionId != b.SessionId ||
        a.SessionNamePrefix != b.SessionNamePrefix ||
        a.ExtraArgs != b.ExtraArgs ||
        a.Enabled != b.Enabled ||
        !CursorOptionsEqual(a.Cursor, b.Cursor) ||
        (b.ProductId == ProductIds.Codex &&
         (!a.Codex.HasSameServerOptions(b.Codex) ||
          a.Environment.Count != b.Environment.Count ||
          a.Environment.Any(pair => !b.Environment.TryGetValue(pair.Key, out var value) || value != pair.Value)));

    private static bool CursorOptionsEqual(CursorSessionOptions a, CursorSessionOptions b) =>
        a.Verbose == b.Verbose &&
        a.Debug == b.Debug &&
        a.RunLoginInTerminal == b.RunLoginInTerminal &&
        string.Equals(a.ApiKeyPath, b.ApiKeyPath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.AuthTokenFile, b.AuthTokenFile, StringComparison.OrdinalIgnoreCase) &&
        a.ExtraWorkerDirs.SequenceEqual(b.ExtraWorkerDirs, StringComparer.OrdinalIgnoreCase);

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "instance" : cleaned;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _log.Dispose();
    }
}
