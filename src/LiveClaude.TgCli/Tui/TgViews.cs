using System.Collections.ObjectModel;
using System.Text;
using LiveClaude.Abstractions;
using LiveClaude.Cli.Cli;
using LiveClaude.Core.Claude;
using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Core.Supervision;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LiveClaude.TgCli.Tui;

internal static class TgViews
{
    public static TgTabHandle CreateDashboardTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var items = new ObservableCollection<string>();
        var list = new ListView { X = 0, Y = 0, Width = Dim.Percent(45), Height = Dim.Fill(2), Source = new ListWrapper<string>(items) };
        var details = new TextView { X = Pos.Right(list) + 1, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(2), ReadOnly = true };

        var btnStart = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Start" };
        var btnStop = new Button { X = Pos.Right(btnStart) + 2, Y = Pos.AnchorEnd(1), Text = "Stop" };
        var btnRestart = new Button { X = Pos.Right(btnStop) + 2, Y = Pos.AnchorEnd(1), Text = "Restart" };

        void UpdateDetails()
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Status.Instances.Count) { details.Text = "No instances configured."; return; }
            var inst = state.Status.Instances[idx];
            state.SelectedInstanceId = inst.Id;
            details.Text = $"""
                Name:       {inst.Name}
                Product:    {inst.ProductDisplayName}
                State:      {inst.State} {(string.IsNullOrWhiteSpace(inst.StatusDetail) ? "" : $"({inst.StatusDetail})")}
                Directory:  {inst.Directory}
                PID:        {inst.ProcessId?.ToString() ?? "-"}
                Restarts:   {inst.RestartCount}
                URL:        {inst.SessionUrl ?? "-"}
                Last Line:  {inst.LastOutput ?? "-"}
                Error:      {inst.LastError ?? "-"}
                """;
        }

        void Refresh()
        {
            var sel = list.SelectedItem ?? 0;
            items.Clear();
            foreach (var inst in state.Status.Instances)
                items.Add($"{inst.Name} [{inst.State}]");
            if (items.Count > 0)
                list.SelectedItem = Math.Clamp(sel, 0, items.Count - 1);
            UpdateDetails();
        }

        list.ValueChanged += (_, _) => UpdateDetails();

        async Task ControlAsync(Func<string, Task> op)
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Status.Instances.Count) return;
            try { await op(state.Status.Instances[idx].Id); }
            catch (Exception ex) { app.Invoke(() => MessageBox.ErrorQuery(app, "Error", ex.Message, "OK")); }
        }

        btnStart.Accepting += (_, _) => _ = ControlAsync(id => state.Api.StartInstanceAsync(id));
        btnStop.Accepting += (_, _) => _ = ControlAsync(id => state.Api.StopInstanceAsync(id));
        btnRestart.Accepting += (_, _) => _ = ControlAsync(id => state.Api.RestartInstanceAsync(id));

        root.Add(list, details, btnStart, btnStop, btnRestart);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateSessionsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var items = new ObservableCollection<string>();
        var list = new ListView { X = 0, Y = 0, Width = Dim.Percent(35), Height = Dim.Fill(2), Source = new ListWrapper<string>(items) };
        var editor = new TextView { X = Pos.Right(list) + 1, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(2), ReadOnly = true };
        var btnDelete = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Delete" };

        string? lastPreviewId = null;
        string cachedPreview = "";

        void UpdateEditor()
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Config.Sessions.Count) { editor.Text = "No sessions."; return; }
            var s = state.Config.Sessions[idx];
            if (!string.Equals(lastPreviewId, s.Id, StringComparison.OrdinalIgnoreCase))
            {
                lastPreviewId = s.Id;
                try
                {
                    var plan = ProductHost.Get(s.ProductId).BuildLaunch(s, state.Config, new LaunchContext(s.ContinuePrevious ? DateTimeOffset.UtcNow : null));
                    cachedPreview = CliOutput.FormatCommand(plan.ExecutablePath, plan.Arguments);
                }
                catch (Exception ex) { cachedPreview = ex.Message; }
            }

            editor.Text = $"""
                Name:        {s.Name}
                Product:     {s.ProductId}
                Directory:   {s.Directory}
                Enabled:     {s.Enabled}
                AutoStart:   {s.AutoStart}
                Spawn:       {s.Spawn}
                Permissions: {s.PermissionMode}
                Capacity:    {s.Capacity}

                Command Preview:
                {cachedPreview}
                """;
        }

        void Refresh()
        {
            lastPreviewId = null;
            var sel = list.SelectedItem ?? 0;
            items.Clear();
            foreach (var s in state.Config.Sessions)
                items.Add($"{(s.Enabled ? "●" : "○")} {s.Name}");
            if (items.Count > 0)
                list.SelectedItem = Math.Clamp(sel, 0, items.Count - 1);
            UpdateEditor();
        }

        list.ValueChanged += (_, _) => UpdateEditor();
        btnDelete.Accepting += (_, _) =>
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Config.Sessions.Count) return;
            var target = state.Config.Sessions[idx];
            if (MessageBox.Query(app, "Delete Session", $"Remove '{target.Name}'?", "Yes", "No") == 0)
            {
                _ = Task.Run(async () =>
                {
                    await state.Api.DeleteSessionAsync(target.Id);
                    state.Config = await state.Api.GetConfigAsync();
                    app.Invoke(Refresh);
                });
            }
        };

        root.Add(list, editor, btnDelete);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTerminalHandle CreateTerminalTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var output = new TextView { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(2), ReadOnly = true };
        var input = new TextField { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(10) };
        var btnSend = new Button { X = Pos.Right(input) + 1, Y = Pos.AnchorEnd(1), Text = "Send" };

        void Send()
        {
            var id = state.SelectedInstanceId;
            var text = input.Text ?? "";
            if (id is null || text.Length == 0) return;
            input.Text = "";
            _ = state.Api.SendInputAsync(id, text + "\r");
        }

        btnSend.Accepting += (_, _) => Send();
        root.Add(output, input, btnSend);

        return new TgTerminalHandle(root, (id, data) =>
        {
            if (!string.Equals(id, state.SelectedInstanceId, StringComparison.OrdinalIgnoreCase)) return;
            output.Text = (output.Text ?? "") + data;
            output.MoveEnd();
        });
    }

    public static TgTabHandle CreateLogsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var filterField = new TextField { X = 1, Y = 0, Width = 30, Text = "" };
        var btnReload = new Button { X = Pos.Right(filterField) + 2, Y = 0, Text = "Reload" };
        var text = new TextView { X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Fill(), ReadOnly = true };
        List<string> rawLines = new();

        void ApplyFilter()
        {
            var f = filterField.Text ?? "";
            var lines = string.IsNullOrEmpty(f) ? rawLines : rawLines.Where(l => l.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
            text.Text = string.Join(Environment.NewLine, lines);
            text.MoveEnd();
        }

        void Refresh()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var path = Path.Combine(ConfigStore.LogDirectory, "supervisor.log");
                    var loaded = File.Exists(path) ? await ReadTailAsync(path, 500) : new List<string>();
                    app.Invoke(() => { rawLines = loaded; ApplyFilter(); });
                }
                catch { /* ignore */ }
            });
        }

        filterField.TextChanged += (_, _) => ApplyFilter();
        btnReload.Accepting += (_, _) => Refresh();
        root.Add(new Label { X = 0, Y = 0, Text = "" }, filterField, btnReload, text);
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateEnvironmentsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var items = new ObservableCollection<string>();
        var list = new ListView { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(2), Source = new ListWrapper<string>(items) };
        var btnLoad = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Load Environments" };

        void Refresh()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = new EnvironmentsClient();
                    var envs = await client.ListAsync();
                    app.Invoke(() =>
                    {
                        items.Clear();
                        foreach (var e in envs)
                            items.Add($"{e.Id} · {e.State} · {e.Directory ?? "-"}");
                    });
                }
                catch (Exception ex) { app.Invoke(() => MessageBox.ErrorQuery(app, "Environments", ex.Message, "OK")); }
            });
        }

        btnLoad.Accepting += (_, _) => Refresh();
        root.Add(list, btnLoad);
        return new TgTabHandle(root, () => { });
    }

    public static TgTabHandle CreateHostingTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var info = new TextView { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(), ReadOnly = true };

        void Refresh()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var p = PlatformLoader.Current;
                    var u = await p.UserAutostart.QueryAsync();
                    var s = p.SystemAutostart is not null ? await p.SystemAutostart.QueryAsync() : null;
                    var sb = new StringBuilder();
                    sb.AppendLine($"[User] {p.UserAutostart.DisplayName}: {u.Describe()}");
                    sb.AppendLine(s is not null
                        ? $"[System] {p.SystemAutostart!.DisplayName}: {s.Describe()}"
                        : "[System] Not supported on this OS");
                    app.Invoke(() => info.Text = sb.ToString());
                }
                catch { /* ignore */ }
            });
        }

        root.Add(info);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateSettingsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var items = new ObservableCollection<string>();
        var list = new ListView { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(), Source = new ListWrapper<string>(items) };

        void Refresh()
        {
            items.Clear();
            var cfg = state.Config;
            items.Add($"Backoff Initial: {cfg.Backoff.InitialSeconds}s · Max: {cfg.Backoff.MaxSeconds}s");
            items.Add($"Use Pseudo Console (PTY): {cfg.UsePseudoConsole}");
            items.Add($"Theme Preset: {cfg.Theme.PresetName}");
            foreach (var prod in ProductHost.All)
                items.Add($"{prod.DisplayName}: {prod.ResolveExecutable(cfg) ?? "(not found)"}");
        }

        root.Add(list);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    private static async Task<List<string>> ReadTailAsync(string path, int maxLines)
    {
        const int maxBytes = 128 * 1024;
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
        if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        if (fs.Position > 0) await reader.ReadLineAsync();
        var q = new Queue<string>(maxLines + 1);
        while (await reader.ReadLineAsync() is { } line)
        {
            q.Enqueue(line);
            if (q.Count > maxLines) q.Dequeue();
        }
        return [.. q];
    }
}
