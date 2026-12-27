using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text.Json;
using System.Xml.Linq;

namespace SystemMania;

/// <summary>One recorded driver installation on one device.</summary>
public class HistoryRecord
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string Category { get; set; } = "";
    public DateTime WhenUtc { get; set; }
    public string Inf { get; set; } = "";
    /// <summary>The driver package's own name, e.g. "nvlddmkm.inf" – stable across versions.</summary>
    public string Package { get; set; } = "";
    /// <summary>The package's folder in Windows' driver store, e.g. "nvlddmkm.inf_amd64_0a1b2c3d4e5f6789".</summary>
    public string PackageId { get; set; } = "";
    public string Version { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public string Provider { get; set; } = "";
    public bool Inbox { get; set; }
    public string Status { get; set; } = "";

    /// <summary>True when this installation was made through System Mania.</summary>
    public bool ViaSystemMania { get; set; }
    /// <summary>The name of the update System Mania installed, when <see cref="ViaSystemMania"/> is set.</summary>
    public string UpdateTitle { get; set; } = "";

    internal string Key => $"{DeviceId}|{WhenUtc.Ticks}|{Inf}|{Version}".ToUpperInvariant();
}

/// <summary>A step in one driver's history, as shown to the user.</summary>
public class HistoryStep
{
    public DateTime When { get; set; }
    public bool IsUpdate { get; set; }
    public string Version { get; set; } = "";
    public string PreviousVersion { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Inf { get; set; } = "";
    public bool Inbox { get; set; }
    public bool Succeeded { get; set; } = true;
    public string Status { get; set; } = "";
    public bool ViaSystemMania { get; set; }
    public string UpdateTitle { get; set; } = "";
    public string PackageId { get; set; } = "";
    /// <summary>
    /// Set on an earlier version that Windows still holds in its driver store: the stored
    /// package's path, so that version can be installed again.
    /// </summary>
    public string StoredInf { get; set; } = "";
    public bool CanInstall => StoredInf.Length > 0;
    public bool IsRollback => ViaSystemMania && UpdateTitle.StartsWith(DriverHistory.RollbackTitle);
}

/// <summary>An update System Mania itself installed: what it was for and when it ran.</summary>
public class AppInstall
{
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string Title { get; set; } = "";
    public string HardwareId { get; set; } = "";
    public string Device { get; set; } = "";
}

/// <summary>A driver (a device plus one driver package) and everything recorded about it.</summary>
public class DriverHistoryItem
{
    public string DeviceName { get; set; } = "";
    public string Category { get; set; } = "";
    public string Package { get; set; } = "";
    public string Provider { get; set; } = "";
    public string CurrentVersion { get; set; } = "";
    public int UpdateCount { get; set; }
    public DateTime LastChange { get; set; }
    public List<HistoryStep> Steps { get; } = new();
    /// <summary>The device, or the identical devices, this history belongs to.</summary>
    public List<string> DeviceIds { get; } = new();

    public string LastChangeText => LastChange.ToString("yyyy-MM-dd HH:mm");
    public bool HasUpdates => UpdateCount > 0;
}

/// <summary>
/// Driver update history. Windows records each driver installation in its device-configuration
/// event log, but keeps only a short window of it, so every reading is merged into System Mania's
/// own history file and the record keeps growing from the first time the app is run.
/// </summary>
public static class DriverHistory
{
    private const string LogName = "Microsoft-Windows-Kernel-PnP/Configuration";
    private const int DeviceConfiguredEvent = 400;
    private const string NotConnected = "Not currently connected";

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SystemManiaData", "driver-history.json");

    /// <summary>Reads Windows' log, merges it into the saved history and returns the result per driver.</summary>
    public static List<DriverHistoryItem> Load(out DateTime? earliest)
    {
        var records = ReadStore();
        var known = new HashSet<string>(records.Select(r => r.Key));

        var logged = ReadEventLog();
        var fresh = logged.Where(r => known.Add(r.Key)).ToList();
        if (fresh.Count > 0)
        {
            NameDevices(fresh);
            records.AddRange(fresh);
        }

        // Records saved by earlier versions lack the driver-store folder; fill it in while
        // Windows' log still has the event.
        bool filled = false;
        var folders = logged.Where(r => r.PackageId.Length > 0)
            .GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().PackageId);
        foreach (var record in records.Where(r => r.PackageId.Length == 0))
        {
            if (!folders.TryGetValue(record.Key, out var folder)) continue;
            record.PackageId = folder;
            filled = true;
        }

        bool marked = MarkAppInstalls(records);
        if (fresh.Count > 0 || marked || filled) WriteStore(records);

        earliest = records.Count > 0 ? records.Min(r => r.WhenUtc).ToLocalTime() : null;
        return Build(records);
    }

    // ---------- Installs made through System Mania ----------

    private static string AppInstallsPath => Path.Combine(Path.GetDirectoryName(StorePath)!, "app-installs.json");

    /// <summary>Notes that System Mania has just installed an update, so its history entry can say so.</summary>
    public static void RecordAppInstall(AvailableUpdate update, DateTime startUtc, DateTime endUtc) =>
        RecordAppInstall(update.Title, update.HardwareId, update.MatchedDevice, startUtc, endUtc);

    /// <summary>Starts the title of an install that put an earlier version back.</summary>
    public const string RollbackTitle = "Rolled back to version ";

    public static void RecordAppInstall(string title, string hardwareId, string device, DateTime startUtc, DateTime endUtc)
    {
        try
        {
            var installs = ReadAppInstalls();
            installs.Add(new AppInstall
            {
                StartUtc = startUtc,
                EndUtc = endUtc,
                Title = title,
                HardwareId = hardwareId,
                Device = device,
            });
            Directory.CreateDirectory(Path.GetDirectoryName(AppInstallsPath)!);
            File.WriteAllText(AppInstallsPath, JsonSerializer.Serialize(installs));
        }
        catch (Exception)
        {
            // Losing the note must never fail an install that worked.
        }
    }

    private static List<AppInstall> ReadAppInstalls()
    {
        try
        {
            if (File.Exists(AppInstallsPath))
                return JsonSerializer.Deserialize<List<AppInstall>>(File.ReadAllText(AppInstallsPath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    /// <summary>
    /// Windows logs a driver installation without saying which program asked for it. An entry is
    /// System Mania's when it was logged while System Mania was installing an update for that device.
    /// </summary>
    private static bool MarkAppInstalls(List<HistoryRecord> records)
    {
        var installs = ReadAppInstalls();
        if (installs.Count == 0) return false;

        bool changed = false;
        foreach (var record in records.Where(r => !r.ViaSystemMania))
        {
            var install = installs.FirstOrDefault(i =>
                record.WhenUtc >= i.StartUtc.AddSeconds(-5) &&
                record.WhenUtc <= i.EndUtc.AddSeconds(60) &&
                IsSameDevice(record, i));
            if (install == null) continue;

            record.ViaSystemMania = true;
            record.UpdateTitle = install.Title;
            changed = true;
        }
        return changed;
    }

    private static bool IsSameDevice(HistoryRecord record, AppInstall install)
    {
        // A device's instance ID begins with its hardware ID, e.g. PCI\VEN_8086&DEV_A71D&…
        if (install.HardwareId.Length > 0 &&
            record.DeviceId.StartsWith(install.HardwareId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (install.Device.Length > 0 &&
            record.DeviceName.Equals(install.Device, StringComparison.OrdinalIgnoreCase))
            return true;
        // Nothing to identify the device by: the time window alone has to do.
        return install.HardwareId.Length == 0 && install.Device.Length == 0;
    }

    // ---------- Turning raw records into per-driver histories ----------

    private static List<DriverHistoryItem> Build(List<HistoryRecord> records)
    {
        var items = new List<DriverHistoryItem>();

        // Identical devices (e.g. several USB hubs) share one row per driver package.
        foreach (var group in records.GroupBy(r => (r.DeviceName, r.Package), TupleComparer.Instance))
        {
            var steps = new List<HistoryStep>();
            foreach (var device in group.GroupBy(r => r.DeviceId, StringComparer.OrdinalIgnoreCase))
            {
                string? lastVersion = null;
                foreach (var record in device.OrderBy(r => r.WhenUtc))
                {
                    bool ok = record.Status is "" or "0x0";
                    // Windows re-applies the same driver often (restarts, re-plugging); only a
                    // change of version, or a failure, is worth a line.
                    // A reinstall made through System Mania is kept, since the user asked for it.
                    if (ok && record.Version == lastVersion && !record.ViaSystemMania) continue;

                    steps.Add(new HistoryStep
                    {
                        When = record.WhenUtc.ToLocalTime(),
                        IsUpdate = ok && lastVersion != null,
                        Version = record.Version,
                        PreviousVersion = ok ? lastVersion ?? "" : "",
                        DriverDate = record.DriverDate,
                        Provider = record.Provider,
                        Inf = record.Inf,
                        Inbox = record.Inbox,
                        Succeeded = ok,
                        Status = record.Status,
                        ViaSystemMania = record.ViaSystemMania,
                        UpdateTitle = record.UpdateTitle,
                        PackageId = record.PackageId,
                    });
                    if (ok) lastVersion = record.Version;
                }
            }

            // The same change on several identical devices is one step.
            steps = steps
                .GroupBy(s => (s.Version, s.PreviousVersion, s.Succeeded, s.When.ToString("yyyyMMddHHmm")))
                .Select(g => g.FirstOrDefault(s => s.ViaSystemMania) ?? g.First())
                .OrderByDescending(s => s.When)
                .ToList();
            if (steps.Count == 0) continue;

            var first = group.First();
            var latestOk = steps.FirstOrDefault(s => s.Succeeded) ?? steps[0];
            var item = new DriverHistoryItem
            {
                DeviceName = first.DeviceName,
                Category = first.Category,
                Package = first.Package,
                Provider = latestOk.Provider,
                CurrentVersion = latestOk.Version,
                UpdateCount = steps.Count(s => s.IsUpdate),
                LastChange = steps[0].When,
            };
            item.Steps.AddRange(steps);
            item.DeviceIds.AddRange(group.Select(r => r.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase));

            // Earlier versions Windows still holds can be installed again: offer each once, on
            // its most recent entry. Not for devices that are no longer connected.
            if (first.Category != NotConnected)
            {
                var offered = new HashSet<string> { item.CurrentVersion };
                foreach (var step in steps.Where(s => s.Succeeded))
                {
                    if (!offered.Add(step.Version)) continue;
                    step.StoredInf = DriverRollback.FindStored(item.Package, step.PackageId, step.Version) ?? "";
                }
            }
            items.Add(item);
        }
        return items;
    }

    private sealed class TupleComparer : IEqualityComparer<(string, string)>
    {
        public static readonly TupleComparer Instance = new();
        public bool Equals((string, string) a, (string, string) b) =>
            string.Equals(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, string) v) =>
            HashCode.Combine(v.Item1.ToUpperInvariant(), v.Item2.ToUpperInvariant());
    }

    // ---------- Windows event log ----------

    private static List<HistoryRecord> ReadEventLog()
    {
        var result = new List<HistoryRecord>();
        try
        {
            var query = new EventLogQuery(LogName, PathType.LogName, $"*[System[(EventID={DeviceConfiguredEvent})]]");
            using var reader = new EventLogReader(query);
            for (var ev = reader.ReadEvent(); ev != null; ev = reader.ReadEvent())
            {
                using (ev)
                {
                    if (ev.TimeCreated == null) continue;
                    var data = XElement.Parse(ev.ToXml()).Descendants()
                        .Where(e => e.Name.LocalName == "Data" && e.Attribute("Name") != null)
                        .GroupBy(e => e.Attribute("Name")!.Value)
                        .ToDictionary(g => g.Key, g => g.First().Value.Trim());

                    string Get(string name) => data.TryGetValue(name, out var v) ? v : "";
                    var deviceId = Get("DeviceInstanceId");
                    var version = Get("DriverVersion");
                    if (deviceId.Length == 0 || version.Length == 0) continue;

                    result.Add(new HistoryRecord
                    {
                        DeviceId = deviceId,
                        WhenUtc = ev.TimeCreated.Value.ToUniversalTime(),
                        Inf = Get("DriverName"),
                        Package = PackageName(Get("DriverPackageId"), Get("DriverName")),
                        PackageId = Get("DriverPackageId"),
                        Version = version,
                        DriverDate = NormaliseDate(Get("DriverDate")),
                        Provider = Get("DriverProvider"),
                        Inbox = Get("DriverInbox").Equals("true", StringComparison.OrdinalIgnoreCase),
                        Status = Get("Status"),
                    });
                }
            }
        }
        catch (Exception)
        {
            // Log missing, disabled or unreadable: the saved history still works.
        }
        return result;
    }

    /// <summary>"nvlddmkm.inf_amd64_0a1b2c3d4e5f6789" → "nvlddmkm.inf".</summary>
    private static string PackageName(string packageId, string fallback)
    {
        int cut = packageId.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
        return cut > 0 ? packageId[..(cut + 4)].ToLowerInvariant() : fallback.ToLowerInvariant();
    }

    private static string NormaliseDate(string date) =>
        DateTime.TryParseExact(date, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd") : date;

    /// <summary>Fills in friendly device names and categories for devices currently present.</summary>
    private static void NameDevices(List<HistoryRecord> records)
    {
        var names = new Dictionary<string, (string Name, string Class)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass FROM Win32_PnPEntity");
            using var results = searcher.Get();
            foreach (ManagementObject mo in results)
            {
                using (mo)
                {
                    if (mo["DeviceID"] is string id)
                        names[id] = ((mo["Name"] as string)?.Trim() ?? "", (mo["PNPClass"] as string)?.Trim() ?? "");
                }
            }
        }
        catch (ManagementException) { }

        foreach (var record in records)
        {
            if (names.TryGetValue(record.DeviceId, out var info) && info.Name.Length > 0)
            {
                record.DeviceName = info.Name;
                record.Category = InventoryService.FriendlyClass(info.Class);
            }
            else
            {
                // Device no longer present: show its hardware identity, without the instance suffix.
                int cut = record.DeviceId.LastIndexOf('\\');
                record.DeviceName = cut > 0 ? record.DeviceId[..cut] : record.DeviceId;
                record.Category = NotConnected;
            }
        }
    }

    // ---------- Saved history ----------

    private static List<HistoryRecord> ReadStore()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<List<HistoryRecord>>(File.ReadAllText(StorePath)) ?? new();
        }
        catch (Exception)
        {
            // A damaged file must not block the app; it is rebuilt from the Windows log.
        }
        return new();
    }

    private static void WriteStore(List<HistoryRecord> records)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var temp = StorePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(records));
            File.Move(temp, StorePath, overwrite: true);
        }
        catch (Exception)
        {
            // Not being able to save only means this reading is not kept.
        }
    }
}
