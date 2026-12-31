using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SystemMania;

/// <summary>One benchmark run: the scores, and what the PC looked like at the time.</summary>
public class BenchmarkRun
{
    public DateTime WhenUtc { get; set; }
    public string AppVersion { get; set; } = "";
    public string Cpu { get; set; } = "";
    public int Threads { get; set; }
    public string GpuName { get; set; } = "";
    public string GpuDriver { get; set; } = "";
    public string OsBuild { get; set; } = "";
    public bool OnBattery { get; set; }
    /// <summary>The busiest other program when the run started, if any was busy.</summary>
    public string BusyProgram { get; set; } = "";
    /// <summary>The user's own label for the run, e.g. "before the BIOS update".</summary>
    public string Note { get; set; } = "";

    public double? CpuSingle { get; set; }
    public double? CpuMulti { get; set; }
    public double? Memory { get; set; }
    public double? Gpu { get; set; }

    /// <summary>The raw measurements behind the scores, e.g. "Memory copy (GB/s)".</summary>
    public Dictionary<string, double> Details { get; set; } = new();

    public DateTime When => WhenUtc.ToLocalTime();
    public string WhenText => When.ToString("yyyy-MM-dd HH:mm");
    public string Label => WhenText + (Note.Length > 0 ? $"   “{Note}”" : "");
    public override string ToString() => Label;
    public string CpuSingleText => Text(CpuSingle);
    public string CpuMultiText => Text(CpuMulti);
    public string MemoryText => Text(Memory);
    public string GpuText => Text(Gpu);
    /// <summary>Filled in by the screen: what changed on the PC since the run before.</summary>
    public string ChangesText { get; set; } = "";

    private static string Text(double? score) => score is double s ? s.ToString("N0") : "–";
}

/// <summary>
/// CPU and memory benchmarks. Each test does a fixed kind of work for a fixed time and counts how
/// much got done, so results from different days on the same PC can be compared directly.
/// A score of 1000 is a fixed reference level; higher is faster.
/// </summary>
public static class Benchmarks
{
    private static readonly TimeSpan TestTime = TimeSpan.FromSeconds(0.7);
    private const int Repeats = 3;

    /// <summary>
    /// Other programs can only slow a measurement down, never speed it up, so each one is taken
    /// several times and the best kept: that is the figure least disturbed by whatever else ran.
    /// </summary>
    private static double Best(Func<double> measure, bool lowerIsBetter = false)
    {
        var values = Enumerable.Range(0, Repeats).Select(_ => measure()).ToList();
        return lowerIsBetter ? values.Min() : values.Max();
    }

    // Reference rates that score 1000 (roughly a mid-range desktop processor of the early 2020s).
    private const double RefHashMBps = 1100, RefMandelMips = 330, RefSortMeps = 8.5;
    private const double RefCopyGBps = 9, RefFillGBps = 14, RefLatencyNs = 85;

    // ---------- CPU ----------

    public static void RunCpu(BenchmarkRun run, Action<string, double> progress, CancellationToken cancel)
    {
        var kernels = new (string Name, string Unit, Func<TimeSpan, double> Work, double Reference)[]
        {
            ("Hashing", "MB/s", Hash, RefHashMBps),
            ("Floating point", "M iterations/s", Mandelbrot, RefMandelMips),
            ("Sorting", "M items/s", Sort, RefSortMeps),
        };
        int threads = Environment.ProcessorCount;
        run.Threads = threads;

        double single = 1, multi = 1;
        for (int i = 0; i < kernels.Length; i++)
        {
            var k = kernels[i];
            cancel.ThrowIfCancellationRequested();
            progress($"CPU, one core: {k.Name.ToLowerInvariant()}", i / 6.0);
            double one = Best(() => k.Work(TestTime));
            run.Details[$"CPU one core – {k.Name} ({k.Unit})"] = one;
            single *= one / k.Reference;

            cancel.ThrowIfCancellationRequested();
            progress($"CPU, all {threads} threads: {k.Name.ToLowerInvariant()}", (i + 0.5) / 6.0 + 0.25);
            double total = Best(() => OnAllThreads(threads, () => k.Work(TestTime)));
            run.Details[$"CPU all threads – {k.Name} ({k.Unit})"] = total;
            multi *= total / k.Reference;
        }
        run.CpuSingle = 1000 * Math.Pow(single, 1.0 / kernels.Length);
        run.CpuMulti = 1000 * Math.Pow(multi, 1.0 / kernels.Length);
        if (MonitorHub.Latest is { CpuTempC: double hot }) run.Details[Detective.CpuTempAfter] = Math.Round(hot);
    }

    private static double OnAllThreads(int count, Func<double> work)
    {
        var results = new double[count];
        using var start = new ManualResetEventSlim();
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() =>
        {
            start.Wait();
            results[i] = work();
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        start.Set();
        threads.ForEach(t => t.Join());
        return results.Sum();
    }

    /// <summary>SHA-256 over a 64 KB block: megabytes hashed per second.</summary>
    private static double Hash(TimeSpan time)
    {
        var data = new byte[65536];
        new Random(1).NextBytes(data);
        Span<byte> digest = stackalloc byte[32];
        long blocks = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < time)
        {
            for (int i = 0; i < 16; i++) SHA256.HashData(data, digest);
            blocks += 16;
        }
        return blocks * data.Length / 1e6 / clock.Elapsed.TotalSeconds;
    }

    /// <summary>Mandelbrot set arithmetic in double precision: millions of iterations per second.</summary>
    private static double Mandelbrot(TimeSpan time)
    {
        long iterations = 0;
        double sink = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < time)
        {
            for (int py = 0; py < 64; py++)
            for (int px = 0; px < 64; px++)
            {
                double cr = -2.0 + px * (3.0 / 64), ci = -1.25 + py * (2.5 / 64), zr = 0, zi = 0;
                int n = 0;
                while (n < 256 && zr * zr + zi * zi <= 4)
                {
                    double t = zr * zr - zi * zi + cr;
                    zi = 2 * zr * zi + ci;
                    zr = t;
                    n++;
                }
                iterations += n;
                sink += zr;
            }
        }
        GC.KeepAlive(sink);
        return iterations / 1e6 / clock.Elapsed.TotalSeconds;
    }

    /// <summary>Sorting 200,000 random integers: millions of items sorted per second.</summary>
    private static double Sort(TimeSpan time)
    {
        var source = new int[200_000];
        var random = new Random(2);
        for (int i = 0; i < source.Length; i++) source[i] = random.Next();
        var work = new int[source.Length];
        long items = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < time)
        {
            source.CopyTo(work, 0);
            Array.Sort(work);
            items += work.Length;
        }
        return items / 1e6 / clock.Elapsed.TotalSeconds;
    }

    // ---------- Memory ----------

    public static void RunMemory(BenchmarkRun run, Action<string, double> progress, CancellationToken cancel)
    {
        const int size = 256 << 20;
        progress("Memory: preparing", 0);
        var a = GC.AllocateUninitializedArray<byte>(size);
        var b = GC.AllocateUninitializedArray<byte>(size);
        a.AsSpan().Fill(1);
        b.AsSpan().Fill(2); // touch every page before timing

        cancel.ThrowIfCancellationRequested();
        progress("Memory: copying", 0.15);
        var clock = new Stopwatch();
        double copy = Best(() =>
        {
            long bytes = 0;
            clock.Restart();
            while (clock.Elapsed < TestTime) { a.AsSpan().CopyTo(b); bytes += size; }
            return bytes / 1e9 / clock.Elapsed.TotalSeconds;
        });

        cancel.ThrowIfCancellationRequested();
        progress("Memory: writing", 0.4);
        byte value = 0;
        double fill = Best(() =>
        {
            long bytes = 0;
            clock.Restart();
            while (clock.Elapsed < TestTime) { b.AsSpan().Fill(value++); bytes += size; }
            return bytes / 1e9 / clock.Elapsed.TotalSeconds;
        });
        a = b = null!;

        // Following a chain of pointers scattered through 128 MB: each step is a cache miss, so
        // this measures how long memory takes to answer.
        cancel.ThrowIfCancellationRequested();
        progress("Memory: random access", 0.65);
        const int count = 1 << 25;
        var next = new int[count];
        for (int i = 0; i < count; i++) next[i] = i;
        var random = new Random(7);
        for (int i = count - 1; i > 0; i--) // Sattolo's shuffle: one single cycle through every slot
        {
            int j = random.Next(i);
            (next[i], next[j]) = (next[j], next[i]);
        }
        int at = 0;
        double latency = Best(() =>
        {
            long steps = 0;
            clock.Restart();
            while (clock.Elapsed < TestTime)
            {
                for (int i = 0; i < 1_000_000; i++) at = next[at];
                steps += 1_000_000;
            }
            return clock.Elapsed.TotalSeconds * 1e9 / steps;
        }, lowerIsBetter: true);
        GC.KeepAlive(at);
        next = null!;
        GC.Collect();

        run.Details["Memory copy (GB/s)"] = copy;
        run.Details["Memory write (GB/s)"] = fill;
        run.Details["Memory random access (ns)"] = latency;
        run.Memory = 1000 * Math.Pow(copy / RefCopyGBps * (fill / RefFillGBps) * (RefLatencyNs / latency), 1.0 / 3);
    }

    // ---------- The PC at the time ----------

    /// <summary>True when the PC is running from its battery.</summary>
    public static bool OnBattery => GetSystemPowerStatus(out var power) && power.ACLineStatus == 0;

    public static void Describe(BenchmarkRun run)
    {
        run.WhenUtc = DateTime.UtcNow;
        run.AppVersion = AppUpdater.VersionLabel;
        run.OsBuild = Environment.OSVersion.Version.Build.ToString();
        run.OnBattery = GetSystemPowerStatus(out var power) && power.ACLineStatus == 0;
        // What else the PC was doing, so a lower score can be explained later.
        var conditions = MonitorHub.Conditions(out string busiest);
        foreach (var (name, value) in conditions) run.Details[name] = value;
        run.BusyProgram = busiest;
        MonitorHub.Start(); // the throttling watch covers the run
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            using var results = searcher.Get();
            foreach (ManagementBaseObject mo in results) run.Cpu = (mo["Name"] as string)?.Trim() ?? "";
        }
        catch (Exception) { }
    }

    /// <summary>The installed driver version of the graphics adapter with this name.</summary>
    public static string GpuDriverVersion(string adapterName)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
            using var results = searcher.Get();
            foreach (ManagementBaseObject mo in results)
                if (string.Equals((mo["Name"] as string)?.Trim(), adapterName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return (mo["DriverVersion"] as string)?.Trim() ?? "";
        }
        catch (Exception) { }
        return "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    // ---------- Saved runs ----------

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData", "benchmarks.json");

    public static List<BenchmarkRun> LoadRuns()
    {
        try
        {
            if (File.Exists(StorePath))
                return (JsonSerializer.Deserialize<List<BenchmarkRun>>(File.ReadAllText(StorePath)) ?? new())
                    .OrderBy(r => r.WhenUtc).ToList();
        }
        catch (Exception) { }
        return new();
    }

    public static void SaveRuns(List<BenchmarkRun> runs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, JsonSerializer.Serialize(runs));
    }
}
