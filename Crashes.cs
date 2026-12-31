using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SystemMania;

public enum CrashKind { BlueScreen, UnexpectedShutdown, ProgramCrash, ProgramHang }

/// <summary>One thing that went wrong: a blue screen, a loss of power, or a program failing.</summary>
public class CrashEvent
{
    public DateTime When { get; set; }
    public CrashKind Kind { get; set; }

    // Blue screens
    public uint? StopCode { get; set; }
    public ulong[] Parameters { get; set; } = Array.Empty<ulong>();
    public string DumpPath { get; set; } = "";
    /// <summary>The file Windows' own analysis blamed, e.g. "nvlddmkm.sys".</summary>
    public string Suspect { get; set; } = "";

    // Programs
    public string Program { get; set; } = "";
    public string Version { get; set; } = "";
    public string Module { get; set; } = "";
    public string ExceptionCode { get; set; } = "";
    public string ProgramPath { get; set; } = "";

    public string WhenText => When.ToString("yyyy-MM-dd HH:mm");
    public bool IsSystem => Kind is CrashKind.BlueScreen or CrashKind.UnexpectedShutdown;
    public string KindText => Kind switch
    {
        CrashKind.BlueScreen => "Blue screen",
        CrashKind.UnexpectedShutdown => "Lost power",
        CrashKind.ProgramCrash => "Program crashed",
        _ => "Program froze",
    };
    public string What => Kind switch
    {
        CrashKind.BlueScreen => (StopCode is uint code ? Crashes.StopName(code) : "Windows stopped") +
                                (Suspect.Length > 0 ? $"  –  {Suspect}" : ""),
        CrashKind.UnexpectedShutdown => "The PC went off without shutting down",
        _ => Program + (Version.Length > 0 ? $"  {Version}" : ""),
    };
}

/// <summary>What a stop code means, in plain words.</summary>
public record StopCodeInfo(string Name, string Meaning, string UsualCauses);

/// <summary>
/// Crash Mania's information: blue screens, unexpected shutdowns and failing programs from
/// Windows' own logs, Windows' reliability score, and what each failure means.
/// </summary>
public static class Crashes
{
    private static readonly Dictionary<uint, StopCodeInfo> StopCodes = new()
    {
        [0x0A] = new("IRQL_NOT_LESS_OR_EQUAL", "Windows or a driver used memory it was not allowed to touch at that moment.",
            "A faulty driver, failing memory, or a fault in Windows itself."),
        [0xD1] = new("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "A driver used memory it was not allowed to touch at that moment.",
            "Almost always the driver named, so update it or put the previous version back."),
        [0x1E] = new("KMODE_EXCEPTION_NOT_HANDLED", "Windows' core or a driver hit an error it had no way to recover from.",
            "A faulty driver or failing hardware."),
        [0x7E] = new("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "A driver or Windows component hit an error it could not recover from.",
            "A faulty or incompatible driver, often after an update."),
        [0x1000007E] = new("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "A driver or Windows component hit an error it could not recover from.",
            "A faulty or incompatible driver, often after an update."),
        [0x3B] = new("SYSTEM_SERVICE_EXCEPTION", "An error happened while Windows was doing something on behalf of a program.",
            "A faulty driver (graphics drivers are common), or damaged system files."),
        [0x50] = new("PAGE_FAULT_IN_NONPAGED_AREA", "Windows looked for data in memory that should always be there, and it was not.",
            "A faulty driver, failing memory, or antivirus software."),
        [0x1A] = new("MEMORY_MANAGEMENT", "Windows found its record of the PC's memory in a state that should be impossible.",
            "Failing memory is the first suspect; a faulty driver the second."),
        [0x4E] = new("PFN_LIST_CORRUPT", "Windows' list of memory pages was damaged.", "Failing memory or a faulty driver."),
        [0x19] = new("BAD_POOL_HEADER", "A block of Windows' working memory was damaged.", "A faulty driver or failing memory."),
        [0xC2] = new("BAD_POOL_CALLER", "A driver asked for or released memory in a way that is not allowed.", "A faulty driver."),
        [0x139] = new("KERNEL_SECURITY_CHECK_FAILURE", "Windows found one of its own internal structures damaged and stopped to be safe.",
            "A faulty driver or failing memory."),
        [0x133] = new("DPC_WATCHDOG_VIOLATION", "A driver kept the processor busy for too long without letting Windows carry on.",
            "A storage, graphics or network driver, or old SSD firmware."),
        [0x101] = new("CLOCK_WATCHDOG_TIMEOUT", "One of the processor's cores stopped responding.",
            "Processor instability: overclocking or undervolting, overheating, or a BIOS fault."),
        [0x124] = new("WHEA_UNCORRECTABLE_ERROR", "The hardware itself reported an error it could not correct.",
            "A hardware fault: processor, memory, overheating, or an unstable overclock or undervolt."),
        [0x116] = new("VIDEO_TDR_FAILURE", "The graphics driver stopped responding and could not be restarted.",
            "The graphics driver, an overheating graphics processor, or a failing one."),
        [0x117] = new("VIDEO_TDR_TIMEOUT_DETECTED", "The graphics driver stopped responding.", "The graphics driver or an overheating graphics processor."),
        [0x119] = new("VIDEO_SCHEDULER_INTERNAL_ERROR", "Windows' graphics scheduler hit a fatal error.", "The graphics driver or graphics hardware."),
        [0x141] = new("VIDEO_ENGINE_TIMEOUT_DETECTED", "The graphics processor stopped responding.", "The graphics driver or graphics hardware."),
        [0x113] = new("VIDEO_DXGKRNL_FATAL_ERROR", "Windows' graphics core hit a fatal error.", "The graphics driver."),
        [0x7A] = new("KERNEL_DATA_INPAGE_ERROR", "Windows could not read back data it had stored on the disk.",
            "A failing disk or cable, or damaged files. Check the disk's health in Disk Mania."),
        [0x77] = new("KERNEL_STACK_INPAGE_ERROR", "Windows could not read back data it had stored on the disk.", "A failing disk or failing memory."),
        [0x7B] = new("INACCESSIBLE_BOOT_DEVICE", "Windows could not reach the disk it starts from.", "A storage driver, a BIOS storage setting, or a failing disk."),
        [0xEF] = new("CRITICAL_PROCESS_DIED", "A program Windows cannot run without stopped.", "Damaged system files, a failing disk, or a faulty driver."),
        [0xF4] = new("CRITICAL_OBJECT_TERMINATION", "A program Windows cannot run without stopped.", "A failing disk or damaged system files."),
        [0x9F] = new("DRIVER_POWER_STATE_FAILURE", "A driver did not finish going to sleep or waking up in time.",
            "The driver named, usually network, graphics or USB. Often seen around sleep and wake."),
        [0x3D] = new("INTERRUPT_EXCEPTION_NOT_HANDLED", "A hardware interrupt caused an error that could not be handled.", "A faulty driver or hardware."),
        [0x7F] = new("UNEXPECTED_KERNEL_MODE_TRAP", "The processor reported an error Windows' core could not handle.",
            "Failing memory or processor, overheating, or a faulty driver."),
        [0xC4] = new("DRIVER_VERIFIER_DETECTED_VIOLATION", "Driver Verifier caught a driver breaking the rules.", "The driver named."),
        [0xC5] = new("DRIVER_CORRUPTED_EXPOOL", "A driver damaged Windows' working memory.", "A faulty driver."),
        [0xCE] = new("DRIVER_UNLOADED_WITHOUT_CANCELLING_PENDING_OPERATIONS", "A driver was removed while it still had work in progress.", "The driver named."),
        [0xFC] = new("ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "A driver tried to run code from memory that only holds data.", "A faulty driver."),
        [0x154] = new("UNEXPECTED_STORE_EXCEPTION", "Windows' memory store hit an error.", "A failing disk, or antivirus software."),
        [0x1CA] = new("SYNTHETIC_WATCHDOG_TIMEOUT", "The whole PC stopped responding for too long.", "Hardware or firmware instability."),
        [0x162] = new("KERNEL_AUTO_BOOST_INVALID_LOCK_RELEASE", "A driver released a lock it did not hold.", "A faulty driver."),
        [0x18] = new("REFERENCE_BY_POINTER", "A driver lost count of something it was using.", "A faulty driver."),
        [0x109] = new("CRITICAL_STRUCTURE_CORRUPTION", "Windows found its own core code or data changed.", "Failing memory, or a driver altering Windows."),
        [0x1D] = new("NO_SPIN_LOCK_AVAILABLE", "Windows ran out of an internal resource.", "A faulty driver."),
        [0x44] = new("MULTIPLE_IRP_COMPLETE_REQUESTS", "A driver finished the same request twice.", "A faulty driver."),
        [0xE2] = new("MANUALLY_INITIATED_CRASH", "The crash was started on purpose from the keyboard.", "Not a fault."),
        [0x1C7] = new("STORE_DATA_STRUCTURE_CORRUPTION", "Windows' compressed-memory store was damaged.", "Failing memory or a faulty driver."),
    };

    public static StopCodeInfo? Stop(uint code) => StopCodes.GetValueOrDefault(code);

    public static string StopName(uint code) => StopCodes.TryGetValue(code, out var info) ? info.Name : $"Stop code 0x{code:X}";

    /// <summary>The usual reasons a program crashes with this code.</summary>
    public static string ExceptionMeaning(string code) => code.ToLowerInvariant().TrimStart('0', 'x') switch
    {
        "c0000005" => "it tried to use memory it was not allowed to (an access violation)",
        "c0000409" => "it detected damage to its own memory and stopped itself",
        "c0000374" => "its working memory was damaged (heap corruption)",
        "c00000fd" => "it ran out of stack space, usually from a loop that never ends",
        "c000001d" => "it tried to run an instruction this processor does not have",
        "c0000094" => "it divided a number by zero",
        "c0000006" => "a file it was running from could not be read (disk or network trouble)",
        "c0000135" => "a file it needs was missing",
        "e0434352" => "an error in its own (.NET) code that it did not handle",
        "e06d7363" => "an error in its own (C++) code that it did not handle",
        "c000041d" => "an error happened while it was handling a message from Windows",
        "c0000096" => "it tried something only Windows itself may do",
        "80000003" => "it stopped at a check its makers left in",
        _ => "",
    };

    /// <summary>Files that are Windows' own core: seeing one blamed says little about the real cause.</summary>
    public static bool IsWindowsCore(string file) =>
        Regex.IsMatch(file, @"^(ntoskrnl|ntkrnlmp|ntkrnlpa|ntkrpamp|hal|win32k|win32kbase|win32kfull)\.(exe|dll|sys)$", RegexOptions.IgnoreCase);

    /// <summary>Who made a driver and what it is for, read from the file itself.</summary>
    public static (string Company, string Description, string Version, string Path)? DriverFile(string file)
    {
        if (file.Length == 0) return null;
        foreach (var folder in new[] { Path.Combine(Environment.SystemDirectory, "drivers"), Environment.SystemDirectory })
        {
            try
            {
                string path = Path.Combine(folder, file);
                if (!File.Exists(path)) continue;
                var info = FileVersionInfo.GetVersionInfo(path);
                return (info.CompanyName?.Trim() ?? "", info.FileDescription?.Trim() ?? "", info.FileVersion?.Trim() ?? "", path);
            }
            catch (Exception) { }
        }
        return null;
    }

    /// <summary>True when this PC runs a preview (Insider) build of Windows, which crashes more often.</summary>
    public static bool IsInsiderBuild
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsSelfHost\Applicability");
                return key?.GetValue("BranchName") is string branch && branch.Length > 0;
            }
            catch (Exception) { return false; }
        }
    }

    private static IEnumerable<EventRecord> Events(string log, string providers, string ids, int days)
    {
        long span = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        EventLogReader reader;
        try
        {
            reader = new EventLogReader(new EventLogQuery(log, PathType.LogName,
                $"*[System[Provider[{providers}] and ({ids}) and TimeCreated[timediff(@SystemTime) <= {span}]]]") { ReverseDirection = true });
        }
        catch (Exception) { yield break; }
        using (reader)
        {
            for (int i = 0; i < 2000; i++)
            {
                EventRecord? record;
                try { record = reader.ReadEvent(); }
                catch (Exception) { yield break; }
                if (record == null) yield break;
                yield return record;
            }
        }
    }

    private static string Text(EventRecord record, int index)
    {
        try { return index < record.Properties.Count ? Convert.ToString(record.Properties[index].Value, CultureInfo.InvariantCulture)?.Trim() ?? "" : ""; }
        catch (Exception) { return ""; }
    }

    /// <summary>Everything that went wrong in the last <paramref name="days"/> days, newest first.</summary>
    public static List<CrashEvent> Load(int days = 180)
    {
        var list = new List<CrashEvent>();

        // ----- Blue screens and losses of power (System log) -----
        var system = new List<CrashEvent>();
        foreach (var record in Events("System", "@Name='Microsoft-Windows-WER-SystemErrorReporting'", "EventID>0", days))
        {
            using (record)
            {
                if (record.TimeCreated is not DateTime when) continue;
                var crash = system.FirstOrDefault(c => c.Kind == CrashKind.BlueScreen && Math.Abs((c.When - when).TotalMinutes) < 2);
                if (crash == null) system.Add(crash = new CrashEvent { When = when, Kind = CrashKind.BlueScreen });
                string first = Text(record, 0);
                var match = Regex.Match(first, @"^0x([0-9a-fA-F]+)\s*\(([^)]*)\)");
                if (match.Success)
                {
                    crash.StopCode = Convert.ToUInt32(match.Groups[1].Value, 16);
                    crash.Parameters = match.Groups[2].Value.Split(',')
                        .Select(p => ulong.TryParse(p.Trim().Replace("0x", ""), NumberStyles.HexNumber, null, out ulong v) ? v : 0).ToArray();
                    crash.DumpPath = Text(record, 1);
                }
                else if (record.Properties.Count == 1 && first.Length > 0) crash.Suspect = first;
            }
        }
        foreach (var record in Events("System", "@Name='Microsoft-Windows-Kernel-Power'", "EventID=41", days))
        {
            using (record)
            {
                if (record.TimeCreated is not DateTime when) continue;
                // Logged when the PC next starts; the blue screen's own report follows within minutes.
                var crash = system.FirstOrDefault(c => c.Kind == CrashKind.BlueScreen && Math.Abs((c.When - when).TotalMinutes) < 15);
                uint code = uint.TryParse(Text(record, 0), out uint c) ? c : 0;
                if (crash != null)
                {
                    crash.StopCode ??= code == 0 ? null : code;
                    continue;
                }
                system.Add(code != 0
                    ? new CrashEvent { When = when, Kind = CrashKind.BlueScreen, StopCode = code }
                    : new CrashEvent { When = when, Kind = CrashKind.UnexpectedShutdown });
            }
        }
        list.AddRange(system);

        // ----- Programs (Application log) -----
        foreach (var record in Events("Application", "@Name='Application Error'", "EventID=1000", days))
        {
            using (record)
            {
                if (record.TimeCreated is not DateTime when) continue;
                list.Add(new CrashEvent
                {
                    When = when, Kind = CrashKind.ProgramCrash, Program = Text(record, 0), Version = Text(record, 1),
                    Module = Text(record, 3), ExceptionCode = Text(record, 6), ProgramPath = Text(record, 10),
                });
            }
        }
        foreach (var record in Events("Application", "@Name='Application Hang'", "EventID=1002", days))
        {
            using (record)
            {
                if (record.TimeCreated is not DateTime when) continue;
                list.Add(new CrashEvent
                {
                    When = when, Kind = CrashKind.ProgramHang, Program = Text(record, 0), Version = Text(record, 1), ProgramPath = Text(record, 5),
                });
            }
        }
        return list.OrderByDescending(c => c.When).ToList();
    }

    /// <summary>Windows' reliability score (1 = poor, 10 = perfect), one value per day, oldest first.</summary>
    public static List<(DateTime Day, double Index)> Stability()
    {
        var days = new SortedDictionary<DateTime, (DateTime When, double Index)>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT TimeGenerated, SystemStabilityIndex FROM Win32_ReliabilityStabilityMetrics");
            foreach (ManagementBaseObject o in searcher.Get())
            {
                var when = ManagementDateTimeConverter.ToDateTime((string)o["TimeGenerated"]);
                double index = Convert.ToDouble(o["SystemStabilityIndex"], CultureInfo.InvariantCulture);
                if (!days.TryGetValue(when.Date, out var kept) || when > kept.When) days[when.Date] = (when, index);
            }
        }
        catch (Exception) { }
        return days.Select(d => (d.Key, d.Value.Index)).ToList();
    }
}

/// <summary>One thing that changed on the PC: a driver, a Windows update, a program, a setting.</summary>
public record PcChange(DateTime When, string Kind, string Title, string Detail = "")
{
    public string WhenText => When.ToString("d MMM HH:mm");
}

/// <summary>
/// Gathers what changed on the PC between two moments, from every record System Mania and
/// Windows keep: driver history, Windows updates, programs installed or removed, and changes
/// made in Performance Mania.
/// </summary>
public static class ChangeFinder
{
    private static List<PcChange>? _windows;
    private static DateTime _windowsRead;
    private static readonly object Gate = new();

    /// <summary>Windows updates and program installs, from Windows' reliability records.</summary>
    private static List<PcChange> WindowsRecords()
    {
        lock (Gate)
        {
            if (_windows != null && DateTime.UtcNow - _windowsRead < TimeSpan.FromMinutes(5)) return _windows;
            var list = new List<PcChange>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT TimeGenerated, SourceName, EventIdentifier, ProductName, Message FROM Win32_ReliabilityRecords " +
                    "WHERE SourceName='MsiInstaller' OR SourceName='Microsoft-Windows-WindowsUpdateClient'");
                foreach (ManagementBaseObject o in searcher.Get())
                {
                    var when = ManagementDateTimeConverter.ToDateTime((string)o["TimeGenerated"]);
                    string product = (o["ProductName"] as string ?? "").Trim();
                    string message = o["Message"] as string ?? "";
                    int id = Convert.ToInt32(o["EventIdentifier"] ?? 0);
                    if (product.Length == 0) continue;
                    // Antivirus definitions arrive several times a day and change nothing else.
                    if (Regex.IsMatch(product, "Security Intelligence Update|Definition Update", RegexOptions.IgnoreCase)) continue;
                    if ((o["SourceName"] as string) == "MsiInstaller")
                    {
                        string? kind = id switch { 1033 => "Program installed", 1034 => "Program removed", 1036 or 1022 => "Program updated", _ => null };
                        if (kind != null) list.Add(new PcChange(when, kind, product));
                    }
                    else if (id == 19 || message.Contains("success", StringComparison.OrdinalIgnoreCase))
                        list.Add(new PcChange(when, "Windows update", product));
                }
            }
            catch (Exception) { }
            _windows = list;
            _windowsRead = DateTime.UtcNow;
            return list;
        }
    }

    /// <summary>Everything that changed after <paramref name="from"/> and up to <paramref name="to"/> (local time), oldest first.</summary>
    public static List<PcChange> Between(DateTime from, DateTime to)
    {
        var list = new List<PcChange>();
        try
        {
            foreach (var item in DriverHistory.Load(out _))
                foreach (var step in item.Steps.Where(s => s.Succeeded && s.When > from && s.When <= to && (s.IsUpdate || s.PreviousVersion.Length > 0)))
                    list.Add(new PcChange(new DateTime(step.When.Year, step.When.Month, step.When.Day, step.When.Hour, step.When.Minute, 0),
                        step.IsRollback ? "Driver put back" : "Driver update",
                        item.DeviceName + (step.PreviousVersion.Length > 0 && step.PreviousVersion != step.Version
                            ? $":  {step.PreviousVersion}  →  {step.Version}" : $":  {step.Version}"),
                        step.ViaSystemMania ? "Installed with System Mania" : ""));
            // One update often arrives as several packages for the same device.
            list = list.OrderBy(c => c.When).GroupBy(c => c.Title).Select(g => g.Last()).ToList();
        }
        catch (Exception) { }

        // A driver update Windows delivered appears in both records; the driver history says more.
        var windows = WindowsRecords().Where(c => c.When > from && c.When <= to).ToList();
        list.AddRange(windows.GroupBy(c => (c.Kind, c.Title)).Select(g => g.OrderBy(c => c.When).Last()));

        try
        {
            foreach (var change in ChangeLog.Load())
            {
                var when = change.WhenUtc.ToLocalTime();
                if (when > from && when <= to) list.Add(new PcChange(when, "Performance Mania", change.Title, change.UndoneUtc != null ? "Since undone" : ""));
                if (change.UndoneUtc?.ToLocalTime() is DateTime undone && undone > from && undone <= to)
                    list.Add(new PcChange(undone, "Performance Mania", "Undid: " + change.Title));
            }
        }
        catch (Exception) { }
        return list.OrderBy(c => c.When).ToList();
    }
}
