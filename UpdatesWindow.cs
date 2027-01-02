using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mania.Common.Updates;

namespace SystemMania;

/// <summary>When System Mania looks for a newer version of itself. Drivers and other programs have their own pages.</summary>
public class UpdatesWindow : ManiaWindow
{
    private const string Program = "System Mania";

    private readonly ProgramUpdates _updates;
    private readonly CheckBox _onStartup = new() { Content = UpdateWords.OnStartup(Program) };
    private readonly ComboBox _schedule = new() { Width = 150, ItemsSource = UpdateWords.Schedules };
    private readonly TextBlock _status = Ui.Muted("");
    private readonly Button _check, _install;

    public UpdatesWindow(ProgramUpdates updates)
    {
        _updates = updates;
        Title = "Updates";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;

        var choices = updates.Settings.Choices;
        _onStartup.IsChecked = choices.OnStartup;
        _schedule.SelectedItem = UpdateWords.For(choices.Schedule);
        AutomationProperties.SetName(_schedule, UpdateWords.WhileRunning);
        _status.Text = UpdateWords.LastChecked(updates.Settings.LastChecked);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _check = Ui.Button("Check now", () => _ = CheckAsync());
        _install = Ui.Button("", () => _ = InstallAsync());
        _install.IsVisible = false;
        _install.HorizontalAlignment = HorizontalAlignment.Left;

        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Updates for System Mania", FontSize = 18, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(_onStartup);
        var schedule = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        schedule.Children.Add(new TextBlock { Text = UpdateWords.WhileRunning, VerticalAlignment = VerticalAlignment.Center });
        schedule.Children.Add(_schedule);
        panel.Children.Add(schedule);
        panel.Children.Add(Ui.Muted(UpdateWords.About(Program)));
        var now = new DockPanel();
        DockPanel.SetDock(_check, Dock.Left);
        now.Children.Add(_check);
        now.Children.Add(_status);
        panel.Children.Add(now);
        panel.Children.Add(_install);

        var save = new Button { Content = "Save", Classes = { "primary" }, IsDefault = true, MinWidth = 90 };
        var cancel = new Button { Content = "Cancel", Classes = { "flat" }, IsCancel = true, Margin = new Thickness(10, 0, 0, 0) };
        save.Click += (_, _) => { if (Save()) Close(); };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private bool Save()
    {
        if (_updates.Settings.Save(new(_onStartup.IsChecked == true, ((ScheduleChoice)_schedule.SelectedItem!).Schedule))) return true;
        Warn(UpdateWords.NotSaved);
        return false;
    }

    private void Warn(string words)
    {
        _status.Text = words;
        _status.UseResource(ForegroundProperty, "Warn");
    }

    private async Task CheckAsync()
    {
        _check.IsEnabled = _install.IsVisible = false;
        _status.Text = "Checking…";
        _status.UseResource(ForegroundProperty, "Muted");
        var answer = await _updates.CheckNowAsync();
        _status.Text = UpdateWords.Answer(Program, answer, _updates.AvailableVersion);
        _install.Content = UpdateWords.Install(answer);
        _install.IsVisible = answer is UpdateAnswer.Available or UpdateAnswer.Ready;
        _check.IsEnabled = true;
    }

    /// <summary>An update the user chose is downloaded: have it installed. Raised also when this window has been closed.</summary>
    public event Action? Install;

    /// <summary>Downloads what "Check now" found, then has it installed.</summary>
    private async Task InstallAsync()
    {
        _check.IsEnabled = _install.IsEnabled = false;
        _status.UseResource(ForegroundProperty, "Muted");
        var answer = await _updates.GetAsync(percent => Dispatcher.UIThread.Post(() =>
        {
            if (!_install.IsEnabled) _status.Text = UpdateWords.Downloading(_updates.AvailableVersion, percent);
        }));
        _check.IsEnabled = _install.IsEnabled = true;
        if (answer != UpdateAnswer.Ready)
        {
            Warn(UpdateWords.NotDownloaded);
            return;
        }
        _status.Text = UpdateWords.Installing(Program, _updates.AvailableVersion);
        if (IsVisible && Save()) Close();
        Install?.Invoke();                                  // it goes in once this window has closed
    }
}
