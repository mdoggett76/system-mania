using System.Windows;

namespace SystemMania;

/// <summary>Start-up screen showing what the app is doing, including its own update check.</summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = AppUpdater.VersionLabel;
    }

    /// <summary>Safe to call from any thread.</summary>
    public void SetStatus(string text) => Dispatcher.Invoke(() => StatusText.Text = text);

    /// <summary>A percentage, or null for "busy, amount unknown". Safe to call from any thread.</summary>
    public void SetProgress(int? percent) => Dispatcher.Invoke(() =>
    {
        Progress.IsIndeterminate = percent == null;
        if (percent is int value) Progress.Value = value;
    });
}
