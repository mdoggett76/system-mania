using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

public class StressResult
{
    public DateTime WhenUtc { get; set; } = DateTime.UtcNow;
    public double Minutes { get; set; }
    public bool Cpu { get; set; }
    public bool Memory { get; set; }
    public bool Gpu { get; set; }
    public string GpuName { get; set; } = "";
    public bool Stopped { get; set; }
    public long CpuRounds { get; set; }
    public long CpuErrors { get; set; }
    public long MemoryGBChecked { get; set; }
    public long MemoryErrors { get; set; }
    public double? CpuPeakC { get; set; }
    public double? GpuPeakC { get; set; }
    public double? CpuSpeedStart { get; set; }
    public double? CpuSpeedEnd { get; set; }
    public double? GpuFpsFirst { get; set; }
    public double? GpuFpsLast { get; set; }
    public List<string> Throttling { get; set; } = new();
    public string Problem { get; set; } = "";

    public string WhenText => WhenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string PartsText => string.Join(" + ", new[] { Cpu ? "Processor" : "", Memory ? "Memory" : "", Gpu ? "Graphics" : "" }.Where(p => p.Length > 0));
    public string LengthText => Minutes >= 1 ? $"{Minutes:0.#} min" : $"{Minutes * 60:0} s";
    public string HeatText => string.Join("  ", new[] { CpuPeakC is double c ? $"CPU {c:0} °C" : "", GpuPeakC is double g ? $"GPU {g:0} °C" : "" }.Where(p => p.Length > 0));
    public bool Passed => CpuErrors == 0 && MemoryErrors == 0 && Problem.Length == 0;
    public string VerdictText => !Passed ? "FAILED" : Throttling.Count > 0 ? "Stable, but slowed by heat" : Stopped ? "Stable (stopped early)" : "Stable";

    /// <summary>The result in plain words, most important first (Finding weights: 3 bad, 2 warning, 1 note, 0 good).</summary>
    public List<Finding> Verdict()
    {
        var list = new List<Finding>();
        if (Problem.Length > 0) list.Add(new(3, "The test could not run properly", Problem));
        if (CpuErrors > 0)
            list.Add(new(3, $"The processor gave {CpuErrors:N0} wrong answers",
                "Every calculation in this test has one right answer. A wrong one means the processor or its memory is unstable under load: " +
                "too hot, overclocked or undervolted too far, a failing power supply, or faulty hardware. This is the kind of fault that causes blue screens."));
        if (MemoryErrors > 0)
            list.Add(new(3, $"Memory handed back {MemoryErrors:N0} values that were not what was written",
                "That points at a faulty memory module or memory settings (XMP/overclock) that are too ambitious. Windows Memory Diagnostic can confirm it."));
        if (list.Count == 0)
            list.Add(new(0, Stopped ? $"No errors in {LengthText} (stopped early)" : $"No errors in {LengthText} of full load",
                (Cpu ? $"{CpuRounds:N0} rounds of calculations all gave the right answer.  " : "") + (Memory ? $"{MemoryGBChecked:N0} GB of memory written and read back correctly.  " : "") +
                (Minutes < 10 ? "A short run catches gross faults; marginal ones can take 30 minutes or more to show." : "")));
        foreach (string spell in Throttling.Distinct().Take(4)) list.Add(new(2, spell, ""));
        if (CpuSpeedStart is double start && CpuSpeedEnd is double end && end < start * 0.88)
            list.Add(new(2, $"The processor ended the test {1 - end / start:0%} slower than it began",
                "It ran at full speed until it warmed up, then held back to stay within its heat or power limit. Normal in a thin laptop, but it is speed you are not getting in long jobs."));
        if (GpuFpsFirst is double first && GpuFpsLast is double last && last < first * 0.9)
            list.Add(new(2, $"The graphics processor ended {1 - last / first:0%} slower than it began ({first:0} → {last:0} frames a second)",
                "Heat or the laptop's power limit held it back once it warmed up."));
        if (CpuPeakC >= 95) list.Add(new(Throttling.Count > 0 ? 2 : 1, $"The processor reached {CpuPeakC:0} °C", "That is at its limit. Cleaning the fans and vents, a cooling stand, or fresh thermal paste on an older laptop bring it down."));
        else if (CpuPeakC is double peak) list.Add(new(0, $"The processor peaked at {peak:0} °C", ""));
        if (GpuPeakC >= 85) list.Add(new(1, $"The graphics processor reached {GpuPeakC:0} °C", "Close to where it starts slowing itself down."));
        else if (GpuPeakC is double gpuPeak) list.Add(new(0, $"The graphics processor peaked at {gpuPeak:0} °C", ""));
        return list;
    }
}

/// <summary>Loads the processor, memory and graphics fully for a set time, checking every answer and watching the heat.</summary>
public static class StressTest
{
    private static string FilePath => Path.Combine(AppSettings.Folder, "stress-tests.json");

    public static List<StressResult> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<StressResult>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    private static void Save(StressResult result)
    {
        try
        {
            var all = Load();
            all.Add(result);
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    /// <summary>One round of processor work with a single right answer: hashing a block over and over, and floating-point sums.</summary>
    private static (ulong Hash, double Sum) Round(byte[] block)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(block, digest);
        for (int i = 0; i < 40; i++)
        {
            digest.CopyTo(block.AsSpan(i * 32 % (block.Length - 32)));
            SHA256.HashData(block, digest);
        }
        double sum = 0;
        for (int i = 1; i <= 200_000; i++) sum += Math.Sqrt(i) * Math.Sin(i * 0.001) / (1 + (i & 7));
        return (BitConverter.ToUInt64(digest), sum);
    }

    private static byte[] FreshBlock()
    {
        var block = new byte[64 * 1024];
        for (int i = 0; i < block.Length; i++) block[i] = (byte)(i * 31 + 7);
        return block;
    }

    public static StressResult Run(bool cpu, bool memory, GpuAdapter? gpu, TimeSpan length,
        Action<double, StressResult> progress, CancellationToken cancel)
    {
        var result = new StressResult { Cpu = cpu, Memory = memory, Gpu = gpu != null, GpuName = gpu?.Name ?? "" };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var threads = new List<Thread>();
        long rounds = 0, cpuErrors = 0, memoryErrors = 0, memoryBytes = 0;
        var speeds = new List<double>();
        var fps = new List<double>();
        var spells = new List<string>();
        object gate = new();

        void Sampled(MonitorSample sample)
        {
            lock (gate)
            {
                if (sample.CpuTempC is double c) result.CpuPeakC = Math.Max(result.CpuPeakC ?? 0, c);
                foreach (var g in sample.Gpus)
                    if (g.TempC is double t && (gpu == null || g.Name == gpu.Name || sample.Gpus.Count == 1)) result.GpuPeakC = Math.Max(result.GpuPeakC ?? 0, t);
                if (cpu) speeds.Add(sample.CpuSpeedPercent);
                foreach (var status in MonitorHub.Watch.Status.Where(s => s.Level >= 2))
                    if (!spells.Contains($"{status.Part}: {status.Text}")) spells.Add($"{status.Part}: {status.Text}");
            }
        }

        MonitorHub.Sampled += Sampled;
        MonitorHub.Request("stress", true);
        using var hold = HogWatch.Hold();
        try
        {
            if (cpu)
            {
                var expected = Round(FreshBlock());
                // Leave one thread's worth when the graphics test also runs, so it is not starved of the processor it needs to feed the GPU.
                int count = Math.Max(1, Environment.ProcessorCount - (gpu != null ? 1 : 0));
                for (int t = 0; t < count; t++)
                {
                    var thread = new Thread(() =>
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            var got = Round(FreshBlock());
                            Interlocked.Increment(ref rounds);
                            if (got.Hash != expected.Hash || BitConverter.DoubleToInt64Bits(got.Sum) != BitConverter.DoubleToInt64Bits(expected.Sum))
                                Interlocked.Increment(ref cpuErrors);
                        }
                    }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "System Mania stress" };
                    threads.Add(thread);
                }
            }
            if (memory)
            {
                var thread = new Thread(() =>
                {
                    try
                    {
                        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                        GlobalMemoryStatusEx(ref status);
                        // Half of what is free, at most 8 GB, in blocks: enough to exercise the modules without pushing Windows into its page file.
                        long budget = (long)Math.Min(status.ullAvailPhys / 2, 8UL << 30);
                        int blockLength = 32 << 20; // 32 M ulongs = 256 MB
                        var blocks = new List<ulong[]>();
                        for (long used = 0; used + blockLength * 8L <= budget; used += blockLength * 8L) blocks.Add(new ulong[blockLength]);
                        ulong pattern = 0x5555_AAAA_3333_CCCCUL;
                        while (!stop.IsCancellationRequested)
                        {
                            foreach (var block in blocks)
                            {
                                if (stop.IsCancellationRequested) break;
                                for (int i = 0; i < block.Length; i++) block[i] = pattern ^ (ulong)i * 0x9E3779B97F4A7C15UL;
                                long bad = 0;
                                for (int i = 0; i < block.Length; i++) if (block[i] != (pattern ^ (ulong)i * 0x9E3779B97F4A7C15UL)) bad++;
                                if (bad > 0) Interlocked.Add(ref memoryErrors, bad);
                                Interlocked.Add(ref memoryBytes, block.Length * 8L);
                            }
                            pattern = ~pattern * 0x2545F4914F6CDD1DUL + 1;
                        }
                    }
                    catch (OutOfMemoryException)
                    {
                        lock (gate) result.Problem = "There was not enough free memory to test. Close some programs and try again.";
                    }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "System Mania memory stress" };
                threads.Add(thread);
            }
            if (gpu != null)
            {
                var thread = new Thread(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        try
                        {
                            var run = new BenchmarkRun();
                            GpuBenchmark.Run(run, gpu, (_, _) => { }, stop.Token);
                            if (run.Details.FirstOrDefault(d => d.Key.StartsWith("GPU frames per second")).Value is double rate && rate > 0)
                                lock (gate) fps.Add(rate);
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex)
                        {
                            lock (gate) result.Problem = "The graphics test failed: " + ex.Message;
                            return;
                        }
                    }
                }) { IsBackground = true, Name = "System Mania graphics stress" };
                threads.Add(thread);
            }

            foreach (var thread in threads) thread.Start();
            while (watch.Elapsed < length && !cancel.IsCancellationRequested)
            {
                Thread.Sleep(500);
                lock (gate) Fill();
                progress(Math.Min(1, watch.Elapsed / length), result);
                if (result.CpuErrors + result.MemoryErrors > 1000) break; // plainly broken: no need to cook it further
            }
            result.Stopped = cancel.IsCancellationRequested;
        }
        finally
        {
            stop.Cancel();
            foreach (var thread in threads) thread.Join(15000);
            MonitorHub.Sampled -= Sampled;
            MonitorHub.Request("stress", false);
        }
        lock (gate) Fill();
        result.Minutes = watch.Elapsed.TotalMinutes;
        result.Throttling = spells.ToList();
        Save(result);
        return result;

        void Fill()
        {
            result.CpuRounds = Interlocked.Read(ref rounds);
            result.CpuErrors = Interlocked.Read(ref cpuErrors);
            result.MemoryErrors = Interlocked.Read(ref memoryErrors);
            result.MemoryGBChecked = Interlocked.Read(ref memoryBytes) >> 30;
            result.Minutes = watch.Elapsed.TotalMinutes;
            if (speeds.Count >= 6)
            {
                int edge = Math.Max(3, speeds.Count / 10);
                result.CpuSpeedStart = speeds.Skip(2).Take(edge).Average();
                result.CpuSpeedEnd = speeds.TakeLast(edge).Average();
            }
            if (fps.Count >= 2) { result.GpuFpsFirst = fps[0]; result.GpuFpsLast = fps[^1]; }
        }
    }
}

/// <summary>Benchmark Mania's stress test tab.</summary>
public class StressTestView : ManiaPage
{
    private readonly CheckBox _cpu = new() { Content = "Processor", IsChecked = true, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _memory = new() { Content = "Memory", IsChecked = true, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _gpu = new() { Content = "Graphics", IsChecked = true, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _adapter = new() { MinWidth = 220, Margin = new Thickness(0, 0, 16, 0) };
    private readonly ComboBox _length = new() { Width = 120, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Button _start, _stop;
    private readonly ProgressBar _bar = new() { Height = 8, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
    private readonly TextBlock _live = Ui.Muted("");
    private readonly StackPanel _verdict = new();
    private readonly LineChart _chart;
    private readonly ChartSeries _cpuTemp = new() { Name = "Processor °C", Color = LineChart.Blue }, _gpuTemp = new() { Name = "Graphics °C", Color = LineChart.Orange },
        _speed = new() { Name = "Processor speed %", Color = LineChart.Green };
    private readonly DataGrid _past;
    private CancellationTokenSource? _cancel;

    public StressTestView()
    {
        _start = Ui.Button("Start stress test", () => _ = RunAsync(), primary: true);
        _stop = Ui.Button("Stop", () => _cancel?.Cancel());
        _stop.IsVisible = false;
        foreach (var (text, minutes) in new[] { ("1 minute", 1.0), ("5 minutes", 5), ("15 minutes", 15), ("30 minutes", 30), ("1 hour", 60) })
            _length.Items.Add(new ComboBoxItem { Content = text, Tag = minutes });
        _length.SelectedIndex = 1;

        var controls = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (Control item in new Control[] { _cpu, _memory, _gpu, _adapter, Ui.Muted("for  "), _length, _start, _stop }) controls.Children.Add(item);
        ((TextBlock)controls.Children[4]).VerticalAlignment = VerticalAlignment.Center;

        var top = new StackPanel();
        top.Children.Add(Ui.Heading("Stress and stability test"));
        top.Children.Add(Ui.Muted("Runs the processor, memory and graphics flat out, checks every answer and watches the heat. It shows whether the PC is stable " +
                                  "under load and whether it slows itself down once hot. The fans will get loud; plug a laptop in first. Stop it at any time."));
        top.Children.Add(controls);
        top.Children.Add(_bar);
        _live.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(_live);

        _chart = Ui.Chart(170, _cpuTemp, _gpuTemp, _speed);
        _chart.ZeroBased = false;
        var chartCard = new StackPanel();
        chartCard.Children.Add(Ui.Heading("During the test"));
        chartCard.Children.Add(_chart);
        chartCard.Children.Add(Ui.Muted("Blue: processor temperature (°C).  Orange: graphics temperature (°C).  Green: processor speed (% of its rated speed).", 12));

        _verdict.Children.Add(Ui.Heading("Result"));
        _verdict.Children.Add(Ui.Muted("No test run yet in this session."));

        _past = Ui.Grid(("When", "WhenText", 150), ("Tested", "PartsText", 220), ("For", "LengthText", 80), ("Result", "VerdictText", 220), ("Hottest", "HeatText", 0));
        _past.MaxHeight = 220;
        _past.SelectionChanged += (_, _) => { if (_past.SelectedItem is StressResult chosen) ShowVerdict(chosen); };
        var pastCard = new StackPanel();
        pastCard.Children.Add(Ui.Heading("Earlier tests"));
        pastCard.Children.Add(_past);

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(Ui.Card(top));
        panel.Children.Add(Ui.Card(_verdict));
        panel.Children.Add(Ui.Card(chartCard));
        panel.Children.Add(Ui.Card(pastCard));
        Content = Ui.Scroll(panel);
        Ui.OnFirstShow(this, () =>
        {
            try
            {
                foreach (var adapter in GpuBenchmark.Adapters()) _adapter.Items.Add(adapter);
            }
            catch (Exception) { }
            _adapter.DisplayMemberBinding = new Avalonia.Data.Binding("Name");
            if (_adapter.Items.Count > 0) _adapter.SelectedIndex = 0; else _gpu.IsChecked = _gpu.IsEnabled = false;
            _past.ItemsSource = StressTest.Load().AsEnumerable().Reverse().ToList();
        });
    }

    private void ShowVerdict(StressResult result)
    {
        _verdict.Children.Clear();
        _verdict.Children.Add(Ui.Heading($"Result  ·  {result.WhenText}  ·  {result.PartsText}  ·  {result.LengthText}"));
        var headline = Ui.Text(result.VerdictText, 20, true, !result.Passed ? "Bad" : result.Throttling.Count > 0 ? "Warn" : "Good");
        headline.Margin = new Thickness(0, 0, 0, 8);
        _verdict.Children.Add(headline);
        foreach (var finding in result.Verdict())
            _verdict.Children.Add(Ui.Status(finding.Weight, finding.Title, finding.Detail));
    }

    private async Task RunAsync()
    {
        bool cpu = _cpu.IsChecked == true, memory = _memory.IsChecked == true;
        var gpu = _gpu.IsChecked == true ? _adapter.SelectedItem as GpuAdapter : null;
        if (!cpu && !memory && gpu == null) return;
        if (Benchmarks.OnBattery && await MessageBox.ShowAsync(Ui.WindowOf(this),
                "The PC is on battery. A stress test drains it quickly and runs slower than on mains.\n\nRun it anyway?", "System Mania",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        double minutes = (double)((ComboBoxItem)_length.SelectedItem!).Tag!;
        _cancel = new CancellationTokenSource();
        _start.IsVisible = false;
        _stop.IsVisible = _bar.IsVisible = true;
        _cpu.IsEnabled = _memory.IsEnabled = _gpu.IsEnabled = _adapter.IsEnabled = _length.IsEnabled = false;
        foreach (var series in new[] { _cpuTemp, _gpuTemp, _speed }) series.Values.Clear();

        void Sampled(MonitorSample sample) => Dispatcher.UIThread.Post(() =>
        {
            if (sample.CpuTempC is double c) _cpuTemp.Values.Add(c);
            if ((gpu != null ? sample.Gpus.FirstOrDefault(g => g.Name == gpu.Name) : sample.Gpus.FirstOrDefault())?.TempC is double t) _gpuTemp.Values.Add(t);
            _speed.Values.Add(sample.CpuSpeedPercent);
            _chart.Refresh();
        });
        MonitorHub.Sampled += Sampled;
        var progress = new Progress<(double Done, string Text)>(p => { _bar.Value = p.Done; _live.Text = p.Text; });
        try
        {
            var result = await Task.Run(() => StressTest.Run(cpu, memory, gpu, TimeSpan.FromMinutes(minutes), (done, r) =>
                ((IProgress<(double, string)>)progress).Report((done,
                    $"{TimeSpan.FromMinutes(r.Minutes):m\\:ss} of {TimeSpan.FromMinutes(minutes):m\\:ss}" +
                    (cpu ? $"   ·   {r.CpuRounds:N0} processor rounds, {r.CpuErrors:N0} errors" : "") +
                    (memory ? $"   ·   {r.MemoryGBChecked:N0} GB of memory checked, {r.MemoryErrors:N0} errors" : "") +
                    (r.CpuPeakC is double c ? $"   ·   CPU peak {c:0} °C" : "") + (r.GpuPeakC is double g ? $"   ·   GPU peak {g:0} °C" : ""))), _cancel.Token));
            ShowVerdict(result);
            _live.Text = "Finished.";
            _past.ItemsSource = StressTest.Load().AsEnumerable().Reverse().ToList();
        }
        catch (Exception ex)
        {
            _live.Text = "The test stopped: " + ex.Message;
        }
        finally
        {
            MonitorHub.Sampled -= Sampled;
            _start.IsVisible = true;
            _stop.IsVisible = _bar.IsVisible = false;
            _cpu.IsEnabled = _memory.IsEnabled = _adapter.IsEnabled = _length.IsEnabled = true;
            _gpu.IsEnabled = _adapter.Items.Count > 0;
        }
    }
}
