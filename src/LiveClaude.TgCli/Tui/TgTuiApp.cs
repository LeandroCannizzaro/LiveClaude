using System.Collections.ObjectModel;
using LiveClaude.Abstractions;
using LiveClaude.Cli.Cli;
using LiveClaude.Core.Ipc;
using LiveClaude.Core.Model;
using LiveClaude.Core.Supervision;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LiveClaude.TgCli.Tui;

/// <summary>
/// Terminal.Gui v2 application host for LiveClaude.TgCli. Uses native event-driven input/rendering
/// with background IPC polling and cached view data.
/// </summary>
public static class TgTuiApp
{
    public static async Task<int> RunAsync(bool forceInProcess, CancellationToken ct)
    {
        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: true, forceInProcess: forceInProcess, ct);

        var status = await conn.Api.GetStatusAsync(ct);
        var config = await conn.Api.GetConfigAsync(ct);

        using var app = Application.Create();
        app.Init();

        var win = new Window
        {
            Title = "LiveClaude (Terminal.Gui)",
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1)
        };

        var headerLabel = new Label
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill(1),
            Text = FormatHeader(conn.IsRemote, conn.Api.IsConnected, status)
        };
        win.Add(headerLabel);

        var tabs = new Tabs
        {
            X = 0,
            Y = 1,
            Width = Dim.Fill(),
            Height = Dim.Fill(1)
        };

        var state = new TgSharedState(conn.Api, conn.IsRemote, status, config);
        var dashboard = TgViews.CreateDashboardTab(app, state);
        var sessions = TgViews.CreateSessionsTab(app, state);
        var terminal = TgViews.CreateTerminalTab(app, state);
        var logs = TgViews.CreateLogsTab(app, state);
        var envs = TgViews.CreateEnvironmentsTab(app, state);
        var hosting = TgViews.CreateHostingTab(app, state);
        var settings = TgViews.CreateSettingsTab(app, state);

        dashboard.Root.Title = "Dashboard";
        sessions.Root.Title = "Sessions";
        terminal.Root.Title = "Terminal";
        logs.Root.Title = "Logs";
        envs.Root.Title = "Environments";
        hosting.Root.Title = "Hosting";
        settings.Root.Title = "Settings";

        tabs.Add(dashboard.Root, sessions.Root, terminal.Root, logs.Root, envs.Root, hosting.Root, settings.Root);
        tabs.Value = dashboard.Root;

        tabs.ValueChanged += (_, e) =>
        {
            if (e.NewValue == sessions.Root) sessions.Refresh();
            else if (e.NewValue == logs.Root) logs.Refresh();
            else if (e.NewValue == settings.Root) settings.Refresh();
            else if (e.NewValue == hosting.Root) hosting.Refresh();
        };

        var statusBar = new StatusBar
        {
            Y = Pos.AnchorEnd(1)
        };
        statusBar.Add(
            new Shortcut(Terminal.Gui.Input.Key.F5, "Refresh", () => _ = RefreshAllAsync()),
            new Shortcut(Terminal.Gui.Input.Key.Q.WithCtrl, "Quit", () => app.RequestStop())
        );

        win.Add(tabs, statusBar);

        async Task RefreshAllAsync()
        {
            try
            {
                state.Status = await conn.Api.GetStatusAsync(ct);
                state.Config = await conn.Api.GetConfigAsync(ct);
                app.Invoke(() =>
                {
                    headerLabel.Text = FormatHeader(conn.IsRemote, conn.Api.IsConnected, state.Status);
                    dashboard.Refresh();
                    sessions.Refresh();
                });
            }
            catch { /* transient */ }
        }

        conn.Api.StatusChanged += s =>
        {
            state.Status = s;
            app.Invoke(() =>
            {
                headerLabel.Text = FormatHeader(conn.IsRemote, conn.Api.IsConnected, state.Status);
                dashboard.Refresh();
            });
        };

        conn.Api.TerminalOutput += (id, data) =>
        {
            app.Invoke(() => terminal.AppendOutput(id, data));
        };

        using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (conn.IsRemote)
        {
            _ = Task.Run(async () =>
            {
                while (!pollCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(2000, pollCts.Token);
                        if (!conn.Api.IsConnected) continue;
                        state.Status = await conn.Api.GetStatusAsync(pollCts.Token);
                        app.Invoke(() =>
                        {
                            headerLabel.Text = FormatHeader(conn.IsRemote, conn.Api.IsConnected, state.Status);
                            dashboard.Refresh();
                        });
                    }
                    catch (OperationCanceledException) { break; }
                    catch { /* transient */ }
                }
            }, CancellationToken.None);
        }

        try
        {
            app.Run(win);
        }
        finally
        {
            await pollCts.CancelAsync();
        }

        return 0;
    }

    private static string FormatHeader(bool isRemote, bool isConnected, SupervisorStatus status)
    {
        var conn = isRemote ? (isConnected ? $"Connected ({status.Host})" : "Reconnecting...") : "In-process";
        return $"LiveClaude · {conn} · {status.Platform} · {status.Instances.Count} session(s)";
    }
}

internal sealed class TgSharedState(ISupervisorApi api, bool isRemote, SupervisorStatus status, AppConfig config)
{
    public ISupervisorApi Api { get; } = api;
    public bool IsRemote { get; } = isRemote;
    public SupervisorStatus Status { get; set; } = status;
    public AppConfig Config { get; set; } = config;
    public string? SelectedInstanceId { get; set; } = status.Instances.FirstOrDefault()?.Id;
}

internal sealed class TgTabHandle(View root, Action refresh)
{
    public View Root { get; } = root;
    public Action Refresh { get; } = refresh;
}

internal sealed class TgTerminalHandle(View root, Action<string, string> appendOutput)
{
    public View Root { get; } = root;
    public Action<string, string> AppendOutput { get; } = appendOutput;
}
