using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Views;

namespace LiveClaude.TgCli.Tui;

/// <summary>
/// Cross-platform clipboard support and path-aware paste handling for Terminal.Gui.
///
/// Terminal.Gui's built-in UnixClipboard relies solely on xclip, which is not installed by default
/// on Ubuntu (and does not cover Wayland sessions using wl-clipboard). On Windows, copying a folder
/// in Explorer places a CF_HDROP list on the clipboard without CF_UNICODETEXT. This wrapper fills
/// both gaps so pasting paths copied from file managers works reliably across Linux and Windows.
/// </summary>
internal static class TgClipboard
{
    public static void Install(IApplication app)
    {
        if (app.Driver is { } driver)
            driver.Clipboard = new TgSystemClipboard(driver.Clipboard);
    }

    public static void BindExtraPasteKeys(TextField field)
    {
        field.KeyBindings.Add(Key.V.WithCtrl.WithShift, Command.Paste);
        field.KeyBindings.Add(Key.InsertChar.WithShift, Command.Paste);
    }

    /// <summary>
    /// Normalizes a pasted filesystem path from common file manager formats:
    /// - GTK/Nautilus x-special/gnome-copied-files ("copy\nfile:///...")
    /// - file:// URIs (with percent-encoding such as %20)
    /// - Windows Explorer "Copy as path" surrounding double/single quotes
    /// - Leading/trailing whitespace and newlines
    /// </summary>
    public static string NormalizePastedPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var lines = raw
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length == 0)
            return string.Empty;

        var startIndex = 0;
        if (lines.Length > 1 &&
            (string.Equals(lines[0], "copy", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(lines[0], "cut", StringComparison.OrdinalIgnoreCase)))
        {
            startIndex = 1;
        }

        var candidate = lines[startIndex].Trim();
        if (candidate.Length == 0)
            return string.Empty;

        if (candidate.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
            uri.IsFile)
        {
            candidate = uri.LocalPath;
        }

        if (candidate.Length >= 2 &&
            ((candidate[0] == '"' && candidate[^1] == '"') ||
             (candidate[0] == '\'' && candidate[^1] == '\'')))
        {
            candidate = candidate[1..^1].Trim();
        }

        return candidate;
    }
}

/// <summary>
/// Single-line TextField tailored for directory and file paths: supports Ctrl+Shift+V / Shift+Insert
/// in addition to Ctrl+V and bracketed paste, and normalizes pasted paths from file managers.
/// </summary>
internal sealed class PathTextField : TextField
{
    public PathTextField()
    {
        TgClipboard.BindExtraPasteKeys(this);
    }

    protected override string OnSanitizingPaste(string text)
    {
        var normalized = TgClipboard.NormalizePastedPath(text);
        return base.OnSanitizingPaste(normalized);
    }
}

internal sealed class TgSystemClipboard : ClipboardBase
{
    private readonly IClipboard? _inner;
    private readonly bool _isSupported;

    public TgSystemClipboard(IClipboard? inner)
    {
        _inner = inner;
        _isSupported = DetectSupported(inner);
    }

    public override bool IsSupported => _isSupported;

    protected override string GetClipboardDataImpl()
    {
        if (OperatingSystem.IsWindows())
            return GetWindowsClipboard();

        if (OperatingSystem.IsLinux())
            return GetLinuxClipboard();

        return TryGetFromInner() ?? string.Empty;
    }

    protected override void SetClipboardDataImpl(string text)
    {
        if (OperatingSystem.IsLinux() && !IsWsl())
        {
            if (TrySetLinuxClipboard(text))
                return;
        }

        if (_inner?.IsSupported == true)
            _inner.TrySetClipboardData(text);
    }

    private string? TryGetFromInner()
    {
        if (_inner?.IsSupported == true && _inner.TryGetClipboardData(out var data) && !string.IsNullOrEmpty(data))
            return data;
        return null;
    }

    private static bool DetectSupported(IClipboard? inner)
    {
        if (OperatingSystem.IsWindows())
            return true;

        if (inner?.IsSupported == true)
            return true;

        if (OperatingSystem.IsLinux())
        {
            return HasCommand("wl-paste") ||
                   HasCommand("xclip") ||
                   HasCommand("xsel") ||
                   HasCommand("python3");
        }

        return false;
    }

    private static bool IsWsl() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSL_DISTRO_NAME")) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSL_INTEROP"));

    // ---------------------------------------------------------------------
    // Windows: delegate to built-in clipboard first, then fall back to CF_HDROP
    // so Ctrl+C on a folder in Windows Explorer pastes its directory path.
    // ---------------------------------------------------------------------

    private string GetWindowsClipboard()
    {
        var text = TryGetFromInner();
        if (!string.IsNullOrEmpty(text))
            return text;

        return TryReadWindowsDropList() ?? string.Empty;
    }

    private static string? TryReadWindowsDropList()
    {
        const uint cfHdrop = 15;
        if (!OpenClipboard(IntPtr.Zero))
            return null;

        try
        {
            var handle = GetClipboardData(cfHdrop);
            if (handle == IntPtr.Zero)
                return null;

            var count = DragQueryFileW(handle, 0xFFFFFFFF, null, 0);
            if (count == 0)
                return null;

            var len = DragQueryFileW(handle, 0, null, 0);
            if (len == 0)
                return null;

            var sb = new StringBuilder((int)len + 1);
            if (DragQueryFileW(handle, 0, sb, (uint)sb.Capacity) == 0)
                return null;

            return sb.ToString();
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    // ---------------------------------------------------------------------
    // Linux: support Wayland (wl-paste), X11 (xclip / xsel), and Python GTK/Tk
    // fallback for stock Ubuntu desktops where xclip/wl-clipboard are absent.
    // ---------------------------------------------------------------------

    private string GetLinuxClipboard()
    {
        if (IsWsl())
        {
            var wsl = TryGetFromInner();
            if (!string.IsNullOrEmpty(wsl))
                return wsl;
        }

        var hasWayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var hasX11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

        if (hasWayland && TryReadWlPaste() is { Length: > 0 } wlText)
            return wlText;

        if (hasX11)
        {
            if (TryReadXclip() is { Length: > 0 } xclipText)
                return xclipText;
            if (TryReadXsel() is { Length: > 0 } xselText)
                return xselText;
        }

        if (!hasWayland && TryReadWlPaste() is { Length: > 0 } wlFallback)
            return wlFallback;

        if (!hasX11)
        {
            if (TryReadXclip() is { Length: > 0 } xclipFallback)
                return xclipFallback;
            if (TryReadXsel() is { Length: > 0 } xselFallback)
                return xselFallback;
        }

        if (TryReadViaPython() is { Length: > 0 } pyText)
            return pyText;

        return TryGetFromInner() ?? string.Empty;
    }

    private static bool TrySetLinuxClipboard(string text)
    {
        var hasWayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var hasX11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

        if (hasWayland && HasCommand("wl-copy") && RunWriteProcess("wl-copy", [], text))
            return true;

        if (hasX11 && HasCommand("xclip") && RunWriteProcess("xclip", ["-selection", "clipboard", "-i"], text))
            return true;

        if (hasX11 && HasCommand("xsel") && RunWriteProcess("xsel", ["--clipboard", "--input"], text))
            return true;

        if (!hasWayland && HasCommand("wl-copy") && RunWriteProcess("wl-copy", [], text))
            return true;

        return false;
    }

    private static string? TryReadWlPaste()
    {
        if (!HasCommand("wl-paste"))
            return null;

        return RunReadProcess("wl-paste", ["--no-newline", "--type", "text/plain;charset=utf-8"])
            ?? RunReadProcess("wl-paste", ["--no-newline", "--type", "text/plain"])
            ?? RunReadProcess("wl-paste", ["--no-newline", "--type", "text/uri-list"])
            ?? RunReadProcess("wl-paste", ["--no-newline"]);
    }

    private static string? TryReadXclip()
    {
        if (!HasCommand("xclip"))
            return null;

        return RunReadProcess("xclip", ["-selection", "clipboard", "-o", "-t", "UTF8_STRING"])
            ?? RunReadProcess("xclip", ["-selection", "clipboard", "-o", "-t", "text/uri-list"])
            ?? RunReadProcess("xclip", ["-selection", "clipboard", "-o"]);
    }

    private static string? TryReadXsel()
    {
        if (!HasCommand("xsel"))
            return null;

        return RunReadProcess("xsel", ["--clipboard", "--output"]);
    }

    private static string? TryReadViaPython()
    {
        if (!HasCommand("python3"))
            return null;

        // Works on stock Ubuntu Desktop (python3-gi / GTK3 is pre-installed), falling back to tkinter.
        const string script =
            "import sys\n" +
            "try:\n" +
            "    import gi\n" +
            "    gi.require_version('Gtk', '3.0')\n" +
            "    from gi.repository import Gtk, Gdk\n" +
            "    cb = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)\n" +
            "    txt = cb.wait_for_text()\n" +
            "    if txt:\n" +
            "        sys.stdout.write(txt)\n" +
            "        sys.exit(0)\n" +
            "    uris = cb.wait_for_uris()\n" +
            "    if uris:\n" +
            "        sys.stdout.write(uris[0])\n" +
            "        sys.exit(0)\n" +
            "except Exception:\n" +
            "    pass\n" +
            "try:\n" +
            "    import tkinter as tk\n" +
            "    r = tk.Tk()\n" +
            "    r.withdraw()\n" +
            "    txt = r.clipboard_get()\n" +
            "    r.destroy()\n" +
            "    if txt:\n" +
            "        sys.stdout.write(txt)\n" +
            "        sys.exit(0)\n" +
            "except Exception:\n" +
            "    pass\n" +
            "sys.exit(1)\n";

        return RunReadProcess("python3", ["-c", script]);
    }

    private static bool HasCommand(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
            return false;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full))
                    return true;
            }
            catch
            {
                // ignore malformed PATH entries
            }
        }
        return false;
    }

    private static string? RunReadProcess(string fileName, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;

            var outputTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return null;
            }

            if (proc.ExitCode != 0)
                return null;

            var text = outputTask.GetAwaiter().GetResult();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private static bool RunWriteProcess(string fileName, string[] args, string input)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = Encoding.UTF8
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null)
                return false;

            proc.StandardInput.Write(input);
            proc.StandardInput.Close();

            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return false;
            }

            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
