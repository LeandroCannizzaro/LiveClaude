using Avalonia.Controls;
using Avalonia.Interactivity;
using LiveClaude.Abstractions;
using LiveClaude.App.ViewModels;

namespace LiveClaude.App.Views;

public partial class CodexMobilePairing : UserControl
{
    public CodexMobilePairing()
    {
        InitializeComponent();
        PairingPanel.IsVisible = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    }

    private void OnCodexMobileGuide(object? sender, RoutedEventArgs e) =>
        ShellViewModel.OpenUrl("https://learn.chatgpt.com/docs/remote-connections");

    private async void OnOpenPairing(object? sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        var originalContent = button?.Content;
        if (button is not null)
        {
            if (!button.IsEnabled)
                return;
            button.IsEnabled = false;
            button.Content = "Opening ChatGPT…";
        }

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            if (OperatingSystem.IsMacOS() &&
                (await ProcessRunner.TryRunAsync("/usr/bin/open", ["-a", "ChatGPT"], ct: budget.Token)).Success)
                return;

            if (OperatingSystem.IsWindows())
            {
                var result = await ProcessRunner.TryRunAsync("powershell.exe",
                    ["-NoProfile", "-NonInteractive", "-Command",
                     "Get-StartApps | Select-Object -ExpandProperty AppID"],
                    ct: budget.Token);
                var appId = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(id => id.EndsWith("!App", StringComparison.OrdinalIgnoreCase) &&
                        (id.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) ||
                         id.StartsWith("OpenAI.ChatGPT-Desktop_", StringComparison.OrdinalIgnoreCase)));
                if (result.Success && appId is not null)
                {
                    if ((await ProcessRunner.TryRunAsync("explorer.exe", [@"shell:AppsFolder\" + appId], ct: budget.Token)).Success)
                        return;
                }
            }

            await Dialogs.ShowWarningAsync("Open ChatGPT from your system's application launcher, then go to Settings → Connections → Control this Mac or PC.",
                "Pair a phone");
        }
        catch (OperationCanceledException)
        {
            await Dialogs.ShowWarningAsync("Opening ChatGPT timed out. Open ChatGPT from your system's application launcher, then go to Settings → Connections → Control this Mac or PC.",
                "Pair a phone");
        }
        finally
        {
            if (button is not null)
            {
                button.Content = originalContent;
                button.IsEnabled = true;
            }
        }
    }
}
