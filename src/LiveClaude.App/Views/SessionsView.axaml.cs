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

    private void OnSessionTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, e.Source))
            Editor?.RefreshPreview();
    }

    private void OnUpdatePreview(object? sender, RoutedEventArgs e) => Editor?.RefreshPreview();

    /// <summary>
    /// Starts the interactive client so the user can answer its project trust prompt.
    /// </summary>
    private async void OnTrustDirectory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell || shell.SessionOperation.IsBusy)
            return;

        var session = shell.Editor.ToConfig();
        if (!await ValidateDirectoryAsync(session.Directory))
            return;

        var product = ProductHost.TryGet(session.ProductId);
        if (product is null)
            return;

        var gen = shell.SessionOperation.Begin("trust", session.Id, $"Preparing Trust terminal for {product.DisplayName}…", OperationStatus.Running);
        try
        {
            if (await ResolveCliAsync(product, shell.Config, shell.SessionOperation, gen) is not { } executable)
            {
                shell.SessionOperation.Clear();
                return;
            }

            shell.SessionOperation.Advance(gen, OperationStatus.Running, $"Opening embedded terminal for {product.DisplayName}…");
            // Project trust is stored in the user's Codex home. Use the same override as the server.
            var environment = session.ProductId == ProductIds.Codex &&
                              session.Environment.TryGetValue("CODEX_HOME", out var codexHome)
                ? new Dictionary<string, string> { ["CODEX_HOME"] = codexHome }
                : new Dictionary<string, string>();
            IReadOnlyList<string> arguments = product.Id == ProductIds.Codex ? ["--cd", session.Directory] : [];
            var launch = ManagedCli.PrepareLaunch(product.Id, new LaunchPlan(executable, arguments, session.Directory, environment));
            OpenTerminal(launch);
            shell.SessionOperation.Complete(gen, $"Terminal opened for {product.DisplayName}.");
        }
        catch (Exception ex)
        {
            shell.SessionOperation.Fail(gen, ex.Message);
        }
    }

    private async void OnOpenLocalCodex(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell || Editor is not { IsCodexProduct: true } editor || shell.SessionOperation.IsBusy)
            return;

        var session = editor.ToConfig();
        if (!await ValidateDirectoryAsync(session.Directory) ||
            ProductHost.TryGet(session.ProductId) is not { } product ||
            product is not IInteractiveAgentProduct interactive)
            return;

        var validation = product.Validate(session, shell.Config);
        if (validation is not null)
        {
            await Dialogs.ShowWarningAsync(validation);
            return;
        }

        var gen = shell.SessionOperation.Begin("openLocalCodex", session.Id, "Preparing local Codex…", OperationStatus.Running);
        try
        {
            if (await ResolveCliAsync(product, shell.Config, shell.SessionOperation, gen) is not null)
            {
                shell.SessionOperation.Advance(gen, OperationStatus.Running, "Opening local Codex terminal…");
                OpenTerminal(ManagedCli.PrepareLaunch(product.Id, interactive.BuildInteractiveLaunch(session, shell.Config)));
                shell.SessionOperation.Complete(gen, "Local Codex terminal opened.");
            }
            else
            {
                shell.SessionOperation.Clear();
            }
        }
        catch (Exception ex)
        {
            shell.SessionOperation.Fail(gen, ex.Message);
        }
    }

    /// <summary>Runs the configured launch once, interactively (trust / login / confirmation).</summary>
    private async void OnRunOnce(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell || Editor is null || shell.SessionOperation.IsBusy ||
            !await ValidateDirectoryAsync(Editor.Directory))
            return;

        var session = Editor.ToConfig();
        var product = ProductHost.Get(session.ProductId);
        var gen = shell.SessionOperation.Begin("runOnce", session.Id, $"Preparing {product.DisplayName}…", OperationStatus.Running);
        try
        {
            if (await ResolveCliAsync(product, shell.Config, shell.SessionOperation, gen) is null)
            {
                shell.SessionOperation.Clear();
                return;
            }

            shell.SessionOperation.Advance(gen, OperationStatus.Running, $"Opening {product.DisplayName} in terminal…");
            var plan = product.BuildLaunch(session, shell.Config, new LaunchContext());
            OpenTerminal(ManagedCli.PrepareLaunch(product.Id, plan));
            shell.SessionOperation.Complete(gen, $"{product.DisplayName} opened in terminal.");
        }
        catch (Exception ex)
        {
            shell.SessionOperation.Fail(gen, ex.Message);
        }
    }

    private static void OpenTerminal(LaunchPlan plan) =>
        MainWindow.Current?.OpenInteractiveTerminal(plan.WorkingDirectory, plan.Arguments.ToArray(),
            plan.ExecutablePath, plan.Environment);

    private static async Task<string?> ResolveCliAsync(IAgentProduct product, Core.Model.AppConfig config, OperationState operation, long gen)
    {
        var error = await ManagedCli.EnsureAvailableAsync(
            product,
            config,
            report: null,
            onProgress: progress => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                operation.Advance(gen, OperationStatus.Running, progress.Message, progress.ProgressPercent)));
        if (error is not null)
        {
            await Dialogs.ShowWarningAsync(error);
            return null;
        }

        return product.ResolveExecutable(config);
    }

    private static async Task<bool> ValidateDirectoryAsync(string directory)
    {
        if (Directory.Exists(directory))
            return true;

        await Dialogs.ShowWarningAsync("Choose an existing project directory first.");
        return false;
    }
}
