using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>One thing to put back when a change is undone.</summary>
public class UndoStep
{
    /// <summary>"RegistryValue", "RegistryKey", "Service" or "Task".</summary>
    public string Type { get; set; } = "";

    // Registry value: what it held before (or that it did not exist).
    public string Hive { get; set; } = "";          // HKCU or HKLM
    public int View { get; set; } = 64;             // 64 or 32
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Existed { get; set; }
    public string ValueKind { get; set; } = "";
    public string Data { get; set; } = "";

    // Registry key: a file exported by reg.exe before the key was removed.
    public string BackupFile { get; set; } = "";

    // Service: how it was set to start, and whether it was running.
    public string Service { get; set; } = "";
    public string StartMode { get; set; } = "";     // Auto, Manual, Disabled
    public bool Delayed { get; set; }
    public bool WasRunning { get; set; }

    // Scheduled task: it was enabled.
    public string TaskPath { get; set; } = "";
}

/// <summary>A change System Mania made to the PC, and how to reverse it.</summary>
public class ChangeEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime WhenUtc { get; set; } = DateTime.UtcNow;
    public string Area { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public List<UndoStep> Undo { get; set; } = new();
    public DateTime? UndoneUtc { get; set; }

    public bool CanUndo => Undo.Count > 0 && UndoneUtc == null;
    public string WhenText => WhenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string StatusText => UndoneUtc is DateTime t ? $"Undone {t.ToLocalTime():d MMM HH:mm}"
        : Undo.Count == 0 ? "Cannot be undone" : "In effect";
}

/// <summary>
/// The record of every change Performance Mania makes, kept so each can be looked up and undone.
/// </summary>
public static class ChangeLog
{
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData");
    private static string StorePath => Path.Combine(Folder, "performance-changes.json");
    public static string BackupFolder => Path.Combine(Folder, "registry-backups");

    public static List<ChangeEntry> Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<List<ChangeEntry>>(File.ReadAllText(StorePath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    private static void Save(List<ChangeEntry> entries)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(StorePath, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void Add(ChangeEntry entry)
    {
        var all = Load();
        all.Add(entry);
        Save(all);
    }

    /// <summary>Reverses a change. Returns null when it worked, otherwise what went wrong.</summary>
    public static string? UndoChange(Guid id)
    {
        var all = Load();
        var entry = all.FirstOrDefault(e => e.Id == id);
        if (entry == null) return "That change is no longer in the history.";
        if (!entry.CanUndo) return "That change cannot be undone.";

        var problems = new List<string>();
        foreach (var step in entry.Undo.AsEnumerable().Reverse())
        {
            try
            {
                string? problem = step.Type switch
                {
                    "RegistryValue" => Reg.Restore(step),
                    "RegistryKey" => Reg.Import(step),
                    "Service" => Services.Configure(step.Service, step.StartMode, step.Delayed)
                                 ?? (step.WasRunning ? Services.Start(step.Service) : null),
                    "Task" => Tool.Run("schtasks.exe", "/Change", "/TN", step.TaskPath, "/ENABLE"),
                    "Power" => PowerPlans.Undo(step),
                    _ => "Unknown kind of change.",
                };
                if (problem != null) problems.Add(problem);
            }
            catch (Exception ex)
            {
                problems.Add(Reg.Friendly(ex));
            }
        }
        if (problems.Count > 0) return string.Join("  ", problems.Distinct());

        entry.UndoneUtc = DateTime.UtcNow;
        Save(all);
        return null;
    }
}

/// <summary>Runs a Windows command-line tool quietly.</summary>
public static class Tool
{
    /// <summary>Returns null when the tool reports success, otherwise its message.</summary>
    public static string? Run(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit(60000);
        if (process.ExitCode == 0) return null;
        string text = (error.Result + " " + output.Result).Trim();
        if (text.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || process.ExitCode == 5)
            return Reg.NeedsAdmin;
        return text.Length > 0 ? string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            : $"{exe} failed (code {process.ExitCode}).";
    }
}

/// <summary>Registry reading and writing with a note of what was there before.</summary>
public static class Reg
{
    public const string NeedsAdmin = "Administrator rights are needed for this change. Restart System Mania as administrator and try again.";

    public static string Friendly(Exception ex) =>
        ex is UnauthorizedAccessException or System.Security.SecurityException ? NeedsAdmin : ex.Message;

    public static RegistryKey Base(string hive, int view) => RegistryKey.OpenBaseKey(
        hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
        view == 32 ? RegistryView.Registry32 : RegistryView.Registry64);

    /// <summary>The key's full name as people write it, e.g. HKLM\SOFTWARE\… (32-bit).</summary>
    public static string Display(string hive, int view, string key) =>
        $"{hive}\\{key}" + (view == 32 ? "  (32-bit programs)" : "");

    /// <summary>Notes a value as it is now, so it can be put back.</summary>
    public static UndoStep Snapshot(string hive, int view, string key, string name)
    {
        var step = new UndoStep { Type = "RegistryValue", Hive = hive, View = view, Key = key, Name = name };
        using var root = Base(hive, view);
        using var k = root.OpenSubKey(key);
        var value = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (k == null || value == null) return step;
        step.Existed = true;
        var kind = k.GetValueKind(name);
        step.ValueKind = kind.ToString();
        step.Data = value switch
        {
            byte[] bytes => Convert.ToBase64String(bytes),
            string[] lines => string.Join("\0", lines),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        };
        return step;
    }

    public static string? Restore(UndoStep step)
    {
        using var root = Base(step.Hive, step.View);
        if (!step.Existed)
        {
            using var existing = root.OpenSubKey(step.Key, writable: true);
            existing?.DeleteValue(step.Name, throwOnMissingValue: false);
            return null;
        }
        using var key = root.CreateSubKey(step.Key, writable: true);
        var kind = Enum.Parse<RegistryValueKind>(step.ValueKind);
        object data = kind switch
        {
            RegistryValueKind.Binary or RegistryValueKind.None => Convert.FromBase64String(step.Data),
            RegistryValueKind.MultiString => step.Data.Length == 0 ? Array.Empty<string>() : step.Data.Split('\0'),
            RegistryValueKind.DWord => unchecked((int)long.Parse(step.Data)),
            RegistryValueKind.QWord => long.Parse(step.Data),
            _ => step.Data,
        };
        key.SetValue(step.Name, data, kind);
        return null;
    }

    /// <summary>Sets a value, returning how to put the old one back.</summary>
    public static UndoStep Set(string hive, int view, string key, string name, object data, RegistryValueKind kind)
    {
        var before = Snapshot(hive, view, key, name);
        using var root = Base(hive, view);
        using var k = root.CreateSubKey(key, writable: true);
        k.SetValue(name, data, kind);
        return before;
    }

    /// <summary>Removes a value, returning how to put it back.</summary>
    public static UndoStep DeleteValue(string hive, int view, string key, string name)
    {
        var before = Snapshot(hive, view, key, name);
        using var root = Base(hive, view);
        using var k = root.OpenSubKey(key, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
        return before;
    }

    /// <summary>Exports a key and everything under it to a file, then removes it.</summary>
    public static UndoStep DeleteKey(string hive, int view, string key)
    {
        Directory.CreateDirectory(ChangeLog.BackupFolder);
        string file = Path.Combine(ChangeLog.BackupFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.reg");
        string? problem = Tool.Run("reg.exe", "export", $"{hive}\\{key}", file, "/y", view == 32 ? "/reg:32" : "/reg:64");
        if (problem != null || !File.Exists(file))
            throw new InvalidOperationException("The key could not be backed up, so it was left alone. " + problem);
        using var root = Base(hive, view);
        root.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        return new UndoStep { Type = "RegistryKey", Hive = hive, View = view, Key = key, BackupFile = file };
    }

    public static string? Import(UndoStep step)
    {
        if (!File.Exists(step.BackupFile)) return "The backup of that registry key is no longer on this PC.";
        return Tool.Run("reg.exe", "import", step.BackupFile, step.View == 32 ? "/reg:32" : "/reg:64");
    }
}
