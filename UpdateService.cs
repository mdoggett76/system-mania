using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SystemMania;

/// <summary>
/// Finds, downloads and installs driver and firmware updates through the Windows Update Agent,
/// the same Microsoft-signed source Windows itself uses.
/// </summary>
public class UpdateService
{
    private const int ServerWindowsUpdate = 2;
    private const int ResultSucceeded = 2;
    private const int ResultSucceededWithErrors = 3;

    private dynamic? _session;

    public static bool IsElevated
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false; // the tests open the screens there too
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    private dynamic Session
    {
        get
        {
            if (_session == null)
            {
                _session = Create("Microsoft.Update.Session");
                _session.ClientApplicationID = "System Mania";
            }
            return _session;
        }
    }

    /// <summary>Searches for driver and firmware updates that apply to this machine.</summary>
    public List<AvailableUpdate> Search()
    {
        var found = new Dictionary<string, AvailableUpdate>(StringComparer.OrdinalIgnoreCase);

        // Recommended drivers, then the ones Windows lists under "Optional updates".
        RunSearch("IsInstalled=0 and IsHidden=0 and Type='Driver'", found, required: true);
        RunSearch("IsInstalled=0 and IsHidden=0 and Type='Driver' and DeploymentAction='OptionalInstallation'",
            found, required: false);

        // An update Windows has already installed successfully, yet offers again, did not stay
        // installed: say so instead of presenting it as new.
        var installed = InstalledBefore();
        foreach (var update in found.Values)
        {
            if (!installed.TryGetValue(update.UpdateId, out var when)) continue;
            update.InstalledBefore = when;
            update.State = AvailableUpdate.OfferedAgain;
        }

        return found.Values
            .OrderBy(u => u.IsFirmware ? 0 : 1)
            .ThenBy(u => u.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Updates in Windows Update's history that were installed successfully, with the latest time of each.</summary>
    private Dictionary<string, DateTime> InstalledBefore()
    {
        var result = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            dynamic searcher = Session.CreateUpdateSearcher();
            int total = searcher.GetTotalHistoryCount();
            if (total == 0) return result;
            dynamic history = searcher.QueryHistory(0, Math.Min(total, 500));
            int count = history.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic entry = history.Item(i);
                // Operation 1 = installation; ResultCode 2 = succeeded.
                if ((int)entry.Operation != 1 || (int)entry.ResultCode != 2) continue;
                string id = (string)entry.UpdateIdentity.UpdateID;
                DateTime when = ((DateTime)entry.Date).ToLocalTime();
                if (!result.TryGetValue(id, out var known) || when > known) result[id] = when;
            }
        }
        catch (Exception)
        {
            // History unavailable: updates are simply shown as available.
        }
        return result;
    }

    private void RunSearch(string criteria, Dictionary<string, AvailableUpdate> found, bool required)
    {
        dynamic result;
        try
        {
            dynamic searcher = Session.CreateUpdateSearcher();
            try
            {
                searcher.ServerSelection = ServerWindowsUpdate;
                result = searcher.Search(criteria);
            }
            catch (COMException) when (required)
            {
                // Managed PCs may block direct Windows Update access; use the configured server.
                searcher = Session.CreateUpdateSearcher();
                result = searcher.Search(criteria);
            }
        }
        catch (COMException) when (!required)
        {
            return;
        }

        dynamic updates = result.Updates;
        int count = updates.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic u = updates.Item(i);
            var update = Convert(u);
            if (update.UpdateId.Length > 0 && !found.ContainsKey(update.UpdateId))
                found[update.UpdateId] = update;
        }
    }

    private static AvailableUpdate Convert(dynamic u)
    {
        var update = new AvailableUpdate { Com = u };
        update.UpdateId = Try(() => (string)u.Identity.UpdateID) ?? "";
        update.Title = Try(() => (string)u.Title) ?? "";
        update.Description = Try(() => (string)u.Description) ?? "";
        update.ReleaseNotes = Try(() => (string)u.ReleaseNotes) ?? "";
        update.SupportUrl = Try(() => (string)u.SupportUrl) ?? "";
        update.DriverClass = Try(() => (string)u.DriverClass) ?? "";
        update.Provider = Try(() => (string)u.DriverProvider) ?? "";
        update.Manufacturer = Try(() => (string)u.DriverManufacturer) ?? "";
        update.Model = Try(() => (string)u.DriverModel) ?? "";
        update.HardwareId = Try(() => (string)u.DriverHardwareID) ?? "";
        update.DriverDate = TryValue(() => (DateTime)u.DriverVerDate);
        update.SizeBytes = TryValue(() => (long)System.Convert.ToInt64(u.MaxDownloadSize)) ?? 0;
        update.MayRequireReboot = TryValue(() => (int)u.InstallationBehavior.RebootBehavior != 0) ?? false;

        try
        {
            dynamic urls = u.MoreInfoUrls;
            int n = urls.Count;
            for (int i = 0; i < n; i++)
            {
                string url = urls.Item(i);
                if (!string.IsNullOrWhiteSpace(url)) update.MoreInfoUrls.Add(url);
            }
        }
        catch (Exception) { }

        return update;
    }

    /// <summary>Marks inventory rows that have an update and records the installed version on each update.</summary>
    public static void Match(IEnumerable<InventoryItem> inventory, IEnumerable<AvailableUpdate> updates)
    {
        var items = inventory.ToList();
        foreach (var item in items)
            item.Status = item.ManufacturerStatus.Length > 0 ? item.ManufacturerStatus
                : item.Trackable ? "No update found"
                : "Check manufacturer";

        foreach (var update in updates)
        {
            if (update.IsManufacturer || update.HardwareId.Length == 0) continue;
            foreach (var item in items.Where(i => i.HardwareIds.Contains(update.HardwareId)))
            {
                item.Status = "Update available";
                if (update.MatchedDevice.Length == 0)
                {
                    update.MatchedDevice = item.Name;
                    // Extension INFs are versioned separately from the device's base driver,
                    // so the base driver's version would be a misleading comparison.
                    if (!update.DriverClass.Equals("Extension", StringComparison.OrdinalIgnoreCase))
                        update.InstalledVersion = item.Version;
                }
            }
        }
    }

    /// <summary>Downloads and installs the given updates one at a time. Requires elevation.</summary>
    public InstallOutcome DownloadAndInstall(IReadOnlyList<AvailableUpdate> updates, IProgress<string> progress)
    {
        int succeeded = 0, failed = 0;
        bool reboot = false;
        var messages = new List<string>();

        for (int i = 0; i < updates.Count; i++)
        {
            var update = updates[i];
            var prefix = $"({i + 1} of {updates.Count}) ";
            try
            {
                var startedUtc = DateTime.UtcNow;
                dynamic com = update.Com!;
                if (!(bool)com.EulaAccepted) com.AcceptEula();

                dynamic collection = Create("Microsoft.Update.UpdateColl");
                collection.Add(com);

                if (!(bool)com.IsDownloaded)
                {
                    update.State = "Downloading…";
                    progress.Report(prefix + "Downloading " + update.Title);
                    dynamic downloader = Session.CreateUpdateDownloader();
                    downloader.Updates = collection;
                    dynamic download = downloader.Download();
                    int downloadCode = download.ResultCode;
                    if (downloadCode != ResultSucceeded && downloadCode != ResultSucceededWithErrors)
                        throw new InvalidOperationException(
                            $"download failed (0x{(int)download.HResult:X8})");
                }

                update.State = "Installing…";
                progress.Report(prefix + "Installing " + update.Title);
                dynamic installer = Session.CreateUpdateInstaller();
                installer.Updates = collection;
                dynamic install = installer.Install();
                int installCode = install.ResultCode;
                reboot |= (bool)install.RebootRequired;

                if (installCode == ResultSucceeded || installCode == ResultSucceededWithErrors)
                {
                    succeeded++;
                    DriverHistory.RecordAppInstall(update, startedUtc, DateTime.UtcNow);
                    update.State = (bool)install.RebootRequired ? "Installed – restart needed" : "Installed";
                    update.IsSelected = false;
                }
                else
                {
                    throw new InvalidOperationException(
                        $"install failed (0x{(int)install.GetUpdateResult(0).HResult:X8})");
                }
            }
            catch (Exception ex)
            {
                failed++;
                update.State = "Failed";
                messages.Add($"{update.Title}: {Describe(ex)}");
            }
        }

        return new InstallOutcome(succeeded, failed, reboot, messages);
    }

    public static string Describe(Exception ex) =>
        ex is COMException com ? $"{com.Message.Trim()} (0x{com.HResult:X8})".TrimStart() : ex.Message;

    private static dynamic Create(string progId)
    {
        var type = Type.GetTypeFromProgID(progId)
            ?? throw new InvalidOperationException("Windows Update Agent is not available on this PC.");
        return Activator.CreateInstance(type)!;
    }

    private static string? Try(Func<string> get)
    {
        try { return get(); } catch (Exception) { return null; }
    }

    private static T? TryValue<T>(Func<T> get) where T : struct
    {
        try { return get(); } catch (Exception) { return null; }
    }
}
