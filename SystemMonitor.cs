using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.DXGI;

namespace SystemMania;

/// <summary>What one graphics processor is doing.</summary>
public class GpuReading
{
    public string Name { get; set; } = "";
    public double Percent { get; set; }
    public long MemoryUsed { get; set; }
    public long MemoryTotal { get; set; }
    public double? TempC { get; set; }
    public double? Watts { get; set; }
    public double? ClockMHz { get; set; }
    public double? FanRpm { get; set; }
    /// <summary>The temperature at which the graphics processor slows itself, when it says.</summary>
    public double? SlowdownTempC { get; set; }
    /// <summary>Why the graphics processor is holding its speed back (NVIDIA only; see <see cref="Nvml"/>).</summary>
    public ulong Limits { get; set; }
    public bool ReportsLimits { get; set; }
}

public record ProcessUse(int Id, string Name, double CpuPercent, long MemoryBytes, double GpuPercent, double DiskBytesPerSec)
{
    public string CpuText => CpuPercent >= 0.05 ? CpuPercent.ToString("0.0") + " %" : "";
    public string MemoryText => SystemMonitor.Size(MemoryBytes);
    public string GpuText => GpuPercent >= 0.05 ? GpuPercent.ToString("0.0") + " %" : "";
    public string DiskText => DiskBytesPerSec >= 50_000 ? (DiskBytesPerSec / 1e6).ToString("0.0") + " MB/s" : "";
}

/// <summary>Everything Monitor Mania shows, read at one moment.</summary>
public class MonitorSample
{
    public DateTime WhenUtc { get; set; } = DateTime.UtcNow;

    public double CpuPercent { get; set; }
    /// <summary>Running speed as a percentage of the processor's nominal speed (above 100 with turbo).</summary>
    public double CpuSpeedPercent { get; set; }
    public double CpuMHz { get; set; }
    /// <summary>The ceiling the PC's firmware currently puts on processor speed; 100 means none.</summary>
    public double CpuLimitPercent { get; set; } = 100;
    public double? CpuTempC { get; set; }
    public string CpuTempSource { get; set; } = "";
    /// <summary>Below 100 when Windows itself is slowing the processor to cool the PC.</summary>
    public double? PassiveLimitPercent { get; set; }
    public double? CpuWatts { get; set; }

    public long MemoryUsed { get; set; }
    public long MemoryTotal { get; set; }
    public double MemoryPercent => MemoryTotal > 0 ? 100.0 * MemoryUsed / MemoryTotal : 0;

    public List<GpuReading> Gpus { get; set; } = new();

    public double DiskReadBps { get; set; }
    public double DiskWriteBps { get; set; }
    public double DiskActivePercent { get; set; }
    public double NetDownBps { get; set; }
    public double NetUpBps { get; set; }

    public bool OnBattery { get; set; }
    public int? BatteryPercent { get; set; }
    /// <summary>Power flowing out of (positive) or into (negative) the battery.</summary>
    public double? BatteryWatts { get; set; }

    public List<ProcessUse> Processes { get; set; } = new();
}

/// <summary>
/// Reads the PC's live figures. Everything comes from Windows itself or, for NVIDIA graphics,
/// from the driver's own library: no extra driver is installed. Call <see cref="Read"/> at a
/// steady pace from one thread; rates are worked out between consecutive calls.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0") + " GB"
        : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0") + " MB"
        : (bytes / 1024.0).ToString("0") + " KB";

    /// <summary>One whole category of Windows performance counters, read in a single go.</summary>
    private sealed class Category
    {
        private readonly string _name;
        private InstanceDataCollectionCollection? _before, _now;
        private bool _missing;

        public Category(string name) => _name = name;

        public void Snapshot()
        {
            if (_missing) return;
            try
            {
                _before = _now;
                _now = new PerformanceCounterCategory(_name).ReadCategory();
            }
            catch (Exception)
            {
                _missing = true; // this PC does not have it
                _now = null;
            }
        }

        /// <summary>The counter's value for every instance, worked out since the previous snapshot.</summary>
        public Dictionary<string, double> Rates(string counter)
        {
            var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (_now?[counter] is not { } now || _before?[counter] is not { } before) return result;
            foreach (InstanceData data in now.Values)
            {
                if (before[data.InstanceName] is not { } old) continue;
                try { result[data.InstanceName] = CounterSample.Calculate(old.Sample, data.Sample); }
                catch (Exception) { }
            }
            return result;
        }

        /// <summary>The counter's present value for every instance (for counters that are not rates).</summary>
        public Dictionary<string, long> Raw(string counter)
        {
            var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (_now?[counter] is not { } now) return result;
            foreach (InstanceData data in now.Values) result[data.InstanceName] = data.RawValue;
            return result;
        }
    }

    private sealed class Single
    {
        private PerformanceCounter? _counter;
        public Single(string category, string counter, string instance)
        {
            try
            {
                _counter = new PerformanceCounter(category, counter, instance, readOnly: true);
                _counter.NextValue();
            }
            catch (Exception) { _counter = null; }
        }
        public double? Value()
        {
            try { return _counter?.NextValue(); }
            catch (Exception) { _counter = null; return null; }
        }
    }

    private record Adapter(string Name, long Luid, long Memory, IntPtr Nvidia);

    private readonly Single _cpu = new("Processor Information", "% Processor Utility", "_Total");
    private readonly Single _cpuFallback = new("Processor", "% Processor Time", "_Total");
    private readonly Single _speed = new("Processor Information", "% Processor Performance", "_Total");
    private readonly Single _nominal = new("Processor Information", "Processor Frequency", "_Total");
    private readonly Single _limit = new("Processor Information", "% Performance Limit", "_Total");
    private readonly Single _diskRead = new("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
    private readonly Single _diskWrite = new("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
    private readonly Single _diskIdle = new("PhysicalDisk", "% Idle Time", "_Total");
    private readonly Category _network = new("Network Interface");
    private readonly Category _thermal = new("Thermal Zone Information");
    private readonly Category _energy = new("Energy Meter");
    private readonly Category _gpuEngine = new("GPU Engine");
    private readonly Category _gpuMemory = new("GPU Adapter Memory");

    private readonly List<Adapter> _adapters = new();
    private readonly bool _nvidia;
    private Dictionary<int, (long Cpu, long Io)> _lastProcesses = new();
    private long _lastProcessTicks;
    private int _tick;
    private double? _batteryWatts;

    public SystemMonitor()
    {
        _nvidia = Nvml.Start();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? adapter).Success && adapter != null; i++)
            {
                using (adapter)
                {
                    var d = adapter.Description1;
                    if ((d.Flags & AdapterFlags.Software) != 0) continue;
                    long luid = ((long)d.Luid.HighPart << 32) | d.Luid.LowPart;
                    if (_adapters.Any(a => a.Luid == luid)) continue;
                    _adapters.Add(new Adapter(d.Description, luid, (long)(ulong)d.DedicatedVideoMemory,
                        _nvidia ? Nvml.Find(d.Description) : IntPtr.Zero));
                }
            }
        }
        catch (Exception) { }
        _adapters.Sort((a, b) => b.Memory.CompareTo(a.Memory));
    }

    public void Dispose() { }

    /// <param name="withProcesses">Also work out what each program is using (a little more work).</param>
    public MonitorSample Read(bool withProcesses = true)
    {
        var sample = new MonitorSample();
        _tick++;

        // Processor
        sample.CpuPercent = Math.Clamp(_cpu.Value() ?? _cpuFallback.Value() ?? 0, 0, 100);
        sample.CpuSpeedPercent = _speed.Value() ?? 0;
        sample.CpuMHz = (_nominal.Value() ?? 0) * sample.CpuSpeedPercent / 100;
        sample.CpuLimitPercent = _limit.Value() is double limit && limit > 0 ? limit : 100;

        _thermal.Snapshot();
        var zones = _thermal.Raw("High Precision Temperature");
        if (zones.Count == 0) zones = _thermal.Raw("Temperature").ToDictionary(z => z.Key, z => z.Value * 10);
        // Tenths of a kelvin. A zone that reports nothing sensible is left out.
        var hottest = zones.Where(z => z.Value > 2732 + 50 && z.Value < 2732 + 1300).OrderByDescending(z => z.Value).FirstOrDefault();
        if (hottest.Key != null)
        {
            sample.CpuTempC = (hottest.Value - 2731.5) / 10;
            sample.CpuTempSource = hottest.Key;
        }
        var passive = _thermal.Raw("% Passive Limit");
        if (passive.Count > 0) sample.PassiveLimitPercent = passive.Values.Min();

        _energy.Snapshot();
        foreach (var (name, milliwatts) in _energy.Rates("Power"))
            if (name.Contains("PKG", StringComparison.OrdinalIgnoreCase) && milliwatts > 0)
                sample.CpuWatts = (sample.CpuWatts ?? 0) + milliwatts / 1000;

        // Memory
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory))
        {
            sample.MemoryTotal = (long)memory.TotalPhys;
            sample.MemoryUsed = (long)(memory.TotalPhys - memory.AvailPhys);
        }

        // Disk and network
        sample.DiskReadBps = _diskRead.Value() ?? 0;
        sample.DiskWriteBps = _diskWrite.Value() ?? 0;
        sample.DiskActivePercent = Math.Clamp(100 - (_diskIdle.Value() ?? 100), 0, 100);
        _network.Snapshot();
        sample.NetDownBps = _network.Rates("Bytes Received/sec").Values.Sum();
        sample.NetUpBps = _network.Rates("Bytes Sent/sec").Values.Sum();

        // Graphics
        _gpuEngine.Snapshot();
        _gpuMemory.Snapshot();
        var engines = _gpuEngine.Rates("Utilization Percentage");
        var perProcessGpu = new Dictionary<int, double>();
        var perAdapter = new Dictionary<long, Dictionary<string, double>>();
        var perProcessEngine = new Dictionary<(int, string), double>();
        foreach (var (instance, percent) in engines)
        {
            // pid_1234_luid_0x00000000_0x0001ABCD_phys_0_eng_0_engtype_3D
            if (percent <= 0 || !TryParseEngine(instance, out int pid, out long luid, out string engine)) continue;
            if (!perAdapter.TryGetValue(luid, out var byEngine)) perAdapter[luid] = byEngine = new();
            byEngine[engine] = byEngine.GetValueOrDefault(engine) + percent;
            perProcessEngine[(pid, luid + engine)] = perProcessEngine.GetValueOrDefault((pid, luid + engine)) + percent;
        }
        // As Task Manager does: a processor's (or program's) use is that of its busiest engine.
        foreach (var ((pid, _), percent) in perProcessEngine)
            perProcessGpu[pid] = Math.Max(perProcessGpu.GetValueOrDefault(pid), percent);
        var dedicated = _gpuMemory.Raw("Dedicated Usage");
        foreach (var adapter in _adapters)
        {
            var gpu = new GpuReading { Name = adapter.Name, MemoryTotal = adapter.Memory };
            if (perAdapter.TryGetValue(adapter.Luid, out var byEngine)) gpu.Percent = Math.Clamp(byEngine.Values.Max(), 0, 100);
            foreach (var (instance, bytes) in dedicated)
                if (TryParseLuid(instance, out long luid) && luid == adapter.Luid) gpu.MemoryUsed += bytes;
            if (KernelGraphics.Read(adapter.Luid) is { } perf)
            {
                if (perf.TempC > 0) gpu.TempC = perf.TempC;
                if (perf.FanRpm > 0) gpu.FanRpm = perf.FanRpm;
            }
            if (adapter.Nvidia != IntPtr.Zero) Nvml.Fill(adapter.Nvidia, gpu);
            sample.Gpus.Add(gpu);
        }

        // Power
        if (GetSystemPowerStatus(out var power))
        {
            sample.OnBattery = power.ACLineStatus == 0;
            if (power.BatteryLifePercent <= 100 && (power.BatteryFlag & 128) == 0) sample.BatteryPercent = power.BatteryLifePercent;
        }
        if (_tick % 5 == 1) _batteryWatts = ReadBatteryWatts();
        sample.BatteryWatts = _batteryWatts;

        if (withProcesses) sample.Processes = ReadProcesses(perProcessGpu);
        return sample;
    }

    private static bool TryParseLuid(string instance, out long luid)
    {
        luid = 0;
        int at = instance.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        var parts = instance[(at + 5)..].Split('_');
        if (parts.Length < 2) return false;
        try
        {
            luid = (Convert.ToInt64(parts[0], 16) << 32) | Convert.ToInt64(parts[1], 16);
            return true;
        }
        catch (Exception) { return false; }
    }

    private static bool TryParseEngine(string instance, out int pid, out long luid, out string engine)
    {
        pid = 0;
        engine = "";
        if (!TryParseLuid(instance, out luid) || !instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return false;
        int end = instance.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(instance.AsSpan(4, end - 4), out pid)) return false;
        int eng = instance.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
        engine = eng >= 0 ? instance[eng..] : "";
        return true;
    }

    private static double? ReadBatteryWatts()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT ChargeRate, DischargeRate FROM BatteryStatus");
            double watts = 0;
            bool any = false;
            foreach (ManagementBaseObject battery in searcher.Get())
            {
                any = true;
                watts += Convert.ToDouble(battery["DischargeRate"] ?? 0) / 1000 - Convert.ToDouble(battery["ChargeRate"] ?? 0) / 1000;
            }
            return any ? watts : null;
        }
        catch (Exception) { return null; }
    }

    // ---------- Programs ----------

    private List<ProcessUse> ReadProcesses(Dictionary<int, double> gpu)
    {
        var list = new List<ProcessUse>();
        long now = Stopwatch.GetTimestamp();
        double seconds = _lastProcessTicks == 0 ? 0 : (now - _lastProcessTicks) / (double)Stopwatch.Frequency;
        var seen = new Dictionary<int, (long, long)>();
        int size = 1 << 20;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            int status;
            while ((status = NtQuerySystemInformation(5, buffer, size, out int needed)) == unchecked((int)0xC0000004))
            {
                size = Math.Max(needed + (64 << 10), size * 2);
                buffer = Marshal.ReAllocHGlobal(buffer, size);
            }
            if (status != 0) return list;

            int cores = Environment.ProcessorCount;
            for (IntPtr entry = buffer; ;)
            {
                int next = Marshal.ReadInt32(entry);
                int id = (int)Marshal.ReadInt64(entry, 0x50);
                long cpu = Marshal.ReadInt64(entry, 0x28) + Marshal.ReadInt64(entry, 0x30);
                long io = Marshal.ReadInt64(entry, 0xE8) + Marshal.ReadInt64(entry, 0xF0);
                long memory = Marshal.ReadInt64(entry, 0x08);
                int nameLength = Marshal.ReadInt16(entry, 0x38);
                IntPtr namePointer = Marshal.ReadIntPtr(entry, 0x40);
                string name = id == 0 ? "System Idle Process"
                    : namePointer != IntPtr.Zero && nameLength > 0 ? Marshal.PtrToStringUni(namePointer, nameLength / 2) ?? "" : "System";
                if (id != 0)
                {
                    seen[id] = (cpu, io);
                    double cpuPercent = 0, ioRate = 0;
                    if (seconds > 0 && _lastProcesses.TryGetValue(id, out var before) && cpu >= before.Cpu)
                    {
                        cpuPercent = Math.Clamp((cpu - before.Cpu) / 1e7 / seconds / cores * 100, 0, 100);
                        ioRate = Math.Max(0, (io - before.Io) / seconds);
                    }
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                    list.Add(new ProcessUse(id, name, cpuPercent, memory, gpu.GetValueOrDefault(id), ioRate));
                }
                if (next == 0) break;
                entry += next;
            }
        }
        catch (Exception) { }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        _lastProcesses = seen;
        _lastProcessTicks = now;
        return list;
    }

    // ---------- Windows ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int needed);
}

/// <summary>
/// Temperature and fan speed as the graphics driver reports them to Windows (what Task Manager
/// shows). Works for any make of graphics processor with a recent driver.
/// </summary>
internal static class KernelGraphics
{
    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter
    {
        public uint LuidLow;
        public int LuidHigh;
        public uint Handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo
    {
        public uint Handle;
        public int Type;
        public IntPtr Data;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CloseAdapter
    {
        public uint Handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerfData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
        public uint FanRPM, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter open);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref QueryInfo query);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref CloseAdapter close);

    private const int AdapterPerfData = 62;

    public static (double TempC, double FanRpm)? Read(long luid)
    {
        var open = new OpenAdapter { LuidLow = (uint)(luid & 0xFFFFFFFF), LuidHigh = (int)(luid >> 32) };
        try
        {
            if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
        }
        catch (Exception) { return null; }
        IntPtr data = Marshal.AllocHGlobal(Marshal.SizeOf<PerfData>());
        try
        {
            Marshal.StructureToPtr(new PerfData(), data, false);
            var query = new QueryInfo { Handle = open.Handle, Type = AdapterPerfData, Data = data, Size = (uint)Marshal.SizeOf<PerfData>() };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return null;
            var perf = Marshal.PtrToStructure<PerfData>(data);
            return (perf.Temperature / 10.0, perf.FanRPM);
        }
        catch (Exception) { return null; }
        finally
        {
            Marshal.FreeHGlobal(data);
            var close = new CloseAdapter { Handle = open.Handle };
            try { D3DKMTCloseAdapter(ref close); } catch (Exception) { }
        }
    }
}

/// <summary>
/// NVIDIA's own management library, installed with its driver. It says what no Windows counter
/// does: how much power the graphics processor draws and whether it is holding itself back
/// because of heat or a power limit.
/// </summary>
public static class Nvml
{
    // Why the clocks are being held down, as NVIDIA numbers the reasons.
    public const ulong Idle = 0x1, PowerCap = 0x4, HardwareSlowdown = 0x8, SoftwareThermal = 0x20,
        HardwareThermal = 0x40, PowerBrake = 0x80;
    public const ulong Heat = SoftwareThermal | HardwareThermal | HardwareSlowdown;

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu, Memory;
    }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperatureThreshold(IntPtr device, int kind, out uint celsius);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int kind, out uint megahertz);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization use);

    private static readonly Dictionary<string, IntPtr> Devices = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<IntPtr, double?> Slowdown = new();
    private static bool? _started;

    public static bool Start()
    {
        if (_started is bool known) return known;
        try
        {
            if (nvmlInit_v2() != 0 || nvmlDeviceGetCount_v2(out uint count) != 0) return (_started = false).Value;
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out var device) != 0) continue;
                var name = new StringBuilder(96);
                if (nvmlDeviceGetName(device, name, 96) == 0) Devices[name.ToString()] = device;
                Slowdown[device] = nvmlDeviceGetTemperatureThreshold(device, 1, out uint limit) == 0 && limit > 0 ? limit : null;
            }
            return (_started = Devices.Count > 0).Value;
        }
        catch (Exception)
        {
            // No NVIDIA graphics, or a driver without the library.
            return (_started = false).Value;
        }
    }

    public static IntPtr Find(string adapterName) =>
        Devices.FirstOrDefault(d => d.Key.Equals(adapterName, StringComparison.OrdinalIgnoreCase) ||
                                    adapterName.Contains(d.Key, StringComparison.OrdinalIgnoreCase) ||
                                    d.Key.Contains(adapterName, StringComparison.OrdinalIgnoreCase)).Value;

    public static void Fill(IntPtr device, GpuReading gpu)
    {
        try
        {
            if (nvmlDeviceGetTemperature(device, 0, out uint celsius) == 0) gpu.TempC = celsius;
            if (nvmlDeviceGetPowerUsage(device, out uint milliwatts) == 0) gpu.Watts = milliwatts / 1000.0;
            if (nvmlDeviceGetClockInfo(device, 0, out uint megahertz) == 0) gpu.ClockMHz = megahertz;
            if (nvmlDeviceGetCurrentClocksThrottleReasons(device, out ulong reasons) == 0)
            {
                gpu.Limits = reasons;
                gpu.ReportsLimits = true;
            }
            if (nvmlDeviceGetUtilizationRates(device, out var use) == 0) gpu.Percent = Math.Max(gpu.Percent, use.Gpu);
            gpu.SlowdownTempC = Slowdown.GetValueOrDefault(device);
        }
        catch (Exception) { }
    }

    /// <summary>The reasons in plain words, most serious first; "" when nothing is holding it back.</summary>
    public static string Describe(ulong reasons)
    {
        var parts = new List<string>();
        if ((reasons & (HardwareThermal | SoftwareThermal)) != 0) parts.Add("slowed down because it is too hot");
        if ((reasons & HardwareSlowdown) != 0) parts.Add("slowed down by the hardware (heat or power)");
        if ((reasons & PowerBrake) != 0) parts.Add("slowed down by the power supply");
        if ((reasons & PowerCap) != 0) parts.Add("held at its power limit");
        return string.Join(", ", parts);
    }
}
