using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LiveClaude.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView() => InitializeComponent();

    private void OnAttachTerminal(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
            MainWindow.Current?.AttachTerminal(id);
    }

    private void OnOpenLogs(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && DataContext is ViewModels.ShellViewModel shell)
        {
            var instance = shell.Instances.FirstOrDefault(i => i.Id == id);
            if (instance is not null)
                shell.SelectedInstance = instance;
            shell.SelectedTabIndex = 3;
        }
    }
}
