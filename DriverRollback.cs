using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SystemMania;

/// <summary>What the elevated copy of the app is asked to do, and what it reports back.</summary>
public class RollbackRequest
{
    public string InfPath { get; set; } = "";
    public List<string> HardwareIds { get; set; } = new();
    public bool RestorePoint { get; set; }
    public string ResultPath { get; set; } = "";
}

public class RollbackResult
{
    public bool Succeeded { get; set; }
    public bool RestartNeeded { get; set; }
    public bool RestorePointMade { get; set; }
    public string Error { get; set; } = "";
}

/// <summary>
/// Puts an earlier version of a driver back on a device. Windows keeps the driver packages it has
/// installed in its driver store; as long as the earlier package is still there, it can be
/// installed again over a newer one.
/// </summary>
public static class DriverRollback
{
    public const string HelperSwitch = "--install-driver";

    private static string Repository => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "DriverStore", "FileRepository");

    // ---------- Finding an earlier version in Windows' driver store ----------

    /// <summary>
    /// The full path of the stored driver package with this name and version, or null when Windows
    /// no longer holds it (or it is a kind that cannot be installed on its own).
    /// </summary>
    public static string? FindStored(string package, string packageId, string version)
    {
        if (package.Length == 0 || version.Length == 0) return null;
        try
        {
            if (packageId.Length > 0)
            {
                var exact = Path.Combine(Repository, packageId, package);
                if (IsUsable(exact, version)) return exact;
            }
            foreach (var folder in Directory.EnumerateDirectories(Repository, package + "_*"))
            {
                var inf = Path.Combine(folder, package);
                if (IsUsable(inf, version)) return inf;
            }
        }
        catch (Exception)
        {
            // Store unreadable: simply nothing to offer.
        }
        return null;
    }

    private static bool IsUsable(string inf, string version)
    {
        if (!File.Exists(inf)) return false;
        var text = File.ReadAllText(inf);
        var match = Regex.Match(text, @"^\s*DriverVer\s*=\s*[^,\r\n]*,\s*([0-9.]+)",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (!match.Success || !SameVersion(match.Groups[1].Value, version)) return false;
        // Extension packages only add settings to another driver; they are not installed by themselves.
        return !Regex.IsMatch(text, @"^\s*Class\s*=\s*Extension\b|e2f84ce7-8efa-411c-aa69-97454ca4cb57",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
    }

    private static bool SameVersion(string a, string b) =>
        Version.TryParse(a, out var va) && Version.TryParse(b, out var vb)
            ? va.Equals(vb)
            : a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Hardware IDs of the given devices that are present now, most specific first.</summary>
    public static List<string> HardwareIdsOf(IEnumerable<string> deviceInstanceIds)
    {
        var wanted = new HashSet<string>(deviceInstanceIds, StringComparer.OrdinalIgnoreCase);
        var ids = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT DeviceID, HardwareID FROM Win32_PnPEntity");
            using var results = searcher.Get();
            foreach (ManagementObject mo in results)
            {
                using (mo)
                {
                    if (mo["DeviceID"] is not string id || !wanted.Contains(id)) continue;
                    if (mo["HardwareID"] is string[] hardware)
                        foreach (var h in hardware)
                            if (!ids.Contains(h, StringComparer.OrdinalIgnoreCase)) ids.Add(h);
                }
            }
        }
        catch (ManagementException) { }
        return ids;
    }

    // ---------- Installing ----------

    /// <summary>
    /// Installs the stored package on the devices with these hardware IDs. Needs administrator
    /// rights, so unless the app already has them it starts an elevated copy of itself to do
    /// the work (Windows asks the user to allow it) and waits for the answer.
    /// </summary>
    public static async Task<RollbackResult> InstallAsync(string infPath, List<string> hardwareIds, bool restorePoint)
    {
        var request = new RollbackRequest { InfPath = infPath, HardwareIds = hardwareIds, RestorePoint = restorePoint };
        if (UpdateService.IsElevated) return await Task.Run(() => Run(request));

        var folder = Path.Combine(Path.GetTempPath(), "SystemMania");
        Directory.CreateDirectory(folder);
        var requestPath = Path.Combine(folder, $"rollback-{Guid.NewGuid():N}.json");
        request.ResultPath = Path.ChangeExtension(requestPath, ".result.json");
        try
        {
            File.WriteAllText(requestPath, JsonSerializer.Serialize(request));
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"{HelperSwitch} \"{requestPath}\"",
            });
            if (process == null) return new RollbackResult { Error = "The installer could not be started." };
            await process.WaitForExitAsync();

            if (File.Exists(request.ResultPath))
                return JsonSerializer.Deserialize<RollbackResult>(File.ReadAllText(request.ResultPath))
                       ?? new RollbackResult { Error = "The installer gave no result." };
            return new RollbackResult { Error = $"The installer stopped without a result (code {process.ExitCode})." };
        }
        catch (Win32Exception)
        {
            return new RollbackResult { Error = "Administrator rights were not granted, so nothing was changed." };
        }
        finally
        {
            try { File.Delete(requestPath); File.Delete(request.ResultPath); } catch (Exception) { }
        }
    }

    /// <summary>Entry point of the elevated copy: reads the request, does it, writes the result.</summary>
    public static int RunHelper(string requestPath)
    {
        RollbackResult result;
        string resultPath = "";
        try
        {
            var request = JsonSerializer.Deserialize<RollbackRequest>(File.ReadAllText(requestPath))!;
            resultPath = request.ResultPath;
            result = Run(request);
        }
        catch (Exception ex)
        {
            result = new RollbackResult { Error = ex.Message };
        }
        try
        {
            if (resultPath.Length > 0) File.WriteAllText(resultPath, JsonSerializer.Serialize(result));
        }
        catch (Exception) { }
        return result.Succeeded ? 0 : 1;
    }

    private static RollbackResult Run(RollbackRequest request)
    {
        var result = new RollbackResult();

        // Only ever install something Windows itself already holds in its driver store.
        var inf = Path.GetFullPath(request.InfPath);
        if (!inf.StartsWith(Repository + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !inf.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || !File.Exists(inf))
        {
            result.Error = "That driver package is not in Windows' driver store.";
            return result;
        }
        if (request.HardwareIds.Count == 0)
        {
            result.Error = "The device is not connected.";
            return result;
        }

        if (request.RestorePoint)
            result.RestorePointMade = InventoryService.TryCreateRestorePoint("System Mania – before driver rollback");

        int lastError = 0;
        foreach (var hardwareId in request.HardwareIds)
        {
            if (UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, hardwareId, inf, InstallFlagForce, out bool restart))
            {
                result.Succeeded = true;
                result.RestartNeeded = restart;
                return result;
            }
            lastError = Marshal.GetLastWin32Error();
            if (lastError == ErrorAccessDenied) break; // no ID will do better
            // Otherwise this ID is not one the package names (or no device has it): try the next.
        }

        result.Error = lastError switch
        {
            ErrorAccessDenied => "Administrator rights are needed to install a driver.",
            ErrorNoSuchDevInst or ErrorNoMoreItems =>
                "That driver package does not support this device as it is connected now.",
            _ => new Win32Exception(lastError).Message + $" (0x{lastError:X8})",
        };
        return result;
    }

    private const uint InstallFlagForce = 0x1; // install even though the current driver is newer
    private const int ErrorAccessDenied = 5;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorNoSuchDevInst = unchecked((int)0xE000020B);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true,
        EntryPoint = "UpdateDriverForPlugAndPlayDevicesW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr parentWindow, string hardwareId,
        string fullInfPath, uint installFlags, [MarshalAs(UnmanagedType.Bool)] out bool rebootRequired);
}
