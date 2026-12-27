using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SystemMania;

/// <summary>
/// Benchmark Mania: runs CPU, memory and GPU benchmarks, keeps every result, and sets each run
/// beside what changed on the PC since the one before – above all, driver updates.
/// </summary>
public partial class BenchmarkManiaView : UserControl
{
    private record DriverChange(DateTime When, string Device, string From, string To);

    private record Score(string Title, string Note, Color Color, Func<BenchmarkRun, double?> Value);

    private static readonly Score[] Scores =
    {
        new("CPU – one core", "how fast a single task runs", LineChart.Blue, r => r.CpuSingle),
        new("CPU – all cores", "heavy work spread over every core", LineChart.Purple, r => r.CpuMulti),
        new("Memory", "copying, writing and looking things up", LineChart.Green, r => r.Memory),
        new("GPU", "drawing a demanding 3D scene", LineChart.Orange, r => r.Gpu),
    };

    /// <summary>Run-to-run differences smaller than this are normal and not called a change.</summary>
    private const double Noise = 0.05;

    private List<BenchmarkRun> _runs = new();
    private List<DriverChange> _driverChanges = new();
    private bool _loaded, _running;
    private CancellationTokenSource? _cancel;

    public BenchmarkManiaView()
    {
        InitializeComponent();
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible || _loaded) return;
            _loaded = true;
            var adapters = await Task.Run(GpuBenchmark.Adapters);
            GpuChoice.ItemsSource = adapters;
            if (adapters.Count > 0) GpuChoice.SelectedIndex = 0;
            else { GpuCheck.IsChecked = false; GpuCheck.IsEnabled = GpuChoice.IsEnabled = false; }
            await ReloadAsync();
        };
    }

    // ---------- Loading and showing ----------

    private async Task ReloadAsync(BenchmarkRun? select = null)
    {
        (_runs, _driverChanges) = await Task.Run(() =>
        {
            var changes = new List<DriverChange>();
            try
            {
                foreach (var item in DriverHistory.Load(out _))
                    changes.AddRange(item.Steps
                        .Where(s => s.Succeeded && s.IsUpdate && s.PreviousVersion != s.Version)
                        .Select(s => new DriverChange(s.When, item.DeviceName, s.PreviousVersion, s.Version)));
            }
            catch (Exception) { }
            return (Benchmarks.LoadRuns(), changes.OrderBy(c => c.When).ToList());
        });

        for (int i = 0; i < _runs.Count; i++)
            _runs[i].ChangesText = i == 0 ? "First run" : Summary(_runs[i - 1], _runs[i]);

        RunsGrid.ItemsSource = _runs.AsEnumerable().Reverse().ToList();
        RunsEmpty.Visibility = _runs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RunsGrid.SelectedItem = select != null
            ? _runs.FirstOrDefault(r => r.WhenUtc == select.WhenUtc)
            : _runs.LastOrDefault();
        if (RunsGrid.SelectedItem == null) ShowDetails(null);
        BuildCards();
    }

    private List<DriverChange> DriversChangedBetween(BenchmarkRun before, BenchmarkRun after) =>
        _driverChanges.Where(c => c.When > before.When && c.When <= after.When).ToList();

    /// <summary>Everything that differs between two runs, other than the scores.</summary>
    private List<string> Differences(BenchmarkRun before, BenchmarkRun after)
    {
        var list = new List<string>();
        int drivers = DriversChangedBetween(before, after).Count;
        if (drivers > 0) list.Add(drivers == 1 ? "1 driver update" : $"{drivers} driver updates");
        if (before.GpuName == after.GpuName && before.GpuDriver.Length > 0 && after.GpuDriver.Length > 0 &&
            before.GpuDriver != after.GpuDriver)
            list.Add("graphics driver changed");
        if (before.OsBuild != after.OsBuild) list.Add("Windows updated");
        if (before.OnBattery != after.OnBattery) list.Add(after.OnBattery ? "now on battery" : "now on mains power");
        return list;
    }

    private string Summary(BenchmarkRun before, BenchmarkRun after)
    {
        var list = Differences(before, after);
        return list.Count == 0 ? "No changes recorded" : char.ToUpper(list[0][0]) + string.Join(", ", list)[1..];
    }

    /// <summary>One card per score: the latest value, how it compares, and its line over every run.</summary>
    private void BuildCards()
    {
        Cards.Children.Clear();
        foreach (var score in Scores)
        {
            var runs = _runs.Where(r => score.Value(r) != null).ToList();
            var panel = new DockPanel();

            var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14 };
            title.Inlines.Add(new Run("●  ") { Foreground = new SolidColorBrush(score.Color) });
            title.Inlines.Add(new Run(score.Title));
            var note = new Run("    " + score.Note) { FontWeight = FontWeights.Normal, FontSize = 12 };
            note.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            title.Inlines.Add(note);
            DockPanel.SetDock(title, Dock.Top);
            panel.Children.Add(title);

            var figures = new TextBlock { Margin = new Thickness(0, 6, 0, 6) };
            DockPanel.SetDock(figures, Dock.Top);
            panel.Children.Add(figures);

            if (runs.Count == 0)
            {
                figures.Text = "Not measured yet";
                figures.SetResourceReference(ForegroundProperty, "Muted");
            }
            else
            {
                double latest = score.Value(runs[^1])!.Value;
                figures.Inlines.Add(new Run(latest.ToString("N0")) { FontSize = 26, FontWeight = FontWeights.SemiBold });
                if (runs.Count > 1)
                {
                    figures.Inlines.Add(new Run("    "));
                    figures.Inlines.Add(Change(score.Value(runs[^2])!.Value, latest, "vs last run"));
                    if (runs.Count > 2)
                    {
                        figures.Inlines.Add(new Run("     "));
                        figures.Inlines.Add(Change(score.Value(runs[0])!.Value, latest, "vs first run"));
                    }
                }

                var chart = new LineChart { ZeroBased = false, ShowDots = true, MinHeight = 60 };
                var series = new ChartSeries { Name = score.Title, Color = score.Color };
                series.Values.AddRange(runs.Select(r => score.Value(r)!.Value));
                chart.Series.Add(series);
                // A dashed line marks a run that followed driver updates.
                for (int i = 1; i < runs.Count; i++)
                    if (DriversChangedBetween(runs[i - 1], runs[i]).Count > 0) chart.Markers.Add(i);
                if (chart.Markers.Count > 0) chart.ToolTip = "Dashed lines mark runs made after driver updates.";
                panel.Children.Add(chart);
            }

            Cards.Children.Add(new Border
            {
                Style = (Style)FindResource("Card"), Child = panel, Margin = new Thickness(0, 0, 10, 10),
            });
        }
    }

    /// <summary>"+4.2% since the run before", coloured by whether it is a real change.</summary>
    private static Run Change(double before, double after, string since)
    {
        double change = before > 0 ? after / before - 1 : 0;
        var run = new Run(Math.Abs(change) < Noise
            ? $"same {since}"
            : $"{(change > 0 ? "+" : "−")}{Math.Abs(change):0.0%} {since}");
        run.SetResourceReference(TextElement.ForegroundProperty,
            Math.Abs(change) < Noise ? "Muted" : change > 0 ? "Good" : "Warn");
        return run;
    }

    private void RunsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowDetails(RunsGrid.SelectedItem as BenchmarkRun);

    private void ShowDetails(BenchmarkRun? run)
    {
        DetailPanel.Children.Clear();
        DeleteButton.Visibility = run == null ? Visibility.Collapsed : Visibility.Visible;
        if (run == null)
        {
            DetailTitle.Text = "Select a run to see its details.";
            return;
        }
        DetailTitle.Text = run.When.ToString("d MMMM yyyy, HH:mm");

        void Heading(string text)
        {
            var block = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) };
            DetailPanel.Children.Add(block);
        }
        TextBlock Line(string label, string value)
        {
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
            if (label.Length > 0)
            {
                var name = new Run(label + ":  ");
                name.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                block.Inlines.Add(name);
            }
            block.Inlines.Add(new Run(value));
            DetailPanel.Children.Add(block);
            return block;
        }

        int index = _runs.IndexOf(run);
        foreach (var score in Scores)
        {
            if (score.Value(run) is not double value) continue;
            var line = Line(score.Title, value.ToString("N0"));
            var earlier = _runs.Take(index).LastOrDefault(r => score.Value(r) != null);
            if (earlier != null)
            {
                line.Inlines.Add(new Run("     "));
                line.Inlines.Add(Change(score.Value(earlier)!.Value, value, "since the run before"));
            }
        }

        Heading("The PC at the time");
        Line("Processor", $"{run.Cpu}  ({run.Threads} threads)");
        if (run.GpuName.Length > 0)
            Line("Graphics", run.GpuName + (run.GpuDriver.Length > 0 ? $", driver {run.GpuDriver}" : ""));
        Line("Windows build", run.OsBuild);
        Line("Power", run.OnBattery ? "On battery – scores are usually lower than on mains power" : "Mains power");

        if (index > 0)
        {
            var before = _runs[index - 1];
            Heading($"Changed since the run before ({before.When:d MMM, HH:mm})");
            var drivers = DriversChangedBetween(before, run);
            var others = Differences(before, run).Where(d => !d.Contains("driver update")).ToList();
            if (drivers.Count == 0 && others.Count == 0) Line("", "No driver updates or other changes were recorded.");
            foreach (var other in others) Line("", char.ToUpper(other[0]) + other[1..]);
            foreach (var change in drivers)
                Line("", $"{change.Device}:  {change.From}  →  {change.To}   ({change.When:d MMM, HH:mm})");
        }

        if (run.Details.Count > 0)
        {
            Heading("Measurements");
            foreach (var (name, value) in run.Details)
                Line(name, value >= 100 ? value.ToString("N0") : value.ToString("0.##"));
        }
    }

    // ---------- Running ----------

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cancel?.Cancel();

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        bool cpu = CpuCheck.IsChecked == true, memory = MemoryCheck.IsChecked == true;
        var gpu = GpuCheck.IsChecked == true ? GpuChoice.SelectedItem as GpuAdapter : null;
        if (!cpu && !memory && gpu == null)
        {
            RunStatus.Text = "Tick at least one of CPU, Memory and GPU.";
            return;
        }

        _running = true;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        RunButton.IsEnabled = false;
        CancelButton.Visibility = RunProgress.Visibility = Visibility.Visible;

        // Each part's own 0–1 progress is placed in its share of the whole bar.
        int parts = (cpu ? 2 : 0) + (memory ? 1 : 0) + (gpu != null ? 1 : 0), doneParts = 0, weight = 1;
        void Report(string stage, double fraction) => Dispatcher.BeginInvoke(() =>
        {
            RunStatus.Text = stage + "…";
            RunProgress.Value = (doneParts + Math.Clamp(fraction, 0, 1) * weight) / parts;
        });

        var run = new BenchmarkRun();
        var problems = new List<string>();
        try
        {
            await Task.Factory.StartNew(() =>
            {
                Benchmarks.Describe(run);
                if (cpu) { weight = 2; Benchmarks.RunCpu(run, Report, token); doneParts += 2; }
                if (memory) { weight = 1; Benchmarks.RunMemory(run, Report, token); doneParts += 1; }
                if (gpu != null)
                {
                    weight = 1;
                    try { GpuBenchmark.Run(run, gpu, Report, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { problems.Add("The GPU test could not run: " + ex.Message); }
                }
            }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            if (run.CpuSingle != null || run.Memory != null || run.Gpu != null)
            {
                var all = Benchmarks.LoadRuns();
                all.Add(run);
                Benchmarks.SaveRuns(all);
                await ReloadAsync(run);
                RunStatus.Text = "Finished." + (run.OnBattery ? "  The PC was on battery, which usually lowers scores." : "") +
                                 (problems.Count > 0 ? "  " + string.Join("  ", problems) : "");
            }
            else RunStatus.Text = string.Join("  ", problems);
        }
        catch (OperationCanceledException)
        {
            RunStatus.Text = "Cancelled; nothing was saved.";
        }
        catch (Exception ex)
        {
            RunStatus.Text = "The benchmark stopped: " + ex.Message;
        }
        finally
        {
            _running = false;
            RunButton.IsEnabled = true;
            CancelButton.Visibility = RunProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (RunsGrid.SelectedItem is not BenchmarkRun run) return;
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            $"Delete the benchmark run of {run.When:d MMMM yyyy, HH:mm}? This cannot be undone.",
            "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        var all = Benchmarks.LoadRuns();
        all.RemoveAll(r => r.WhenUtc == run.WhenUtc);
        Benchmarks.SaveRuns(all);
        await ReloadAsync();
    }
}
