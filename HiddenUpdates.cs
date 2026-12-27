using System.IO;
using System.Text.Json;

namespace SystemMania;

/// <summary>
/// Updates the user has chosen not to see again. Kept by System Mania only: Windows Update's own
/// list is not changed, so nothing here needs administrator rights and it is undone with one click.
/// </summary>
public static class HiddenUpdates
{
    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData", "hidden-updates.json");

    private static HashSet<string>? _ids;

    private static HashSet<string> Ids
    {
        get
        {
            if (_ids != null) return _ids;
            try
            {
                if (File.Exists(StorePath))
                    _ids = new HashSet<string>(
                        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StorePath)) ?? new(),
                        StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception) { }
            return _ids ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static bool Contains(string updateId) => updateId.Length > 0 && Ids.Contains(updateId);

    public static void Set(string updateId, bool hidden)
    {
        if (updateId.Length == 0) return;
        if (hidden) Ids.Add(updateId); else Ids.Remove(updateId);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(Ids.ToList()));
        }
        catch (Exception) { }
    }
}
