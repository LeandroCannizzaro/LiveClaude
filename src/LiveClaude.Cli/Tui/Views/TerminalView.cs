using LiveClaude.Cli.Cli.Commands;
using LiveClaude.Vt;

namespace LiveClaude.Cli.Tui.Views;

public sealed class TerminalView : ITuiView
{
    private readonly TerminalScreen _screen = new(80, 24);
    private readonly VtParser _parser;
    private readonly object _gate = new();
    private string? _attachedId;
    private bool _focused;

    public TerminalView()
    {
        _parser = new VtParser(_screen);
    }

    public string Title => "Terminal";
    public bool CapturesAllKeys => _focused;
    public string ShortcutsHint => _focused
        ? "LIVE TERMINAL MODE — Keys sent to process · Press Ctrl+] to release focus"
        : "Enter Attach & focus · [ / ] Switch instance · Ctrl+] Release focus";

    public void OnActivated(TuiContext ctx)
    {
        var targetId = ctx.SelectedInstanceId ?? ctx.Status.Instances.FirstOrDefault()?.Id;
        if (targetId is not null && !string.Equals(targetId, _attachedId, StringComparison.OrdinalIgnoreCase))
            _ = AttachToAsync(targetId, ctx);
    }

    public void OnTerminalOutput(string id, string data)
    {
        if (!string.Equals(id, _attachedId, StringComparison.OrdinalIgnoreCase))
            return;

        lock (_gate)
            _parser.Write(data);
    }

    private async Task AttachToAsync(string id, TuiContext ctx)
    {
        if (_attachedId is not null)
        {
            try { await ctx.Api.DetachAsync(_attachedId); } catch { /* ignore */ }
        }

        _attachedId = id;
        lock (_gate)
            _parser.Write("\x1b[2J\x1b[H");

        try
        {
            var initial = await ctx.Api.AttachAsync(id);
            if (!string.IsNullOrEmpty(initial))
            {
                lock (_gate)
                    _parser.Write(initial);
            }
        }
        catch (Exception ex)
        {
            ctx.ShowToast(ex.Message, isError: true);
        }
    }

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        var t = ctx.Theme;
        var inst = ctx.Status.Instances.FirstOrDefault(i => string.Equals(i.Id, _attachedId, StringComparison.OrdinalIgnoreCase));
        var header = inst is null ? "Terminal (no instance)" : $"Terminal — {inst.Name} ({(_focused ? "FOCUSED" : "view only")})";

        buf.DrawBox(x, y, w, h, header, _focused ? t.BorderFocused : t.Border, _focused ? t.Accent : t.Text, t.Background, rounded: true);

        var innerW = Math.Max(10, w - 2);
        var innerH = Math.Max(4, h - 2);

        lock (_gate)
        {
            if (_screen.Columns != innerW || _screen.Rows != innerH)
            {
                _screen.Resize(innerW, innerH);
                if (_attachedId is not null)
                    _ = ctx.Api.ResizeAsync(_attachedId, innerW, innerH);
            }

            for (var r = 0; r < innerH; r++)
            {
                for (var c = 0; c < innerW; c++)
                {
                    var cell = _screen[r, c];
                    var fg = cell.Foreground >= 0 ? Unpack(cell.Foreground) : t.Text;
                    var bg = cell.Background >= 0 ? Unpack(cell.Background) : t.Background;
                    if (cell.Flags.HasFlag(CellFlags.Inverse))
                        (fg, bg) = (bg, fg);
                    buf.SetCell(x + 1 + c, y + 1 + r, cell.Char, fg, bg, cell.Flags.HasFlag(CellFlags.Bold));
                }
            }

            if (_focused && _screen.CursorVisible)
            {
                var cx = x + 1 + Math.Clamp(_screen.CursorColumn, 0, innerW - 1);
                var cy = y + 1 + Math.Clamp(_screen.CursorRow, 0, innerH - 1);
                var cur = _screen[_screen.CursorRow, _screen.CursorColumn];
                buf.SetCell(cx, cy, cur.Char == '\0' ? ' ' : cur.Char, t.AccentText, t.Accent, bold: true);
            }
        }
    }

    public async Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        if (_focused)
        {
            if ((key.Key == ConsoleKey.Oem6 && key.Modifiers.HasFlag(ConsoleModifiers.Control)) || key.KeyChar == '\x1d')
            {
                _focused = false;
                return true;
            }

            if (_attachedId is not null)
            {
                var seq = TerminalCommands.KeyInfoToVt(key);
                if (!string.IsNullOrEmpty(seq))
                    await ctx.Api.SendInputAsync(_attachedId, seq);
            }
            return true;
        }

        if (key.Key == ConsoleKey.Enter && _attachedId is not null)
        {
            _focused = true;
            return true;
        }

        var instances = ctx.Status.Instances;
        if (instances.Count > 0 && (key.KeyChar == '[' || key.KeyChar == ']'))
        {
            var cur = instances.FindIndex(i => string.Equals(i.Id, _attachedId, StringComparison.OrdinalIgnoreCase));
            var next = key.KeyChar == ']'
                ? (cur + 1) % instances.Count
                : (cur - 1 + instances.Count) % instances.Count;
            ctx.SelectedInstanceId = instances[next].Id;
            await AttachToAsync(instances[next].Id, ctx);
            return true;
        }

        return false;
    }

    private static Rgb Unpack(int rgb) =>
        new((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
}
