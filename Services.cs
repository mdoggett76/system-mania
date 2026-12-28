using System.Diagnostics;
using System.IO;
using System.Management;

namespace SystemMania;

public class ServiceInfo
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Auto, Manual, Disabled (or Boot / System for drivers).</summary>
    public string StartMode { get; set; } = "";
    public bool Delayed { get; set; }
    public bool Running { get; set; }
    public string Command { get; set; } = "";
    public string Program { get; set; } = "";
    public string Company { get; set; } = "";
    public bool IsMicrosoft => Company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    public string StartText => StartMode switch
    {
        "Auto" => Delayed ? "Automatic (delayed)" : "Automatic",
        "Manual" => "Manual",
        "Disabled" => "Disabled",
        _ => StartMode,
    };
    public string StateText => Running ? "Running" : "Stopped";
}

/// <summary>Reads Windows services and changes how they start.</summary>
public static class Services
{
    public static List<ServiceInfo> Read()
    {
        var list = new List<ServiceInfo>();
        using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_Service");
        foreach (var o in searcher.Get())
        {
            var s = new ServiceInfo
            {
                Name = o["Name"] as string ?? "",
                DisplayName = o["DisplayName"] as string ?? "",
                Description = o["Description"] as string ?? "",
                StartMode = o["StartMode"] as string ?? "",
                Running = (o["State"] as string) == "Running",
                Command = o["PathName"] as string ?? "",
            };
            try { s.Delayed = o["DelayedAutoStart"] is bool delayed && delayed; } catch (ManagementException) { }
            s.Program = CommandPath.Of(s.Command)?.Path ?? "";
            try
            {
                if (s.Program.Length > 0 && File.Exists(s.Program))
                    s.Company = FileVersionInfo.GetVersionInfo(s.Program).CompanyName ?? "";
            }
            catch (Exception) { }
            list.Add(s);
        }
        return list.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Sets how a service starts. Returns null on success, otherwise the problem.</summary>
    public static string? Configure(string name, string mode, bool delayed)
    {
        string start = mode switch
        {
            "Auto" => delayed ? "delayed-auto" : "auto",
            "Manual" => "demand",
            "Disabled" => "disabled",
            _ => "",
        };
        if (start.Length == 0) return $"A service cannot be set to start as “{mode}”.";
        return Tool.Run("sc.exe", "config", name, "start=", start);
    }

    public static string? Start(string name)
    {
        string? problem = Tool.Run("sc.exe", "start", name);
        return problem == Reg.NeedsAdmin ? problem : null; // "already running" and the like are not failures
    }

    public static void Stop(string name) => Tool.Run("sc.exe", "stop", name);

    /// <summary>
    /// Changes how a service starts (and optionally stops it now), and records the change.
    /// Returns null on success, otherwise the problem; nothing is recorded when it fails.
    /// </summary>
    public static string? Change(ServiceInfo service, string mode, bool delayed, bool stopNow, string area, string title, string detail)
    {
        var undo = new UndoStep
        {
            Type = "Service", Service = service.Name, StartMode = service.StartMode,
            Delayed = service.Delayed, WasRunning = service.Running && stopNow,
        };
        string? problem = Configure(service.Name, mode, delayed);
        if (problem != null) return problem;
        if (stopNow && service.Running) Stop(service.Name);
        ChangeLog.Add(new ChangeEntry { Area = area, Title = title, Detail = detail, Undo = { undo } });
        return null;
    }
}

/// <summary>Works out which program a command line starts.</summary>
public static class CommandPath
{
    private static readonly string[] Extensions =
        { ".exe", ".dll", ".bat", ".cmd", ".com", ".scr", ".msi", ".vbs", ".js", ".ps1", ".cpl", ".sys", ".lnk", ".ocx" };

    /// <summary>Programs that only run something else; the entry cannot be judged by them.</summary>
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "rundll32.exe", "regsvr32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "msiexec.exe", "wscript.exe",
        "cscript.exe", "mshta.exe", "explorer.exe", "conhost.exe", "svchost.exe", "dllhost.exe",
    };

    /// <summary>
    /// The full path of the program in a command line and whether that file exists, or null when
    /// it cannot be told: no full path, a drive that is not connected, or a host such as rundll32.
    /// </summary>
    public static (string Path, bool Exists)? Of(string? command, bool allowHosts = true)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string text = Environment.ExpandEnvironmentVariables(command.Trim());
        if (text.StartsWith(@"\??\")) text = text[4..];
        if (text.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), text[12..]);
        if (text.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase) || text.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
            text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), text);

        string? found = null;
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            if (end > 1) found = text[1..end];
        }
        else
        {
            // Unquoted paths may contain spaces: try each longer stretch until one is a real file.
            var words = text.Split(' ');
            string candidate = "", firstPlausible = "";
            foreach (var word in words)
            {
                candidate = candidate.Length == 0 ? word : candidate + " " + word;
                bool plausible = Extensions.Any(e => candidate.EndsWith(e, StringComparison.OrdinalIgnoreCase));
                if (plausible && firstPlausible.Length == 0) firstPlausible = candidate;
                if (plausible && SafeExists(candidate)) { found = candidate; break; }
            }
            found ??= firstPlausible.Length > 0 ? firstPlausible : null;
        }
        if (found == null) return null;
        found = found.Trim().TrimEnd(',');

        try
        {
            if (!Path.IsPathFullyQualified(found) || found.StartsWith(@"\\")) return null;
            string root = Path.GetPathRoot(found) ?? "";
            if (root.Length == 0 || !Directory.Exists(root)) return null; // drive not connected
            if (!allowHosts && Hosts.Contains(Path.GetFileName(found))) return null;
        }
        catch (Exception) { return null; }
        return (found, SafeExists(found));
    }

    private static bool SafeExists(string path)
    {
        try { return File.Exists(path); } catch (Exception) { return false; }
    }
}
