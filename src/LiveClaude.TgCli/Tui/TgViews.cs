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
    private static ListView CreateTextList(Pos x, Pos y, Dim width, Dim height, ObservableCollection<string> lines) =>
        new()
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Source = new ListWrapper<string>(lines)
        };

    private static void SetLines(ObservableCollection<string> target, IEnumerable<string> lines)
    {
        target.Clear();
        foreach (var line in lines)
            target.Add(line);
    }

    public static TgTabHandle CreateDashboardTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var items = new ObservableCollection<string>();
        var detailLines = new ObservableCollection<string>();

        var leftFrame = new FrameView { Title = "Instances", X = 0, Y = 0, Width = Dim.Percent(42), Height = Dim.Fill(2), CanFocus = true };
        var list = CreateTextList(0, 0, Dim.Fill(), Dim.Fill(), items);
        leftFrame.Add(list);

        var rightFrame = new FrameView { Title = "Instance Details", X = Pos.Right(leftFrame) + 1, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(2), CanFocus = true };
        var details = CreateTextList(0, 0, Dim.Fill(), Dim.Fill(), detailLines);
        rightFrame.Add(details);

        var btnStart = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Start" };
        var btnStop = new Button { X = Pos.Right(btnStart) + 2, Y = Pos.AnchorEnd(1), Text = "Stop" };
        var btnRestart = new Button { X = Pos.Right(btnStop) + 2, Y = Pos.AnchorEnd(1), Text = "Restart" };
        var btnTrust = new Button { X = Pos.Right(btnRestart) + 2, Y = Pos.AnchorEnd(1), Text = "Trust" };
        var trustPromptedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void PromptTrust(InstanceSnapshot inst)
        {
            var confirm = MessageBox.Query(
                app,
                "Trust Directory",
                $"The directory '{inst.Directory}' is not trusted by {inst.ProductDisplayName} yet.\n\nTrust this directory and continue?",
                "Yes",
                "No") ?? 1;
            if (confirm != 0) return;

            _ = Task.Run(async () =>
            {
                var result = await WorkspaceTrust.AcceptAsync(state.Api, inst);
                app.SafeInvoke(() =>
                {
                    if (result.NeedsInteractiveTerminal)
                        MessageBox.Query(app, "Trust Directory", result.Message, "OK");
                });
            });
        }

        void UpdateDetails()
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Status.Instances.Count)
            {
                SetLines(detailLines, ["No instances configured."]);
                return;
            }

            var inst = state.Status.Instances[idx];
            state.SelectedInstanceId = inst.Id;
            SetLines(detailLines,
            [
                $"Name:       {inst.Name}",
                $"Product:    {inst.ProductDisplayName}",
                $"State:      {inst.State}{(string.IsNullOrWhiteSpace(inst.StatusDetail) ? "" : $" ({inst.StatusDetail})")}",
                $"Directory:  {inst.Directory}",
                $"PID:        {inst.ProcessId?.ToString() ?? "-"}",
                $"Restarts:   {inst.RestartCount}",
                $"URL:        {inst.SessionUrl ?? "-"}",
                $"Last Line:  {inst.LastOutput ?? "-"}",
                $"Error:      {inst.LastError ?? "-"}"
            ]);
        }

        void Refresh()
        {
            var sel = list.SelectedItem ?? 0;
            items.Clear();
            foreach (var inst in state.Status.Instances)
            {
                items.Add($"{inst.Name} [{inst.State}]");
                if (inst.State == InstanceState.NeedsAttention && inst.AttentionSignal == OutputSignal.TrustPrompt)
                {
                    if (trustPromptedIds.Add(inst.Id))
                        app.SafeInvoke(() => PromptTrust(inst));
                }
                else
                {
                    trustPromptedIds.Remove(inst.Id);
                }
            }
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
            catch (Exception ex) { app.SafeInvoke(() => MessageBox.ErrorQuery(app, "Error", ex.Message, "OK")); }
        }

        btnStart.Accepting += (_, _) => _ = ControlAsync(id => state.Api.StartInstanceAsync(id));
        btnStop.Accepting += (_, _) => _ = ControlAsync(id => state.Api.StopInstanceAsync(id));
        btnRestart.Accepting += (_, _) => _ = ControlAsync(id => state.Api.RestartInstanceAsync(id));
        btnTrust.Accepting += (_, _) =>
        {
            var idx = list.SelectedItem ?? 0;
            if (idx >= 0 && idx < state.Status.Instances.Count)
                PromptTrust(state.Status.Instances[idx]);
        };

        root.Add(leftFrame, rightFrame, btnStart, btnStop, btnRestart, btnTrust);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateSessionsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var items = new ObservableCollection<string>();
        var editorLines = new ObservableCollection<string>();

        var list = CreateTextList(0, 0, Dim.Percent(35), Dim.Fill(2), items);
        var editor = CreateTextList(Pos.Right(list) + 1, 0, Dim.Fill(), Dim.Fill(2), editorLines);
        var btnDelete = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Delete" };

        string? lastPreviewId = null;
        string cachedPreview = "";

        void UpdateEditor()
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Config.Sessions.Count)
            {
                SetLines(editorLines, ["No sessions."]);
                return;
            }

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

            SetLines(editorLines,
            [
                $"Name:        {s.Name}",
                $"Product:     {s.ProductId}",
                $"Directory:   {s.Directory}",
                $"Enabled:     {s.Enabled}",
                $"AutoStart:   {s.AutoStart}",
                $"Spawn:       {s.Spawn}",
                $"Permissions: {s.PermissionMode}",
                $"Capacity:    {s.Capacity}",
                "",
                "Command Preview:",
                cachedPreview
            ]);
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
                    app.SafeInvoke(Refresh);
                });
            }
        };

        root.Add(list, editor, btnDelete);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTerminalHandle CreateTerminalTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var lines = new ObservableCollection<string>();
        var output = CreateTextList(0, 0, Dim.Fill(), Dim.Fill(2), lines);
        var input = new TextField { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(12) };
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
            foreach (var raw in data.Replace("\r", "").Split('\n'))
            {
                if (raw.Length > 0)
                    lines.Add(raw);
            }
            while (lines.Count > 500)
                lines.RemoveAt(0);
            if (lines.Count > 0)
                output.SelectedItem = lines.Count - 1;
        });
    }

    public static TgTabHandle CreateLogsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var lblSource = new Label { X = 0, Y = 0, Width = 28, Text = "Source: supervisor.log" };
        var btnPrev = new Button { X = Pos.Right(lblSource) + 1, Y = 0, Text = "<" };
        var btnNext = new Button { X = Pos.Right(btnPrev) + 1, Y = 0, Text = ">" };
        var lblFilter = new Label { X = Pos.Right(btnNext) + 2, Y = 0, Text = "Filter:" };
        var filterField = new TextField { X = Pos.Right(lblFilter) + 1, Y = 0, Width = 24, Text = "" };
        var btnReload = new Button { X = Pos.Right(filterField) + 2, Y = 0, Text = "Reload" };

        var logLines = new ObservableCollection<string>();
        var list = CreateTextList(0, 1, Dim.Fill(), Dim.Fill(), logLines);

        List<string> rawLines = new();
        var target = "supervisor";

        void ApplyFilter()
        {
            var f = filterField.Text ?? "";
            var filtered = string.IsNullOrEmpty(f)
                ? rawLines
                : rawLines.Where(l => l.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();

            SetLines(logLines, filtered.Count > 0 ? filtered : ["(no log lines)"]);
            if (logLines.Count > 0)
                list.SelectedItem = logLines.Count - 1;
        }

        void Refresh()
        {
            var sourceName = target == "supervisor"
                ? "supervisor.log"
                : state.Status.Instances.FirstOrDefault(i => string.Equals(i.Id, target, StringComparison.OrdinalIgnoreCase))?.Name ?? target;
            lblSource.Text = $"Source: {sourceName}";

            _ = Task.Run(async () =>
            {
                try
                {
                    List<string> loaded;
                    if (target == "supervisor")
                    {
                        var path = Path.Combine(ConfigStore.LogDirectory, "supervisor.log");
                        loaded = File.Exists(path) ? await ReadTailAsync(path, 500) : new List<string>();
                    }
                    else
                    {
                        loaded = (await state.Api.GetLogTailAsync(target, 500)).ToList();
                    }
                    app.SafeInvoke(() => { rawLines = loaded; ApplyFilter(); });
                }
                catch { /* ignore */ }
            });
        }

        void SwitchSource(int delta)
        {
            var sources = new List<string> { "supervisor" };
            sources.AddRange(state.Status.Instances.Select(i => i.Id));
            var idx = Math.Max(0, sources.IndexOf(target));
            target = sources[(idx + delta + sources.Count) % sources.Count];
            Refresh();
        }

        btnPrev.Accepting += (_, _) => SwitchSource(-1);
        btnNext.Accepting += (_, _) => SwitchSource(1);
        filterField.TextChanged += (_, _) => ApplyFilter();
        btnReload.Accepting += (_, _) => Refresh();

        root.Add(lblSource, btnPrev, btnNext, lblFilter, filterField, btnReload, list);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateEnvironmentsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var items = new ObservableCollection<string>();
        var list = CreateTextList(0, 0, Dim.Fill(), Dim.Fill(2), items);
        var btnLoad = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Load Environments" };

        void Refresh()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = new EnvironmentsClient();
                    var envs = await client.ListAsync();
                    app.SafeInvoke(() =>
                    {
                        items.Clear();
                        foreach (var e in envs)
                            items.Add($"{e.Id} · {e.State} · {e.Directory ?? "-"}");
                    });
                }
                catch (Exception ex) { app.SafeInvoke(() => MessageBox.ErrorQuery(app, "Environments", ex.Message, "OK")); }
            });
        }

        btnLoad.Accepting += (_, _) => Refresh();
        root.Add(list, btnLoad);
        return new TgTabHandle(root, () => { });
    }

    public static TgTabHandle CreateHostingTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var lines = new ObservableCollection<string>(["Checking autostart host status..."]);
        var list = CreateTextList(0, 0, Dim.Fill(), Dim.Fill(2), lines);
        var btnRefresh = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Refresh" };

        void Refresh()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var p = PlatformLoader.Current;
                    var u = await p.UserAutostart.QueryAsync();
                    var s = p.SystemAutostart is not null ? await p.SystemAutostart.QueryAsync() : null;
                    var result = new List<string>
                    {
                        $"[User]   {p.UserAutostart.DisplayName}: {u.Describe()}",
                        $"         {p.UserAutostart.Summary}",
                        s is not null
                            ? $"[System] {p.SystemAutostart!.DisplayName}: {s.Describe()}"
                            : "[System] Not supported on this OS"
                    };
                    app.SafeInvoke(() => SetLines(lines, result));
                }
                catch (Exception ex)
                {
                    app.SafeInvoke(() => SetLines(lines, [ex.Message]));
                }
            });
        }

        btnRefresh.Accepting += (_, _) => Refresh();
        root.Add(list, btnRefresh);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateSettingsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill() };
        var subTabs = new Tabs { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill() };

        var generalItems = new ObservableCollection<string>();
        var generalView = new View { Title = "General", Width = Dim.Fill(), Height = Dim.Fill() };
        generalView.Add(CreateTextList(0, 0, Dim.Fill(), Dim.Fill(), generalItems));

        var productItems = new ObservableCollection<string>();
        var productsView = new View { Title = "Products", Width = Dim.Fill(), Height = Dim.Fill() };
        productsView.Add(CreateTextList(0, 0, Dim.Fill(), Dim.Fill(), productItems));

        var themeItems = new ObservableCollection<string>();
        var themeView = new View { Title = "Theme & Paths", Width = Dim.Fill(), Height = Dim.Fill() };
        themeView.Add(CreateTextList(0, 0, Dim.Fill(), Dim.Fill(), themeItems));

        subTabs.Add(generalView, productsView, themeView);
        subTabs.Value = generalView;

        string? cachedConfigPath = null;
        var resolvedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Refresh()
        {
            var cfg = state.Config;
            cachedConfigPath ??= new ConfigStore().Path;

            SetLines(generalItems,
            [
                $"Backoff Initial (s):     {cfg.Backoff.InitialSeconds}",
                $"Backoff Max (s):         {cfg.Backoff.MaxSeconds}",
                $"Backoff Multiplier:      {cfg.Backoff.Multiplier}",
                $"Reset Healthy After (s): {cfg.Backoff.ResetAfterHealthySeconds}",
                $"Max Restarts:            {cfg.Backoff.MaxRestarts}",
                $"Graceful Stop Wait (s):  {cfg.GracefulStopSeconds}",
                $"Health Check (s):        {cfg.HealthCheckSeconds}",
                $"Log Tail Lines:          {cfg.LogTailLines}",
                $"Log Max Size (MB):       {cfg.LogMaxSizeMb}",
                $"Use Pseudo Console:      {(cfg.UsePseudoConsole ? "Yes" : "No")}"
            ]);

            var pLines = new List<string>();
            foreach (var prod in ProductHost.All)
            {
                if (!resolvedPaths.TryGetValue(prod.Id, out var resolved))
                {
                    resolved = prod.ResolveExecutable(cfg) ?? "(not found)";
                    resolvedPaths[prod.Id] = resolved;
                }
                var settings = cfg.Products.ForProduct(prod.Id)!;
                pLines.Add($"{prod.DisplayName} — Source:   {settings.EffectiveSource}");
                pLines.Add($"{prod.DisplayName} — Path:     {settings.Path ?? "(auto)"}");
                pLines.Add($"{prod.DisplayName} — Resolved: {resolved}");
            }
            pLines.Add($"Claude Track Environments: {(cfg.Products.Claude.TrackEnvironments ? "Yes" : "No")}");
            SetLines(productItems, pLines);

            SetLines(themeItems,
            [
                $"Theme Preset:  {cfg.Theme.PresetName}",
                $"Config File:   {cachedConfigPath}",
                $"Log Directory: {ConfigStore.LogDirectory}"
            ]);
        }

        root.Add(subTabs);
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
