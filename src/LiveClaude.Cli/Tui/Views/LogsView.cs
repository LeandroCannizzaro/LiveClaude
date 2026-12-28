using System.Text;
using LiveClaude.Core.Config;

namespace LiveClaude.Cli.Tui.Views;

public sealed class LogsView : ITuiView
{
    private readonly List<string> _lines = new();
    private List<string> _filteredLines = new();
    private bool _filterDirty = true;
    private int _reloadInFlight;
    private int _scrollOffset;
    private bool _follow = true;
    private string _filter = "";
    private string _target = "supervisor";
    private DateTimeOffset _lastPoll;

    public string Title => "Logs";
    public string ShortcutsHint => "↑/↓ Scroll · PgUp/PgDn Page · [ / ] Switch source · f Toggle follow · / Filter";

    public void OnActivated(TuiContext ctx)
    {
        if (ctx.SelectedInstanceId is not null)
            _target = ctx.SelectedInstanceId;
        _lastPoll = DateTimeOffset.UtcNow;
        _ = ReloadAsync(ctx);
    }

    private async Task ReloadAsync(TuiContext ctx)
    {
        if (Interlocked.CompareExchange(ref _reloadInFlight, 1, 0) != 0)
            return;

        try
        {
            var loaded = new List<string>();
            if (_target == "supervisor")
            {
                var path = Path.Combine(ConfigStore.LogDirectory, "supervisor.log");
                if (File.Exists(path))
                    loaded.AddRange(await ReadTailLinesAsync(path, 500));
            }
            else
            {
                var tail = await ctx.Api.GetLogTailAsync(_target, 500);
                loaded.AddRange(tail);
            }

            _lines.Clear();
            _lines.AddRange(loaded);
            _filterDirty = true;
            ctx.Invalidate();
        }
        catch { /* ignore */ }
        finally
        {
            Volatile.Write(ref _reloadInFlight, 0);
        }
    }

    private static async Task<List<string>> ReadTailLinesAsync(string path, int maxLines)
    {
        const int maxBytes = 128 * 1024;
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
        if (fs.Length > maxBytes)
            fs.Seek(-maxBytes, SeekOrigin.End);

        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        if (fs.Position > 0)
            await reader.ReadLineAsync(); // discard partial first line after seek

        var queue = new Queue<string>(maxLines + 1);
        while (await reader.ReadLineAsync() is { } line)
        {
            queue.Enqueue(line);
            if (queue.Count > maxLines)
                queue.Dequeue();
        }
        return [.. queue];
    }

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        if ((DateTimeOffset.UtcNow - _lastPoll).TotalSeconds >= 1.5)
        {
            _lastPoll = DateTimeOffset.UtcNow;
            _ = ReloadAsync(ctx);
        }

        var t = ctx.Theme;
        var sourceName = _target == "supervisor"
            ? "supervisor.log"
            : ctx.Status.Instances.FirstOrDefault(i => string.Equals(i.Id, _target, StringComparison.OrdinalIgnoreCase))?.Name ?? _target;

        var title = $"Logs — {sourceName} · {(_follow ? "FOLLOW" : "PAUSED")}" +
                    (string.IsNullOrEmpty(_filter) ? "" : $" · filter:\"{_filter}\"");

        buf.DrawBox(x, y, w, h, title, t.BorderFocused, t.Accent, t.Surface);

        if (_filterDirty)
        {
            _filterDirty = false;
            _filteredLines = string.IsNullOrEmpty(_filter)
                ? [.. _lines]
                : _lines.Where(l => l.Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var visible = Math.Max(1, h - 2);
        var maxOffset = Math.Max(0, _filteredLines.Count - visible);
        if (_follow)
            _scrollOffset = maxOffset;
        else
            _scrollOffset = Math.Clamp(_scrollOffset, 0, maxOffset);

        for (var i = 0; i < visible && _scrollOffset + i < _filteredLines.Count; i++)
        {
            var line = _filteredLines[_scrollOffset + i];
            var fg = line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("fail", StringComparison.OrdinalIgnoreCase)
                ? t.Danger
                : (line.Contains("warn", StringComparison.OrdinalIgnoreCase) ? t.Warning : t.Text);
            buf.WriteTruncated(x + 2, y + 1 + i, line, w - 4, fg, t.Surface);
        }
    }

    public async Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        switch (key.Key)
        {
            case ConsoleKey.UpArrow:
                _follow = false;
                if (_scrollOffset > 0) _scrollOffset--;
                return true;
            case ConsoleKey.DownArrow:
                _scrollOffset++;
                return true;
            case ConsoleKey.PageUp:
                _follow = false;
                _scrollOffset = Math.Max(0, _scrollOffset - 15);
                return true;
            case ConsoleKey.PageDown:
                _scrollOffset += 15;
                return true;
            case ConsoleKey.F:
                _follow = !_follow;
                return true;
            case ConsoleKey.Oem2 when key.KeyChar == '/':
                ctx.ShowModal(new InputModal("Filter Logs", "Text to match (empty to clear):", _filter, false, v =>
                {
                    if (v is not null)
                    {
                        _filter = v;
                        _filterDirty = true;
                    }
                }));
                return true;
            case ConsoleKey.Oem4 or ConsoleKey.Oem6:
            {
                var sources = new List<string> { "supervisor" };
                sources.AddRange(ctx.Status.Instances.Select(i => i.Id));
                var idx = sources.IndexOf(_target);
                var next = key.KeyChar == ']'
                    ? (idx + 1) % sources.Count
                    : (idx - 1 + sources.Count) % sources.Count;
                _target = sources[next];
                await ReloadAsync(ctx);
                return true;
            }
            default:
                return false;
        }
    }
}
