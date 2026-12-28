using Avalonia.Controls;
using Avalonia.Interactivity;
using LiveClaude.App.ViewModels;
using LiveClaude.Core.Products;
using LiveClaude.Core.Model;

namespace LiveClaude.App.Views;

public partial class AppSettingsView : UserControl
{
    public AppSettingsView()
    {
        InitializeComponent();
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private async void OnInstallManagedCli(object? sender, RoutedEventArgs e)
    {
        if (Shell is not { } shell || sender is not Button { Tag: string productId } button ||
            ProductHost.TryGet(productId) is not { } product)
            return;

        var config = shell.Config.Clone();
        if (config.Products.ForProduct(productId) is not { } settings)
            return;

        settings.Source = CliSource.Managed;
        var label = button.Content;
        button.IsEnabled = false;
        button.Content = "Installing…";
        var gen = shell.SettingsOperation.Begin("installCli", product.Id, $"Preparing {product.DisplayName} CLI…", OperationStatus.Running);
        try
        {
            var error = await ManagedCli.EnsureAvailableAsync(
                product,
                config,
                report: null,
                onProgress: p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    shell.SettingsOperation.Advance(gen, OperationStatus.Running, p.Message, p.ProgressPercent)),
                update: true);
            if (error is not null)
            {
                shell.SettingsOperation.Fail(gen, error);
                await Dialogs.ShowWarningAsync(error, $"Install {product.DisplayName}");
            }
            else
            {
                await shell.RefreshCliInstallsAsync();
                shell.SettingsOperation.Complete(gen, $"{product.DisplayName} CLI is ready.");
            }
        }
        finally
        {
            button.Content = label;
            button.IsEnabled = true;
        }
    }

    private void UseInstall(string productId, string path)
    {
        if (Shell is not { } shell)
            return;

        var source = ManagedCli.IsManaged(productId, path) ? CliSource.Managed : CliSource.External;
        switch (productId)
        {
            case ProductIds.Claude:
                if (source == CliSource.Managed)
                    shell.ClaudeCliSource = source;
                else
                    shell.ClaudePath = path;
                break;
            case ProductIds.Cursor:
                if (source == CliSource.Managed)
                    shell.CursorCliSource = source;
                else
                    shell.CursorPath = path;
                break;
            case ProductIds.Antigravity:
                if (source == CliSource.Managed)
                    shell.AntigravityCliSource = source;
                else
                    shell.AntigravityPath = path;
                break;
            case ProductIds.Codex:
                if (source == CliSource.Managed)
                    shell.CodexCliSource = source;
                else
                    shell.CodexPath = path;
                break;
        }
    }

    private void OnUseCodexInstall(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            UseInstall(ProductIds.Codex, path);
    }

    private async void OnSignInCodex(object? sender, RoutedEventArgs e)
    {
        if (Shell is not null)
            await Shell.Login.StartLoginAsync(ProductIds.Codex);
    }

    private void OnUseClaudeInstall(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            UseInstall(ProductIds.Claude, path);
    }

    private void OnUseCursorInstall(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            UseInstall(ProductIds.Cursor, path);
    }

    private void OnUseAntigravityInstall(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            UseInstall(ProductIds.Antigravity, path);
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
