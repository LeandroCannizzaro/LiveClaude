using LiveClaude.Core.Claude;
using LiveClaude.Core.Config;
using LiveClaude.Core.Logging;
using LiveClaude.Core.Model;

namespace LiveClaude.Cli.Tui.Views;

public sealed class EnvironmentsView : ITuiView
{
    private sealed class EnvRow
    {
        public required RemoteEnvironment Env { get; init; }
        public required EnvironmentClassification Class { get; init; }
        public bool Selected { get; set; }
        public string? LastError { get; set; }
    }

    private readonly List<EnvRow> _rows = new();
    private int _cursor;
    private bool _showNonBridge;
    private bool _loading;
    private string _status = "Press 'r' to load environments.";

    public string Title => "Environments";
    public string ShortcutsHint => "↑/↓ Move · Space Toggle · d Select duplicates · s Select stale · Del/x Delete · b Non-bridge · r Reload";

    public void OnActivated(TuiContext ctx)
    {
        if (_rows.Count == 0 && !_loading)
            _ = LoadAsync(ctx);
    }

    private async Task LoadAsync(TuiContext ctx)
    {
        _loading = true;
        _status = "Loading environments from Anthropic API…";
        try
        {
            ConfigStore.EnsureDirectories();
            using var log = new RollingLogWriter(Path.Combine(ConfigStore.LogDirectory, "environments.log"), maxSizeMb: 4);
            using var client = new EnvironmentsClient(log: l => log.Write(l));
            var all = await client.ListAsync();
            var filtered = _showNonBridge ? all : all.Where(e => e.IsBridge).ToList();

            _rows.Clear();
            foreach (var env in filtered.OrderBy(e => e.Directory ?? e.Name).ThenByDescending(e => e.CreatedUtc))
            {
                var cls = EnvironmentClassifier.Describe(env, ctx.Status.Instances, ctx.Config.Sessions);
                _rows.Add(new EnvRow { Env = env, Class = cls });
            }
            _status = $"{_rows.Count} environment(s) loaded.";
        }
        catch (Exception ex)
        {
            _status = ex.Message;
            ctx.ShowToast(ex.Message, isError: true);
        }
        finally
        {
            _loading = false;
        }
    }

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        var t = ctx.Theme;
        var selectedCount = _rows.Count(r => r.Selected);
        var title = $"Environments ({_rows.Count}) · {selectedCount} selected · {_status}";
        buf.DrawBox(x, y, w, h, title, t.BorderFocused, t.Accent, t.Surface);

        if (_rows.Count == 0)
        {
            buf.WriteText(x + 2, y + 2, _status, t.Muted, t.Surface, w - 4);
            return;
        }

        _cursor = Math.Clamp(_cursor, 0, _rows.Count - 1);
        var visible = Math.Max(1, h - 2);
        var start = Math.Max(0, _cursor - visible + 1);

        for (var i = 0; i < visible && start + i < _rows.Count; i++)
        {
            var idx = start + i;
            var row = _rows[idx];
            var isCur = idx == _cursor;
            var bg = isCur ? t.SelectionBg : t.Surface;
            var rowY = y + 1 + i;

            buf.FillRect(x + 1, rowY, w - 2, 1, ' ', t.Text, bg);

            var check = row.Class.Usage == EnvironmentUsage.InUse
                ? "[P]"
                : (row.Selected ? "[x]" : "[ ]");
            var (usageText, usageFg) = row.Class.Usage switch
            {
                EnvironmentUsage.InUse => ($"live ({row.Class.OwnerName ?? "protected"})", t.Success),
                EnvironmentUsage.Stale => ("stale", t.Warning),
                _ => (row.Env.IsBridge ? "untracked" : "non-bridge", t.Muted)
            };

            buf.WriteText(x + 2, rowY, check, row.Selected ? t.Accent : t.Muted, bg);
            buf.WriteTruncated(x + 6, rowY, usageText, 18, usageFg, bg, bold: row.Class.Usage == EnvironmentUsage.InUse);
            buf.WriteTruncated(x + 25, rowY, row.Env.Directory ?? row.Env.Name, Math.Max(1, w - 46), t.Text, bg, bold: isCur);

            var right = row.LastError ?? row.Env.CreatedUtc?.ToLocalTime().ToString("dd MMM HH:mm") ?? "—";
            var rightFg = row.LastError is not null ? t.Danger : t.Muted;
            if (w > 48)
                buf.WriteTruncated(x + w - 20, rowY, right, 18, rightFg, bg);
        }
    }

    public Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        switch (key.Key)
        {
            case ConsoleKey.R:
                _ = LoadAsync(ctx);
                return Task.FromResult(true);
            case ConsoleKey.B:
                _showNonBridge = !_showNonBridge;
                _ = LoadAsync(ctx);
                return Task.FromResult(true);
            case ConsoleKey.UpArrow when _cursor > 0:
                _cursor--;
                return Task.FromResult(true);
            case ConsoleKey.DownArrow when _cursor < _rows.Count - 1:
                _cursor++;
                return Task.FromResult(true);
            case ConsoleKey.Spacebar when _rows.Count > 0:
            {
                var row = _rows[_cursor];
                if (row.Class.Usage == EnvironmentUsage.InUse)
                    ctx.ShowToast(row.Class.ProtectionNote ?? "Live environment is protected.", isError: true);
                else
                    row.Selected = !row.Selected;
                return Task.FromResult(true);
            }
            case ConsoleKey.S:
                foreach (var row in _rows)
                    row.Selected = row.Class.Usage == EnvironmentUsage.Stale;
                return Task.FromResult(true);
            case ConsoleKey.D:
            {
                var dups = EnvironmentClassifier
                    .FindDuplicates(_rows.Select(r => r.Env), ctx.Status.Instances)
                    .Select(e => e.Id)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var row in _rows)
                    row.Selected = row.Class.Usage != EnvironmentUsage.InUse && dups.Contains(row.Env.Id);
                return Task.FromResult(true);
            }
            case ConsoleKey.Delete or ConsoleKey.X:
            {
                var targets = _rows.Where(r => r.Selected && r.Class.Usage != EnvironmentUsage.InUse).ToList();
                if (targets.Count == 0)
                {
                    ctx.ShowToast("Select at least one non-live environment first.", isError: true);
                    return Task.FromResult(true);
                }
                ctx.ShowModal(new ConfirmModal("Delete Environments", $"Delete {targets.Count} selected environment(s)?", yes =>
                {
                    if (yes) _ = DeleteBatchAsync(targets, force: false, ctx);
                }));
                return Task.FromResult(true);
            }
            default:
                return Task.FromResult(false);
        }
    }

    private async Task DeleteBatchAsync(List<EnvRow> targets, bool force, TuiContext ctx)
    {
        ConfigStore.EnsureDirectories();
        using var log = new RollingLogWriter(Path.Combine(ConfigStore.LogDirectory, "environments.log"), maxSizeMb: 4);
        using var client = new EnvironmentsClient(log: l => log.Write(l));

        var needsForce = new List<EnvRow>();
        var deleted = 0;

        foreach (var row in targets)
        {
            try
            {
                await client.DeleteAsync(row.Env.Id, force);
                _rows.Remove(row);
                deleted++;
            }
            catch (EnvironmentsApiException ex)
            {
                row.LastError = ex.Message;
                if (ex.RequiresForce && !force)
                    needsForce.Add(row);
            }
        }

        if (needsForce.Count > 0)
        {
            ctx.ShowModal(new ConfirmModal(
                "409 Conflict — Force Delete?",
                $"{needsForce.Count} environment(s) still have active session records attached. Force delete with force=true?",
                yes =>
                {
                    if (yes) _ = DeleteBatchAsync(needsForce, force: true, ctx);
                }));
        }
        else
        {
            ctx.ShowToast($"Deleted {deleted} environment(s).");
        }
    }
}
