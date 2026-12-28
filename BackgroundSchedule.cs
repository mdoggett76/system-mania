using System.IO;
using System.Text.Json;

namespace SystemMania;

/// <summary>When one background job runs: never, every day, or once a week, at a set time.</summary>
public class JobSchedule
{
    public const string Never = "Never", Daily = "Daily", Weekly = "Weekly";

    public string Frequency { get; set; } = Never;
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;
    public int Hour { get; set; } = 12;
    public int Minute { get; set; }

    public bool Enabled => Frequency is Daily or Weekly;

    /// <summary>The most recent moment (local time) at or before <paramref name="now"/> when the job was due.</summary>
    public DateTime? LastDue(DateTime now)
    {
        if (!Enabled) return null;
        var due = now.Date.AddHours(Hour).AddMinutes(Minute);
        if (Frequency == Weekly) due = due.AddDays(-(((int)now.DayOfWeek - (int)Day + 7) % 7));
        if (due > now) due = due.AddDays(Frequency == Weekly ? -7 : -1);
        return due;
    }

    /// <summary>The next moment (local time) after <paramref name="now"/> when the job is due.</summary>
    public DateTime? NextDue(DateTime now) =>
        LastDue(now) is DateTime last ? last.AddDays(Frequency == Weekly ? 7 : 1) : null;

    public string Describe() => Frequency switch
    {
        Daily => $"Every day at {Hour:00}:{Minute:00}",
        Weekly => $"Every {Day} at {Hour:00}:{Minute:00}",
        _ => "Never",
    };
}

/// <summary>
/// The background service's settings. Kept where both the app (as the user) and the service
/// (as Windows) can read them.
/// </summary>
public class BackgroundSettings
{
    public const string Drivers = "drivers", Disks = "disks", Benchmark = "benchmark";

    public JobSchedule DriverCheck { get; set; } = new();
    public JobSchedule DiskTests { get; set; } = new();
    public JobSchedule Benchmarks { get; set; } = new();
    /// <summary>The installed app. When it disappears (uninstalled), the service removes itself.</summary>
    public string AppPath { get; set; } = "";
    /// <summary>When these settings were saved: a job is never "overdue" from before then.</summary>
    public DateTime SavedUtc { get; set; }

    public bool AnyEnabled => DriverCheck.Enabled || DiskTests.Enabled || Benchmarks.Enabled;

    public JobSchedule For(string job) => job switch { Drivers => DriverCheck, Disks => DiskTests, _ => Benchmarks };

    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SystemMania");
    private static string SettingsPath => Path.Combine(Folder, "schedule.json");
    public static string LogPath => Path.Combine(Folder, "service.log");

    public static bool Exists => File.Exists(SettingsPath);

    public static BackgroundSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<BackgroundSettings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    /// <param name="sameTimetable">True when the timetable itself has not changed, so overdue runs still count.</param>
    public void Save(bool sameTimetable = false)
    {
        if (!sameTimetable) SavedUtc = DateTime.UtcNow;
        Directory.CreateDirectory(Folder);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>What the service has done: when each job last ran and how it went.</summary>
public class BackgroundState
{
    public Dictionary<string, DateTime> LastRunUtc { get; set; } = new();
    public Dictionary<string, string> LastResult { get; set; } = new();

    private static string StatePath => Path.Combine(BackgroundSettings.Folder, "service-state.json");

    public static BackgroundState Load()
    {
        try
        {
            if (File.Exists(StatePath))
                return JsonSerializer.Deserialize<BackgroundState>(File.ReadAllText(StatePath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(BackgroundSettings.Folder);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>True when the job's time has come round since it last ran (and since the schedule was set).</summary>
    public bool IsDue(string job, BackgroundSettings settings, DateTime nowLocal)
    {
        if (settings.For(job).LastDue(nowLocal) is not DateTime due) return false;
        var since = settings.SavedUtc;
        if (LastRunUtc.TryGetValue(job, out var ran) && ran > since) since = ran;
        return due.ToUniversalTime() > since;
    }

    public string Describe(string job) =>
        LastRunUtc.TryGetValue(job, out var ran)
            ? $"Last run {ran.ToLocalTime():d MMM yyyy HH:mm} – {(LastResult.TryGetValue(job, out var result) ? result : "finished")}"
            : "Not run yet";
}
