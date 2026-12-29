using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LiveClaude.App.Views;

namespace LiveClaude.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Show the About window (without buttons, with a startup progress bar) immediately
            // so the user gets instant visual feedback while supervisor connection & sessions load.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var splash = new AboutWindow(startupSplash: true);
            splash.Show();

            Dispatcher.UIThread.Post(async () =>
            {
                var mainWindow = new MainWindow(deferConnect: true);
                try
                {
                    await mainWindow.InitializeForStartupAsync((msg, pct) => splash.UpdateStartupProgress(msg, pct));
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }

                desktop.MainWindow = mainWindow;
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                mainWindow.Show();
                splash.Close();
            });
        }

        base.OnFrameworkInitializationCompleted();
    }
}
