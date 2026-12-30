using System.Diagnostics;
using LiveClaude.Abstractions;
using LiveClaude.Cli.Cli;
using LiveClaude.Cli.Cli.Commands;
using LiveClaude.Cli.Tui.Views;
using LiveClaude.Core.Ipc;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Core.Supervision;
using LiveClaude.Core.Updates;

namespace LiveClaude.Cli.Tui;

public interface ITuiView
{
    string Title { get; }
    string ShortcutsHint { get; }
    bool CapturesAllKeys => false;
    void OnActivated(TuiContext ctx) { }
    void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx);
    Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx);
}

public sealed class TuiContext
{
    private readonly Func<Task> _refreshAsync;
    private readonly Action<int, string?> _switchTab;
    private readonly Func<LaunchPlan, Task> _runExternalAsync;
    private readonly Action? _invalidate;

    public TuiContext(
        ISupervisorApi api,
        bool isRemote,
        Func<Task> refreshAsync,
        Action<int, string?> switchTab,
        Func<LaunchPlan, Task> runExternalAsync,
        Action? invalidate = null)
    {
        Api = api;
        IsRemote = isRemote;
        _refreshAsync = refreshAsync;
        _switchTab = switchTab;
        _runExternalAsync = runExternalAsync;
        _invalidate = invalidate;
    }

    public ISupervisorApi Api { get; }
    public bool IsRemote { get; }
    public SupervisorStatus Status { get; set; } = new();
    public AppConfig Config { get; set; } = new();
    public TuiTheme Theme { get; set; } = new();
    public string? SelectedInstanceId { get; set; }
    public ITuiModal? ActiveModal { get; set; }
    public string ToastMessage { get; private set; } = "";
    public bool ToastIsError { get; private set; }
    public DateTimeOffset ToastUntil { get; private set; }
    public CliInstallProgress? ActiveInstall { get; set; }
    public AvailableUpdate? AvailableUpdate { get; set; }

    public void ShowToast(string message, bool isError = false, int seconds = 4)
    {
        ToastMessage = message;
        ToastIsError = isError;
        ToastUntil = DateTimeOffset.UtcNow.AddSeconds(seconds);
        _invalidate?.Invoke();
    }

    public void Invalidate() => _invalidate?.Invoke();
    public void ShowModal(ITuiModal modal) { ActiveModal = modal; _invalidate?.Invoke(); }
    public Task RefreshAsync() => _refreshAsync();
    public void SwitchTab(int index, string? instanceId = null) => _switchTab(index, instanceId);
    public Task RunExternalInteractiveAsync(LaunchPlan plan) => _runExternalAsync(plan);
}

public static class TuiApp
{
    public static async Task<int> RunAsync(bool forceInProcess, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: forceInProcess, ct);

        var terminalView = new TerminalView();
        var logsView = new LogsView();
        var sessionsView = new SessionsView();
        var envView = new EnvironmentsView();
        var hostingView = new HostingView();
        var settingsView = new SettingsView();
        var dashboardView = new DashboardView();

        ITuiView[] views =
        [
            dashboardView,
            sessionsView,
            terminalView,
            logsView,
            envView,
            hostingView,
            settingsView
        ];

        var activeTab = 0;
        DownloadedUpdate? pendingUpdateDownload = null;
        var running = true;
        AnsiBuffer? buffer = null;
        TuiContext? ctx = null;
        var trustPromptedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var wakeup = new SemaphoreSlim(0, 1);
        var dirty = 1;

        void WakeUp()
        {
            Volatile.Write(ref dirty, 1);
            if (wakeup.CurrentCount == 0)
            {
                try { wakeup.Release(); }
                catch (SemaphoreFullException) { }
            }
        }

        async Task RefreshAsync()
        {
            if (ctx is null) return;
            try
            {
                ctx.Status = await conn.Api.GetStatusAsync(ct);
                ctx.Config = await conn.Api.GetConfigAsync(ct);
                ctx.Theme = TuiTheme.FromPreset(ctx.Config.Theme.PresetName);
                if (ctx.SelectedInstanceId is null && ctx.Status.Instances.Count > 0)
                    ctx.SelectedInstanceId = ctx.Status.Instances[0].Id;
                WakeUp();
            }
            catch (Exception ex)
            {
                ctx.ShowToast(ex.Message, isError: true);
            }
        }

        void SwitchTab(int index, string? instanceId)
        {
            if (ctx is null) return;
            if (instanceId is not null)
                ctx.SelectedInstanceId = instanceId;
            activeTab = Math.Clamp(index, 0, views.Length - 1);
            views[activeTab].OnActivated(ctx);

        _ = Task.Run(async () =>
        {
            var upd = await UpdateCommands.CheckAvailableAsync(TimeSpan.FromSeconds(5), ct);
            if (upd is not null)
            {
                ctx.AvailableUpdate = upd;
                ctx.ShowToast($"Update required: v{upd.Version.ToString(3)} available — press 'u' to update.", seconds: 8);
                WakeUp();
            }
        }, CancellationToken.None);
        }

        async Task RunExternalInteractiveAsync(LaunchPlan plan)
        {
            LeaveAlternateScreen();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = plan.ExecutablePath,
                    WorkingDirectory = Directory.Exists(plan.WorkingDirectory) ? plan.WorkingDirectory : Environment.CurrentDirectory,
                    UseShellExecute = false
                };
                foreach (var arg in plan.Arguments)
                    psi.ArgumentList.Add(arg);
                foreach (var kv in plan.Environment)
                    psi.Environment[kv.Key] = kv.Value;

                using var proc = Process.Start(psi);
                if (proc is not null)
                    await proc.WaitForExitAsync(ct);
            }
            finally
            {
                EnterAlternateScreen();
                buffer?.Invalidate();
            }
        }

        ctx = new TuiContext(conn.Api, conn.IsRemote, RefreshAsync, SwitchTab, RunExternalInteractiveAsync, WakeUp);
        await RefreshAsync();

        conn.Api.StatusChanged += status =>
        {
            ctx.Status = status;
            foreach (var inst in status.Instances)
            {
                if (inst.State == InstanceState.NeedsAttention && inst.AttentionSignal == OutputSignal.TrustPrompt)
                {
                    if (trustPromptedIds.Add(inst.Id) && ctx.ActiveModal is null)
                        DashboardView.PromptTrust(inst, ctx);
                }
                else
                {
                    trustPromptedIds.Remove(inst.Id);
                }
            }
            WakeUp();
        };
        conn.Api.TerminalOutput += (id, data) =>
        {
            terminalView.OnTerminalOutput(id, data);
            if (activeTab == 2)
                WakeUp();
        };
        conn.Api.CliInstallProgress += progress =>
        {
            ctx.ActiveInstall = progress.Phase is CliInstallPhase.Available or CliInstallPhase.Failed ? null : progress;
            WakeUp();
        };

        views[activeTab].OnActivated(ctx);

        _ = Task.Run(async () =>
        {
            var upd = await UpdateCommands.CheckAvailableAsync(TimeSpan.FromSeconds(5), ct);
            if (upd is not null)
            {
                ctx.AvailableUpdate = upd;
                ctx.ShowToast($"Update required: v{upd.Version.ToString(3)} available — press 'u' to update.", seconds: 8);
                WakeUp();
            }
        }, CancellationToken.None);

        EnterAlternateScreen();
        try
        {
            buffer = new AnsiBuffer(SafeWidth(), SafeHeight());
            var lastRefresh = DateTimeOffset.UtcNow;
            var lastUptimeTick = DateTimeOffset.UtcNow;
            var statusPollInFlight = 0;

            while (running && !ct.IsCancellationRequested)
            {
                var w = SafeWidth();
                var h = SafeHeight();
                if (w != buffer.Width || h != buffer.Height)
                {
                    buffer.Resize(w, h);
                    Volatile.Write(ref dirty, 1);
                }

                // Drain all pending keyboard input without sleeping between consecutive keys.
                while (Console.KeyAvailable)
                {
                    var key = Console.ReadKey(intercept: true);
                    Volatile.Write(ref dirty, 1);

                    if (ctx.ActiveModal is not null)
                    {
                        if (ctx.ActiveModal.HandleKey(key))
                            ctx.ActiveModal = null;
                        continue;
                    }

                    var current = views[activeTab];
                    if (current.CapturesAllKeys)
                    {
                        await current.HandleKeyAsync(key, ctx);
                        continue;
                    }

                    if (key.Key == ConsoleKey.Q && key.Modifiers == 0)
                    {
                        running = false;
                        break;
                    }

                    if (key.Key == ConsoleKey.Tab)
                    {
                        var next = key.Modifiers.HasFlag(ConsoleModifiers.Shift)
                            ? (activeTab + views.Length - 1) % views.Length
                            : (activeTab + 1) % views.Length;
                        SwitchTab(next, null);
                        continue;
                    }

                    if (key.KeyChar is >= '1' and <= '7' && key.Modifiers == 0)
                    {
                        SwitchTab(key.KeyChar - '1', null);
                        continue;
                    }

                    if (key.Key == ConsoleKey.F5)
                    {
                        await RefreshAsync();
                        ctx.ShowToast("Refreshed.");
                        continue;
                    }

                    if (key.Key == ConsoleKey.U && key.Modifiers == 0 && ctx.AvailableUpdate is { } pendingUpdate)
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                var downloaded = await UpdateCommands.DownloadForTuiAsync(pendingUpdate, msg => ctx.ShowToast(msg, seconds: 10), ct);
                                if (downloaded is not null)
                                {
                                    pendingUpdateDownload = downloaded;
                                    await Task.Delay(300, ct);
                                    running = false;
                                    WakeUp();
                                }
                            }
                            catch (Exception ex)
                            {
                                ctx.ShowToast($"Update failed: {ex.Message}", isError: true, seconds: 8);
                            }
                        }, CancellationToken.None);
                        continue;
                    }

                    await current.HandleKeyAsync(key, ctx);
                }

                if (!running)
                    break;

                var now = DateTimeOffset.UtcNow;
                if ((now - lastRefresh).TotalSeconds >= 2 &&
                    conn.IsRemote && conn.Api.IsConnected &&
                    Interlocked.CompareExchange(ref statusPollInFlight, 1, 0) == 0)
                {
                    lastRefresh = now;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            ctx.Status = await conn.Api.GetStatusAsync(ct);
                            WakeUp();
                        }
                        catch { /* transient */ }
                        finally
                        {
                            Volatile.Write(ref statusPollInFlight, 0);
                        }
                    }, CancellationToken.None);
                }

                if ((now - lastUptimeTick).TotalSeconds >= 1)
                {
                    lastUptimeTick = now;
                    Volatile.Write(ref dirty, 1);
                }

                if (Interlocked.Exchange(ref dirty, 0) == 1)
                {
                    RenderFrame(buffer, views, activeTab, ctx);
                    buffer.Flush(Console.Out);
                }

                if (!Console.KeyAvailable)
                    await wakeup.WaitAsync(15, ct);
            }
        }
        finally
        {
            LeaveAlternateScreen();
        }

        if (pendingUpdateDownload is not null)
        {
            await conn.DisposeAsync();
            var relaunchArgs = forceInProcess ? new[] { "--in-process" } : Array.Empty<string>();
            return UpdateCommands.FinishTuiUpdateAfterExit(pendingUpdateDownload, relaunchArgs);
        }

        return 0;
    }

    private static void RenderFrame(AnsiBuffer buf, ITuiView[] views, int activeTab, TuiContext ctx)
    {
        var t = ctx.Theme;
        var w = buf.Width;
        var h = buf.Height;
        buf.Clear(t.Text, t.Background);

        // Header (row 0..1)
        var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "2.3.5";
        buf.FillRect(0, 0, w, 1, ' ', t.Text, t.Surface);
        buf.WriteText(1, 0, "● LiveClaude", t.Accent, t.Surface, bold: true);
        buf.WriteText(14, 0, $"v{version}", t.Muted, t.Surface);

        var connText = ctx.IsRemote
            ? (ctx.Api.IsConnected ? $"● Connected ({ctx.Status.Host})" : "○ Reconnecting…")
            : "○ In-process";
        var connColor = ctx.IsRemote && ctx.Api.IsConnected ? t.Success : t.Warning;
        buf.WriteText(23, 0, connText, connColor, t.Surface);

        if (ctx.AvailableUpdate is { } upd)
        {
            var updText = $"▲ Update v{upd.Version.ToString(3)} (u)";
            buf.WriteText(46, 0, updText, t.Warning, t.Surface, bold: true);
        }

        var rightInfo = $"{ctx.Status.Platform} · {ctx.Status.Instances.Count} session(s)";
        if (w > rightInfo.Length + 46)
            buf.WriteText(w - rightInfo.Length - 2, 0, rightInfo, t.Muted, t.Surface);

        // Tab bar (row 1)
        buf.FillRect(0, 1, w, 1, ' ', t.Muted, t.SurfaceAlt);
        var tx = 1;
        for (var i = 0; i < views.Length; i++)
        {
            var label = $" [{i + 1}] {views[i].Title} ";
            var isSel = i == activeTab;
            var fg = isSel ? t.AccentText : t.Muted;
            var bg = isSel ? t.Accent : t.SurfaceAlt;
            if (tx + label.Length < w)
                buf.WriteText(tx, 1, label, fg, bg, bold: isSel);
            tx += label.Length + 1;
        }

        // Main content area (row 2 .. h-3)
        var contentH = Math.Max(4, h - 4);
        views[activeTab].Render(buf, 0, 2, w, contentH, ctx);

        // Footer (row h-2 .. h-1)
        var footerY = h - 2;
        buf.FillRect(0, footerY, w, 1, ' ', t.Text, t.Surface);
        if (ctx.ActiveInstall is { } inst)
        {
            var pct = inst.ProgressPercent ?? 0;
            buf.WriteText(1, footerY, $"Installing {inst.ProductId}: {inst.Message}", t.Accent, t.Surface, w - 28);
            if (w > 30)
                buf.DrawProgressBar(w - 22, footerY, 20, pct, t.Accent, t.Border, t.Surface);
        }
        else if (!string.IsNullOrEmpty(ctx.ToastMessage) && DateTimeOffset.UtcNow < ctx.ToastUntil)
        {
            buf.WriteTruncated(1, footerY, ctx.ToastMessage, w - 2, ctx.ToastIsError ? t.Danger : t.Success, t.Surface, bold: true);
        }
        else
        {
            buf.WriteTruncated(1, footerY, views[activeTab].ShortcutsHint, w - 2, t.Muted, t.Surface);
        }

        buf.FillRect(0, h - 1, w, 1, ' ', t.Muted, t.Background);
        buf.WriteTruncated(1, h - 1, "1-7 Switch tab · Tab Next · F5 Refresh · q Quit", w - 2, t.Muted, t.Background);

        // Modal overlay
        ctx.ActiveModal?.Render(buf, t);
    }

    private static int SafeWidth()
    {
        try { return Math.Max(60, Console.WindowWidth); }
        catch { return 100; }
    }

    private static int SafeHeight()
    {
        try { return Math.Max(20, Console.WindowHeight); }
        catch { return 30; }
    }

    private static void EnterAlternateScreen()
    {
        Console.Write("\x1b[?1049h\x1b[?25l\x1b[2J");
        Console.Out.Flush();
    }

    private static void LeaveAlternateScreen()
    {
        Console.Write("\x1b[0m\x1b[?25h\x1b[?1049l");
        Console.Out.Flush();
    }
}
