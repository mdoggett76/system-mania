using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SystemMania;

/// <summary>What the battery says about itself, and its history from Windows' battery report.</summary>
public class BatteryInfo
{
    public bool Present { get; set; }
    public string Name { get; set; } = "";
    public string Maker { get; set; } = "";
    public string Chemistry { get; set; } = "";
    public int DesignMWh { get; set; }
    public int FullMWh { get; set; }
    public int RemainingMWh { get; set; }
    public int? Cycles { get; set; }
    public bool OnMains { get; set; }
    public int Percent { get; set; }
    /// <summary>Watts going in (positive) or out (negative).</summary>
    public double? Watts { get; set; }
    public List<(DateTime Day, int FullMWh)> History { get; } = new();

    public double? HealthPercent => DesignMWh > 0 && FullMWh > 0 ? Math.Min(100, 100.0 * FullMWh / DesignMWh) : null;

    /// <summary>Capacity lost per year, from the history (null when there is too little of it).</summary>
    public double? LossPerYearPercent
    {
        get
        {
            if (History.Count < 2 || DesignMWh <= 0) return null;
            var (first, last) = (History[0], History[^1]);
            double years = (last.Day - first.Day).TotalDays / 365.25;
            if (years < 0.08) return null; // under a month says nothing
            return Math.Max(0, 100.0 * (first.FullMWh - last.FullMWh) / DesignMWh / years);
        }
    }
}

public static class Battery
{
    private static object? Wmi(string cls, string property)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi", $"SELECT {property} FROM {cls}");
            foreach (ManagementObject item in search.Get()) return item[property];
        }
        catch (Exception) { }
        return null;
    }

    public static BatteryInfo Read(bool withHistory)
    {
        var info = new BatteryInfo();
        var sample = MonitorHub.Latest ?? new SystemMonitor().Read(false);
        info.OnMains = !sample.OnBattery;
        info.Percent = (int)(sample.BatteryPercent ?? 0);
        info.Watts = sample.BatteryWatts;
        info.FullMWh = Convert.ToInt32(Wmi("BatteryFullChargedCapacity", "FullChargedCapacity") ?? 0);
        info.DesignMWh = Convert.ToInt32(Wmi("BatteryStaticData", "DesignedCapacity") ?? 0);
        info.RemainingMWh = Convert.ToInt32(Wmi("BatteryStatus", "RemainingCapacity") ?? 0);
        if (Wmi("BatteryCycleCount", "CycleCount") is { } cycles && Convert.ToInt32(cycles) > 0) info.Cycles = Convert.ToInt32(cycles);
        info.Present = info.FullMWh > 0 || sample.BatteryPercent != null;
        if (!info.Present || !withHistory) return info;

        // Windows keeps a long history of the battery's capacity; its report is the only way to it.
        string file = Path.Combine(Path.GetTempPath(), $"sm-battery-{Environment.ProcessId}.xml");
        try
        {
            Shell.Run("powercfg.exe", 30000, "/batteryreport", "/xml", "/output", file);
            if (File.Exists(file))
            {
                var report = XDocument.Load(file);
                var battery = report.Descendants().FirstOrDefault(e => e.Name.LocalName == "Battery");
                string Value(string name) => battery?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
                info.Name = Value("Id");
                info.Maker = Value("Manufacturer");
                info.Chemistry = Value("Chemistry");
                if (info.DesignMWh == 0 && int.TryParse(Value("DesignCapacity"), out int design)) info.DesignMWh = design;
                if (info.FullMWh == 0 && int.TryParse(Value("FullChargeCapacity"), out int full)) info.FullMWh = full;
                if (info.Cycles == null && int.TryParse(Value("CycleCount"), out int count) && count > 0) info.Cycles = count;
                foreach (var entry in report.Descendants().Where(e => e.Name.LocalName == "HistoryEntry"))
                {
                    if (DateTime.TryParse((string?)entry.Attribute("StartDate"), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var day)
                        && int.TryParse((string?)entry.Attribute("FullChargeCapacity"), out int capacity) && capacity > 0)
                        info.History.Add((day.ToLocalTime().Date, capacity));
                }
                var byDay = info.History.GroupBy(h => h.Day).Select(g => g.Last()).OrderBy(h => h.Day).ToList();
                info.History.Clear();
                info.History.AddRange(byDay);
            }
        }
        catch (Exception) { }
        finally
        {
            try { File.Delete(file); } catch (Exception) { }
        }
        return info;
    }

    /// <summary>The battery's condition in plain words, most important first.</summary>
    public static List<Finding> Advice(BatteryInfo b)
    {
        var list = new List<Finding>();
        if (b.HealthPercent is double health)
        {
            list.Add(health >= 80 ? new Finding(0, $"The battery holds {health:0}% of what it did when new", "That is healthy. Batteries are usually thought worn out below about 60%.")
                : health >= 60 ? new Finding(2, $"The battery holds {health:0}% of what it did when new", "It is wearing: a charge lasts noticeably less long than when new, but it is still serviceable.")
                : new Finding(3, $"The battery holds only {health:0}% of what it did when new", "It is worn out. Expect short running times and sudden shut-downs under load; consider replacing it."));
            if (b.LossPerYearPercent is double loss && loss > 0.5 && health > 60)
                list.Add(new Finding(1, $"It is losing about {loss:0.#}% of its capacity a year",
                    $"At that rate it reaches 60% in about {(health - 60) / loss:0.#} years."));
        }
        if (b.Cycles is int cycles)
            list.Add(new Finding(cycles > 800 ? 2 : 1, $"{cycles:N0} charge cycles so far", "Laptop batteries are typically rated for 300 to 1,000 full cycles before they fall to 80%."));
        list.Add(new Finding(1, "A laptop kept on mains power lasts longer if it is not held at 100%",
            "Most makers' own tools can stop the charge at 60–80% (on MSI laptops: MSI Center › Battery Master). Heat ages a battery faster than use does."));
        return list;
    }
}

public record PowerPlan(Guid Id, string Name, bool Active);

/// <summary>Windows' power plan and power mode, and the processor limits inside the plan.</summary>
public static class PowerPlans
{
    public static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a"), Balanced = Guid.Empty,
        Performance = new("ded574b5-45a0-4f42-8737-46345c09c238");
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00"),
        MaxState = new("bc5038f7-23e0-4960-96da-33abaf5935ec"), MinState = new("893dee8e-2bef-41e0-89c6-b55d0929964c");

    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    public static string ModeName(Guid mode) => mode == Efficiency ? "Best power efficiency" : mode == Performance ? "Best performance"
        : mode == Balanced ? "Balanced" : "A custom mode";

    /// <summary>The Windows 11 power mode (Settings › System › Power), or null if Windows does not say.</summary>
    public static Guid? Mode => SafeMode();

    private static Guid? SafeMode()
    {
        try { return PowerGetEffectiveOverlayScheme(out Guid mode) == 0 ? mode : null; }
        catch (Exception) { return null; }
    }

    public static string? SetMode(Guid mode)
    {
        try { return PowerSetActiveOverlayScheme(mode) == 0 ? null : "Windows would not change the power mode."; }
        catch (Exception ex) { return ex.Message; }
    }

    public static Guid? ActiveId
    {
        get
        {
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr pointer) != 0) return null;
                var id = Marshal.PtrToStructure<Guid>(pointer);
                LocalFree(pointer);
                return id;
            }
            catch (Exception) { return null; }
        }
    }

    public static List<PowerPlan> List()
    {
        var plans = new List<PowerPlan>();
        var (_, output) = Shell.Run("powercfg.exe", 15000, "/list");
        foreach (Match match in Regex.Matches(output, @"([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\s+\((.+?)\)\s*(\*?)"))
            plans.Add(new PowerPlan(Guid.Parse(match.Groups[1].Value), match.Groups[2].Value, match.Groups[3].Value == "*"));
        return plans;
    }

    public static string? SetPlan(Guid plan)
    {
        try { return PowerSetActiveScheme(IntPtr.Zero, ref plan) == 0 ? null : "Windows would not switch the power plan."; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>The most (or least) of its speed the plan lets the processor use, in per cent.</summary>
    public static uint? ProcessorState(bool max, bool onMains)
    {
        try
        {
            if (ActiveId is not Guid plan) return null;
            Guid group = Processor, setting = max ? MaxState : MinState;
            uint result = onMains ? PowerReadACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out uint value)
                : PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, out value);
            return result == 0 ? value : null;
        }
        catch (Exception) { return null; }
    }

    public static string? SetMaxStateOnMains(uint percent)
    {
        try
        {
            if (ActiveId is not Guid plan) return "The active power plan could not be read.";
            Guid group = Processor, setting = MaxState;
            if (PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref group, ref setting, percent) != 0) return Reg.NeedsAdmin;
            return SetPlan(plan); // makes the new value take effect
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Puts back a power setting noted by <see cref="Remember"/>.</summary>
    public static string? Undo(UndoStep step) => step.Name switch
    {
        "mode" => SetMode(Guid.Parse(step.Data)),
        "plan" => SetPlan(Guid.Parse(step.Data)),
        "max" => SetMaxStateOnMains(uint.Parse(step.Data)),
        _ => "Unknown power setting.",
    };

    public static UndoStep Remember(string what, string value) => new() { Type = "Power", Name = what, Data = value };

    public record Advice(int Level, string Title, string Detail = "", string? FixText = null, Func<string?>? Fix = null);

    public static List<Advice> Advise()
    {
        var list = new List<Advice>();
        bool mains = !Benchmarks.OnBattery;
        var plans = List();
        var active = plans.FirstOrDefault(p => p.Active);
        Guid? mode = Mode;

        if (mode is Guid now)
        {
            if (mains && now != Performance)
                list.Add(new(2, $"Windows' power mode is “{ModeName(now)}” while on mains power",
                    "“Best performance” lets the processor reach full speed sooner and hold it. On mains there is nothing to save by holding back.",
                    "Switch to Best performance", () => Change("Set Windows' power mode to Best performance", "mode", now.ToString(), () => SetMode(Performance))));
            else if (!mains && now == Performance)
                list.Add(new(1, "Windows' power mode is “Best performance” on battery",
                    "That drains the battery fastest. “Balanced” runs longer with little difference in everyday use.",
                    "Switch to Balanced", () => Change("Set Windows' power mode to Balanced", "mode", now.ToString(), () => SetMode(Balanced))));
            else
                list.Add(new(0, $"Windows' power mode is “{ModeName(now)}”", mains ? "The right choice on mains power." : "A sensible choice on battery."));
        }

        if (active != null)
        {
            bool saver = active.Id == new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
            var balanced = plans.FirstOrDefault(p => p.Id == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"));
            if (saver && mains && balanced != null)
                list.Add(new(2, "The power plan is “Power saver” while on mains power", "It holds the processor back to save energy.",
                    "Switch to Balanced", () => Change("Switched the power plan to Balanced", "plan", active.Id.ToString(), () => SetPlan(balanced.Id))));
            else
                list.Add(new(0, $"The power plan is “{active.Name}”", plans.Count > 1 ? $"{plans.Count} plans are set up on this PC." : ""));
        }

        if (ProcessorState(true, true) is uint max)
        {
            if (max < 100)
                list.Add(new(2, $"The power plan caps the processor at {max}% of its speed on mains power",
                    "This is sometimes set to keep a hot laptop quiet, and it turns off the processor's turbo speeds. Benchmarks and heavy work run slower for it.",
                    "Allow 100%", () => Change("Let the processor use 100% of its speed on mains power", "max", max.ToString(), () => SetMaxStateOnMains(100))));
            else
                list.Add(new(0, "The power plan lets the processor use 100% of its speed on mains power"));
        }
        if (ProcessorState(true, false) is uint onBattery && onBattery < 100)
            list.Add(new(1, $"On battery the plan caps the processor at {onBattery}%", "That saves battery and is usually deliberate."));

        if (MonitorHub.Latest is { CpuLimitPercent: double limit } && limit < 99)
            list.Add(new(1, $"The PC's firmware holds the processor to {limit:0}% of its speed",
                "This ceiling comes from the PC maker's own settings (on MSI laptops: MSI Center › User Scenario), not from Windows. " +
                "The “Extreme Performance” scenario there usually lifts it, at the cost of more heat and fan noise."));
        return list;
    }

    private static string? Change(string title, string what, string previous, Func<string?> apply)
    {
        string? problem = apply();
        if (problem == null)
            ChangeLog.Add(new ChangeEntry { Area = "Power", Title = title, Undo = { Remember(what, previous) } });
        return problem;
    }
}
