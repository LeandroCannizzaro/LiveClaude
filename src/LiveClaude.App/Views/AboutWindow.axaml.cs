using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LiveClaude.App.ViewModels;

namespace LiveClaude.App.Views;

public partial class AboutWindow : Window
{
    private const string RepositoryUrl = "https://github.com/LeandroCannizzaro/LiveClaude";
    private const string ProductPageUrl = "https://leandrocannizzaro.github.io/LiveClaude/";
    private const string ReleaseNotesUrl = "https://leandrocannizzaro.github.io/LiveClaude/release-notes.html";

    public AboutWindow() : this(startupSplash: false)
    {
    }

    public AboutWindow(bool startupSplash)
    {
        InitializeComponent();
        VersionText.Text = $"version {AppInfo.Version} · {Abstractions.PlatformLoader.Current.DisplayName}";

        if (startupSplash)
        {
            Title = "Starting LiveClaude…";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            ButtonsPanel.IsVisible = false;
            StartupPanel.IsVisible = true;
        }
    }

    public void UpdateStartupProgress(string message, double? percent = null)
    {
        StartupStatusText.Text = message;
        if (percent is { } p)
        {
            StartupProgressBar.IsIndeterminate = false;
            StartupProgressBar.Value = Math.Clamp(p, 0, 100);
        }
        else
        {
            StartupProgressBar.IsIndeterminate = true;
        }
    }

    private void OnOpenRepository(object? sender, RoutedEventArgs e) => ShellViewModel.OpenUrl(RepositoryUrl);

    private void OnOpenProductPage(object? sender, RoutedEventArgs e) => ShellViewModel.OpenUrl(ProductPageUrl);

    private void OnOpenReleaseNotes(object? sender, RoutedEventArgs e) => ShellViewModel.OpenUrl(ReleaseNotesUrl);

    private void OnOpenLicense(object? sender, RoutedEventArgs e) => ShellViewModel.OpenUrl($"{RepositoryUrl}/blob/main/LICENSE");

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}

/// <summary>Version of the running build, as shown in the footer and in the About window.</summary>
public static class AppInfo
{
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();

        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            // Strip the build metadata the SDK appends (1.0.4+abc1234).
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "unknown";
        }
        catch (IOException)
        {
            // fall through
        }

        return assembly.GetName().Version?.ToString(3) ?? "unknown";
    }
}
