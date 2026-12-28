using System.Text;

namespace LiveClaude.Cli.Tui;

public readonly record struct TuiCell(char Char, Rgb Fg, Rgb Bg, bool Bold = false);

/// <summary>
/// Double-buffered character grid that emits minimal ANSI 24-bit color sequences on flush so the
/// terminal UI renders smoothly without flicker.
/// </summary>
public sealed class AnsiBuffer
{
    private TuiCell[,] _front;
    private TuiCell[,] _back;
    private bool _forceFullRedraw = true;

    public int Width { get; private set; }
    public int Height { get; private set; }

    public AnsiBuffer(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _front = new TuiCell[Height, Width];
        _back = new TuiCell[Height, Width];
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == Width && height == Height)
            return;

        Width = width;
        Height = height;
        _front = new TuiCell[Height, Width];
        _back = new TuiCell[Height, Width];
        _forceFullRedraw = true;
    }

    public void Invalidate() => _forceFullRedraw = true;

    public void Clear(Rgb fg, Rgb bg)
    {
        var blank = new TuiCell(' ', fg, bg);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                _back[y, x] = blank;
    }

    public void SetCell(int x, int y, char ch, Rgb fg, Rgb bg, bool bold = false)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height)
            return;
        if (char.IsControl(ch))
            ch = ' ';
        _back[y, x] = new TuiCell(ch, fg, bg, bold);
    }

    public void FillRect(int x, int y, int w, int h, char ch, Rgb fg, Rgb bg)
    {
        for (var row = y; row < y + h; row++)
            for (var col = x; col < x + w; col++)
                SetCell(col, row, ch, fg, bg);
    }

    public void WriteText(int x, int y, string? text, Rgb fg, Rgb bg, int maxWidth = int.MaxValue, bool bold = false)
    {
        if (string.IsNullOrEmpty(text) || y < 0 || y >= Height || maxWidth <= 0)
            return;

        var limit = Math.Min(Width - x, maxWidth);
        var col = 0;
        foreach (var ch in text)
        {
            if (col >= limit)
                break;
            if (x + col >= 0)
                SetCell(x + col, y, ch, fg, bg, bold);
            col++;
        }
    }

    public void WriteTruncated(int x, int y, string? text, int maxWidth, Rgb fg, Rgb bg, bool bold = false)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0)
            return;

        if (text.Length <= maxWidth)
        {
            WriteText(x, y, text, fg, bg, maxWidth, bold);
            return;
        }

        if (maxWidth == 1)
        {
            SetCell(x, y, '…', fg, bg, bold);
            return;
        }

        WriteText(x, y, text[..(maxWidth - 1)] + "…", fg, bg, maxWidth, bold);
    }

    public void DrawBox(int x, int y, int w, int h, string? title, Rgb borderFg, Rgb titleFg, Rgb bg, bool rounded = true)
    {
        if (w < 2 || h < 2)
            return;

        var tl = rounded ? '╭' : '┌';
        var tr = rounded ? '╮' : '┐';
        var bl = rounded ? '╰' : '└';
        var br = rounded ? '╯' : '┘';

        FillRect(x, y, w, h, ' ', titleFg, bg);

        SetCell(x, y, tl, borderFg, bg);
        SetCell(x + w - 1, y, tr, borderFg, bg);
        SetCell(x, y + h - 1, bl, borderFg, bg);
        SetCell(x + w - 1, y + h - 1, br, borderFg, bg);

        for (var col = x + 1; col < x + w - 1; col++)
        {
            SetCell(col, y, '─', borderFg, bg);
            SetCell(col, y + h - 1, '─', borderFg, bg);
        }

        for (var row = y + 1; row < y + h - 1; row++)
        {
            SetCell(x, row, '│', borderFg, bg);
            SetCell(x + w - 1, row, '│', borderFg, bg);
        }

        if (!string.IsNullOrWhiteSpace(title) && w > 6)
        {
            var label = $" {title} ";
            WriteTruncated(x + 2, y, label, w - 4, titleFg, bg, bold: true);
        }
    }

    public void DrawProgressBar(int x, int y, int width, double percent, Rgb fillFg, Rgb emptyFg, Rgb bg)
    {
        if (width <= 0)
            return;
        var clamped = Math.Clamp(percent, 0, 100);
        var filled = (int)Math.Round(width * clamped / 100.0);
        for (var i = 0; i < width; i++)
        {
            if (i < filled)
                SetCell(x + i, y, '█', fillFg, bg);
            else
                SetCell(x + i, y, '░', emptyFg, bg);
        }
    }

    /// <summary>Builds the ANSI diff string to update the terminal.</summary>
    public string RenderDiff()
    {
        var sb = new StringBuilder(4096);
        Rgb? curFg = null;
        Rgb? curBg = null;
        bool? curBold = null;

        for (var y = 0; y < Height; y++)
        {
            var positioned = false;
            for (var x = 0; x < Width; x++)
            {
                var cell = _back[y, x];
                if (!_forceFullRedraw && cell == _front[y, x])
                {
                    positioned = false;
                    continue;
                }

                _front[y, x] = cell;
                if (!positioned)
                {
                    sb.Append($"\x1b[{y + 1};{x + 1}H");
                    positioned = true;
                }

                if (curBold != cell.Bold)
                {
                    sb.Append(cell.Bold ? "\x1b[1m" : "\x1b[22m");
                    curBold = cell.Bold;
                }

                if (curFg != cell.Fg)
                {
                    sb.Append($"\x1b[38;2;{cell.Fg.R};{cell.Fg.G};{cell.Fg.B}m");
                    curFg = cell.Fg;
                }

                if (curBg != cell.Bg)
                {
                    sb.Append($"\x1b[48;2;{cell.Bg.R};{cell.Bg.G};{cell.Bg.B}m");
                    curBg = cell.Bg;
                }

                sb.Append(cell.Char);
            }
        }

        _forceFullRedraw = false;
        if (sb.Length > 0)
            sb.Append("\x1b[0m");

        return sb.ToString();
    }

    public void Flush(TextWriter output)
    {
        var diff = RenderDiff();
        if (diff.Length > 0)
        {
            // Bracket frame output with synchronized update so terminals commit the frame atomically.
            output.Write("\x1b[?2026h");
            output.Write(diff);
            output.Write("\x1b[?2026l");
        }
        output.Flush();
    }
}
