using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace SystemMania;

/// <summary>
/// Performance Mania: what starts with Windows, which background services could go, registry
/// entries that point nowhere, and junk files – with a history of every change and a way back.
/// </summary>
public partial class PerformanceManiaView : UserControl
{
    private bool _loaded, _servicesLoaded, _junkLoaded, _busy;
    private List<JunkCategory> _junk = new();

    public PerformanceManiaView()
    {
        InitializeComponent();
        // Tabs laid out in code sit before the change history, which stays last.
        foreach (var tab in new[] { Ui.Tab("Boot time", new BootTimeView()), Ui.Tab("Power", new PowerPlanView()), Ui.Tab("Profiles", new ProfilesView()) })
            Tabs.Items.Insert(Tabs.Items.IndexOf(HistoryTab), tab);
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible || _loaded) return;
            _loaded = true;
            AdminBanner.Visibility = UpdateService.IsElevated ? Visibility.Collapsed : Visibility.Visible;
            ShowDelay();
            LoadHistory();
            await Task.WhenAll(LoadStartupAsync(), RefreshDashboardAsync());
        };
    }

    private void RestartAsAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (Program.RelaunchElevated(Array.Empty<string>())) Application.Current.Shutdown();
    }

    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Tabs) || !_loaded) return;
        if (ReferenceEquals(Tabs.SelectedItem, DashboardTab))
        {
            // Something was changed on another tab since the dashboard last looked.
            if (_dashStale) await RefreshDashboardAsync();
        }
        else if (ReferenceEquals(Tabs.SelectedItem, ServicesTab) && !_servicesLoaded) await LoadServicesAsync();
        else if (ReferenceEquals(Tabs.SelectedItem, JunkTab) && !_junkLoaded) await MeasureJunkAsync();
        else if (ReferenceEquals(Tabs.SelectedItem, HistoryTab)) LoadHistory();
    }

    // ---------- Small building blocks for the detail panes ----------

    private static TextBlock Title(string text) =>
        new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };

    private static TextBlock Fact(string label, string value)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
        var name = new Run(label + ":  ");
        name.SetResourceReference(TextElement.ForegroundProperty, "Muted");
        block.Inlines.Add(name);
        block.Inlines.Add(new Run(value));
        return block;
    }

    private static TextBlock Paragraph(string text, string? brush = null, double top = 6)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 6) };
        if (brush != null) block.SetResourceReference(ForegroundProperty, brush);
        return block;
    }

    private Button ActionButton(string text, bool primary, Func<Task> action)
    {
        var button = new Button
        {
            Content = text, Style = (Style)FindResource(primary ? "PrimaryButton" : "FlatButton"),
            Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 8),
        };
        button.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try { await action(); }
            finally { _busy = false; }
        };
        return button;
    }

    private const string UndoHint = "  It is recorded under Change history, where it can be undone.";

    // ---------- 1. Startup ----------

    private void ShowDelay()
    {
        bool removed = StartupItems.DelayRemoved();
        DelayTitle.Text = removed
            ? "✓  Windows starts your startup programs straight away"
            : "Windows waits before starting your startup programs";
        DelayTitle.SetResourceReference(ForegroundProperty, removed ? "Good" : "Ink");
        DelayText.Text = (removed
            ? "The built-in delay has been removed for your account."
            : "After you sign in, Windows holds startup programs back for about ten seconds and until the processor is idle. " +
              "Removing the delay starts them at once; on a fast PC that makes the desktop ready sooner.") +
            "  Setting:  " + StartupItems.DelayLocation;
        DelayButton.Visibility = removed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RemoveDelay_Click(object sender, RoutedEventArgs e)
    {
        string? problem = StartupItems.RemoveDelay();
        ShowDelay();
        StartupNote.Text = problem ?? "The delay has been removed; it takes effect the next time you sign in." + UndoHint;
        StartupNote.SetResourceReference(ForegroundProperty, problem != null ? "Warn" : "Good");
        LoadHistory();
    }

    private async void RefreshStartup_Click(object sender, RoutedEventArgs e) => await LoadStartupAsync();

    private async Task LoadStartupAsync(string? select = null, string? message = null, bool failed = false)
    {
        var items = await Task.Run(StartupItems.Scan);
        StartupGrid.ItemsSource = items;
        var active = items.Where(i => i.Enabled).ToList();
        int disable = active.Count(i => i.Advice == Advice.Disable), delay = active.Count(i => i.Advice == Advice.Delay);
        StartupNote.Text = message ??
            $"{active.Count} programs, services and tasks start with Windows.  " +
            (disable + delay == 0
                ? "None of them is one System Mania would advise switching off or delaying."
                : $"Advice: disable {disable}, delay {delay}.") +
            "  Windows' own services are not listed here.";
        StartupNote.SetResourceReference(ForegroundProperty, message == null ? "Muted" : failed ? "Warn" : "Good");
        StartupGrid.SelectedItem = items.FirstOrDefault(i => i.Source == select) ?? items.FirstOrDefault();
        if (StartupGrid.SelectedItem == null) ShowStartupItem(null);
    }

    private void StartupGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowStartupItem(StartupGrid.SelectedItem as StartupItem);

    private void ShowStartupItem(StartupItem? item)
    {
        var panel = StartupDetail.Children;
        panel.Clear();
        if (item == null)
        {
            panel.Add(Paragraph("Select an item to see what it is and what System Mania advises.", "Muted", 0));
            return;
        }
        panel.Add(Title(item.Name));
        panel.Add(Fact("Type", item.Kind));
        panel.Add(Fact("Now", item.Status));
        if (item.Publisher.Length > 0) panel.Add(Fact("Publisher", item.Publisher));
        panel.Add(Fact("Runs", item.Command.Length > 0 ? item.Command : "–"));
        panel.Add(Fact("Found in", item.Source));

        if (item.Enabled && item.Advice != Advice.None)
        {
            string heading = item.Advice switch
            {
                Advice.Disable => "Advice: disable it at startup",
                Advice.Delay => "Advice: delay it",
                Advice.Keep => "Advice: keep it",
                _ => "Advice: your choice",
            };
            var head = Paragraph(heading, item.Advice is Advice.Disable or Advice.Delay ? "Warn" : item.Advice == Advice.Keep ? "Good" : null, 10);
            head.FontWeight = FontWeights.SemiBold;
            panel.Add(head);
        }
        if (item.Reason.Length > 0) panel.Add(Paragraph(item.Reason, null, 0));

        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (item.Service is { } service)
        {
            if (!service.Delayed)
                buttons.Children.Add(ActionButton("Delay its start", item.Advice == Advice.Delay, () => ChangeStartupService(item, "Auto", true,
                    $"Delayed the start of the service “{item.Name}”")));
            buttons.Children.Add(ActionButton("Do not start with Windows", false, () => ChangeStartupService(item, "Manual", false,
                $"Set the service “{item.Name}” to start only when needed")));
            panel.Add(buttons);
            panel.Add(Paragraph("Delayed: it starts about two minutes after Windows. Not starting with Windows sets it to manual: " +
                                "it still starts if something asks for it.", "Muted"));
        }
        else
        {
            buttons.Children.Add(item.Enabled
                ? ActionButton("Disable at startup", item.Advice == Advice.Disable, () => ToggleStartup(item, false))
                : ActionButton("Enable at startup", false, () => ToggleStartup(item, true)));
            panel.Add(buttons);
            panel.Add(Paragraph("Disabling leaves the program installed and usable; it just stops opening by itself.", "Muted"));
        }
    }

    private async Task ToggleStartup(StartupItem item, bool enable)
    {
        string? problem = await Task.Run(() => StartupItems.SetEnabled(item, enable));
        await LoadStartupAsync(item.Source,
            problem ?? $"“{item.Name}” will {(enable ? "start" : "no longer start")} with Windows." + (enable ? "" : UndoHint), problem != null);
        LoadHistory();
    }

    private async Task ChangeStartupService(StartupItem item, string mode, bool delayed, string title)
    {
        string? problem = await Task.Run(() => Services.Change(item.Service!, mode, delayed, stopNow: false, StartupItems.Area, title,
            item.Source + "\n" + item.Command + $"\nWas: {item.Service!.StartText}"));
        _servicesLoaded = false;
        await LoadStartupAsync(item.Source, problem ?? title + "." + UndoHint, problem != null);
        LoadHistory();
    }

    // ---------- 2. Background services ----------

    private async void RefreshServices_Click(object sender, RoutedEventArgs e) => await LoadServicesAsync();

    private async Task LoadServicesAsync(string? select = null, string? message = null, bool failed = false)
    {
        _servicesLoaded = true;
        bool everything = AllServices.IsChecked == true;
        var services = await Task.Run(() => ServiceAdvisor.Scan(everything));
        ServicesGrid.ItemsSource = services;
        int candidates = services.Count(s => s.Known && s.Info.StartMode != "Disabled");
        ServicesNote.Text = message ??
            $"{candidates} Windows services here only matter if you use a particular feature; each says what you would lose. " +
            "Services belonging to other programs follow.";
        ServicesNote.SetResourceReference(ForegroundProperty, message == null ? "Muted" : failed ? "Warn" : "Good");
        ServicesGrid.SelectedItem = services.FirstOrDefault(s => s.Info.Name == select) ?? services.FirstOrDefault();
        if (ServicesGrid.SelectedItem == null) ShowService(null);
    }

    private void ServicesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowService(ServicesGrid.SelectedItem as BackgroundService);

    private void ShowService(BackgroundService? item)
    {
        var panel = ServiceDetail.Children;
        panel.Clear();
        if (item == null)
        {
            panel.Add(Paragraph("Select a service to see what it does.", "Muted", 0));
            return;
        }
        var info = item.Info;
        panel.Add(Title(info.DisplayName));
        panel.Add(Fact("Service name", info.Name));
        panel.Add(Fact("Now", info.StateText));
        panel.Add(Fact("Starts", info.StartText));
        if (info.Company.Length > 0) panel.Add(Fact("Publisher", info.Company));
        if (info.Program.Length > 0) panel.Add(Fact("Program", info.Program));

        if (item.Known)
        {
            panel.Add(Fact("What it is for", item.Feature));
            var safe = Paragraph("Can be disabled if " + item.SafeIf, "Warn", 8);
            safe.FontWeight = FontWeights.SemiBold;
            panel.Add(safe);
        }
        else
        {
            if (item.Feature.Length > 0) panel.Add(Paragraph(item.Feature, item.Essential ? "Good" : null, 8));
            else if (!item.Essential)
                panel.Add(Paragraph("This belongs to a program you installed, not to Windows. Disable it only if you know you do not " +
                                    "need that program working in the background.", null, 8));
        }
        if (info.Description.Length > 0) panel.Add(Paragraph("Windows describes it as:  " + info.Description, "Muted"));

        if (item.Essential || info.StartMode == "Disabled")
        {
            if (info.StartMode == "Disabled")
                panel.Add(Paragraph("It is disabled. If System Mania disabled it, undo that under Change history.", "Muted"));
            return;
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ActionButton("Disable", false, () => ChangeService(item, "Disabled")));
        if (info.StartMode != "Manual")
            buttons.Children.Add(ActionButton("Set to manual", false, () => ChangeService(item, "Manual")));
        panel.Add(buttons);
        panel.Add(Paragraph("Disable stops it now and keeps it from starting at all. Manual stops it now but lets Windows start " +
                            "it again when something needs it – the safer choice if you are unsure.", "Muted"));
    }

    private async Task ChangeService(BackgroundService item, string mode)
    {
        var info = item.Info;
        string what = mode == "Disabled" ? "Disable" : "Set to manual";
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            $"{what} “{info.DisplayName}”?\n\n" +
            (item.Known ? $"What it is for: {item.Feature}\nOnly do this if {item.SafeIf}\n\n" : "") +
            "The service is stopped now. You can undo this at any time under Change history.",
            "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        string title = mode == "Disabled" ? $"Disabled the service “{info.DisplayName}”" : $"Set the service “{info.DisplayName}” to manual";
        string? problem = await Task.Run(() => Services.Change(info, mode, false, stopNow: true, ServiceAdvisor.Area, title,
            $"Windows service:  {info.Name}\nWas: {info.StartText}, {info.StateText.ToLowerInvariant()}" +
            (item.Known ? $"\nWhat it is for: {item.Feature}" : "")));
        await LoadServicesAsync(info.Name, problem ?? title + "." + UndoHint, problem != null);
        LoadHistory();
    }

    // ---------- 3. Registry ----------

    private async void ScanRegistry_Click(object sender, RoutedEventArgs e) => await ScanRegistryAsync();

    private async Task ScanRegistryAsync(string? message = null, bool failed = false)
    {
        RegistryScanButton.IsEnabled = false;
        RegistryNote.Text = "Checking the registry…";
        var issues = await Task.Run(RegistryCheck.Scan);
        RegistryGrid.ItemsSource = issues;
        RegistryScanButton.IsEnabled = true;
        RegistryRemoveButton.IsEnabled = issues.Count > 0;
        RegistryLocation.Text = "";
        RegistryNote.Text = message ?? (issues.Count == 0
            ? "No invalid entries were found."
            : $"{issues.Count} entries point at something that is no longer there. Removing them tidies the registry; " +
              "only invalid startup entries and services have any effect on speed. Services are not ticked: check those first.");
        RegistryNote.SetResourceReference(ForegroundProperty, message == null ? "Muted" : failed ? "Warn" : "Good");
    }

    private void RegistryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RegistryLocation.Text = RegistryGrid.SelectedItem is RegistryIssue issue ? "Where:  " + issue.Location : "";

    private async void RemoveRegistry_Click(object sender, RoutedEventArgs e)
    {
        var chosen = (RegistryGrid.ItemsSource as List<RegistryIssue> ?? new()).Where(i => i.Selected).ToList();
        if (chosen.Count == 0)
        {
            RegistryNote.Text = "Tick the entries to remove first.";
            return;
        }
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            $"Remove {chosen.Count} invalid registry {(chosen.Count == 1 ? "entry" : "entries")}?\n\n" +
            "Each one is saved first, so the removal can be undone under Change history.",
            "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        var (removed, problems) = await Task.Run(() => RegistryCheck.Remove(chosen));
        string message = (removed == 1 ? "1 entry was removed." : $"{removed} entries were removed.") +
                         (removed > 0 ? UndoHint : "") +
                         (problems.Count > 0 ? "  Some could not be removed: " + string.Join("  ", problems) : "");
        await ScanRegistryAsync(message, problems.Count > 0);
        LoadHistory();
    }

    // ---------- 4. Junk files ----------

    private async void ScanJunk_Click(object sender, RoutedEventArgs e) => await MeasureJunkAsync();

    private async Task MeasureJunkAsync(string? message = null, bool failed = false)
    {
        _junkLoaded = true;
        JunkScanButton.IsEnabled = JunkDeleteButton.IsEnabled = false;
        JunkNote.Text = "Measuring junk and temporary files…";
        JunkNote.SetResourceReference(ForegroundProperty, "Muted");
        // Keep the ticks the user had set.
        var ticked = _junk.ToDictionary(c => c.Name, c => c.Selected);
        _junk = await Task.Run(() =>
        {
            var categories = JunkFiles.Categories();
            JunkFiles.Measure(categories);
            return categories;
        });
        foreach (var category in _junk)
            if (ticked.TryGetValue(category.Name, out bool selected)) category.Selected = selected;

        JunkPanel.Children.Clear();
        foreach (var category in _junk)
        {
            var box = new CheckBox { IsChecked = category.Selected && category.Bytes > 0, IsEnabled = category.Bytes > 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
            category.Selected = box.IsChecked == true;
            box.Click += (_, _) => { category.Selected = box.IsChecked == true; ShowJunkTotal(); };

            var text = new StackPanel();
            var heading = new TextBlock();
            heading.Inlines.Add(new Run(category.Name) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
            heading.Inlines.Add(new Run($"     {category.SizeText}") { FontWeight = FontWeights.SemiBold });
            var count = new Run(category.Files == 1 ? "   1 file" : $"   {category.Files:N0} files");
            count.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            heading.Inlines.Add(count);
            text.Children.Add(heading);
            text.Children.Add(Paragraph(category.About, null, 3));
            var sources = Paragraph("From:  " + string.Join("\n           ", category.Sources), "Muted", 0);
            sources.FontSize = 12;
            text.Children.Add(sources);

            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(box, Dock.Left);
            row.Children.Add(box);
            row.Children.Add(text);
            JunkPanel.Children.Add(row);
        }
        JunkScanButton.IsEnabled = true;
        ShowJunkTotal();
        if (message != null)
        {
            JunkNote.Text = message;
            JunkNote.SetResourceReference(ForegroundProperty, failed ? "Warn" : "Good");
        }
    }

    private void ShowJunkTotal()
    {
        long total = _junk.Sum(c => c.Bytes), chosen = _junk.Where(c => c.Selected).Sum(c => c.Bytes);
        JunkNote.Text = $"{JunkFiles.Size(total)} of junk and temporary files found; {JunkFiles.Size(chosen)} ticked for deletion." +
                        (UpdateService.IsElevated ? "" : "  Without administrator rights some Windows folders cannot be measured.");
        JunkNote.SetResourceReference(ForegroundProperty, "Muted");
        JunkDeleteButton.IsEnabled = chosen > 0;
    }

    private async void DeleteJunk_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _junk.Where(c => c.Selected && c.Bytes > 0).ToList();
        if (chosen.Count == 0) return;
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            $"Delete about {JunkFiles.Size(chosen.Sum(c => c.Bytes))} of files for good?\n\n" +
            string.Join("\n", chosen.Select(c => $"•  {c.Name}  ({c.SizeText})")) +
            "\n\nThis is the one change here that cannot be undone. Files in use are left alone.",
            "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        JunkScanButton.IsEnabled = JunkDeleteButton.IsEnabled = false;
        JunkNote.Text = "Deleting…";
        var (freed, deleted, skipped) = await Task.Run(() => JunkFiles.Delete(chosen));
        await MeasureJunkAsync($"{JunkFiles.Size(freed)} freed by deleting {deleted:N0} files." +
                               (skipped > 0 ? $"  {skipped:N0} were in use or protected and were left." : ""));
        LoadHistory();
    }

    // ---------- Change history ----------

    private void LoadHistory(Guid? select = null)
    {
        var entries = ChangeLog.Load().OrderByDescending(e => e.WhenUtc).ToList();
        _dashStale = true; // called after every change
        HistoryGrid.ItemsSource = entries;
        HistoryGrid.SelectedItem = entries.FirstOrDefault(e => e.Id == select) ?? entries.FirstOrDefault();
        if (HistoryGrid.SelectedItem == null) ShowChange(null);
    }

    private void HistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowChange(HistoryGrid.SelectedItem as ChangeEntry);

    private void ShowChange(ChangeEntry? entry, string? message = null, bool failed = false)
    {
        var panel = HistoryDetail.Children;
        panel.Clear();
        if (entry == null)
        {
            panel.Add(Paragraph("No changes have been made yet. Whatever you change in Performance Mania is listed here.", "Muted", 0));
            return;
        }
        panel.Add(Title(entry.Title));
        panel.Add(Fact("When", entry.WhenUtc.ToLocalTime().ToString("d MMMM yyyy, HH:mm")));
        panel.Add(Fact("Area", entry.Area));
        panel.Add(Fact("State", entry.StatusText));
        if (entry.Detail.Length > 0) panel.Add(Paragraph(entry.Detail, null, 8));
        if (message != null) panel.Add(Paragraph(message, failed ? "Warn" : "Good", 8));

        if (entry.CanUndo)
        {
            var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(ActionButton("Undo this change", true, () => UndoAsync(entry)));
            panel.Add(buttons);
        }
        else if (entry.Undo.Count == 0)
            panel.Add(Paragraph(entry.Area == JunkFiles.Area
                ? "Deleted files cannot be brought back."
                : "This change switched something back on; to reverse it, switch it off again where you made the change.", "Muted"));
    }

    private async Task UndoAsync(ChangeEntry entry)
    {
        string? problem = await Task.Run(() => ChangeLog.UndoChange(entry.Id));
        LoadHistory(entry.Id);
        var current = HistoryGrid.SelectedItem as ChangeEntry ?? entry;
        ShowChange(current, problem ?? "The change has been undone.", problem != null);
        // What the other tabs show may now be out of date.
        ShowDelay();
        _servicesLoaded = false;
        await LoadStartupAsync();
    }
}
