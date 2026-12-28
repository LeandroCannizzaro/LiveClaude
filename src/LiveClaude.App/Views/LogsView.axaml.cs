using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiveClaude.App.ViewModels;

namespace LiveClaude.App.Views;

public partial class LogsView : UserControl
{
    private readonly DispatcherTimer _timer;
    private long _loadGeneration;
    private string? _loadedInstanceId;
    private bool _hasLoadedData;

    public LogsView()
    {
        InitializeComponent();

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) =>
        {
            if (AutoRefresh.IsChecked == true && IsEffectivelyVisible)
                await LoadAsync();
        };

        Loaded += async (_, _) =>
        {
            _timer.Start();
            await LoadAsync();
        };

        Unloaded += (_, _) => _timer.Stop();
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private async Task LoadAsync()
    {
        var api = Shell?.Api;
        var instance = InstancePicker.SelectedItem as InstanceViewModel ?? Shell?.SelectedInstance;

        if (api is null || instance is null)
        {
            LogStatusText.Text = api is null ? "Not connected to supervisor." : "No session selected.";
            return;
        }

        var generation = ++_loadGeneration;
        var targetId = instance.Id;
        var switchedInstance = !string.Equals(_loadedInstanceId, targetId, StringComparison.OrdinalIgnoreCase);

        if (switchedInstance)
            _hasLoadedData = false;

        LogStatusText.Text = $"Refreshing logs for {instance.Name}…";

        try
        {
            var lines = await api.GetLogTailAsync(targetId, 500);

            // Ignore late results if the user switched sessions or triggered a newer refresh.
            var currentId = (InstancePicker.SelectedItem as InstanceViewModel ?? Shell?.SelectedInstance)?.Id;
            if (generation != _loadGeneration || !string.Equals(currentId, targetId, StringComparison.OrdinalIgnoreCase))
                return;

            _loadedInstanceId = targetId;
            _hasLoadedData = true;

            if (lines.Count == 0)
            {
                LogBox.Text = "(No log entries yet)";
                LogStatusText.Text = $"Loaded {instance.Name} (0 lines).";
                return;
            }

            var text = string.Join(Environment.NewLine, lines);
            LogStatusText.Text = $"Loaded {instance.Name} ({lines.Count} lines).";

            if (LogBox.Text == text)
                return;

            LogBox.Text = text;

            // Put the caret at the end and let the TextBox scroll to it: Avalonia has no ScrollToEnd
            // on TextBox, and following a growing log from the top is useless.
            LogBox.CaretIndex = text.Length;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            if (generation != _loadGeneration)
                return;

            if (_hasLoadedData && !switchedInstance)
            {
                LogStatusText.Text = $"Showing previous logs — refresh failed: {ex.Message}";
            }
            else
            {
                LogBox.Text = $"Could not read the logs: {ex.Message}";
                LogStatusText.Text = "Log load failed.";
            }
        }
    }

    private async void OnInstancePicked(object? sender, SelectionChangedEventArgs e) => await LoadAsync();

    private async void OnRefresh(object? sender, RoutedEventArgs e) => await LoadAsync();
}
