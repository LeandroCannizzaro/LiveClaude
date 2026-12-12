using Avalonia.Controls;
using Avalonia.Interactivity;
using LiveClaude.Abstractions;
using LiveClaude.App.ViewModels;
using LiveClaude.Core.Products;

namespace LiveClaude.App.Views;

public partial class AppSettingsView : UserControl
{
    public AppSettingsView()
    {
        InitializeComponent();
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private void OnUseCodexInstall(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null && sender is Button { Tag: string path })
            Shell.CodexPath = path;
    }

    private async void OnSignInCodex(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null)
            await Shell.Login.StartLoginAsync(ProductIds.Codex);
    }

    private void OnCodexMobileGuide(object? sender, RoutedEventArgs e) =>
        ShellViewModel.OpenUrl("https://learn.chatgpt.com/docs/remote-connections");

    private async void OnOpenChatGptDesktop(object? sender, RoutedEventArgs e)
    {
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
                     "Get-StartApps -Name ChatGPT | Where-Object Name -eq ChatGPT | Select-Object -ExpandProperty AppID"],
                    ct: budget.Token);
                var appId = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(id => id.StartsWith("OpenAI.ChatGPT-Desktop_", StringComparison.OrdinalIgnoreCase) && id.Contains('!'));
                if (result.Success && appId is not null)
                {
                    if ((await ProcessRunner.TryRunAsync("explorer.exe", [@"shell:AppsFolder\" + appId], ct: budget.Token)).Success)
                        return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Opening the desktop app is optional during pairing.
        }

        await Dialogs.ShowWarningAsync("Open ChatGPT from your system's application launcher, then follow the pairing guide.",
            "Open ChatGPT desktop");
    }

    private void OnUseClaudeInstall(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null && sender is Button { Tag: string path })
            Shell.ClaudePath = path;
    }

    private void OnUseCursorInstall(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null && sender is Button { Tag: string path })
            Shell.CursorPath = path;
    }

    private void OnUseAntigravityInstall(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null && sender is Button { Tag: string path })
            Shell.AntigravityPath = path;
    }

    private async void OnSignInClaude(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null)
            await Shell.Login.StartLoginAsync(ProductIds.Claude);
    }

    private async void OnSignInCursor(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null)
            await Shell.Login.StartLoginAsync(ProductIds.Cursor);
    }

    private async void OnSignInAntigravity(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null)
            await Shell.Login.StartLoginAsync(ProductIds.Antigravity);
    }
}
