using System.Windows;
using System.Windows.Controls;

namespace SystemMania;

/// <summary>
/// Where the user chooses how often the background service checks for drivers, tests the disks
/// and runs benchmarks. Shown the first time System Mania runs, and from the header afterwards.
/// </summary>
public class ScheduleWindow : Window
{
    private sealed class Row
    {
        public ComboBox Frequency = new() { Width = 110 };
        public ComboBox Day = new() { Width = 120, Margin = new Thickness(8, 0, 0, 0) };
        public ComboBox Hour = new() { Width = 64, Margin = new Thickness(8, 0, 0, 0) };
        public ComboBox Minute = new() { Width = 64, Margin = new Thickness(4, 0, 0, 0) };
        public TextBlock At = new() { Text = "at", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 2, 0) };
    }

    private static readonly DayOfWeek[] Days =
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
    };

    private readonly Row _drivers = new(), _disks = new(), _benchmark = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _save, _cancel;

    public ScheduleWindow(Window? owner, bool firstRun)
    {
        Title = "Background checks";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Owner = owner;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBg");
        SetResourceReference(ForegroundProperty, "Ink");
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);

        var settings = BackgroundSettings.Load();
        if (firstRun)
        {
            // A sensible starting point; nothing happens until the user saves it.
            settings.DriverCheck = new JobSchedule { Frequency = JobSchedule.Daily, Hour = 12 };
            settings.DiskTests = new JobSchedule { Frequency = JobSchedule.Weekly, Day = DayOfWeek.Sunday, Hour = 12, Minute = 15 };
            settings.Benchmarks = new JobSchedule { Frequency = JobSchedule.Weekly, Day = DayOfWeek.Sunday, Hour = 12, Minute = 30 };
        }
        var state = BackgroundState.Load();

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = "Let System Mania work in the background", FontSize = 18, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        });
        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        intro.SetResourceReference(ForegroundProperty, "Muted");
        intro.Text = "A small Windows service can check for new drivers and run the disk speed tests and benchmarks " +
                     "by itself, so the graphs build up over time without you having to remember. Choose how often " +
                     "each should happen. You can change this at any time from “Background checks” at the top of the window.";
        panel.Children.Add(intro);

        panel.Children.Add(Section("Check for new drivers", "You are notified when a new driver or firmware update is found. Nothing is installed.",
            _drivers, settings.DriverCheck, firstRun ? "" : state.Describe(BackgroundSettings.Drivers)));
        panel.Children.Add(Section("Run disk speed tests", "Tests every disk, as “Test all disks” does. About 15 seconds per disk.",
            _disks, settings.DiskTests, firstRun ? "" : state.Describe(BackgroundSettings.Disks)));
        panel.Children.Add(Section("Run PC benchmarks", "CPU, memory and GPU. About half a minute, during which the PC is busy.",
            _benchmark, settings.Benchmarks, firstRun ? "" : state.Describe(BackgroundSettings.Benchmark)));

        var notes = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        notes.SetResourceReference(ForegroundProperty, "Muted");
        notes.Text = "The PC must be on with you signed in. A run that was missed happens soon after the PC is next on. " +
                     "Disk tests and benchmarks wait until the PC is on mains power, and results are fairest at a time " +
                     "when you are not using it for anything heavy. The service is installed in " +
                     ServiceInstaller.InstallFolder + " (about 150 MB) and is removed if everything is set to Never.";
        panel.Children.Add(notes);
        panel.Children.Add(_status);

        _save = new Button { Content = "Save", Style = (Style)FindResource("PrimaryButton"), IsDefault = true, MinWidth = 90 };
        _cancel = new Button
        {
            Content = firstRun ? "Not now" : "Cancel", Style = (Style)FindResource("FlatButton"),
            Margin = new Thickness(10, 0, 0, 0), IsCancel = true,
        };
        _save.Click += async (_, _) => await SaveAsync();
        // "Not now" on the first run is remembered, so the question is not asked at every start.
        _cancel.Click += (_, _) =>
        {
            if (firstRun && UpdateService.IsElevated)
                try { new BackgroundSettings { AppPath = Environment.ProcessPath ?? "" }.Save(); } catch (Exception) { }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(_save);
        buttons.Children.Add(_cancel);
        panel.Children.Add(buttons);
        Content = panel;

        if (!UpdateService.IsElevated)
        {
            _status.Text = "System Mania is running without administrator rights, which are needed to install or change the " +
                           "background service. Restart System Mania and allow it when Windows asks.";
            _status.SetResourceReference(ForegroundProperty, "Warn");
            _save.IsEnabled = false;
        }
        else if (!firstRun && settings.AnyEnabled)
        {
            _status.Text = ServiceInstaller.Running ? "The background service is running."
                : ServiceInstaller.Installed ? "The background service is installed but not running; saving starts it."
                : "The background service is not installed; saving installs it.";
            _status.SetResourceReference(ForegroundProperty, "Muted");
        }
    }

    private UIElement Section(string title, string about, Row row, JobSchedule schedule, string last)
    {
        row.Frequency.ItemsSource = new[] { JobSchedule.Never, JobSchedule.Daily, JobSchedule.Weekly };
        row.Day.ItemsSource = Days.Select(d => d.ToString()).ToList();
        row.Hour.ItemsSource = Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToList();
        row.Minute.ItemsSource = new[] { "00", "15", "30", "45" };
        row.Frequency.SelectedItem = schedule.Frequency is JobSchedule.Daily or JobSchedule.Weekly ? schedule.Frequency : JobSchedule.Never;
        row.Day.SelectedIndex = Math.Max(0, Array.IndexOf(Days, schedule.Day));
        row.Hour.SelectedIndex = Math.Clamp(schedule.Hour, 0, 23);
        row.Minute.SelectedIndex = Math.Clamp(schedule.Minute / 15, 0, 3);

        void Show()
        {
            string frequency = row.Frequency.SelectedItem as string ?? JobSchedule.Never;
            row.Day.Visibility = frequency == JobSchedule.Weekly ? Visibility.Visible : Visibility.Collapsed;
            row.At.Visibility = row.Hour.Visibility = row.Minute.Visibility =
                frequency == JobSchedule.Never ? Visibility.Collapsed : Visibility.Visible;
        }
        row.Frequency.SelectionChanged += (_, _) => Show();
        Show();

        var choices = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        choices.Children.Add(row.Frequency);
        choices.Children.Add(row.Day);
        choices.Children.Add(row.At);
        choices.Children.Add(row.Hour);
        choices.Children.Add(new TextBlock { Text = ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Visibility = Visibility.Collapsed });
        choices.Children.Add(row.Minute);

        var text = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        var note = new TextBlock { Text = about + (last.Length > 0 ? "   " + last + "." : ""), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        note.SetResourceReference(ForegroundProperty, "Muted");
        text.Children.Add(note);
        text.Children.Add(choices);
        return text;
    }

    private static JobSchedule Read(Row row) => new()
    {
        Frequency = row.Frequency.SelectedItem as string ?? JobSchedule.Never,
        Day = Days[Math.Max(0, row.Day.SelectedIndex)],
        Hour = Math.Max(0, row.Hour.SelectedIndex),
        Minute = Math.Max(0, row.Minute.SelectedIndex) * 15,
    };

    private async Task SaveAsync()
    {
        var settings = new BackgroundSettings
        {
            DriverCheck = Read(_drivers), DiskTests = Read(_disks), Benchmarks = Read(_benchmark),
            AppPath = Environment.ProcessPath ?? "",
        };
        _save.IsEnabled = _cancel.IsEnabled = false;
        _status.SetResourceReference(ForegroundProperty, "Muted");
        _status.Text = settings.AnyEnabled
            ? (ServiceInstaller.UpToDate ? "Saving…" : "Installing the background service… this copies the program and takes a few seconds.")
            : "Removing the background service…";

        string? problem = await Task.Run(() =>
        {
            try
            {
                settings.Save();
                if (!settings.AnyEnabled) return ServiceInstaller.Remove();
                return ServiceInstaller.UpToDate && ServiceInstaller.Running ? null : ServiceInstaller.InstallOrUpdate();
            }
            catch (Exception ex)
            {
                return Reg.Friendly(ex);
            }
        });

        if (problem == null)
        {
            DialogResult = true;
            return;
        }
        _status.Text = "That did not work: " + problem;
        _status.SetResourceReference(ForegroundProperty, "Warn");
        _save.IsEnabled = _cancel.IsEnabled = true;
    }
}
