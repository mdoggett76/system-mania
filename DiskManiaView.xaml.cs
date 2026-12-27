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
        _timer.Tick += async (_, _) => await SampleAsync();
        // Nothing is read until the tab is first opened, and the monitor only runs while it shows.
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                _timer.Start();
                if (!_loaded) { _loaded = true; await LoadAsync(); }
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
        DiskGrid.SelectedItem = _disks.FirstOrDefault(d => d.Number == selected) ?? _disks.FirstOrDefault();
        bool detail = _disks.Any(d => d.TemperatureC != null || d.PowerOnHours != null);
        DisksNote.Text = _disks.Count == 0 ? "No disks were found."
            : (_disks.Count == 1 ? "1 disk." : $"{_disks.Count} disks.") +
              (detail || UpdateService.IsElevated ? ""
                  : "  Temperature, wear and running hours are only given to administrators: " +
                    "start System Mania with “Run as administrator” to see them.");

        TestDisk.ItemsSource = _disks.Where(d => d.Volumes.Count > 0).ToList();
        if (TestDisk.SelectedItem == null && TestDisk.Items.Count > 0) TestDisk.SelectedIndex = 0;
        BuildActivityCards();
        ShowComparison();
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

        Fact("Disk number", disk.Number + (disk.IsSystem ? "  (Windows starts from this disk)" : ""));
        Fact("Type", disk.TypeText + (disk.SpindleRpm is int rpm ? $", {rpm:N0} rpm" : ""));
        Fact("Capacity", disk.SizeText);
        Fact("Health reported by Windows", disk.Health);
        Fact("Temperature", disk.TemperatureC is int t ? $"{t} °C" : null);
        Fact("Wear", disk.WearPercent is int wear ? $"{wear}% of rated life used" : null);
        Fact("Powered on", disk.PowerOnHours is long hours ? $"{hours:N0} hours ({hours / 24.0:N0} days)" : null);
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
        foreach (var disk in _disks)
        {
            if (!keep.TryGetValue(disk.Number, out var entry))
            {
                var chart = new LineChart { Height = 120, Capacity = HistorySeconds, Fill = true, Unit = " MB/s" };
                var read = new ChartSeries { Name = "Read", Color = LineChart.Blue };
                var write = new ChartSeries { Name = "Write", Color = LineChart.Orange };
                chart.Series.Add(read);
                chart.Series.Add(write);
                entry = (chart, read, write, new TextBlock { Margin = new Thickness(0, 0, 0, 8) });
            }
            _activity[disk.Number] = entry;

            var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, Text = disk.Name + "   " + disk.VolumesText.Replace("–", "") };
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
    private void ShowComparison()
    {
        ComparisonPanel.Children.Clear();
        var all = Disks.LoadResults();
        var latest = all.GroupBy(r => r.DiskKey).Select(g => g.OrderBy(r => r.WhenUtc).Last())
            .OrderByDescending(r => r.SeqReadMBps).ToList();
        if (latest.Count == 0)
        {
            var empty = new TextBlock { TextWrapping = TextWrapping.Wrap };
            empty.SetResourceReference(ForegroundProperty, "Muted");
            empty.Text = "No disk has been tested yet. Run a speed test to see how this PC's disks compare.";
            ComparisonPanel.Children.Add(empty);
            return;
        }

        var metrics = new (string Title, string Note, Func<DiskTestResult, double> Value, Func<DiskTestResult, string> Extra)[]
        {
            ("Sequential read", "large files being read", r => r.SeqReadMBps, _ => ""),
            ("Sequential write", "large files being written", r => r.SeqWriteMBps, _ => ""),
            ("Random 4K read", "starting Windows and programs", r => r.RandReadMBps, r => $"   {r.RandReadIops:N0} IOPS"),
            ("Random 4K write", "many small files being saved", r => r.RandWriteMBps, r => $"   {r.RandWriteIops:N0} IOPS"),
        };

        foreach (var metric in metrics)
        {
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
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });

                var name = new TextBlock { Text = $"{result.Model}  ({result.Volume})", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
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
                ComparisonPanel.Children.Add(row);
            }
            ComparisonPanel.Children.Add(new Border { Height = 14 });
        }

        var footer = new TextBlock { TextWrapping = TextWrapping.Wrap };
        footer.SetResourceReference(ForegroundProperty, "Muted");
        footer.Text = "Latest result for each disk:  " + string.Join("   ·   ",
            latest.Select(r => $"{r.Model} tested {r.WhenUtc.ToLocalTime():d MMM yyyy HH:mm}" +
                               (all.Count(a => a.DiskKey == r.DiskKey) is int n and > 1 ? $" ({n} tests so far)" : "")));
        ComparisonPanel.Children.Add(footer);
    }
}
