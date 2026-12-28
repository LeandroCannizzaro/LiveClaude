using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.Cli.Tui.Views;

public sealed class SessionsView : ITuiView
{
    private int _selectedSession;
    private int _selectedField;
    private bool _editingForm;
    private SessionConfig _draft = new();
    private string _cachedPreview = "";
    private bool _cachedPreviewIsError;
    private bool _previewDirty = true;
    private bool _wasModalOpen;

    public string Title => "Sessions";
    public string ShortcutsHint => _editingForm
        ? "↑/↓ Field · Enter Edit/Toggle · Ctrl+S Save · p Trust · a Sign in · Esc Back"
        : "↑/↓ Select · Enter Edit · n New · d Delete · p Trust dir · a Sign in";

    public void OnActivated(TuiContext ctx)
    {
        var sessions = ctx.Config.Sessions;
        if (ctx.SelectedInstanceId is not null)
        {
            var idx = sessions.FindIndex(s => string.Equals(s.Id, ctx.SelectedInstanceId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                _selectedSession = idx;
        }
        LoadDraft(ctx);
    }

    private void LoadDraft(TuiContext ctx)
    {
        var sessions = ctx.Config.Sessions;
        if (sessions.Count > 0)
        {
            _selectedSession = Math.Clamp(_selectedSession, 0, sessions.Count - 1);
            _draft = sessions[_selectedSession].Clone();
        }
        else
        {
            _draft = new SessionConfig();
        }
        _selectedField = 0;
        _previewDirty = true;
    }

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        var t = ctx.Theme;
        var sessions = ctx.Config.Sessions;
        var leftW = Math.Clamp(w / 3, 26, 40);
        var rightW = w - leftW;

        buf.DrawBox(x, y, leftW, h, $"Sessions ({sessions.Count})", !_editingForm ? t.BorderFocused : t.Border, t.Text, t.Surface);
        if (sessions.Count == 0)
        {
            buf.WriteText(x + 2, y + 2, "Press 'n' to create", t.Muted, t.Surface, leftW - 4);
        }
        else
        {
            var visible = Math.Max(1, h - 2);
            var start = Math.Max(0, _selectedSession - visible + 1);
            for (var i = 0; i < visible && start + i < sessions.Count; i++)
            {
                var idx = start + i;
                var s = sessions[idx];
                var sel = idx == _selectedSession;
                var bg = sel ? t.SelectionBg : t.Surface;
                buf.FillRect(x + 1, y + 1 + i, leftW - 2, 1, ' ', t.Text, bg);
                var mark = s.Enabled ? "● " : "○ ";
                buf.WriteTruncated(x + 2, y + 1 + i, mark + s.Name, leftW - 4, sel ? t.Text : t.Muted, bg, bold: sel);
            }
        }

        // Right pane: Session Editor + Command Preview
        var fields = BuildFields();
        var previewH = 4;
        var formH = Math.Max(6, h - previewH);
        var rightTitle = string.IsNullOrWhiteSpace(_draft.Name) ? "New Session" : $"Edit: {_draft.Name}";
        buf.DrawBox(x + leftW, y, rightW, formH, rightTitle, _editingForm ? t.BorderFocused : t.Border, t.Accent, t.Surface);

        var visFields = Math.Max(1, formH - 2);
        var fStart = Math.Max(0, _selectedField - visFields + 1);
        for (var i = 0; i < visFields && fStart + i < fields.Count; i++)
        {
            var idx = fStart + i;
            var (label, value, _) = fields[idx];
            var sel = _editingForm && idx == _selectedField;
            var bg = sel ? t.SelectionBg : t.Surface;
            var rowY = y + 1 + i;

            buf.FillRect(x + leftW + 1, rowY, rightW - 2, 1, ' ', t.Text, bg);
            buf.WriteTruncated(x + leftW + 2, rowY, label, 24, sel ? t.Accent : t.Muted, bg, bold: sel);
            buf.WriteTruncated(x + leftW + 27, rowY, value, Math.Max(1, rightW - 29), t.Text, bg);
        }

        // Command preview box (recomputed only when draft/selection changes, never on every frame)
        if (_wasModalOpen && ctx.ActiveModal is null)
        {
            _wasModalOpen = false;
            _previewDirty = true;
        }
        else if (ctx.ActiveModal is not null)
        {
            _wasModalOpen = true;
        }

        if (_previewDirty)
        {
            _previewDirty = false;
            try
            {
                var product = ProductHost.Get(_draft.ProductId);
                var plan = product.BuildLaunch(_draft, ctx.Config, new LaunchContext(LastStopUtc: _draft.ContinuePrevious ? DateTimeOffset.UtcNow : null));
                _cachedPreview = Cli.CliOutput.FormatCommand(plan.ExecutablePath, plan.Arguments);
                _cachedPreviewIsError = false;
            }
            catch (Exception ex)
            {
                _cachedPreview = ex.Message;
                _cachedPreviewIsError = true;
            }
        }

        buf.DrawBox(x + leftW, y + formH, rightW, previewH, "Command Preview", t.Border, t.Muted, t.Surface);
        buf.WriteTruncated(x + leftW + 2, y + formH + 1, _cachedPreview, rightW - 4, _cachedPreviewIsError ? t.Danger : t.Text, t.Surface);
    }

    public async Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        var sessions = ctx.Config.Sessions;

        if (!_editingForm)
        {
            switch (key.Key)
            {
                case ConsoleKey.UpArrow when _selectedSession > 0:
                    _selectedSession--;
                    LoadDraft(ctx);
                    return true;
                case ConsoleKey.DownArrow when _selectedSession < sessions.Count - 1:
                    _selectedSession++;
                    LoadDraft(ctx);
                    return true;
                case ConsoleKey.Enter when sessions.Count > 0:
                    _editingForm = true;
                    return true;
                case ConsoleKey.N:
                    _draft = new SessionConfig { Name = "New Session", Directory = Environment.CurrentDirectory };
                    _selectedField = 0;
                    _editingForm = true;
                    _previewDirty = true;
                    return true;
                case ConsoleKey.D when sessions.Count > 0:
                {
                    var target = sessions[_selectedSession];
                    ctx.ShowModal(new ConfirmModal("Delete Session", $"Remove session '{target.Name}'?", yes =>
                    {
                        if (!yes) return;
                        _ = Task.Run(async () =>
                        {
                            await ctx.Api.DeleteSessionAsync(target.Id);
                            await ctx.RefreshAsync();
                            LoadDraft(ctx);
                            ctx.ShowToast($"Deleted '{target.Name}'.");
                        });
                    }));
                    return true;
                }
                case ConsoleKey.P:
                    await RunTrustAsync(ctx);
                    return true;
                case ConsoleKey.A:
                    await RunLoginAsync(ctx);
                    return true;
            }
            return false;
        }

        // Editing form
        var fields = BuildFields();
        if (key.Key == ConsoleKey.Escape)
        {
            _editingForm = false;
            LoadDraft(ctx);
            return true;
        }

        if (key.Key == ConsoleKey.S && key.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            await SaveDraftAsync(ctx);
            return true;
        }

        switch (key.Key)
        {
            case ConsoleKey.UpArrow when _selectedField > 0:
                _selectedField--;
                return true;
            case ConsoleKey.DownArrow when _selectedField < fields.Count - 1:
                _selectedField++;
                return true;
            case ConsoleKey.Enter:
                fields[_selectedField].OnEdit(ctx);
                _previewDirty = true;
                return true;
            case ConsoleKey.P:
                await RunTrustAsync(ctx);
                return true;
            case ConsoleKey.A:
                await RunLoginAsync(ctx);
                return true;
            default:
                return false;
        }
    }

    private async Task SaveDraftAsync(TuiContext ctx)
    {
        try
        {
            var saved = await ctx.Api.UpsertSessionAsync(_draft);
            await ctx.RefreshAsync();
            var idx = ctx.Config.Sessions.FindIndex(s => string.Equals(s.Id, saved.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _selectedSession = idx;
            _editingForm = false;
            ctx.ShowToast($"Saved '{saved.Name}'.");
        }
        catch (Exception ex)
        {
            ctx.ShowToast(ex.Message, isError: true);
        }
    }

    private async Task RunTrustAsync(TuiContext ctx)
    {
        var dir = _draft.Directory;
        if (!Directory.Exists(dir))
        {
            ctx.ShowToast($"Directory not found: {dir}", isError: true);
            return;
        }
        var product = ProductHost.Get(_draft.ProductId);
        var exe = product.ResolveExecutable(ctx.Config);
        if (exe is null)
        {
            ctx.ShowToast($"Executable not found for {product.DisplayName}.", isError: true);
            return;
        }
        var plan = product is IInteractiveAgentProduct interactive
            ? interactive.BuildInteractiveLaunch(_draft, ctx.Config)
            : new LaunchPlan(exe, Array.Empty<string>(), dir, new Dictionary<string, string>());
        await ctx.RunExternalInteractiveAsync(plan);
    }

    private async Task RunLoginAsync(TuiContext ctx)
    {
        var product = ProductHost.Get(_draft.ProductId);
        var auth = product.AsAuth();
        var exe = product.ResolveExecutable(ctx.Config);
        if (auth is null || exe is null)
        {
            ctx.ShowToast($"Login not available for {product.DisplayName}.", isError: true);
            return;
        }
        var plan = auth.BuildLoginLaunch(ctx.Config, Directory.Exists(_draft.Directory) ? _draft.Directory : Environment.CurrentDirectory);
        if (plan is null)
        {
            ctx.ShowToast($"Login not available for {product.DisplayName}.", isError: true);
            return;
        }
        await ctx.RunExternalInteractiveAsync(plan);
    }

    private List<(string Label, string Value, Action<TuiContext> OnEdit)> BuildFields()
    {
        var list = new List<(string, string, Action<TuiContext>)>
        {
            ("Name", _draft.Name, ctx => ctx.ShowModal(new InputModal("Session Name", "Display name:", _draft.Name, false, v => { if (v is not null) _draft.Name = v; }))),
            ("Directory", _draft.Directory, ctx => ctx.ShowModal(new InputModal("Directory", "Project directory path:", _draft.Directory, false, v => { if (v is not null) _draft.Directory = v; }))),
            ("Product", ProductHost.TryGet(_draft.ProductId)?.DisplayName ?? _draft.ProductId, ctx =>
            {
                var products = ProductHost.All;
                var names = products.Select(p => p.DisplayName).ToList();
                var cur = Math.Max(0, products.ToList().FindIndex(p => string.Equals(p.Id, _draft.ProductId, StringComparison.OrdinalIgnoreCase)));
                ctx.ShowModal(new ChoiceModal("Product", names, cur, idx => { if (idx is { } i) _draft.ProductId = products[i].Id; }));
            }),
            ("Enabled", _draft.Enabled ? "Yes" : "No", _ => _draft.Enabled = !_draft.Enabled),
            ("AutoStart", _draft.AutoStart ? "Yes" : "No", _ => _draft.AutoStart = !_draft.AutoStart),
        };

        if (string.Equals(_draft.ProductId, ProductIds.Claude, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(("Spawn Mode", _draft.Spawn.ToString(), ctx =>
            {
                var vals = Enum.GetValues<SpawnMode>();
                ctx.ShowModal(new ChoiceModal("Spawn Mode", vals.Select(v => v.ToString()).ToList(), Array.IndexOf(vals, _draft.Spawn), i => { if (i is { } idx) _draft.Spawn = vals[idx]; }));
            }));
            list.Add(("Permission Mode", _draft.PermissionMode.ToString(), ctx =>
            {
                var vals = Enum.GetValues<PermissionMode>();
                ctx.ShowModal(new ChoiceModal("Permission Mode", vals.Select(v => v.ToString()).ToList(), Array.IndexOf(vals, _draft.PermissionMode), i => { if (i is { } idx) _draft.PermissionMode = vals[idx]; }));
            }));
            list.Add(("Capacity", _draft.Capacity.ToString(), ctx => ctx.ShowModal(new InputModal("Capacity", "Max concurrent sessions (1-32):", _draft.Capacity.ToString(), false, v => { if (int.TryParse(v, out var n)) _draft.Capacity = Math.Clamp(n, 1, 32); }))));
            list.Add(("Pre-create Session", _draft.CreateSessionInDir ? "Yes" : "No", _ => _draft.CreateSessionInDir = !_draft.CreateSessionInDir));
            list.Add(("Continue Previous", _draft.ContinuePrevious ? "Yes" : "No", _ => _draft.ContinuePrevious = !_draft.ContinuePrevious));
            list.Add(("Sandbox", _draft.Sandbox ? "Yes" : "No", _ => _draft.Sandbox = !_draft.Sandbox));
            list.Add(("Verbose", _draft.Verbose ? "Yes" : "No", _ => _draft.Verbose = !_draft.Verbose));
            list.Add(("Model", _draft.Model ?? "(default)", ctx => ctx.ShowModal(new InputModal("Model", "Model override (empty for default):", _draft.Model ?? "", false, v => { if (v is not null) _draft.Model = string.IsNullOrWhiteSpace(v) ? null : v; }))));
            list.Add(("Session Id", _draft.SessionId ?? "(none)", ctx => ctx.ShowModal(new InputModal("Fixed Session ID", "Session ID (empty for none):", _draft.SessionId ?? "", false, v => { if (v is not null) _draft.SessionId = string.IsNullOrWhiteSpace(v) ? null : v; }))));
        }
        else if (string.Equals(_draft.ProductId, ProductIds.Codex, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(("Codex Remote Control", _draft.Codex.UseNativeRemoteControl ? "Yes" : "No", _ => _draft.Codex.UseNativeRemoteControl = !_draft.Codex.UseNativeRemoteControl));
            list.Add(("Listen Port", _draft.Codex.Port.ToString(), ctx => ctx.ShowModal(new InputModal("Listen Port", "WebSocket port:", _draft.Codex.Port.ToString(), false, v => { if (int.TryParse(v, out var p)) _draft.Codex.Port = p; }))));
            list.Add(("Local Git Worktree", _draft.Codex.UseLocalWorktree ? "Yes" : "No", _ => _draft.Codex.UseLocalWorktree = !_draft.Codex.UseLocalWorktree));
        }

        list.Add(("Extra Args", _draft.ExtraArgs, ctx => ctx.ShowModal(new InputModal("Extra Arguments", "Appended verbatim:", _draft.ExtraArgs, false, v => { if (v is not null) _draft.ExtraArgs = v; }))));
        list.Add(("[ Save Session ]", "Press Enter to save", ctx => _ = SaveDraftAsync(ctx)));
        return list;
    }
}
