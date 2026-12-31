using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace SystemMania;

/// <summary>Disk Mania: what the PC's disks are, how busy they are, and how their speeds compare.</summary>
public partial class DiskManiaView : UserControl
{
    private const int HistorySeconds = 120;

    private List<DiskInfo> _disks = new();
    private readonly Dictionary<int, (LineChart Chart, ChartSeries Read, ChartSeries Write, TextBlock Now)> _activity = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _loaded, _sampling, _testing;
    private CancellationTokenSource? _cancel;

    public DiskManiaView()
    {
        InitializeComponent();
        Tabs.Items.Add(Ui.Tab("Life forecast", new DiskLifeView()));
        Tabs.Items.Add(Ui.Tab("Where the space went", new SpaceMapView()));
        _timer.Tick += async (_, _) => await SampleAsync();
        // Nothing is read until the tab is first opened, and the monitor only runs while it shows.
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                _timer.Start();
                if (!_loaded)
                {
                    _loaded = true;
                    await LoadAsync();
                    // A newer list of rated speeds, if the project has published one.
                    if (await DriveRatings.RefreshAsync()) { ShowRating(); ShowComparison(); }
                }
            }
            else _timer.Stop();
        };
    }

    // ---------- Disks ----------

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        DisksNote.Text = "Reading this PC's disks…";
        int? selected = (DiskGrid.SelectedItem as DiskInfo)?.Number;
        try
        {
            _disks = await Task.Run(Disks.Read);
        }
        catch (Exception ex)
        {
            DisksNote.Text = "Could not read the disks: " + ex.Message;
            return;
        }

        DiskGrid.ItemsSource = _disks;
        // By drive letter, with the arrow showing it; a column the user sorted since is put back to this.
        DiskGrid.Items.SortDescriptions.Clear();
        DiskGrid.Items.SortDescriptions.Add(new SortDescription(nameof(DiskInfo.VolumeOrder), ListSortDirection.Ascending));
        foreach (var column in DiskGrid.Columns) column.SortDirection = null;
        VolumeColumn.SortDirection = ListSortDirection.Ascending;
        DiskGrid.SelectedItem = _disks.FirstOrDefault(d => d.Number == selected) ?? _disks.FirstOrDefault();
        int silent = _disks.Count(d => d.TemperatureC == null);
        DisksNote.Text = _disks.Count == 0 ? "No disks were found."
            : (_disks.Count == 1 ? "1 disk." : $"{_disks.Count} disks.") +
              (silent == 0 ? ""
                  : silent == 1 ? "  One disk does not report its temperature (common for drives connected by USB)."
                  : $"  {silent} disks do not report their temperature (common for drives connected by USB).");

        TestDisk.ItemsSource = _disks.Where(d => d.Volumes.Count > 0).ToList();
        if (TestDisk.SelectedItem == null && TestDisk.Items.Count > 0) TestDisk.SelectedIndex = 0;
        BuildActivityCards();
        ShowRating();
        ShowComparison();
    }

    // ---------- Speed test results over time ----------

    private void ResultsView_Changed(object sender, RoutedEventArgs e)
    {
        if (TrendView == null || ComparisonScroll == null) return; // still being built
        bool graph = ResultsAsGraph.IsChecked == true;
        TrendView.Visibility = graph ? Visibility.Visible : Visibility.Collapsed;
        ComparisonScroll.Visibility = graph ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Four charts, one per measurement, each with a line per disk. Tests made within a few
    /// minutes of each other (a "Test all disks" run) share a position along the chart.
    /// </summary>
    private void ShowTrends(List<DiskTestResult> all)
    {
        TrendCharts.Children.Clear();
        TrendLegend.Inlines.Clear();
        var ordered = all.OrderBy(r => r.WhenUtc).ToList();
        if (ordered.Count == 0)
        {
            TrendNote.Text = "No disk has been tested yet with this version's test.";
            return;
        }

        // Group into sittings: a new one starts after a three-minute gap, or when a disk comes round again.
        var sitting = new Dictionary<DiskTestResult, int>();
        int current = 0;
        var seen = new HashSet<string>();
        for (int i = 0; i < ordered.Count; i++)
        {
            if (i > 0 && (ordered[i].WhenUtc - ordered[i - 1].WhenUtc > TimeSpan.FromMinutes(3) || seen.Contains(ordered[i].DiskKey)))
            {
                current++;
                seen.Clear();
            }
            seen.Add(ordered[i].DiskKey);
            sitting[ordered[i]] = current;
        }

        var disks = ordered.GroupBy(r => r.DiskKey)
            .Select(g => (Key: g.Key, Latest: g.Last(), Tests: g.ToList()))
            .OrderBy(d => d.Latest.Volume, StringComparer.OrdinalIgnoreCase).ToList();
        for (int d = 0; d < disks.Count; d++)
        {
            var colour = LineChart.Palette[d % LineChart.Palette.Length];
            TrendLegend.Inlines.Add(new Run("●  ") { Foreground = new SolidColorBrush(colour) });
            TrendLegend.Inlines.Add(new Run($"{disks[d].Latest.Volume}  {disks[d].Latest.Model}      "));
        }

        var metrics = new (string Title, Func<DiskTestResult, double> Value)[]
        {
            ("Sequential read", r => r.SeqReadMBps), ("Sequential write", r => r.SeqWriteMBps),
            ("Random 4K read", r => r.RandReadMBps), ("Random 4K write", r => r.RandWriteMBps),
        };
        string first = ordered[0].WhenUtc.ToLocalTime().ToString("d MMM yyyy HH:mm");
        string last = ordered[^1].WhenUtc.ToLocalTime().ToString("d MMM yyyy HH:mm");
        for (int m = 0; m < metrics.Length; m++)
        {
            var metric = metrics[m];
            var chart = new LineChart
            {
                ShowDots = true, MinHeight = 70, Capacity = current + 1,
                XStart = first, XEnd = current > 0 ? last : first,
            };
            for (int d = 0; d < disks.Count; d++)
            {
                var series = new ChartSeries
                {
                    Name = disks[d].Latest.Model, Color = LineChart.Palette[d % LineChart.Palette.Length],
                    X = disks[d].Tests.Select(t => (double)sitting[t]).ToList(),
                };
                series.Values.AddRange(disks[d].Tests.Select(metric.Value));
                chart.Series.Add(series);
            }
            var title = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
            title.Inlines.Add(new Run(metric.Title) { FontWeight = FontWeights.SemiBold });
            var unit = new Run("    MB/s");
            unit.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            title.Inlines.Add(unit);
            DockPanel.SetDock(title, Dock.Top);
            var cell = new DockPanel { Margin = new Thickness(0, 0, m % 2 == 0 ? 18 : 0, m < 2 ? 14 : 0) };
            cell.Children.Add(title);
            cell.Children.Add(chart);
            TrendCharts.Children.Add(cell);
        }

        TrendNote.Text = "Each point is one speed test; tests run together share a position, oldest on the left." +
                         (current == 0 ? "  There is one round of tests so far; test again later to see lines." : "") +
                         "  Results from before the test changed in V0.8 are not shown, as they cannot be compared.";
    }

    // ---------- Rated speed of the chosen disk ----------

    private void TestDisk_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowRating();

    private void ShowRating()
    {
        RatingText.Inlines.Clear();
        RatingButton.Visibility = TestDisk.SelectedItem is DiskInfo ? Visibility.Visible : Visibility.Collapsed;
        if (TestDisk.SelectedItem is not DiskInfo disk) return;

        var label = new Run("Rated speed:  ");
        label.SetResourceReference(TextElement.ForegroundProperty, "Muted");
        RatingText.Inlines.Add(label);
        var rating = DriveRatings.For(disk.Model, disk.Key);
        if (rating == null)
        {
            RatingText.Inlines.Add(new Run("not known for this model – results are judged against a typical " +
                                           disk.SpeedClass + ". Enter the maker's figures to judge against those."));
            RatingButton.Content = "Set rated speed…";
            return;
        }
        RatingText.Inlines.Add(new Run($"{rating.Read:N0} MB/s read, {rating.Write:N0} MB/s write") { FontWeight = FontWeights.SemiBold });
        var source = new Run(rating.FromUser ? "   your figure" : $"   maker's figure for the {rating.Name}");
        source.SetResourceReference(TextElement.ForegroundProperty, "Muted");
        RatingText.Inlines.Add(source);
        RatingButton.Content = "Change…";
    }

    /// <summary>A small dialog for the maker's sequential read and write figures.</summary>
    private void Rating_Click(object sender, RoutedEventArgs e)
    {
        if (TestDisk.SelectedItem is not DiskInfo disk) return;
        var current = DriveRatings.For(disk.Model, disk.Key);

        var read = new TextBox { Width = 110, Text = current?.Read.ToString("0") ?? "" };
        var write = new TextBox { Width = 110, Text = current?.Write.ToString("0") ?? "" };
        var problem = new TextBlock { Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
        problem.SetResourceReference(ForegroundProperty, "Warn");

        StackPanel Row(string text, TextBox box)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(new TextBlock { Text = text, Width = 190, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = "  MB/s", VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap };
        intro.Text = $"Enter the sequential speeds the maker gives for {disk.Model} (on the box or its product page). " +
                     "Speed test results for this drive are then judged against them.";
        var ok = new Button { Content = "Save", Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        var clear = new Button { Content = "Use the built-in list", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(10, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(10, 0, 0, 0), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(ok);
        if (current?.FromUser == true) buttons.Children.Add(clear);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(intro);
        panel.Children.Add(Row("Sequential read, up to", read));
        panel.Children.Add(Row("Sequential write, up to", write));
        panel.Children.Add(problem);
        panel.Children.Add(buttons);

        var dialog = new Window
        {
            Title = "Rated speed", Content = panel, Width = 460, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ShowInTaskbar = false, FontFamily = FontFamily, FontSize = 13,
        };
        dialog.SetResourceReference(BackgroundProperty, "WindowBg");
        dialog.SetResourceReference(ForegroundProperty, "Ink");
        dialog.SourceInitialized += (_, _) => Theme.ApplyTitleBar(dialog);

        ok.Click += (_, _) =>
        {
            if (double.TryParse(read.Text, out double r) && double.TryParse(write.Text, out double w) &&
                r is >= 10 and <= 100000 && w is >= 10 and <= 100000)
            {
                DriveRatings.SetUserRating(disk.Key, r, w);
                dialog.DialogResult = true;
            }
            else problem.Text = "Enter both speeds as whole numbers of MB/s, for example 7000 and 5100.";
        };
        clear.Click += (_, _) =>
        {
            DriveRatings.SetUserRating(disk.Key, 0, 0);
            dialog.DialogResult = true;
        };

        if (dialog.ShowDialog() != true) return;
        ShowRating();
        ShowComparison();
        DiskGrid_SelectionChanged(DiskGrid, null!);
    }

    private void DiskGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DetailFacts.Children.Clear();
        DetailVolumes.Children.Clear();
        if (DiskGrid.SelectedItem is not DiskInfo disk)
        {
            DetailTitle.Text = "Select a disk to see its details.";
            return;
        }

        DetailTitle.Text = disk.Model;
        void Fact(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
            var name = new Run(label + ":  ");
            name.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            line.Inlines.Add(name);
            line.Inlines.Add(new Run(value));
            DetailFacts.Children.Add(line);
        }

        Fact("Volumes", disk.Volumes.Count > 0 ? disk.VolumesText : "none with a drive letter");
        Fact("Disk number", disk.Number + (disk.IsSystem ? "  (Windows starts from this disk)" : ""));
        Fact("Type", disk.TypeText + (disk.SpindleRpm is int rpm ? $", {rpm:N0} rpm" : ""));
        Fact("Connection", disk.ConnectionText);
        Fact("Capacity", disk.SizeText);
        if (DriveRatings.For(disk.Model, disk.Key) is { } rated)
            Fact("Rated speed", $"{rated.Read:N0} MB/s read, {rated.Write:N0} MB/s write" +
                                (rated.FromUser ? "  (your figure)" : $"  ({rated.Name})"));
        Fact("Health reported by Windows", disk.Health);
        Fact("Temperature", disk.TemperatureC is int t ? $"{t} °C" : null);
        Fact("Wear", disk.WearPercent is int wear ? $"{wear}% of rated life used" : null);
        Fact("Powered on", disk.PowerOnHours is long hours ? $"{hours:N0} hours ({hours / 24.0:N0} days)" : null);
        Fact("Spare capacity left", disk.SparePercent is int spare ? $"{spare}%" : null);
        Fact("Data written", disk.DataWrittenTB is double written ? $"{written:N1} TB" : null);
        Fact("Media errors", disk.MediaErrors?.ToString("N0"));
        Fact("Read errors", disk.ReadErrors?.ToString("N0"));
        Fact("Write errors", disk.WriteErrors?.ToString("N0"));
        Fact("Firmware", disk.Firmware);
        Fact("Serial number", disk.Serial);
        Fact("Partition style", disk.PartitionStyle);

        var latest = Disks.LoadResults().Where(r => r.DiskKey == disk.Key).OrderBy(r => r.WhenUtc).LastOrDefault();
        if (latest != null)
            Fact("Last speed test", $"{latest.SeqReadMBps:N0} MB/s read, {latest.SeqWriteMBps:N0} MB/s write " +
                                    $"({latest.WhenUtc.ToLocalTime():d MMM yyyy})");

        foreach (var volume in disk.Volumes)
        {
            var title = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) };
            title.Text = $"{volume.Letter}  {volume.Label}".TrimEnd() +
                         (volume.FileSystem.Length > 0 ? $"   ({volume.FileSystem})" : "");
            DetailVolumes.Children.Add(title);
            if (volume.Size <= 0) continue;

            var bar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 100, Value = volume.UsedPercent, BorderThickness = new Thickness(0) };
            bar.SetResourceReference(ForegroundProperty, volume.UsedPercent >= 90 ? "Warn" : "Accent");
            bar.SetResourceReference(BackgroundProperty, "Track");
            DetailVolumes.Children.Add(bar);
            var text = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
            text.SetResourceReference(ForegroundProperty, "Muted");
            text.Text = $"{Disks.FormatSize(volume.Free)} free of {Disks.FormatSize(volume.Size)}  ·  {volume.UsedPercent:0}% used";
            DetailVolumes.Children.Add(text);
        }
    }

    // ---------- Live activity ----------

    private void BuildActivityCards()
    {
        var keep = _activity.ToDictionary(p => p.Key, p => p.Value);
        _activity.Clear();
        ActivityPanel.Children.Clear();
        foreach (var disk in _disks) // already in drive-letter order
        {
            if (!keep.TryGetValue(disk.Number, out var entry))
            {
                var chart = new LineChart { Height = 120, Capacity = HistorySeconds, Fill = true, Unit = " MB/s", SmallestTop = 2 };
                var read = new ChartSeries { Name = "Read", Color = LineChart.Blue };
                var write = new ChartSeries { Name = "Write", Color = LineChart.Orange };
                chart.Series.Add(read);
                chart.Series.Add(write);
                entry = (chart, read, write, new TextBlock { Margin = new Thickness(0, 0, 0, 8) });
            }
            _activity[disk.Number] = entry;

            var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14 };
            title.Inlines.Add(new Run((disk.Volumes.Count > 0 ? disk.VolumesText + "  –  " : "") + disk.Model));
            var number = new Run($"     Disk {disk.Number}  ·  {disk.ConnectionShort}") { FontWeight = FontWeights.Normal };
            number.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            title.Inlines.Add(number);
            var panel = new StackPanel();
            panel.Children.Add(title);
            // A card must not keep a chart that still belongs to an old card.
            if (entry.Now.Parent is Panel oldNow) oldNow.Children.Remove(entry.Now);
            if (entry.Chart.Parent is Panel oldChart) oldChart.Children.Remove(entry.Chart);
            panel.Children.Add(entry.Now);
            panel.Children.Add(entry.Chart);
            ActivityPanel.Children.Add(new Border
            {
                Style = (Style)FindResource("Card"), Child = panel, Margin = new Thickness(0, 0, 0, 10),
            });
        }
    }

    private async Task SampleAsync()
    {
        if (_sampling || _activity.Count == 0) return;
        _sampling = true;
        try
        {
            var now = await Task.Run(Disks.ReadActivity);
            foreach (var (number, entry) in _activity)
            {
                var a = now.TryGetValue(number, out var value) ? value : new DiskActivity(0, 0, 0);
                Push(entry.Read.Values, a.ReadMBps);
                Push(entry.Write.Values, a.WriteMBps);
                entry.Now.Inlines.Clear();
                entry.Now.Inlines.Add(new Run("●  ") { Foreground = new SolidColorBrush(LineChart.Blue) });
                entry.Now.Inlines.Add(new Run($"Read {a.ReadMBps:0.0} MB/s      "));
                entry.Now.Inlines.Add(new Run("●  ") { Foreground = new SolidColorBrush(LineChart.Orange) });
                entry.Now.Inlines.Add(new Run($"Write {a.WriteMBps:0.0} MB/s      Active {a.ActivePercent:0}% of the time"));
                entry.Chart.Refresh();
            }
        }
        catch (Exception) { }
        finally { _sampling = false; }
    }

    private static void Push(List<double> values, double value)
    {
        values.Add(value);
        if (values.Count > HistorySeconds) values.RemoveAt(0);
    }

    // ---------- Speed test ----------

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (TestDisk.SelectedItem is DiskInfo disk) await RunTestsAsync(new[] { disk });
    }

    private async void TestAll_Click(object sender, RoutedEventArgs e) =>
        await RunTestsAsync(TestDisk.Items.Cast<DiskInfo>().ToList());

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cancel?.Cancel();

    private async Task RunTestsAsync(IReadOnlyList<DiskInfo> disks)
    {
        if (_testing || disks.Count == 0) return;
        _testing = true;
        _cancel = new CancellationTokenSource();
        TestButton.IsEnabled = TestAllButton.IsEnabled = TestDisk.IsEnabled = false;
        CancelButton.Visibility = TestProgress.Visibility = Visibility.Visible;

        var problems = new List<string>();
        int done = 0;
        foreach (var disk in disks)
        {
            string[] stages = { "Sequential write", "Sequential read", "Random 4K read", "Random 4K write" };
            var progress = new Progress<(string Stage, double Fraction)>(p =>
            {
                TestStatus.Text = $"Testing disk {disk.Number} ({disk.Model}): {p.Stage.ToLowerInvariant()}…";
                TestProgress.Value = (Array.IndexOf(stages, p.Stage) + Math.Clamp(p.Fraction, 0, 1)) / stages.Length;
            });
            try
            {
                var token = _cancel.Token;
                var result = await Task.Factory.StartNew(() => Disks.RunSpeedTest(disk, progress, token),
                    token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Disks.SaveResult(result);
                done++;
                ShowComparison();
            }
            catch (OperationCanceledException)
            {
                problems.Add("Cancelled.");
                break;
            }
            catch (Exception ex)
            {
                problems.Add($"Disk {disk.Number}: {ex.Message}");
            }
        }

        _testing = false;
        TestButton.IsEnabled = TestAllButton.IsEnabled = TestDisk.IsEnabled = true;
        CancelButton.Visibility = TestProgress.Visibility = Visibility.Collapsed;
        TestStatus.Text = (done == 1 ? "1 disk tested." : $"{done} disks tested.") +
                          (problems.Count > 0 ? "  " + string.Join("  ", problems) : "");
    }

    /// <summary>Each measurement as a row of bars, one per disk, scaled to the fastest.</summary>
    /// <summary>
    /// A result this much lower than the test before is worth explaining; less is ordinary
    /// variation, which is wider for the random 4K figures than for the sequential ones.
    /// </summary>
    private const double SlowerBy = 0.12, RandomSlowerBy = 0.20;

    private void ShowComparison()
    {
        ComparisonPanel.Children.Clear();
        var all = Disks.LoadResults();
        ShowTrends(all);
        var latest = all.GroupBy(r => r.DiskKey).Select(g => g.OrderBy(r => r.WhenUtc).Last())
            .OrderBy(r => r.Volume, StringComparer.OrdinalIgnoreCase).ToList();
        // Results saved before the kind of drive was recorded take it from the disk as it is now.
        foreach (var result in latest.Where(r => r.DiskType.Length == 0))
            result.DiskType = _disks.FirstOrDefault(d => d.Key == result.DiskKey)?.SpeedClass ?? "";
        if (latest.Count == 0)
        {
            var empty = new TextBlock { TextWrapping = TextWrapping.Wrap };
            empty.SetResourceReference(ForegroundProperty, "Muted");
            empty.Text = "No disk has been tested yet with this version's test. Run a speed test to see how this PC's disks compare" +
                         " and whether each performs as its maker rates it.";
            ComparisonPanel.Children.Add(empty);
            return;
        }

        bool anyBelow = false;
        var metrics = new (string Title, string Note, Func<DiskTestResult, double> Value, Func<DiskTestResult, string> Extra)[]
        {
            ("Sequential read", "large files being read", r => r.SeqReadMBps, _ => ""),
            ("Sequential write", "large files being written", r => r.SeqWriteMBps, _ => ""),
            ("Random 4K read", "starting Windows and programs", r => r.RandReadMBps, r => $"   {r.RandReadIops:N0} IOPS"),
            ("Random 4K write", "many small files being saved", r => r.RandWriteMBps, r => $"   {r.RandWriteIops:N0} IOPS"),
        };

        for (int m = 0; m < metrics.Length; m++)
        {
            var metric = metrics[m];
            var heading = new TextBlock { Margin = new Thickness(0, 0, 0, 6) };
            heading.Inlines.Add(new Run(metric.Title) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
            var note = new Run("    " + metric.Note);
            note.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            heading.Inlines.Add(note);
            ComparisonPanel.Children.Add(heading);

            double best = Math.Max(latest.Max(metric.Value), 1e-9);
            foreach (var result in latest)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                // The name column is as wide as the longest name, the same in every row.
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "DiskName" });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 80 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Speed" });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Verdict" });

                var name = new TextBlock { Text = $"{result.Volume}  {result.Model}", Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(name);
                var bar = new ProgressBar { Height = 12, Minimum = 0, Maximum = best, Value = metric.Value(result), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
                bar.SetResourceReference(ForegroundProperty, "Accent");
                bar.SetResourceReference(BackgroundProperty, "Track");
                Grid.SetColumn(bar, 1);
                row.Children.Add(bar);
                double value = metric.Value(result);
                var number = new TextBlock { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                number.Inlines.Add(new Run($"{(value >= 100 ? value.ToString("N0") : value.ToString("0.0"))} MB/s") { FontWeight = FontWeights.SemiBold });
                var extra = new Run(metric.Extra(result));
                extra.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                number.Inlines.Add(extra);
                Grid.SetColumn(number, 2);
                row.Children.Add(number);

                // Is that what a drive of this kind should manage?
                var verdict = new TextBlock { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                if (Disks.Judge(result, m, value) is { } judged)
                {
                    verdict.Text = judged.Text;
                    verdict.SetResourceReference(ForegroundProperty, judged.Ok ? "Good" : "Warn");
                    if (!judged.Ok) anyBelow = true;
                }
                Grid.SetColumn(verdict, 3);
                row.Children.Add(verdict);
                ComparisonPanel.Children.Add(row);
            }
            ComparisonPanel.Children.Add(new Border { Height = 14 });
        }

        // A disk that tested slower than the time before gets a way to the reasons.
        foreach (var result in latest)
        {
            var earlier = all.Where(r => r.DiskKey == result.DiskKey && r.Method == result.Method && r.WhenUtc < result.WhenUtc)
                .OrderBy(r => r.WhenUtc).LastOrDefault();
            if (earlier == null) continue;
            var fell = metrics.Where(metric => metric.Value(earlier) > 0 && metric.Value(result) / metric.Value(earlier) - 1 <= -(metric.Title.StartsWith("Random") ? RandomSlowerBy : SlowerBy))
                .Select(metric => $"{metric.Title.ToLowerInvariant()} {1 - metric.Value(result) / metric.Value(earlier):0%} lower").ToList();
            if (fell.Count == 0) continue;
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            var warning = new Run($"{result.Volume}  {result.Model}:  {string.Join(", ", fell)} than on {earlier.WhenUtc.ToLocalTime():d MMM, HH:mm}.   ");
            warning.SetResourceReference(TextElement.ForegroundProperty, "Warn");
            line.Inlines.Add(warning);
            var why = new Hyperlink(new Run("What changed?"));
            why.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            why.Click += (_, _) => new FindingsWindow(Window.GetWindow(this),
                $"{result.Volume}  {result.Model}",
                $"Tested {result.WhenUtc.ToLocalTime():d MMM yyyy, HH:mm}:  {string.Join(", ", fell)} than the test before ({earlier.WhenUtc.ToLocalTime():d MMM yyyy, HH:mm}). " +
                "The likeliest reasons come first.",
                () => Detective.Disk(earlier, result)).ShowDialog();
            line.Inlines.Add(why);
            ComparisonPanel.Children.Add(line);
        }

        var guide = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        guide.SetResourceReference(ForegroundProperty, "Muted");
        guide.Text = "Sequential speeds are judged against the maker's rated figure for the drive's model, where it is " +
                     "known, and count as in line from three-quarters of it: rated speeds are best-case figures. " +
                     "Random 4K speeds, and drives whose model is not known, are judged against a modest minimum " +
                     "for that kind of drive." +
                     (anyBelow
                         ? "  A drive can fall under it when it is nearly full, hot, busy with something else, or " +
                           "connected through a slower port or cable; test again when it is idle before drawing conclusions."
                         : "");
        ComparisonPanel.Children.Add(guide);

        var footer = new TextBlock { TextWrapping = TextWrapping.Wrap };
        footer.SetResourceReference(ForegroundProperty, "Muted");
        footer.Text = "Latest result for each disk:  " + string.Join("   ·   ",
            latest.Select(r => $"{r.Model} tested {r.WhenUtc.ToLocalTime():d MMM yyyy HH:mm}" +
                               (all.Count(a => a.DiskKey == r.DiskKey) is int n and > 1 ? $" ({n} tests so far)" : "")));
        ComparisonPanel.Children.Add(footer);
    }
}
