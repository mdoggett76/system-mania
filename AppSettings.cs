using System.IO;
using System.Text.Json;

namespace SystemMania;

/// <summary>The user's choices that are not tied to one tool: theme, alerts, mini monitor.</summary>
public class AppSettings
{
    public string Theme { get; set; } = "windows";

    // Resource hog alerts
    public bool AlertsOn { get; set; } = true;
    public int AlertCpuPercent { get; set; } = 25;
    public int AlertMinutes { get; set; } = 5;
    public int AlertMemoryGB { get; set; } = 0; // 0 = a quarter of the PC's memory
    public List<string> AlertIgnore { get; set; } = new();

    // Mini monitor
    /// <summary>The panel of tools down the left stays in view; unpinned, it slides away to a bar.</summary>
    public bool NavPinned { get; set; } = true;
    public bool MiniMonitor { get; set; }
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }

    /// <summary>Profiles the user has saved (the three built-in ones are not stored).</summary>
    public List<Profile> Profiles { get; set; } = new();

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData");
    private static string FilePath => Path.Combine(Folder, "settings.json");

    private static AppSettings? _current;
    private static readonly object Gate = new();

    public static AppSettings Current
    {
        get
        {
            lock (Gate)
            {
                if (_current != null) return _current;
                try
                {
                    if (File.Exists(FilePath))
                        _current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                }
                catch (Exception) { }
                return _current ??= new AppSettings();
            }
        }
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception) { }
        }
    }
}
