using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>
/// Monitor Mania: what the PC is doing right now – processor, graphics, memory, disks and
/// network – how hot it is, what is using it, and whether anything is being held back.
/// </summary>
public partial class MonitorManiaView : ManiaPage
{
    private sealed class Tile
    {
        public TextBlock Value = new() { FontSize = 26, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
        public TextBlock Sub = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        public LineChart Chart = new() { Height = 62, Capacity = MonitorHub.HistoryLength, Fill = true, Margin = new Thickness(-8, 6, 0, 0) };
        public ChartSeries First = new(), Second = new() { Color = LineChart.Orange };
    }

    private Tile? _cpu, _memory, _disk, _network;
    private readonly List<Tile> _gpus = new();
    private readonly ChartSeries _cpuTemp = new() { Name = "Processor", Color = LineChart.Blue };
    private readonly ChartSeries _gpuTemp = new() { Name = "Graphics", Color = LineChart.Orange };
    private bool _built, _windowsNoteDone;
    private int _count;

    public MonitorManiaView()
    {
        InitializeComponent();
        MonitorHub.Sampled += sample => Dispatcher.UIThread.Post(() => Show(sample));
        MonitorHub.Watch.Changed += () => Dispatcher.UIThread.Post(ShowEvents);
        ShowingChanged += showing =>
        {
            MonitorHub.Request("monitor", showing);
            if (!showing) return;
            ShowEvents();
            if (MonitorHub.Latest is { } latest) Show(latest);
            if (!_windowsNoteDone)
            {
                _windowsNoteDone = true;
                _ = ShowWindowsReportsAsync();
            }
        };
    }

    private Tile AddTile(string title, string unit, double? fixedMax, double smallestTop = 1e-9)
    {
        var tile = new Tile();
        tile.Chart.Unit = unit;
        tile.Chart.FixedMax = fixedMax;
        tile.Chart.SmallestTop = smallestTop;
        tile.Chart.Series.Add(tile.First);
        tile.Sub.UseResource(ForegroundProperty, "Muted");
        var heading = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        heading.UseResource(ForegroundProperty, "Muted");
        var panel = new StackPanel();
        panel.Children.Add(heading);
        panel.Children.Add(tile.Value);
        panel.Children.Add(tile.Sub);
        panel.Children.Add(tile.Chart);
        Tiles.Children.Add(new Border
        {
            Classes = { "card" }, Padding = new Thickness(14, 10, 10, 8), Margin = new Thickness(0, 0, 10, 0), Child = panel,
        });
        return tile;
    }

    private void Build(MonitorSample sample)
    {
        _built = true;
        _cpu = AddTile("Processor", "%", 100);
        foreach (var gpu in sample.Gpus.Take(2))
            _gpus.Add(AddTile(sample.Gpus.Count > 1 ? ShortGpu(gpu.Name) : "Graphics", "%", 100));
        _memory = AddTile("Memory", "%", 100);
        _disk = AddTile("Disks", "", null, 2);
        _disk.Chart.Series.Add(_disk.Second);
        _network = AddTile("Network", "", null, 0.5);
        _network.Chart.Series.Add(_network.Second);

        TempChart.Capacity = MonitorHub.HistoryLength;
        TempChart.Series.Add(_cpuTemp);
        TempChart.Series.Add(_gpuTemp);
    }

    private static string ShortGpu(string name) =>
        name.Replace("NVIDIA GeForce ", "").Replace("Intel(R) ", "").Replace("AMD Radeon(TM) ", "Radeon ").Replace(" Laptop GPU", "").Replace(" Graphics", "");

    private static void Push(ChartSeries series, double value)
    {
        series.Values.Add(value);
        if (series.Values.Count > MonitorHub.HistoryLength) series.Values.RemoveAt(0);
    }

    private static string Rate(double bytesPerSecond) =>
        bytesPerSecond >= 1e6 ? $"{bytesPerSecond / 1e6:0.0} MB/s" : $"{bytesPerSecond / 1e3:0} KB/s";

    private void Show(MonitorSample s)
    {
        if (!IsShowing) return;
        if (!_built) Build(s);
        _count++;

        // ----- Tiles -----
        _cpu!.Value.Text = $"{s.CpuPercent:0} %";
        _cpu.Sub.Text = string.Join("  ·  ", new[]
        {
            s.CpuMHz > 0 ? $"{s.CpuMHz / 1000:0.00} GHz" : "",
            s.CpuTempC is double t ? $"{t:0} °C" : "",
            s.CpuWatts is double w ? $"{w:0} W" : "",
        }.Where(x => x.Length > 0));
        Push(_cpu.First, s.CpuPercent);
        _cpu.Chart.Refresh();

        for (int i = 0; i < _gpus.Count && i < s.Gpus.Count; i++)
        {
            var gpu = s.Gpus[i];
            _gpus[i].Value.Text = $"{gpu.Percent:0} %";
            _gpus[i].Sub.Text = string.Join("  ·  ", new[]
            {
                gpu.MemoryTotal > 0 ? $"{gpu.MemoryUsed / 1e9:0.0} of {gpu.MemoryTotal / 1e9:0.#} GB" : "",
                gpu.TempC is double gt ? $"{gt:0} °C" : "",
                gpu.Watts is double gw ? $"{gw:0} W" : "",
            }.Where(x => x.Length > 0));
            Push(_gpus[i].First, gpu.Percent);
            _gpus[i].Chart.Refresh();
        }

        _memory!.Value.Text = $"{s.MemoryPercent:0} %";
        _memory.Sub.Text = $"{s.MemoryUsed / (double)(1L << 30):0.0} of {s.MemoryTotal / (double)(1L << 30):0.0} GB in use";
        Push(_memory.First, s.MemoryPercent);
        _memory.Chart.Refresh();

        _disk!.Value.Text = Rate(s.DiskReadBps + s.DiskWriteBps);
        _disk.Sub.Text = $"read {Rate(s.DiskReadBps)}  ·  write {Rate(s.DiskWriteBps)}";
        Push(_disk.First, s.DiskReadBps / 1e6);
        Push(_disk.Second, s.DiskWriteBps / 1e6);
        _disk.Chart.Refresh();

        _network!.Value.Text = Rate(s.NetDownBps + s.NetUpBps);
        _network.Sub.Text = $"down {Rate(s.NetDownBps)}  ·  up {Rate(s.NetUpBps)}";
        Push(_network.First, s.NetDownBps / 1e6);
        Push(_network.Second, s.NetUpBps / 1e6);
        _network.Chart.Refresh();

        // ----- Heat and power -----
        var main = s.Gpus.FirstOrDefault();
        Facts.Children.Clear();
        void Fact(string label, string value)
        {
            var line = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
            var name = new Run(label + "   ");
            name.UseResource(TextElement.ForegroundProperty, "Muted");
            line.Inlines!.Add(name);
            line.Inlines!.Add(new Run(value) { FontWeight = FontWeight.SemiBold });
            Facts.Children.Add(line);
        }
        Fact("Processor", (s.CpuTempC is double ct ? $"{ct:0} °C" : "no temperature") + (s.CpuWatts is double cw ? $"   {cw:0} W" : ""));
        foreach (var gpu in s.Gpus.Where(g => g.TempC != null || g.Watts != null))
            Fact(s.Gpus.Count > 1 ? ShortGpu(gpu.Name) : "Graphics",
                (gpu.TempC is double gt ? $"{gt:0} °C" : "") + (gpu.Watts is double gw ? $"   {gw:0} W" : "") +
                (gpu.FanRpm is double rpm ? $"   fan {rpm:0} rpm" : ""));
        if (main?.ClockMHz is double clock) Fact("Graphics clock", $"{clock:0} MHz");
        if (s.BatteryPercent is int battery)
            Fact("Battery", $"{battery} %   " + (s.OnBattery
                ? s.BatteryWatts is > 0.5 ? $"draining at {s.BatteryWatts:0} W" : "in use"
                : s.BatteryWatts is < -0.5 ? $"charging at {-s.BatteryWatts:0} W" : "on mains"));

        if (s.CpuTempC is double cpuTemp) Push(_cpuTemp, cpuTemp);
        if (main?.TempC is double gpuTemp) Push(_gpuTemp, gpuTemp);
        TempChart.Refresh();
        if (TempLegend.Inlines!.Count == 0)
        {
            foreach (var series in new[] { _cpuTemp, _gpuTemp })
            {
                TempLegend.Inlines!.Add(new Run("●  ") { Foreground = new SolidColorBrush(series.Color) });
                TempLegend.Inlines!.Add(new Run(series.Name + "      "));
            }
        }
        HeatNote.Text =
            (s.CpuTempC != null ? $"The processor figure is the hottest sensor the PC reports to Windows ({s.CpuTempSource.TrimStart('\\')}). " : "This PC reports no processor temperature to Windows. ") +
            (s.Gpus.Any(g => g.FanRpm != null) ? "" : "Fan speeds are not shown: this PC does not report them to Windows.");

        // ----- Throttling -----
        StatusPanel.Children.Clear();
        foreach (var status in MonitorHub.Watch.Status)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
            var mark = new Run(status.Level == 2 ? "▲  " : status.Level == 1 ? "●  " : "✓  ");
            mark.UseResource(TextElement.ForegroundProperty, status.Level == 2 ? "Warn" : status.Level == 1 ? "Accent" : "Good");
            line.Inlines!.Add(mark);
            line.Inlines!.Add(new Run((status.Part == "Processor" ? "Processor" : ShortGpu(status.Part)) + ":  ") { FontWeight = FontWeight.SemiBold });
            line.Inlines!.Add(new Run(status.Text));
            StatusPanel.Children.Add(line);
        }

        // ----- Programs (every other second, so the list can be read) -----
        if (_count % 2 == 1) ShowProcesses(s);
    }

    private void Sort_Click(object? sender, RoutedEventArgs e)
    {
        if (MonitorHub.Latest is { } latest) ShowProcesses(latest);
    }

    private void ShowProcesses(MonitorSample s)
    {
        if (s.Processes.Count == 0) return;
        // Programs that run as many processes (browsers, Windows' service hosts) are shown as one.
        var grouped = s.Processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessUse(0, g.Count() > 1 ? $"{g.Key}  ({g.Count()})" : g.Key,
                g.Sum(p => p.CpuPercent), g.Sum(p => p.MemoryBytes), Math.Min(100, g.Sum(p => p.GpuPercent)), g.Sum(p => p.DiskBytesPerSec)));
        Func<ProcessUse, double> key = ByMemory.IsChecked == true ? p => p.MemoryBytes
            : ByGpu.IsChecked == true ? p => p.GpuPercent
            : ByDisk.IsChecked == true ? p => p.DiskBytesPerSec
            : p => p.CpuPercent;
        ProcessGrid.ItemsSource = grouped.OrderByDescending(key).ThenByDescending(p => p.MemoryBytes).Take(25).ToList();
        ProcessNote.Text = $"{s.Processes.Count} processes running. CPU is a share of all {Environment.ProcessorCount} processor threads; " +
                           "memory is what each program has to itself.";
    }

    private void ShowEvents()
    {
        var events = ThrottleWatch.Load().OrderByDescending(e => e.StartUtc).ToList();
        EventsGrid.ItemsSource = events;
        EventsGrid.IsVisible = events.Count > 0;
        EventsNote.Text = events.Count == 0
            ? "No slow-downs recorded yet. System Mania notes each one it sees while open, with its cause and peak temperature."
            : $"Slow-downs System Mania has seen while open ({events.Count}):";
    }

    private async Task ShowWindowsReportsAsync()
    {
        const int days = 30;
        var reports = await Task.Run(() => ThrottleWatch.WindowsReports(days));
        if (reports.Count == 0)
        {
            WindowsNote.Text = $"Windows' own log has no reports in the last {days} days of the PC's firmware limiting processor speed.";
            return;
        }
        // A limit that is in force right now, with the PC cool, is how the PC is set up.
        for (int i = 0; i < 20 && MonitorHub.Latest == null; i++) await Task.Delay(500);
        bool standing = MonitorHub.Latest is { CpuLimitPercent: < 99 } now && !(now.CpuTempC >= ThrottleWatch.HotCpu);
        WindowsNote.Text =
            $"Windows' own log: {reports.Count} reports in the last {days} days of the PC's firmware limiting processor speed " +
            $"(latest {reports[0].When:d MMM HH:mm}). " +
            (standing
                ? "They match the standing ceiling above, so they are not a sign of overheating."
                : "If they come and go, the PC was protecting itself from heat or from a weak power supply.");
    }
}
