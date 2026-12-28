using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>
/// Installs, updates and removes the background service. The service runs from its own copy of
/// the program under Program Files, where only administrators can change files: a service that
/// runs as Windows must never run from a folder an ordinary program could write to. It also
/// means the service never holds the installed app's files open when the app updates itself.
/// </summary>
public static class ServiceInstaller
{
    public static string InstallFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "System Mania Service");
    private static string ServiceExe => Path.Combine(InstallFolder, "SystemMania.exe");

    public static bool Installed
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ManiaService.Name);
                return key != null;
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>The version of the service's copy of the program, or "" when there is none.</summary>
    private static string InstalledVersion
    {
        get
        {
            try { return File.Exists(ServiceExe) ? FileVersionInfo.GetVersionInfo(ServiceExe).ProductVersion ?? "" : ""; }
            catch (Exception) { return ""; }
        }
    }

    private static string RunningVersion =>
        FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion ?? "";

    public static bool UpToDate => Installed && InstalledVersion == RunningVersion;

    /// <summary>Is the service running? Asked of Windows, so it works without administrator rights.</summary>
    public static bool Running
    {
        get
        {
            try
            {
                using var searcher = new System.Management.ManagementObjectSearcher(
                    $"SELECT State FROM Win32_Service WHERE Name='{ManiaService.Name}'");
                foreach (var o in searcher.Get()) return (o["State"] as string) == "Running";
            }
            catch (Exception) { }
            return false;
        }
    }

    private static void StopAndWait()
    {
        if (!Installed) return;
        Services.Stop(ManiaService.Name);
        for (int i = 0; i < 40 && Running; i++) Thread.Sleep(500);
    }

    /// <summary>
    /// Installs the service, or brings its copy of the program up to this version, and starts it.
    /// Needs administrator rights. Returns null on success, otherwise the problem.
    /// </summary>
    public static string? InstallOrUpdate()
    {
        if (!UpdateService.IsElevated) return Reg.NeedsAdmin;
        try
        {
            StopAndWait();
            CopyFolder(AppContext.BaseDirectory, InstallFolder);

            if (!Installed)
            {
                string? problem = Tool.Run("sc.exe", "create", ManiaService.Name,
                    "binPath=", $"\"{ServiceExe}\" {ManiaService.Switch}",
                    "start=", "delayed-auto", "DisplayName=", "System Mania Background Service");
                if (problem != null) return problem;
                Tool.Run("sc.exe", "description", ManiaService.Name,
                    "Checks for new drivers and runs disk speed tests and benchmarks at the times set in System Mania.");
            }
            return Services.Start(ManiaService.Name);
        }
        catch (Exception ex)
        {
            return Reg.Friendly(ex);
        }
    }

    /// <summary>Stops and removes the service and its files. Returns null on success.</summary>
    public static string? Remove()
    {
        if (!Installed && !Directory.Exists(InstallFolder)) return null;
        if (!UpdateService.IsElevated) return Reg.NeedsAdmin;
        try
        {
            StopAndWait();
            if (Installed)
            {
                string? problem = Tool.Run("sc.exe", "delete", ManiaService.Name);
                if (problem != null) return problem;
            }
            if (Directory.Exists(InstallFolder)) Directory.Delete(InstallFolder, recursive: true);
            return null;
        }
        catch (Exception ex)
        {
            return Reg.Friendly(ex);
        }
    }

    /// <summary>
    /// Run when the app starts with administrator rights: after the app has updated itself, the
    /// service's copy is brought up to the same version.
    /// </summary>
    public static void KeepCurrent()
    {
        try
        {
            if (!UpdateService.IsElevated || !Installed) return;
            var settings = BackgroundSettings.Load();
            // The app has moved (installed somewhere else): follow it, so the service does not think it has gone.
            string here = Environment.ProcessPath ?? "";
            if (here.Length > 0 && !File.Exists(settings.AppPath))
            {
                settings.AppPath = here;
                settings.Save(sameTimetable: true);
            }
            if (!settings.AnyEnabled) return;
            if (!UpToDate) InstallOrUpdate();
            else if (!Running) Services.Start(ManiaService.Name);
        }
        catch (Exception) { }
    }

    /// <summary>
    /// Called while System Mania is being uninstalled. Removing a service needs administrator
    /// rights, so Windows asks; if that is refused, the service notices the app has gone and
    /// removes itself within the hour.
    /// </summary>
    public static void RemoveOnUninstall()
    {
        try
        {
            if (!Installed) return;
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"/c sc stop {ManiaService.Name} & ping -n 6 127.0.0.1 >nul & sc delete {ManiaService.Name} & " +
                            $"rmdir /s /q \"{InstallFolder}\" & rmdir /s /q \"{BackgroundSettings.Folder}\"",
            });
        }
        catch (Exception) { }
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(from, file);
            wanted.Add(relative);
            string target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        // Files from an older version that the new one no longer has.
        foreach (var file in Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories))
            if (!wanted.Contains(Path.GetRelativePath(to, file)))
                try { File.Delete(file); } catch (Exception) { }
    }
}
