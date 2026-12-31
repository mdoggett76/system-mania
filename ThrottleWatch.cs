using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text.Json;

namespace SystemMania;

/// <summary>One spell of the processor or graphics processor being held back.</summary>
public class ThrottleEvent
{
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    /// <summary>"Processor" or the graphics processor's name.</summary>
    public string Part { get; set; } = "";
    public string Cause { get; set; } = "";
    public string Detail { get; set; } = "";
    public double? PeakTempC { get; set; }

    public string WhenText => StartUtc.ToLocalTime().ToString("d MMM HH:mm:ss");
    public string LastedText
    {
        get
        {
            var lasted = EndUtc - StartUtc;
            return lasted.TotalMinutes >= 1 ? $"{lasted.TotalMinutes:0.#} min" : $"{Math.Max(1, lasted.TotalSeconds):0} s";
        }
    }
    public string TempText => PeakTempC is double t ? $"{t:0} °C" : "";
}

/// <summary>How a part is doing right now, for the status lines.</summary>
/// <param name="Level">0 = running freely, 1 = worth knowing, 2 = being slowed down.</param>
public record ThrottleStatus(string Part, int Level, string Text);

/// <summary>
/// Watches the live readings for signs that the processor or graphics processor is being slowed
/// down, says why as far as Windows and the driver reveal, and keeps a record of each spell.
/// </summary>
public class ThrottleWatch
{
    /// <summary>The processor is treated as hot from here; most slow themselves at about 100 °C.</summary>
    public const double HotCpu = 95;

    private sealed class Spell
    {
        public ThrottleEvent Event = new();
        public int Seen, Clear;
        public bool Recorded;
    }

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData", "throttle-events.json");
    private static readonly object FileLock = new();

    private readonly Dictionary<string, Spell> _spells = new();
    private double _usualLimit;      // the firmware's normal ceiling on this PC
    private double _bestLoadedSpeed; // the best speed seen while the processor was busy

    public List<ThrottleStatus> Status { get; private set; } = new();
    /// <summary>Raised (on the sampling thread) when a spell is first recorded or ends.</summary>
    public event Action? Changed;

    public static List<ThrottleEvent> Load()
    {
        lock (FileLock)
        {
            try
            {
                if (File.Exists(StorePath))
                    return JsonSerializer.Deserialize<List<ThrottleEvent>>(File.ReadAllText(StorePath)) ?? new();
            }
            catch (Exception) { }
            return new();
        }
    }

    private static void Save(ThrottleEvent item)
    {
        lock (FileLock)
        {
            try
            {
                var all = Load();
                all.RemoveAll(e => e.StartUtc == item.StartUtc && e.Part == item.Part && e.Cause == item.Cause);
                all.Add(item);
                if (all.Count > 300) all.RemoveRange(0, all.Count - 300);
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
                File.WriteAllText(StorePath, JsonSerializer.Serialize(all));
            }
            catch (Exception) { }
        }
    }

    public void Feed(MonitorSample s)
    {
        var status = new List<ThrottleStatus>();
        var active = new Dictionary<string, (string Part, string Cause, string Detail, double? Temp)>();

        // ----- Processor -----
        _usualLimit = Math.Max(_usualLimit, s.CpuLimitPercent);
        bool busy = s.CpuPercent >= 70;
        if (busy) _bestLoadedSpeed = Math.Max(_bestLoadedSpeed, s.CpuSpeedPercent);
        bool hot = s.CpuTempC >= HotCpu;
        string temp = s.CpuTempC is double c ? $"{c:0} °C" : "temperature not reported";

        bool windowsCooling = s.PassiveLimitPercent is double passive && passive < 100;
        bool limitDropped = s.CpuLimitPercent < _usualLimit - 4;
        bool slowUnderLoad = busy && _bestLoadedSpeed > 0 && s.CpuSpeedPercent < _bestLoadedSpeed * 0.8;

        if (windowsCooling)
            active["cpu-heat"] = ("Processor", "Slowed by Windows to cool the PC",
                $"Windows limited the processor to {s.PassiveLimitPercent:0}% of its speed; {temp}.", s.CpuTempC);
        else if (limitDropped)
            active[hot ? "cpu-heat" : "cpu-limit"] = ("Processor",
                hot ? "Slowed by the PC's firmware, most likely because of heat" : "Slowed by the PC's firmware",
                $"The firmware lowered the processor's ceiling from {_usualLimit:0}% to {s.CpuLimitPercent:0}%; {temp}.", s.CpuTempC);
        else if (slowUnderLoad)
            active[hot ? "cpu-heat" : "cpu-slow"] = ("Processor",
                hot ? "Running slower under load, most likely because of heat" : "Running slower under load (a power limit is the usual cause)",
                $"While busy it ran at {s.CpuMHz / 1000:0.00} GHz, {100 - 100 * s.CpuSpeedPercent / _bestLoadedSpeed:0}% below its best under load; {temp}.",
                s.CpuTempC);

        if (active.Keys.FirstOrDefault(k => k.StartsWith("cpu")) is string cpuKey)
            status.Add(new ThrottleStatus("Processor", 2, active[cpuKey].Cause + ".  " + active[cpuKey].Detail));
        else if (hot)
            status.Add(new ThrottleStatus("Processor", 1, $"Hot ({temp}) but not being slowed down. Processors slow themselves at about 100 °C."));
        else if (_usualLimit is > 0 and < 99)
            status.Add(new ThrottleStatus("Processor", 0,
                $"Running freely ({temp}). The firmware keeps a standing ceiling of {_usualLimit:0}% on its speed: how this PC is set up, not a fault."));
        else
            status.Add(new ThrottleStatus("Processor", 0, $"Running freely ({temp})."));

        // ----- Graphics -----
        foreach (var gpu in s.Gpus)
        {
            string gpuTemp = gpu.TempC is double g ? $"{g:0} °C" : "temperature not reported";
            bool heat = (gpu.Limits & Nvml.Heat) != 0 ||
                        (gpu.TempC is double now && gpu.SlowdownTempC is double limit && now >= limit - 1);
            bool brake = (gpu.Limits & Nvml.PowerBrake) != 0;
            if (heat || brake)
            {
                string cause = heat ? "Slowed down because it is too hot" : "Slowed down by the power supply";
                string detail = $"{gpuTemp}" + (gpu.SlowdownTempC is double slow ? $" (it slows itself at {slow:0} °C)" : "") +
                                (gpu.Watts is double w ? $", drawing {w:0} W" : "") + ".";
                active["gpu-" + gpu.Name] = (gpu.Name, cause, detail, gpu.TempC);
                status.Add(new ThrottleStatus(gpu.Name, 2, cause + ".  " + detail));
            }
            else if ((gpu.Limits & Nvml.PowerCap) != 0)
                status.Add(new ThrottleStatus(gpu.Name, 1,
                    $"At its power limit{(gpu.Watts is double w ? $" ({w:0} W)" : "")}, {gpuTemp}. That is normal at full load: the laptop decides how much power the graphics processor may draw."));
            else if (gpu.TempC != null || gpu.ReportsLimits)
                status.Add(new ThrottleStatus(gpu.Name, 0, $"Running freely ({gpuTemp})."));
        }

        // ----- Spells: begin after a few seconds, end after a few clear readings -----
        bool changed = false;
        foreach (var (key, now) in active)
        {
            if (!_spells.TryGetValue(key, out var spell))
                _spells[key] = spell = new Spell { Event = new ThrottleEvent { StartUtc = s.WhenUtc, Part = now.Part, Cause = now.Cause } };
            spell.Seen++;
            spell.Clear = 0;
            spell.Event.EndUtc = s.WhenUtc;
            spell.Event.Detail = now.Detail;
            if (now.Temp is double t) spell.Event.PeakTempC = Math.Max(spell.Event.PeakTempC ?? 0, t);
            if (!spell.Recorded && spell.Seen >= 2 && (s.WhenUtc - spell.Event.StartUtc).TotalSeconds >= 3)
            {
                spell.Recorded = true;
                changed = true;
            }
            if (spell.Recorded && spell.Seen % 10 == 0) Save(spell.Event);
        }
        foreach (var key in _spells.Keys.Where(k => !active.ContainsKey(k)).ToList())
        {
            var spell = _spells[key];
            if (++spell.Clear < 4) continue;
            _spells.Remove(key);
            if (spell.Recorded)
            {
                Save(spell.Event);
                changed = true;
            }
        }
        foreach (var spell in _spells.Values.Where(v => v.Recorded && v.Seen == 2)) Save(spell.Event);

        Status = status;
        if (changed) Changed?.Invoke();
    }

    /// <summary>
    /// What Windows itself has logged: each time it noted that the PC's firmware was limiting
    /// processor speed, and for how long since its previous note. Newest first.
    /// </summary>
    public static List<(DateTime When, TimeSpan Limited, int Processors)> WindowsReports(int days = 30)
    {
        var reports = new Dictionary<DateTime, (long Seconds, int Count)>();
        try
        {
            long span = (long)TimeSpan.FromDays(days).TotalMilliseconds;
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and (EventID=37) and " +
                $"TimeCreated[timediff(@SystemTime) <= {span}]]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int read = 0; read < 4000 && reader.ReadEvent() is { } record; read++)
            {
                using (record)
                {
                    if (record.TimeCreated is not DateTime when) continue;
                    var minute = new DateTime(when.Year, when.Month, when.Day, when.Hour, when.Minute, 0);
                    long seconds = record.Properties.Count > 2 ? Convert.ToInt64(record.Properties[2].Value) : 0;
                    var entry = reports.GetValueOrDefault(minute);
                    reports[minute] = (Math.Max(entry.Seconds, seconds), entry.Count + 1);
                }
            }
        }
        catch (Exception) { }
        return reports.OrderByDescending(r => r.Key).Select(r => (r.Key, TimeSpan.FromSeconds(r.Value.Seconds), r.Value.Count)).ToList();
    }
}

/// <summary>
/// Keeps the readings coming on a background thread while the app is open: once a second while
/// Monitor Mania is on screen, every few seconds otherwise (enough for the throttling watch).
/// </summary>
public static class MonitorHub
{
    public const int HistoryLength = 90;

    private static readonly object Gate = new();
    private static Thread? _thread;
    private static volatile bool _fast;

    public static ThrottleWatch Watch { get; } = new();
    public static MonitorSample? Latest { get; private set; }
    /// <summary>Raised on the sampling thread after every reading.</summary>
    public static event Action<MonitorSample>? Sampled;

    private static readonly HashSet<string> Wanting = new();

    /// <summary>True while any screen wants a reading every second, with per-program figures.</summary>
    public static bool Fast => _fast;

    /// <summary>A screen says whether it wants a reading every second; several can at once.</summary>
    public static void Request(string who, bool on)
    {
        lock (Wanting)
        {
            if (on) Wanting.Add(who); else Wanting.Remove(who);
            _fast = Wanting.Count > 0;
        }
        if (on) Start();
    }

    public static void Start()
    {
        lock (Gate)
        {
            if (_thread != null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "System Mania monitor", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    private static void Loop()
    {
        SystemMonitor monitor;
        try { monitor = new SystemMonitor(); }
        catch (Exception) { return; }
        int quiet = 0;
        while (true)
        {
            Thread.Sleep(1000);
            // Away from the screen, one reading in five is plenty.
            if (!_fast && ++quiet % 5 != 0) continue;
            try
            {
                var sample = monitor.Read(withProcesses: true);
                Watch.Feed(sample);
                HogWatch.Feed(sample);
                Latest = sample;
                Sampled?.Invoke(sample);
            }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// What else the PC was doing just before a measurement, for judging the result later:
    /// how busy the processor and graphics were, and with which program.
    /// </summary>
    public static Dictionary<string, double> Conditions(out string busiest)
    {
        busiest = "";
        var result = new Dictionary<string, double>();
        try
        {
            using var monitor = new SystemMonitor();
            monitor.Read();
            Thread.Sleep(1200);
            var s = monitor.Read();
            int self = Environment.ProcessId;
            var others = s.Processes.Where(p => p.Id != self).ToList();
            result[ConditionCpu] = Math.Round(others.Sum(p => p.CpuPercent), 1);
            result[ConditionGpu] = Math.Round(Math.Min(100, others.Sum(p => p.GpuPercent)), 1);
            if (s.CpuTempC is double cpu) result[ConditionCpuTemp] = Math.Round(cpu);
            if (s.Gpus.FirstOrDefault()?.TempC is double gpu) result[ConditionGpuTemp] = Math.Round(gpu);
            var top = others.OrderByDescending(p => Math.Max(p.CpuPercent, p.GpuPercent)).FirstOrDefault();
            if (top != null && Math.Max(top.CpuPercent, top.GpuPercent) >= 5) busiest = top.Name;
        }
        catch (Exception) { }
        return result;
    }

    public const string ConditionCpu = "Before the run: processor in use by other programs (%)",
        ConditionGpu = "Before the run: graphics in use by other programs (%)",
        ConditionCpuTemp = "Before the run: processor temperature (°C)",
        ConditionGpuTemp = "Before the run: graphics temperature (°C)";
}
