using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiveClaude.App.ViewModels;
using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Terminal.Controls;
using Path = System.IO.Path;

namespace LiveClaude.App.Views;

public partial class TerminalPane : UserControl
{
    private LocalTerminalSession? _local;
    private string? _attachedInstanceId;
    private bool _wired;
    private bool _syncingInstancePicker;

    public TerminalPane()
    {
        InitializeComponent();
        Loaded += (_, _) => WireTerminal();
    }





    private ShellViewModel? Shell => DataContext as ShellViewModel;
    private InstanceViewModel? SelectedInstance => InstancePicker.SelectedItem as InstanceViewModel;

    private string ClientProductId => SelectedInstance?.ProductId ?? ProductIds.Claude;

    private void WireTerminal()
    {
        if (_wired)
            return;

        _wired = true;
        Terminal.Input += OnTerminalInput;
        Terminal.GridSizeChanged += OnGridSizeChanged;
    }

    /// <summary>Streams a supervised instance's pseudo terminal into this view, in both directions.</summary>
    public async Task AttachAsync(string instanceId, bool openClientIfNeeded = false)
    {
        var instance = Shell?.Instances.FirstOrDefault(item => item.Id == instanceId);
        if (instance is null)
            return;

        _syncingInstancePicker = true;
        try
        {
            InstancePicker.SelectedItem = instance;
            DirectoryBox.Text = instance.Directory;
        }
        finally
        {
            _syncingInstancePicker = false;
        }

        if (!instance.CanAttachServerTerminal && openClientIfNeeded)
        {
            await OpenClientAsync();
            return;
        }

        var api = Shell?.Api;
        if (api is null)
            return;

        await DetachAsync();
        StopLocal();
        if (!instance.CanAttachServerTerminal)
        {
            Terminal.Clear();
            StatusText.Text = $"Selected '{instance.Name}'. Open the client to use this directory.";
            return;
        }

        _attachedInstanceId = instanceId;
        api.TerminalOutput += OnRemoteOutput;
        StatusText.Text = $"Connecting to '{instance.Name}' terminal…";

        try
        {
            var buffered = await api.AttachAsync(instanceId);
            Terminal.Clear();
            if (!string.IsNullOrEmpty(buffered))
                Terminal.Write(buffered);

            await api.ResizeAsync(instanceId, Terminal.Columns, Terminal.Rows);

            StatusText.Text = $"Attached to '{instance.Name}' — terminal ready for input.";
            Terminal.Focus();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            api.TerminalOutput -= OnRemoteOutput;
            _attachedInstanceId = null;
            StatusText.Text = $"Could not attach to '{instance.Name}': {ex.Message}";
        }
    }

    public async Task DetachAsync()
    {
        var api = Shell?.Api;
        if (api is null || _attachedInstanceId is null)
            return;

        api.TerminalOutput -= OnRemoteOutput;

        try
        {
            await api.DetachAsync(_attachedInstanceId);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            // the supervisor may already be gone
        }

        _attachedInstanceId = null;
        StatusText.Text = "Not attached.";
    }

    /// <summary>Runs a CLI locally in this window: trust, login, and confirmation flows.</summary>
    public async void StartLocal(string directory, string[] arguments, string? executablePath = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        await DetachAsync();
        StopLocal();
        WireTerminal();

        var path = executablePath;
        if (string.IsNullOrWhiteSpace(path) && ProductHost.TryGet(ProductIds.Claude) is { } claude)
        {
            var config = Shell?.Config ?? new AppConfig();
            StatusText.Text = $"Preparing {claude.DisplayName} CLI…";
            var error = await ManagedCli.EnsureAvailableAsync(
                claude,
                config,
                report: null,
                onProgress: p => Dispatcher.UIThread.Post(() => StatusText.Text = p.Message));
            if (error is not null)
            {
                StatusText.Text = error;
                return;
            }

            path = claude.ResolveExecutable(config);
            if (path is not null)
            {
                var plan = ManagedCli.PrepareLaunch(claude.Id, new LaunchPlan(path, arguments, directory,
                    environment ?? new Dictionary<string, string>()));
                arguments = plan.Arguments.ToArray();
                environment = plan.Environment;
            }
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            Terminal.Write("\r\n\x1b[31mCLI not found. Set its path in Settings → Products.\x1b[0m\r\n");
            return;
        }

        DirectoryBox.Text = directory;
        Terminal.Clear();

        _local = new LocalTerminalSession(Terminal);
        _local.Exited += code => Dispatcher.UIThread.Post(() =>
            StatusText.Text = code == 0 ? "Local process exited." : $"Local process exited (code {code}).");
        try
        {
            _local.Start(path, arguments, directory, environment);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not start local process: {ex.Message}";
            Terminal.Write($"\r\n\x1b[31mFailed to start: {ex.Message}\x1b[0m\r\n");
            StopLocal();
            return;
        }

        StatusText.Text = arguments.Length == 0
            ? $"Terminal ready in {directory} — accept the trust prompt, then type /exit."
            : $"Terminal ready ({Path.GetFileNameWithoutExtension(path)} {string.Join(' ', arguments)}) — follow any prompt or browser sign-in.";

        Terminal.Focus();
    }

    public void Shutdown()
    {
        StopLocal();
        _ = DetachAsync();
    }

    private void StopLocal()
    {
        _local?.Dispose();
        _local = null;
    }

    private void OnRemoteOutput(string instanceId, string data)
    {
        if (instanceId != _attachedInstanceId)
            return;

        Dispatcher.UIThread.Post(() => Terminal.Write(data));
    }

    private async void OnTerminalInput(string text)
    {
        // A local session receives its input directly from LocalTerminalSession.
        if (_local is { IsRunning: true })
            return;

        var api = Shell?.Api;
        if (api is null || _attachedInstanceId is null)
            return;

        try
        {
            await api.SendInputAsync(_attachedInstanceId, text);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            StatusText.Text = "Lost the connection to the supervisor.";
        }
    }

    private async void OnGridSizeChanged(int columns, int rows)
    {
        var api = Shell?.Api;
        if (api is null || _attachedInstanceId is null)
            return;

        try
        {
            await api.ResizeAsync(_attachedInstanceId, columns, rows);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            // resize is best effort
        }
    }

    private async void OnInstancePicked(object? sender, SelectionChangedEventArgs e)
    {
        var displayName = ProductHost.TryGet(ClientProductId)?.DisplayName ?? ClientProductId;
        OpenClientButton.Content = $"Open {displayName} here";

        if (!_syncingInstancePicker && SelectedInstance is { } instance)
            await AttachAsync(instance.Id);
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (await Dialogs.PickFolderAsync("Choose a directory", DirectoryBox.Text) is { } folder)
            DirectoryBox.Text = folder;
    }

    private async void OnOpenClient(object? sender, RoutedEventArgs e) => await OpenClientAsync();

    private async Task OpenClientAsync()
    {
        var directory = (DirectoryBox.Text ?? "").Trim();

        if (!Directory.Exists(directory))
        {
            await Dialogs.ShowWarningAsync("Choose an existing directory first.");
            return;
        }

        var product = ProductHost.TryGet(ClientProductId);
        if (product is null)
        {
            await Dialogs.ShowWarningAsync($"Provider {ClientProductId} is unavailable.");
            return;
        }

        var config = Shell?.Config ?? new AppConfig();
        var session = SelectedInstance?.Config?.Clone() ?? new SessionConfig { ProductId = product.Id };
        session.Directory = directory;
        StatusText.Text = $"Preparing {product.DisplayName} client…";
        var error = await ManagedCli.EnsureAvailableAsync(
            product,
            config,
            report: null,
            onProgress: p => Dispatcher.UIThread.Post(() => StatusText.Text = p.Message));
        if (error is not null)
        {
            StatusText.Text = error;
            await Dialogs.ShowWarningAsync(error);
            return;
        }

        if (product.ResolveExecutable(config) is not { } executable)
            return;

        var launch = product is IInteractiveAgentProduct interactive
            ? interactive.BuildInteractiveLaunch(session, config)
            : new LaunchPlan(executable, [], directory, session.Environment);
        var plan = ManagedCli.PrepareLaunch(product.Id, launch);
        StartLocal(plan.WorkingDirectory, plan.Arguments.ToArray(), plan.ExecutablePath, plan.Environment);
    }

    private async void OnSignIn(object? sender, RoutedEventArgs e)
    {
        var shell = Shell;
        if (shell is null)
            return;

        if (SelectedInstance is { } instance)
        {
            await shell.Login.StartLoginAsync(instance.ProductId, DirectoryBox.Text, instance.Config?.Environment);
            return;
        }

        var products = shell.Login.LoginCapableProducts;
        if (products.Count == 0)
        {
            await Dialogs.ShowWarningAsync("No agent product supports interactive sign-in.");
            return;
        }

        if (products.Count == 1 || sender is not Button button)
        {
            await shell.Login.StartLoginAsync(products[0].Id, DirectoryBox.Text);
            return;
        }

        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var product in products)
        {
            var item = new MenuItem { Header = $"Sign in with {product.DisplayName}", Tag = product.Id };
            item.Click += async (_, _) =>
            {
                if (item.Tag is string productId)
                    await shell.Login.StartLoginAsync(productId, DirectoryBox.Text);
            };
            flyout.Items.Add(item);
        }

        button.Flyout = flyout;
        flyout.ShowAt(button);
    }

    private void OnStop(object? sender, RoutedEventArgs e)
    {
        StopLocal();
        _ = DetachAsync();
        StatusText.Text = "Stopped.";
    }

    private void OnClear(object? sender, RoutedEventArgs e) => Terminal.Clear();

    private void OnCopy(object? sender, RoutedEventArgs e) => Terminal.CopyScreen();

    private void OnPaste(object? sender, RoutedEventArgs e) => Terminal.Paste();

    private void OnSendCtrlC(object? sender, RoutedEventArgs e)
    {
        // Both the local session and the remote attachment listen on TerminalView.Input.
        Terminal.Focus();
        Terminal.SendInput("\x03");
    }
}
