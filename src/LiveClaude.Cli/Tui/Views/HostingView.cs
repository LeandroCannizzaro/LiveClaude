using LiveClaude.Abstractions;
using LiveClaude.Service;

namespace LiveClaude.Cli.Tui.Views;

public sealed class HostingView : ITuiView
{
    private int _scopeIndex; // 0 = user, 1 = system
    private string _userStatus = "checking…";
    private string _systemStatus = "checking…";
    private string _account = PlatformLoader.Current.Processes.CurrentUserName;
    private string _lastResult = "";
    private bool _busy;

    public string Title => "Hosting";
    public string ShortcutsHint => "←/→ Switch host · i Install · s Start · x Stop · u Uninstall · a Account · r Refresh";

    public void OnActivated(TuiContext ctx) => _ = RefreshStatusAsync();

    private async Task RefreshStatusAsync()
    {
        var p = PlatformLoader.Current;
        var u = await p.UserAutostart.QueryAsync();
        _userStatus = u.Describe();
        if (p.SystemAutostart is not null)
        {
            var s = await p.SystemAutostart.QueryAsync();
            _systemStatus = s.Describe();
        }
        else
        {
            _systemStatus = "Not supported on this OS";
        }
    }

    public void Render(AnsiBuffer buf, int x, int y, int w, int h, TuiContext ctx)
    {
        var t = ctx.Theme;
        var p = PlatformLoader.Current;
        var halfW = w / 2;

        // User host card
        var userBorder = _scopeIndex == 0 ? t.BorderFocused : t.Border;
        buf.DrawBox(x, y, halfW, h - 5, $"User Session Host (recommended)", userBorder, _scopeIndex == 0 ? t.Accent : t.Text, t.Surface);
        buf.WriteTruncated(x + 2, y + 2, p.UserAutostart.DisplayName, halfW - 4, t.Text, t.Surface, bold: true);
        buf.WriteTruncated(x + 2, y + 3, $"Status: {_userStatus}", halfW - 4, t.Accent, t.Surface);
        buf.WriteTruncated(x + 2, y + 5, p.UserAutostart.Summary, halfW - 4, t.Muted, t.Surface);
        if (!string.IsNullOrWhiteSpace(p.UserAutostart.StartBeforeSignInRequirement))
            buf.WriteTruncated(x + 2, y + 6, p.UserAutostart.StartBeforeSignInRequirement, halfW - 4, t.Muted, t.Surface);

        // System host card
        var sysBorder = _scopeIndex == 1 ? t.BorderFocused : t.Border;
        buf.DrawBox(x + halfW, y, w - halfW, h - 5, "System-Wide Host", sysBorder, _scopeIndex == 1 ? t.Accent : t.Text, t.Surface);
        if (p.SystemAutostart is { } sys)
        {
            buf.WriteTruncated(x + halfW + 2, y + 2, sys.DisplayName, w - halfW - 4, t.Text, t.Surface, bold: true);
            buf.WriteTruncated(x + halfW + 2, y + 3, $"Status: {_systemStatus}", w - halfW - 4, t.Accent, t.Surface);
            buf.WriteTruncated(x + halfW + 2, y + 5, sys.Summary, w - halfW - 4, t.Muted, t.Surface);
            buf.WriteTruncated(x + halfW + 2, y + 7, $"Account: {_account}", w - halfW - 4, t.Text, t.Surface);
        }
        else
        {
            buf.WriteTruncated(x + halfW + 2, y + 2, "Not available on this platform.", w - halfW - 4, t.Muted, t.Surface);
        }

        // Result / log box
        buf.DrawBox(x, y + h - 5, w, 5, _busy ? "Working…" : "Result", t.Border, t.Muted, t.Surface);
        buf.WriteTruncated(x + 2, y + h - 3, string.IsNullOrEmpty(_lastResult) ? "Ready." : _lastResult, w - 4, t.Text, t.Surface);
    }

    public Task<bool> HandleKeyAsync(ConsoleKeyInfo key, TuiContext ctx)
    {
        var p = PlatformLoader.Current;
        switch (key.Key)
        {
            case ConsoleKey.LeftArrow or ConsoleKey.RightArrow:
                if (p.SystemAutostart is not null)
                    _scopeIndex = _scopeIndex == 0 ? 1 : 0;
                return Task.FromResult(true);
            case ConsoleKey.R:
                _ = RefreshStatusAsync();
                return Task.FromResult(true);
            case ConsoleKey.A when _scopeIndex == 1:
                ctx.ShowModal(new InputModal("System Host Account", "Account name (e.g. DOMAIN\\user):", _account, false, v =>
                {
                    if (v is not null) _account = v;
                }));
                return Task.FromResult(true);
            case ConsoleKey.I:
                if (_scopeIndex == 1 && p.SystemAutostart?.RequiresPassword == true && !string.IsNullOrWhiteSpace(_account))
                {
                    ctx.ShowModal(new InputModal("Account Password", $"Password for {_account} (not stored):", "", masked: true, pw =>
                    {
                        if (pw is not null) _ = RunVerbAsync(["install-autostart", "--scope", "system", "--user", _account, "--password", pw], ctx);
                    }));
                }
                else
                {
                    var scope = _scopeIndex == 0 ? "user" : "system";
                    _ = RunVerbAsync(["install-autostart", "--scope", scope], ctx);
                }
                return Task.FromResult(true);
            case ConsoleKey.S:
                _ = RunVerbAsync(["start-autostart", "--scope", _scopeIndex == 0 ? "user" : "system"], ctx);
                return Task.FromResult(true);
            case ConsoleKey.X:
                _ = RunVerbAsync(["stop-autostart", "--scope", _scopeIndex == 0 ? "user" : "system"], ctx);
                return Task.FromResult(true);
            case ConsoleKey.U:
                ctx.ShowModal(new ConfirmModal("Uninstall Host", "Remove the registered autostart host?", yes =>
                {
                    if (yes)
                        _ = RunVerbAsync(["uninstall-autostart", "--scope", _scopeIndex == 0 ? "user" : "system"], ctx);
                }));
                return Task.FromResult(true);
            default:
                return Task.FromResult(false);
        }
    }

    private async Task RunVerbAsync(string[] args, TuiContext ctx)
    {
        if (_busy) return;
        _busy = true;
        _lastResult = $"Running {args[0]}…";
        try
        {
            var code = await Task.Run(() => SupervisorCli.RunAsync(args));
            await RefreshStatusAsync();
            _lastResult = code == 0 ? $"Completed {args[0]} successfully." : $"{args[0]} exited with code {code} (see install.log).";
            ctx.ShowToast(_lastResult, isError: code != 0);
        }
        catch (Exception ex)
        {
            _lastResult = ex.Message;
            ctx.ShowToast(ex.Message, isError: true);
        }
        finally
        {
            _busy = false;
        }
    }
}
