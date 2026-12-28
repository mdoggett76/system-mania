using System.IO;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>A registry entry that points at something no longer on the PC.</summary>
public class RegistryIssue
{
    public bool Selected { get; set; } = true;
    public string Category { get; set; } = "";
    public string Entry { get; set; } = "";
    public string Problem { get; set; } = "";
    public string Hive { get; set; } = "";
    public int View { get; set; } = 64;
    public string Key { get; set; } = "";
    /// <summary>The value to remove, or null to remove the whole key.</summary>
    public string? Value { get; set; }
    public string Location => Reg.Display(Hive, View, Key) + (Value != null ? $"  →  {Value}" : "");
}

/// <summary>
/// Looks in the parts of the registry where leftovers of removed programs are both common and
/// safe to judge: each finding names a file or folder that is not there.
/// </summary>
public static class RegistryCheck
{
    public const string Area = "Registry";
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";

    public static List<RegistryIssue> Scan()
    {
        var issues = new List<RegistryIssue>();
        foreach (var (hive, view) in new[] { ("HKCU", 64), ("HKLM", 64), ("HKLM", 32) })
        {
            Try(() => StartupEntries(issues, hive, view, "Run"));
            Try(() => StartupEntries(issues, hive, view, "RunOnce"));
            Try(() => AppPaths(issues, hive, view));
            Try(() => Uninstallers(issues, hive, view));
        }
        Try(() => SharedFiles(issues, 64));
        Try(() => SharedFiles(issues, 32));
        Try(() => ServicePrograms(issues));
        return issues;
    }

    private static void Try(Action scan)
    {
        try { scan(); } catch (Exception) { }
    }

    /// <summary>A program that exists? 32-bit entries may mean SysWOW64 when they say System32.</summary>
    private static (string Path, bool Exists)? Program(string? command, int view)
    {
        var found = CommandPath.Of(command, allowHosts: false);
        if (found is not var (path, exists) || exists || view != 32) return found;
        string system = Environment.SystemDirectory;
        if (path.StartsWith(system, StringComparison.OrdinalIgnoreCase))
        {
            string wow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64") + path[system.Length..];
            if (File.Exists(wow)) return (wow, true);
        }
        return found;
    }

    private static void StartupEntries(List<RegistryIssue> issues, string hive, int view, string name)
    {
        string path = CurrentVersion + name;
        using var root = Reg.Base(hive, view);
        using var key = root.OpenSubKey(path);
        if (key == null) return;
        foreach (var value in key.GetValueNames())
            if (Program(key.GetValue(value)?.ToString(), view) is (var program, false))
                issues.Add(new RegistryIssue
                {
                    Category = "Startup entry", Entry = value, Hive = hive, View = view, Key = path, Value = value,
                    Problem = "Starts a program that is no longer there:  " + program,
                });
    }

    private static void AppPaths(List<RegistryIssue> issues, string hive, int view)
    {
        string path = CurrentVersion + "App Paths";
        using var root = Reg.Base(hive, view);
        using var key = root.OpenSubKey(path);
        if (key == null) return;
        foreach (var name in key.GetSubKeyNames())
        {
            using var app = key.OpenSubKey(name);
            if (Program(app?.GetValue("")?.ToString(), view) is (var program, false))
                issues.Add(new RegistryIssue
                {
                    Category = "Program path", Entry = name, Hive = hive, View = view, Key = path + "\\" + name,
                    Problem = "Tells Windows where to find a program that is no longer there:  " + program,
                });
        }
    }

    /// <summary>Entries in "Installed apps" whose uninstaller and install folder have both gone.</summary>
    private static void Uninstallers(List<RegistryIssue> issues, string hive, int view)
    {
        string path = CurrentVersion + "Uninstall";
        using var root = Reg.Base(hive, view);
        using var key = root.OpenSubKey(path);
        if (key == null) return;
        foreach (var name in key.GetSubKeyNames())
        {
            using var app = key.OpenSubKey(name);
            if (app == null || app.GetValue("SystemComponent") is int and 1) continue;
            string display = app.GetValue("DisplayName") as string ?? "";
            if (display.Length == 0) continue;
            if (Program(app.GetValue("UninstallString") as string, view) is not (var uninstaller, false)) continue;
            string folder = (app.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
            if (folder.Length > 0 && Directory.Exists(folder)) continue;
            issues.Add(new RegistryIssue
            {
                Category = "Installed apps entry", Entry = display, Hive = hive, View = view, Key = path + "\\" + name,
                Problem = "Listed as installed, but its uninstaller is no longer there:  " + uninstaller,
            });
        }
    }

    private static void SharedFiles(List<RegistryIssue> issues, int view)
    {
        string path = CurrentVersion + "SharedDLLs";
        using var root = Reg.Base("HKLM", view);
        using var key = root.OpenSubKey(path);
        if (key == null) return;
        foreach (var value in key.GetValueNames())
            if (Program("\"" + value + "\"", view) is (var file, false))
                issues.Add(new RegistryIssue
                {
                    Category = "Shared file", Entry = Path.GetFileName(value), Hive = "HKLM", View = view, Key = path, Value = value,
                    Problem = "Counts the programs using a file that is no longer there:  " + file,
                });
    }

    /// <summary>Services (not drivers) whose program has gone. Not ticked by default: look before removing.</summary>
    private static void ServicePrograms(List<RegistryIssue> issues)
    {
        const string path = @"SYSTEM\CurrentControlSet\Services";
        using var key = Registry.LocalMachine.OpenSubKey(path);
        if (key == null) return;
        foreach (var name in key.GetSubKeyNames())
        {
            using var service = key.OpenSubKey(name);
            if (service?.GetValue("Type") is not int type || (type & 0x30) == 0) continue; // own-process and shared services only
            if (Program(service.GetValue("ImagePath") as string, 64) is not (var program, false)) continue;
            issues.Add(new RegistryIssue
            {
                Selected = false,
                Category = "Service", Entry = service.GetValue("DisplayName") as string is { Length: > 0 } d && !d.StartsWith('@') ? d : name,
                Hive = "HKLM", View = 64, Key = path + "\\" + name,
                Problem = "A service whose program is no longer there:  " + program,
            });
        }
    }

    /// <summary>
    /// Removes the chosen entries, keeping what is needed to put each back. Returns how many
    /// were removed and the problems met.
    /// </summary>
    public static (int Removed, List<string> Problems) Remove(List<RegistryIssue> issues)
    {
        var entry = new ChangeEntry { Area = Area };
        var problems = new List<string>();
        var lines = new List<string>();
        foreach (var issue in issues)
        {
            try
            {
                entry.Undo.Add(issue.Value != null
                    ? Reg.DeleteValue(issue.Hive, issue.View, issue.Key, issue.Value)
                    : Reg.DeleteKey(issue.Hive, issue.View, issue.Key));
                lines.Add($"{issue.Category}: {issue.Entry}\n    {issue.Location}");
            }
            catch (Exception ex)
            {
                string problem = Reg.Friendly(ex);
                if (!problems.Contains(problem)) problems.Add(problem);
            }
        }
        if (entry.Undo.Count > 0)
        {
            entry.Title = entry.Undo.Count == 1 ? "Removed 1 invalid registry entry" : $"Removed {entry.Undo.Count} invalid registry entries";
            entry.Detail = string.Join("\n", lines);
            ChangeLog.Add(entry);
        }
        return (entry.Undo.Count, problems);
    }
}
