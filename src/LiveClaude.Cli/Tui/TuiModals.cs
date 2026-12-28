namespace LiveClaude.Cli.Tui;

public interface ITuiModal
{
    void Render(AnsiBuffer buf, TuiTheme theme);
    bool HandleKey(ConsoleKeyInfo key);
}

public sealed class ConfirmModal : ITuiModal
{
    private readonly string _title;
    private readonly string _message;
    private readonly Action<bool> _onComplete;
    private bool _yesSelected;

    public ConfirmModal(string title, string message, Action<bool> onComplete, bool defaultYes = false)
    {
        _title = title;
        _message = message;
        _onComplete = onComplete;
        _yesSelected = defaultYes;
    }

    public void Render(AnsiBuffer buf, TuiTheme theme)
    {
        var w = Math.Min(68, Math.Max(36, buf.Width - 8));
        var lines = Wrap(_message, w - 4);
        var h = Math.Min(buf.Height - 4, lines.Count + 6);
        var x = (buf.Width - w) / 2;
        var y = (buf.Height - h) / 2;

        buf.DrawBox(x, y, w, h, _title, theme.BorderFocused, theme.Accent, theme.Surface);
        for (var i = 0; i < lines.Count && i < h - 5; i++)
            buf.WriteText(x + 2, y + 2 + i, lines[i], theme.Text, theme.Surface, w - 4);

        var btnY = y + h - 2;
        var yesBg = _yesSelected ? theme.Accent : theme.SurfaceAlt;
        var yesFg = _yesSelected ? theme.AccentText : theme.Text;
        var noBg = !_yesSelected ? theme.Accent : theme.SurfaceAlt;
        var noFg = !_yesSelected ? theme.AccentText : theme.Text;

        buf.WriteText(x + w - 20, btnY, "  Yes  ", yesFg, yesBg, bold: _yesSelected);
        buf.WriteText(x + w - 11, btnY, "  No   ", noFg, noBg, bold: !_yesSelected);
        buf.WriteText(x + 2, btnY, "←/→ select · Enter confirm · Esc cancel", theme.Muted, theme.Surface, w - 24);
    }

    public bool HandleKey(ConsoleKeyInfo key)
    {
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow or ConsoleKey.RightArrow or ConsoleKey.Tab:
                _yesSelected = !_yesSelected;
                return false;
            case ConsoleKey.Y:
                _onComplete(true);
                return true;
            case ConsoleKey.N or ConsoleKey.Escape:
                _onComplete(false);
                return true;
            case ConsoleKey.Enter:
                _onComplete(_yesSelected);
                return true;
            default:
                return false;
        }
    }

    public static List<string> Wrap(string text, int maxWidth)
    {
        var result = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (paragraph.Length <= maxWidth)
            {
                result.Add(paragraph);
                continue;
            }

            var words = paragraph.Split(' ');
            var line = "";
            foreach (var word in words)
            {
                if (line.Length + word.Length + 1 > maxWidth)
                {
                    if (line.Length > 0) result.Add(line);
                    line = word.Length > maxWidth ? word[..maxWidth] : word;
                }
                else
                {
                    line = line.Length == 0 ? word : $"{line} {word}";
                }
            }
            if (line.Length > 0) result.Add(line);
        }
        return result;
    }
}

public sealed class InputModal : ITuiModal
{
    private readonly string _title;
    private readonly string _label;
    private readonly bool _masked;
    private readonly Action<string?> _onComplete;
    private string _value;

    public InputModal(string title, string label, string initialValue, bool masked, Action<string?> onComplete)
    {
        _title = title;
        _label = label;
        _value = initialValue;
        _masked = masked;
        _onComplete = onComplete;
    }

    public void Render(AnsiBuffer buf, TuiTheme theme)
    {
        var w = Math.Min(72, Math.Max(40, buf.Width - 8));
        var h = 7;
        var x = (buf.Width - w) / 2;
        var y = (buf.Height - h) / 2;

        buf.DrawBox(x, y, w, h, _title, theme.BorderFocused, theme.Accent, theme.Surface);
        buf.WriteTruncated(x + 2, y + 2, _label, w - 4, theme.Muted, theme.Surface);

        var display = _masked ? new string('●', _value.Length) : _value;
        var fieldW = w - 4;
        if (display.Length >= fieldW)
            display = display[^(fieldW - 1)..];

        buf.FillRect(x + 2, y + 3, fieldW, 1, ' ', theme.Text, theme.SurfaceAlt);
        buf.WriteText(x + 2, y + 3, display + "▌", theme.Text, theme.SurfaceAlt, fieldW);
        buf.WriteText(x + 2, y + 5, "Enter save · Esc cancel", theme.Muted, theme.Surface, w - 4);
    }

    public bool HandleKey(ConsoleKeyInfo key)
    {
        switch (key.Key)
        {
            case ConsoleKey.Escape:
                _onComplete(null);
                return true;
            case ConsoleKey.Enter:
                _onComplete(_value);
                return true;
            case ConsoleKey.Backspace:
                if (_value.Length > 0)
                    _value = _value[..^1];
                return false;
            default:
                if (!char.IsControl(key.KeyChar))
                    _value += key.KeyChar;
                return false;
        }
    }
}

public sealed class ChoiceModal : ITuiModal
{
    private readonly string _title;
    private readonly IReadOnlyList<string> _options;
    private readonly Action<int?> _onComplete;
    private int _index;

    public ChoiceModal(string title, IReadOnlyList<string> options, int initialIndex, Action<int?> onComplete)
    {
        _title = title;
        _options = options;
        _index = Math.Clamp(initialIndex, 0, Math.Max(0, options.Count - 1));
        _onComplete = onComplete;
    }

    public void Render(AnsiBuffer buf, TuiTheme theme)
    {
        var w = Math.Min(60, Math.Max(36, buf.Width - 8));
        var h = Math.Min(buf.Height - 4, _options.Count + 5);
        var x = (buf.Width - w) / 2;
        var y = (buf.Height - h) / 2;

        buf.DrawBox(x, y, w, h, _title, theme.BorderFocused, theme.Accent, theme.Surface);
        var visible = h - 4;
        var start = Math.Max(0, _index - visible + 1);
        for (var i = 0; i < visible && start + i < _options.Count; i++)
        {
            var idx = start + i;
            var sel = idx == _index;
            var bg = sel ? theme.SelectionBg : theme.Surface;
            var fg = sel ? theme.Text : theme.Muted;
            buf.FillRect(x + 2, y + 2 + i, w - 4, 1, ' ', fg, bg);
            buf.WriteTruncated(x + 2, y + 2 + i, (sel ? "▸ " : "  ") + _options[idx], w - 4, fg, bg, bold: sel);
        }

        buf.WriteText(x + 2, y + h - 2, "↑/↓ choose · Enter select · Esc cancel", theme.Muted, theme.Surface, w - 4);
    }

    public bool HandleKey(ConsoleKeyInfo key)
    {
        switch (key.Key)
        {
            case ConsoleKey.UpArrow:
                if (_index > 0) _index--;
                return false;
            case ConsoleKey.DownArrow:
                if (_index < _options.Count - 1) _index++;
                return false;
            case ConsoleKey.Enter:
                _onComplete(_index);
                return true;
            case ConsoleKey.Escape:
                _onComplete(null);
                return true;
            default:
                return false;
        }
    }
}
