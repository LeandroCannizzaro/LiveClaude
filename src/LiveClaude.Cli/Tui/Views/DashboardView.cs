using LiveClaude.Cli.Cli;
using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.Cli.Tui.Views;

public sealed class DashboardView : ITuiView
{
    private int _selected;

    public string Title => "Dashboard";
    public string ShortcutsHint => "↑/↓ Select · s Start · x Stop · r Restart · p Trust · t Terminal · l Logs · e Edit · n New";

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        var t = ctx.Theme;
        var instances = ctx.Status.Instances;
        if (instances.Count > 0)
            _selected = Math.Clamp(_selected, 0, instances.Count - 1);

        var listH = Math.Max(7, h - 8);
        var detailH = h - listH;

        buf.DrawBox(x, y, w, listH, $"Supervised Instances ({instances.Count})", t.BorderFocused, t.Accent, t.Surface);

        if (instances.Count == 0)
        {
            buf.WriteText(x + 2, y + 2, "No sessions configured yet. Press 'n' or switch to [2] Sessions to add one.", t.Muted, t.Surface, w - 4);
        }
        else
        {
            // Column header
            var hdrY = y + 1;
            buf.WriteText(x + 2, hdrY, "Name", t.Muted, t.Surface, bold: true);
            buf.WriteText(x + 24, hdrY, "Product", t.Muted, t.Surface, bold: true);
            buf.WriteText(x + 40, hdrY, "State", t.Muted, t.Surface, bold: true);
            buf.WriteText(x + 58, hdrY, "PID", t.Muted, t.Surface, bold: true);
            buf.WriteText(x + 67, hdrY, "Uptime", t.Muted, t.Surface, bold: true);
            buf.WriteText(x + 77, hdrY, "Directory", t.Muted, t.Surface, bold: true);

            var visible = Math.Max(1, listH - 3);
            var start = Math.Max(0, _selected - visible + 1);
            for (var i = 0; i < visible && start + i < instances.Count; i++)
            {
                var idx = start + i;
                var inst = instances[idx];
                var rowY = y + 2 + i;
                var isSel = idx == _selected;
                var rowBg = isSel ? t.SelectionBg : t.Surface;

                buf.FillRect(x + 1, rowY, w - 2, 1, ' ', t.Text, rowBg);
                buf.WriteTruncated(x + 2, rowY, (isSel ? "▸ " : "  ") + inst.Name, 21, t.Text, rowBg, bold: isSel);
                buf.WriteTruncated(x + 24, rowY, inst.ProductDisplayName, 15, t.Muted, rowBg);

                var (badge, badgeFg) = StateBadge(inst.State, t);
                buf.WriteTruncated(x + 40, rowY, badge, 17, badgeFg, rowBg, bold: true);
                buf.WriteTruncated(x + 58, rowY, inst.ProcessId?.ToString() ?? "—", 8, t.Muted, rowBg);
                buf.WriteTruncated(x + 67, rowY, CliOutput.FormatUptime(inst.StartedUtc), 9, t.Muted, rowBg);
                buf.WriteTruncated(x + 77, rowY, inst.Directory, Math.Max(1, w - 79), t.Muted, rowBg);
            }
        }

        // Details box
        var detY = y + listH;
        buf.DrawBox(x, detY, w, detailH, "Selected Instance Details", t.Border, t.Text, t.Surface);

        if (instances.Count > 0)
        {
            var sel = instances[_selected];
            ctx.SelectedInstanceId = sel.Id;
            buf.WriteTruncated(x + 2, detY + 1, $"ID: {sel.Id}   Restarts: {sel.RestartCount}   Last exit: {sel.LastExitCode?.ToString() ?? "—"}", w - 4, t.Muted, t.Surface);
            if (!string.IsNullOrWhiteSpace(sel.SessionUrl))
                buf.WriteTruncated(x + 2, detY + 2, $"Remote URL: {sel.SessionUrl}", w - 4, t.Accent, t.Surface, bold: true);
            else
                buf.WriteTruncated(x + 2, detY + 2, $"Directory: {sel.Directory}", w - 4, t.Text, t.Surface);

            if (detailH > 4)
            {
                var note = sel.AttentionReason ?? sel.LastError ?? sel.StatusDetail ?? sel.LastOutput ?? "—";
                var noteFg = sel.AttentionReason is not null ? t.Warning : (sel.LastError is not null ? t.Danger : t.Muted);
                buf.WriteTruncated(x + 2, detY + 3, $"Status: {note}", w - 4, noteFg, t.Surface);
            }
        }
    }

    public async Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        var instances = ctx.Status.Instances;
        if (key.Key == ConsoleKey.N)
        {
            ctx.SwitchTab(1);
            return true;
        }

        if (instances.Count == 0)
            return false;

        switch (key.Key)
        {
            case ConsoleKey.UpArrow:
                if (_selected > 0) _selected--;
                ctx.SelectedInstanceId = instances[_selected].Id;
                return true;
            case ConsoleKey.DownArrow:
                if (_selected < instances.Count - 1) _selected++;
                ctx.SelectedInstanceId = instances[_selected].Id;
                return true;
            case ConsoleKey.S:
            {
                var inst = instances[_selected];
                ctx.ShowToast($"Starting {inst.Name}…");
                await ctx.Api.StartInstanceAsync(inst.Id);
                return true;
            }
            case ConsoleKey.X:
            {
                var inst = instances[_selected];
                ctx.ShowToast($"Stopping {inst.Name}…");
                await ctx.Api.StopInstanceAsync(inst.Id);
                return true;
            }
            case ConsoleKey.R:
            {
                var inst = instances[_selected];
                ctx.ShowToast($"Restarting {inst.Name}…");
                await ctx.Api.RestartInstanceAsync(inst.Id);
                return true;
            }
            case ConsoleKey.P:
            {
                var inst = instances[_selected];
                PromptTrust(inst, ctx);
                return true;
            }
            case ConsoleKey.T:
                ctx.SwitchTab(2, instances[_selected].Id);
                return true;
            case ConsoleKey.L:
                ctx.SwitchTab(3, instances[_selected].Id);
                return true;
            case ConsoleKey.E or ConsoleKey.Enter:
                ctx.SwitchTab(1, instances[_selected].Id);
                return true;
            default:
                return false;
        }
    }

    internal static void PromptTrust(InstanceSnapshot inst, TuiContext ctx)
    {
        ctx.ShowModal(new ConfirmModal(
            "Trust Directory",
            $"Trust '{inst.Directory}' for {inst.ProductDisplayName}?",
            yes =>
            {
                if (!yes) return;
                _ = Task.Run(async () =>
                {
                    var result = await WorkspaceTrust.AcceptAsync(ctx.Api, inst);
                    ctx.ShowToast(result.Message);
                    if (result.NeedsInteractiveTerminal)
                        ctx.SwitchTab(2, inst.Id);
                });
            }));
    }

    private static (string Text, Rgb Color) StateBadge(InstanceState state, TuiTheme t) => state switch
    {
        InstanceState.Running => ("● Running", t.Success),
        InstanceState.Starting => ("◐ Starting", t.Accent),
        InstanceState.Stopping => ("◑ Stopping", t.Warning),
        InstanceState.NeedsAttention => ("▲ Attention", t.Warning),
        InstanceState.Backoff => ("↻ Backoff", t.Warning),
        InstanceState.Failed => ("✕ Failed", t.Danger),
        InstanceState.Disabled => ("○ Disabled", t.Muted),
        _ => ("○ Stopped", t.Muted)
    };
}
