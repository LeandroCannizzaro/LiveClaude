using Avalonia.Controls;
using Avalonia.Interactivity;
using LiveClaude.Abstractions;
using LiveClaude.App.ViewModels;
using LiveClaude.Core.Products;

namespace LiveClaude.App.Views;

public partial class SessionsView : UserControl
{
    public SessionsView() => InitializeComponent();

    private SessionEditorViewModel? Editor => (DataContext as ShellViewModel)?.Editor;

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (Editor is null)
            return;

        var folder = await Dialogs.PickFolderAsync("Choose the project directory", Editor.Directory);
        if (folder is null)
            return;

        Editor.Directory = folder;

        if (string.IsNullOrWhiteSpace(Editor.Name))
            Editor.Name = new DirectoryInfo(folder).Name;

        Editor.RefreshPreview();
    }

    private void OnDuplicateCodex(object? sender, RoutedEventArgs e)
    {
        if (Editor is { IsCodexProduct: true } editor)
            editor.DuplicateCodex((DataContext as ShellViewModel)?.Instances
                .Select(instance => instance.Config?.Codex.Port).OfType<int>() ?? []);
    }

    private void OnUpdatePreview(object? sender, RoutedEventArgs e) => Editor?.RefreshPreview();

    /// <summary>
    /// Starts the interactive client so the user can answer its project trust prompt.
    /// </summary>
    private async void OnTrustDirectory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell)
            return;

        var session = shell.Editor.ToConfig();
        if (!await ValidateDirectoryAsync(session.Directory))
            return;

        if (session.ProductId != ProductIds.Codex)
        {
            MainWindow.Current?.OpenInteractiveTerminal(session.Directory);
            return;
        }

        var executable = ProductHost.TryGet(ProductIds.Codex)?.ResolveExecutable(shell.Config);
        if (string.IsNullOrWhiteSpace(executable))
        {
            await Dialogs.ShowWarningAsync("Codex CLI not found. Set its path in Settings → Products.");
            return;
        }

        // Project trust is stored in the user's Codex home. Use the same override as the server.
        var environment = session.Environment.TryGetValue("CODEX_HOME", out var codexHome)
            ? new Dictionary<string, string> { ["CODEX_HOME"] = codexHome }
            : null;
        MainWindow.Current?.OpenInteractiveTerminal(session.Directory, [], executable, environment);
    }

    /// <summary>Runs the configured launch once, interactively (trust / login / confirmation).</summary>
    private async void OnRunOnce(object? sender, RoutedEventArgs e)
    {
        if (Editor is null || !await ValidateDirectoryAsync(Editor.Directory))
            return;

        var config = Editor.ToConfig();
        var product = ProductHost.Get(config.ProductId);
        var plan = product.BuildLaunch(config, new Core.Model.AppConfig(), new LaunchContext());
        MainWindow.Current?.OpenInteractiveTerminal(plan.WorkingDirectory, plan.Arguments.ToArray(), plan.ExecutablePath);
    }

    private static async Task<bool> ValidateDirectoryAsync(string directory)
    {
        if (Directory.Exists(directory))
            return true;

        await Dialogs.ShowWarningAsync("Choose an existing project directory first.");
        return false;
    }
}
