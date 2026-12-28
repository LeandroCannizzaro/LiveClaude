using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.Cli.Tui.Views;

public sealed class SettingsView : ITuiView
{
    private int _subTab; // 0 = General, 1 = Products, 2 = Theme
    private int _row;
    private AppConfig? _draft;
    private readonly Dictionary<string, string> _resolvedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? _cachedConfigPath;
    private bool _pathsDirty = true;
    private bool _wasModalOpen;

    public string Title => "Settings";
    public string ShortcutsHint => "←/→ Sub-tab · ↑/↓ Field · Enter Edit/Toggle · i Install CLI · Ctrl+S Save";

    public void OnActivated(TuiContext ctx)
    {
        _draft = ctx.Config.Clone();
        _row = 0;
        _pathsDirty = true;
    }

    private void EnsureCachedPaths(AppConfig cfg)
    {
        if (!_pathsDirty)
            return;
        _pathsDirty = false;
        _cachedConfigPath ??= new ConfigStore().Path;
        foreach (var prod in ProductHost.All)
            _resolvedPaths[prod.Id] = prod.ResolveExecutable(cfg) ?? "(not found)";
    }

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        var t = ctx.Theme;
        _draft ??= ctx.Config.Clone();

        if (_wasModalOpen && ctx.ActiveModal is null)
        {
            _wasModalOpen = false;
            _pathsDirty = true;
        }
        else if (ctx.ActiveModal is not null)
        {
            _wasModalOpen = true;
        }

        EnsureCachedPaths(_draft);

        string[] subTabs = ["General", "Products", "Theme & Paths"];
        var tabLabel = string.Join("  |  ", subTabs.Select((s, i) => i == _subTab ? $"[{s}]" : s));
        buf.DrawBox(x, y, w, h, $"Settings — {tabLabel}", t.BorderFocused, t.Accent, t.Surface);

        var items = BuildItems(_draft, ctx);
        _row = Math.Clamp(_row, 0, Math.Max(0, items.Count - 1));

        var visible = Math.Max(1, h - 2);
        var start = Math.Max(0, _row - visible + 1);
        for (var i = 0; i < visible && start + i < items.Count; i++)
        {
            var idx = start + i;
            var (label, val, _) = items[idx];
            var sel = idx == _row;
            var bg = sel ? t.SelectionBg : t.Surface;
            var rowY = y + 1 + i;

            buf.FillRect(x + 1, rowY, w - 2, 1, ' ', t.Text, bg);
            buf.WriteTruncated(x + 2, rowY, (sel ? "▸ " : "  ") + label, 34, sel ? t.Accent : t.Muted, bg, bold: sel);
            buf.WriteTruncated(x + 37, rowY, val, Math.Max(1, w - 39), t.Text, bg);
        }
    }

    public async Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        _draft ??= ctx.Config.Clone();

        if (key.Key == ConsoleKey.S && key.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            await SaveAsync(ctx);
            return true;
        }

        switch (key.Key)
        {
            case ConsoleKey.LeftArrow:
                _subTab = (_subTab + 2) % 3;
                _row = 0;
                return true;
            case ConsoleKey.RightArrow:
                _subTab = (_subTab + 1) % 3;
                _row = 0;
                return true;
            case ConsoleKey.UpArrow when _row > 0:
                _row--;
                return true;
            case ConsoleKey.DownArrow:
            {
                var count = GetItemCount(_draft);
                if (_row < count - 1)
                    _row++;
                return true;
            }
            case ConsoleKey.Enter:
            {
                var items = BuildItems(_draft, ctx);
                if (items.Count > 0)
                    items[Math.Clamp(_row, 0, items.Count - 1)].OnEdit(ctx);
                return true;
            }
            case ConsoleKey.I when _subTab == 1:
            {
                var products = ProductHost.All;
                var pid = products[Math.Clamp(_row / 3, 0, Math.Max(0, products.Count - 1))].Id;
                _ = InstallManagedCliAsync(pid, ctx);
                return true;
            }
            default:
                return false;
        }
    }

    private int GetItemCount(AppConfig cfg) => _subTab switch
    {
        0 => 11,
        1 => ProductHost.All.Count * 3 + 2,
        _ => 4
    };

    private async Task SaveAsync(TuiContext ctx)
    {
        if (_draft is null) return;
        try
        {
            await ctx.Api.SaveSettingsAsync(_draft);
            await ctx.RefreshAsync();
            ctx.ShowToast("Settings saved.");
        }
        catch (Exception ex)
        {
            ctx.ShowToast(ex.Message, isError: true);
        }
    }

    private static async Task InstallManagedCliAsync(string productId, TuiContext ctx)
    {
        var product = ProductHost.TryGet(productId);
        if (product is null || !ManagedCli.IsAvailable(productId))
        {
            ctx.ShowToast($"Managed CLI not available for {productId}.", isError: true);
            return;
        }

        ctx.ShowToast($"Installing {productId} CLI…");
        var error = await ManagedCli.EnsureAvailableAsync(product, ctx.Config, report: null, p => ctx.ActiveInstall = p, update: true);
        ctx.ActiveInstall = null;
        if (error is null)
        {
            var installed = product.ListInstalls(ctx.Config).FirstOrDefault(i => i.Source.Contains("Managed", StringComparison.OrdinalIgnoreCase))
                            ?? product.ListInstalls(ctx.Config).FirstOrDefault();
            await ctx.RefreshAsync();
            ctx.ShowToast($"Installed {productId} CLI ({installed?.Version ?? "latest"}).");
        }
        else
        {
            ctx.ShowToast(error, isError: true);
        }
    }

    private List<(string Label, string Value, Action<TuiContext> OnEdit)> BuildItems(AppConfig cfg, TuiContext ctx)
    {
        if (_subTab == 0)
        {
            return
            [
                ("Backoff Initial (s)", cfg.Backoff.InitialSeconds.ToString(), c => c.ShowModal(new InputModal("Backoff Initial", "Seconds:", cfg.Backoff.InitialSeconds.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.Backoff.InitialSeconds = n; }))),
                ("Backoff Max (s)", cfg.Backoff.MaxSeconds.ToString(), c => c.ShowModal(new InputModal("Backoff Max", "Seconds:", cfg.Backoff.MaxSeconds.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.Backoff.MaxSeconds = n; }))),
                ("Backoff Multiplier", cfg.Backoff.Multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture), c => c.ShowModal(new InputModal("Backoff Multiplier", "Multiplier:", cfg.Backoff.Multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture), false, v => { if (double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var n)) cfg.Backoff.Multiplier = n; }))),
                ("Reset Healthy After (s)", cfg.Backoff.ResetAfterHealthySeconds.ToString(), c => c.ShowModal(new InputModal("Reset Healthy", "Seconds:", cfg.Backoff.ResetAfterHealthySeconds.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.Backoff.ResetAfterHealthySeconds = n; }))),
                ("Max Restarts (0 = forever)", cfg.Backoff.MaxRestarts.ToString(), c => c.ShowModal(new InputModal("Max Restarts", "Count:", cfg.Backoff.MaxRestarts.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.Backoff.MaxRestarts = n; }))),
                ("Graceful Stop Wait (s)", cfg.GracefulStopSeconds.ToString(), c => c.ShowModal(new InputModal("Graceful Stop", "Seconds:", cfg.GracefulStopSeconds.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.GracefulStopSeconds = n; }))),
                ("Health Check Interval (s)", cfg.HealthCheckSeconds.ToString(), c => c.ShowModal(new InputModal("Health Check", "Seconds:", cfg.HealthCheckSeconds.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.HealthCheckSeconds = n; }))),
                ("Log Tail Lines", cfg.LogTailLines.ToString(), c => c.ShowModal(new InputModal("Log Tail Lines", "Lines:", cfg.LogTailLines.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.LogTailLines = n; }))),
                ("Log Max Size (MB)", cfg.LogMaxSizeMb.ToString(), c => c.ShowModal(new InputModal("Log Max Size", "MB:", cfg.LogMaxSizeMb.ToString(), false, v => { if (int.TryParse(v, out var n)) cfg.LogMaxSizeMb = n; }))),
                ("Use Pseudo Console (PTY)", cfg.UsePseudoConsole ? "Yes" : "No", _ => cfg.UsePseudoConsole = !cfg.UsePseudoConsole),
                ("[ Save Settings ]", "Press Enter to save", c => _ = SaveAsync(c))
            ];
        }

        if (_subTab == 1)
        {
            var list = new List<(string, string, Action<TuiContext>)>();
            foreach (var prod in ProductHost.All)
            {
                var settings = cfg.Products.ForProduct(prod.Id)!;
                var resolved = _resolvedPaths.TryGetValue(prod.Id, out var r) ? r : "(not found)";
                list.Add(($"{prod.DisplayName} — Source", settings.EffectiveSource.ToString(), c =>
                {
                    var vals = Enum.GetValues<CliSource>();
                    c.ShowModal(new ChoiceModal($"{prod.DisplayName} CLI Source", vals.Select(v => v.ToString()).ToList(), Array.IndexOf(vals, settings.EffectiveSource), i =>
                    {
                        if (i is { } idx) settings.Source = vals[idx];
                    }));
                }));
                list.Add(($"{prod.DisplayName} — Path", settings.Path ?? "(auto)", c =>
                    c.ShowModal(new InputModal($"{prod.DisplayName} Executable", "External path (empty for auto):", settings.Path ?? "", false, v =>
                    {
                        if (v is not null) settings.Path = string.IsNullOrWhiteSpace(v) ? null : v;
                    }))));
                list.Add(($"{prod.DisplayName} — Resolved", resolved + " (press 'i' to install managed)", c => _ = InstallManagedCliAsync(prod.Id, c)));
            }
            list.Add(("Claude Track Environments", cfg.Products.Claude.TrackEnvironments ? "Yes" : "No", _ => cfg.Products.Claude.TrackEnvironments = !cfg.Products.Claude.TrackEnvironments));
            list.Add(("[ Save Settings ]", "Press Enter to save", c => _ = SaveAsync(c)));
            return list;
        }

        // Theme & Paths
        return
        [
            ("Theme Preset", cfg.Theme.PresetName, c =>
            {
                string[] presets = ["Default Dark", "Default Light", "Nord"];
                var cur = Math.Max(0, Array.IndexOf(presets, cfg.Theme.PresetName));
                c.ShowModal(new ChoiceModal("Theme Preset", presets, cur, i =>
                {
                    if (i is { } idx)
                    {
                        cfg.Theme.PresetName = presets[idx];
                        c.Theme = TuiTheme.FromPreset(cfg.Theme.PresetName);
                    }
                }));
            }),
            ("Config File", _cachedConfigPath ?? "", _ => { }),
            ("Log Directory", ConfigStore.LogDirectory, _ => { }),
            ("[ Save Settings ]", "Press Enter to save", c => _ = SaveAsync(c))
        ];
    }
}
