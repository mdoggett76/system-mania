using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace SystemMania;

/// <summary>
/// Performance Mania's Dashboard: the state of every tab on one screen, and a list of everything
/// System Mania recommends, which can be applied in one go.
/// </summary>
public partial class PerformanceManiaView
{
    /// <summary>One change System Mania can make, as shown in the recommendations list.</summary>
    private sealed class Recommendation
    {
        public bool Selected;
        public string Group = "";
        public string Title = "";
        public string Why = "";
        public bool CanUndo = true;
        /// <summary>Makes the change; returns null when it worked, otherwise the problem.</summary>
        public Func<string?>? Apply;
        // Registry entries and junk files are each removed in one batch (one line in the history).
        public List<RegistryIssue>? Registry;
        public JunkCategory? Junk;
    }

    private const string GroupRecommended = "Recommended", GroupTidy = "Tidying up", GroupOptional = "Optional – only if you do not use the feature";

    private List<StartupItem> _dashStartup = new();
    private List<BackgroundService> _dashServices = new();
    private List<RegistryIssue> _dashRegistry = new();
    private List<JunkCategory> _dashJunk = new();
    private List<Recommendation> _recommendations = new();
    private bool _dashBusy, _dashStale = true, _dashChecked;

    private async void RefreshDashboard_Click(object sender, RoutedEventArgs e) => await RefreshDashboardAsync();

    private void ViewRecommendations_Click(object sender, RoutedEventArgs e) => ShowRecommendations(true);

    private void BackToDashboard_Click(object sender, RoutedEventArgs e) => ShowRecommendations(false);

    private void ShowRecommendations(bool show)
    {
        DashboardView.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        RecommendView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Looks at everything again and redraws the cards and the recommendations.</summary>
    private async Task RefreshDashboardAsync(string? message = null, bool failed = false)
    {
        if (_dashBusy) return;
        _dashBusy = true;
        _dashStale = false;
        DashRefreshButton.IsEnabled = DashRecommendButton.IsEnabled = RecApplyButton.IsEnabled = false;
        DashHeadline.Text = "Checking this PC…";
        DashSub.Text = "Startup programs, background services, the registry and junk files.";
        if (!_dashChecked) DrawCards(checking: true);
        try
        {
            (_dashStartup, _dashServices, _dashRegistry, _dashJunk) = await Task.Run(() =>
            {
                var junk = JunkFiles.Categories();
                JunkFiles.Measure(junk);
                return (StartupItems.Scan(), ServiceAdvisor.Scan(false), RegistryCheck.Scan(), junk);
            });
            _dashChecked = true;
            BuildRecommendations();
            DrawCards(checking: false);
            DrawRecommendations();

            int ticked = _recommendations.Count(r => r.Selected);
            DashHeadline.Text = ticked == 0
                ? "✓  Nothing needs changing"
                : ticked == 1 ? "1 recommended change" : $"{ticked} recommended changes";
            DashHeadline.SetResourceReference(ForegroundProperty, ticked == 0 ? "Good" : "Ink");
            int optional = _recommendations.Count - ticked;
            DashSub.Text = (ticked == 0 ? "System Mania has no changes to recommend." : "View the recommendations to see each one and make them together.") +
                           (optional > 0 ? $"  {optional} more are optional and depend on what you use." : "");
            DashRecommendButton.IsEnabled = _recommendations.Count > 0;
            if (message != null)
            {
                RecNote.Text = message;
                RecNote.SetResourceReference(ForegroundProperty, failed ? "Warn" : "Good");
            }
        }
        finally
        {
            DashRefreshButton.IsEnabled = true;
            _dashBusy = false;
            RecApplyButton.IsEnabled = _recommendations.Any(r => r.Selected);
        }
    }

    // ---------- The cards ----------

    private void DrawCards(bool checking)
    {
        DashCards.Children.Clear();
        if (checking)
        {
            foreach (var name in new[] { "Startup", "Startup delay", "Background services", "Registry", "Junk files", "Change history" })
                DashCards.Children.Add(Card(name, "…", "Checking", null, null));
            return;
        }

        var active = _dashStartup.Where(i => i.Enabled).ToList();
        int disable = active.Count(i => i.Advice == Advice.Disable), delay = active.Count(i => i.Advice == Advice.Delay && i.Service != null);
        DashCards.Children.Add(Card("Startup", active.Count.ToString(),
            "programs, services and tasks start with Windows",
            disable + delay == 0 ? "✓  Nothing to disable or delay"
                : "Advice: " + string.Join(", ", new[] { disable > 0 ? $"disable {disable}" : "", delay > 0 ? $"delay {delay}" : "" }.Where(t => t.Length > 0)),
            disable + delay == 0, StartupTab));

        bool removed = StartupItems.DelayRemoved();
        DashCards.Children.Add(Card("Startup delay", removed ? "Off" : "On",
            removed ? "startup programs open as soon as you sign in" : "Windows holds startup programs back after you sign in",
            removed ? "✓  Already removed" : "Advice: remove the delay", removed, StartupTab));

        int optional = _dashServices.Count(s => s.Known && s.Info.StartMode == "Auto");
        DashCards.Children.Add(Card("Background services", optional.ToString(),
            "Windows services start automatically that only matter if you use a certain feature",
            optional == 0 ? "✓  None to consider" : "Your choice – each says what you would lose", optional == 0 ? true : null, ServicesTab));

        DashCards.Children.Add(Card("Registry", _dashRegistry.Count.ToString(),
            _dashRegistry.Count == 1 ? "entry points at something that is no longer there" : "entries point at something that is no longer there",
            _dashRegistry.Count == 0 ? "✓  No invalid entries" : "Advice: remove them (each is saved first)", _dashRegistry.Count == 0, RegistryTab));

        long junk = _dashJunk.Sum(c => c.Bytes), suggested = _dashJunk.Where(c => c.Selected).Sum(c => c.Bytes);
        // Under about 100 MB is not worth a recommendation.
        DashCards.Children.Add(Card("Junk files", JunkFiles.Size(junk),
            $"of junk and temporary files in {_dashJunk.Sum(c => c.Files):N0} files",
            suggested < JunkThreshold ? "✓  Too little to matter" : $"Advice: delete {JunkFiles.Size(suggested)}", suggested < JunkThreshold, JunkTab));

        var changes = ChangeLog.Load();
        int undoable = changes.Count(c => c.CanUndo);
        var last = changes.OrderByDescending(c => c.WhenUtc).FirstOrDefault();
        DashCards.Children.Add(Card("Change history", changes.Count.ToString(),
            changes.Count == 1 ? "change made with Performance Mania" : "changes made with Performance Mania",
            last == null ? "Nothing has been changed yet" : $"{undoable} can be undone – last change {last.WhenUtc.ToLocalTime():d MMM yyyy}", null, HistoryTab));
    }

    private const long JunkThreshold = 100L * 1024 * 1024;

    /// <param name="good">True = fine (green), false = advice (amber), null = neither.</param>
    private Border Card(string title, string figure, string caption, string? status, bool? good, TabItem? opens = null)
    {
        var panel = new StackPanel();
        var heading = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(ForegroundProperty, "Muted");
        panel.Children.Add(heading);
        panel.Children.Add(new TextBlock { Text = figure, FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 0) });
        var about = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        about.SetResourceReference(ForegroundProperty, "Muted");
        panel.Children.Add(about);
        if (status != null)
        {
            var line = new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
            if (good != null) line.SetResourceReference(ForegroundProperty, good == true ? "Good" : "Warn");
            panel.Children.Add(line);
        }

        var card = new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(18, 12, 18, 12) };
        if (opens != null)
        {
            var open = new TextBlock { Text = $"Open {opens.Header} →", Margin = new Thickness(0, 8, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
            open.SetResourceReference(ForegroundProperty, "Accent");
            var dock = new DockPanel();
            DockPanel.SetDock(open, Dock.Bottom);
            dock.Children.Add(open);
            dock.Children.Add(panel);
            card.Child = dock;
            card.Cursor = Cursors.Hand;
            card.ToolTip = $"Open the {opens.Header} tab";
            card.MouseLeftButtonUp += (_, _) => Tabs.SelectedItem = opens;
        }
        else card.Child = panel;
        return card;
    }

    // ---------- The recommendations ----------

    private void BuildRecommendations()
    {
        var list = new List<Recommendation>();

        if (!StartupItems.DelayRemoved())
            list.Add(new Recommendation
            {
                Selected = true, Group = GroupRecommended, Title = "Remove Windows' startup delay",
                Why = "After you sign in, Windows holds startup programs back for about ten seconds and until the processor is idle. " +
                      "Removing the delay makes the desktop ready sooner on a fast PC.",
                Apply = StartupItems.RemoveDelay,
            });

        foreach (var item in _dashStartup.Where(i => i.Enabled).OrderBy(i => i.Order).ThenBy(i => i.Name))
        {
            if (item.Advice == Advice.Disable && item.Service == null)
                list.Add(new Recommendation
                {
                    Selected = true, Group = GroupRecommended, Title = $"Stop “{item.Name}” starting with Windows",
                    Why = item.Reason + "  It stays installed and opens when you start it yourself.",
                    Apply = () => StartupItems.SetEnabled(item, false),
                });
            else if (item.Advice is Advice.Disable or Advice.Delay && item.Service is { } service)
            {
                bool delay = item.Advice == Advice.Delay;
                string title = delay ? $"Delayed the start of the service “{item.Name}”" : $"Set the service “{item.Name}” to start only when needed";
                list.Add(new Recommendation
                {
                    Selected = true, Group = GroupRecommended,
                    Title = delay ? $"Delay the start of the service “{item.Name}”" : $"Start the service “{item.Name}” only when needed",
                    Why = item.Reason + (delay ? "  It will start about two minutes after Windows." : ""),
                    Apply = () => Services.Change(service, delay ? "Auto" : "Manual", delay, stopNow: false, StartupItems.Area, title,
                        item.Source + "\n" + item.Command + $"\nWas: {service.StartText}"),
                });
            }
        }

        foreach (var group in _dashRegistry.GroupBy(i => (i.Category, i.Selected)).OrderByDescending(g => g.Key.Selected))
        {
            var issues = group.ToList();
            string examples = string.Join(", ", issues.Take(3).Select(i => i.Entry)) + (issues.Count > 3 ? $" and {issues.Count - 3} more" : "");
            list.Add(new Recommendation
            {
                Selected = group.Key.Selected, Group = group.Key.Selected ? GroupTidy : GroupOptional,
                Title = $"Remove {issues.Count} invalid registry {(issues.Count == 1 ? "entry" : "entries")}: {group.Key.Category}",
                Why = $"{issues[0].Problem}  ({examples})" +
                      (group.Key.Selected ? "" : "  Check these on the Registry tab before removing them."),
                Registry = issues,
            });
        }

        long suggested = _dashJunk.Where(c => c.Selected).Sum(c => c.Bytes);
        foreach (var category in _dashJunk.Where(c => c.Bytes > 0))
            list.Add(new Recommendation
            {
                Selected = category.Selected && suggested >= JunkThreshold,
                Group = category.Selected ? GroupTidy : GroupOptional,
                Title = $"Delete {category.SizeText} of files: {category.Name}", CanUndo = false,
                Why = category.About, Junk = category,
            });

        foreach (var service in _dashServices.Where(s => s.Known && s.Info.StartMode == "Auto").OrderBy(s => s.Name))
        {
            var info = service.Info;
            string title = $"Set the service “{info.DisplayName}” to manual";
            list.Add(new Recommendation
            {
                Selected = false, Group = GroupOptional, Title = title,
                Why = $"What it is for: {service.Feature}  Safe if {service.SafeIf}  Windows can still start it when something needs it.",
                Apply = () => Services.Change(info, "Manual", false, stopNow: true, ServiceAdvisor.Area, title,
                    $"Windows service:  {info.Name}\nWas: {info.StartText}, {info.StateText.ToLowerInvariant()}\nWhat it is for: {service.Feature}"),
            });
        }

        _recommendations = list.OrderBy(r => r.Group == GroupRecommended ? 0 : r.Group == GroupTidy ? 1 : 2).ToList();
    }

    private void DrawRecommendations()
    {
        RecPanel.Children.Clear();
        if (_recommendations.Count == 0)
            RecPanel.Children.Add(Paragraph("System Mania has nothing to recommend: this PC is already set up well.", "Good", 0));

        string group = "";
        foreach (var item in _recommendations)
        {
            if (item.Group != group)
            {
                group = item.Group;
                var heading = new TextBlock
                {
                    Text = group.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, RecPanel.Children.Count == 0 ? 0 : 14, 0, 10),
                };
                heading.SetResourceReference(ForegroundProperty, "Muted");
                RecPanel.Children.Add(heading);
            }

            var box = new CheckBox { IsChecked = item.Selected, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
            box.Click += (_, _) => { item.Selected = box.IsChecked == true; ShowRecommendationTotal(); };
            var text = new StackPanel();
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
            title.Inlines.Add(new Run(item.Title) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
            if (!item.CanUndo)
            {
                var note = new Run("     cannot be undone");
                note.SetResourceReference(TextElement.ForegroundProperty, "Warn");
                title.Inlines.Add(note);
            }
            text.Children.Add(title);
            var why = Paragraph(item.Why, "Muted", 2);
            why.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(why);

            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Tag = box };
            DockPanel.SetDock(box, Dock.Left);
            row.Children.Add(box);
            row.Children.Add(text);
            RecPanel.Children.Add(row);
        }
        ShowRecommendationTotal();
    }

    private void ShowRecommendationTotal()
    {
        int ticked = _recommendations.Count(r => r.Selected);
        RecNote.Text = _recommendations.Count == 0 ? "Nothing to recommend."
            : $"{ticked} of {_recommendations.Count} changes ticked. Untick any you do not want, then apply the rest together." +
              (UpdateService.IsElevated ? "" : "  Without administrator rights some of them will be refused.");
        RecNote.SetResourceReference(ForegroundProperty, "Muted");
        RecApplyButton.IsEnabled = ticked > 0 && !_dashBusy;
        RecApplyButton.Content = ticked == 1 ? "Apply 1 change" : $"Apply {ticked} changes";
    }

    private void TickRecommendations(Func<Recommendation, bool> choose)
    {
        foreach (var item in _recommendations) item.Selected = choose(item);
        foreach (var row in RecPanel.Children.OfType<DockPanel>())
            if (row.Tag is CheckBox box) box.IsChecked = _recommendations[RecPanel.Children.OfType<DockPanel>().ToList().IndexOf(row)].Selected;
        ShowRecommendationTotal();
    }

    private void TickAll_Click(object sender, RoutedEventArgs e) => TickRecommendations(_ => true);

    private void TickNone_Click(object sender, RoutedEventArgs e) => TickRecommendations(_ => false);

    private void TickRecommended_Click(object sender, RoutedEventArgs e) => TickRecommendations(r => r.Group != GroupOptional);

    private async void ApplyRecommendations_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _recommendations.Where(r => r.Selected).ToList();
        if (chosen.Count == 0 || _dashBusy) return;

        var junk = chosen.Where(r => r.Junk != null).Select(r => r.Junk!).ToList();
        string text = (chosen.Count == 1 ? "Make this change?" : $"Make these {chosen.Count} changes?") + "\n\n" +
                      string.Join("\n", chosen.Take(14).Select(r => "•  " + r.Title)) +
                      (chosen.Count > 14 ? $"\n•  … and {chosen.Count - 14} more" : "") + "\n\n" +
                      (junk.Count > 0
                          ? $"Deleting files ({JunkFiles.Size(junk.Sum(c => c.Bytes))}) cannot be undone. Everything else is recorded under Change history, where each change can be undone."
                          : "Each change is recorded under Change history, where it can be undone.");
        var answer = MessageBox.Show(Window.GetWindow(this)!, text, "System Mania", MessageBoxButton.YesNo,
            junk.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        _dashBusy = true;
        RecApplyButton.IsEnabled = DashRefreshButton.IsEnabled = false;
        RecNote.Text = "Making the changes…";
        RecNote.SetResourceReference(ForegroundProperty, "Muted");

        var (made, problems, freed) = await Task.Run(() =>
        {
            int done = 0;
            long bytes = 0;
            var failed = new List<string>();
            foreach (var item in chosen.Where(r => r.Apply != null))
            {
                string? problem;
                try { problem = item.Apply!(); }
                catch (Exception ex) { problem = Reg.Friendly(ex); }
                if (problem == null) done++;
                else failed.Add($"{item.Title}: {problem}");
            }
            var registry = chosen.Where(r => r.Registry != null).SelectMany(r => r.Registry!).ToList();
            if (registry.Count > 0)
            {
                // Everything is to be removed, whatever was ticked on the Registry tab.
                foreach (var issue in registry) issue.Selected = true;
                var (removed, issues) = RegistryCheck.Remove(registry);
                if (removed > 0) done += chosen.Count(r => r.Registry != null);
                failed.AddRange(issues);
            }
            if (junk.Count > 0)
            {
                foreach (var category in junk) category.Selected = true;
                bytes = JunkFiles.Delete(junk).Freed;
                done += junk.Count;
            }
            return (done, failed, bytes);
        });
        _dashBusy = false;

        string message = (made == 1 ? "1 change was made." : $"{made} changes were made.") +
                         (freed > 0 ? $"  {JunkFiles.Size(freed)} of files deleted." : "") +
                         (problems.Count > 0 ? $"  {problems.Count} could not be made:  " + string.Join("   ", problems.Take(4)) +
                                               (problems.Count > 4 ? $"   … and {problems.Count - 4} more." : "") : "");

        // The other tabs now show old information.
        _servicesLoaded = _junkLoaded = false;
        ShowDelay();
        LoadHistory();
        await LoadStartupAsync();
        if (RegistryGrid.ItemsSource != null) await ScanRegistryAsync();
        await RefreshDashboardAsync(message, problems.Count > 0);
    }
}
