using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SystemMania;

/// <summary>What a drive model is rated at by its maker: sequential read and write, MB/s.</summary>
public record DriveRating(string Name, double Read, double Write, bool FromUser);

/// <summary>
/// Rated speeds by drive model. A list ships with the app; a newer copy is picked up from the
/// project's repository when there is one (so models can be added without a new version); and
/// the user's own figure for a drive always wins.
/// </summary>
public static class DriveRatings
{
    private const string ListUrl = "https://raw.githubusercontent.com/mdoggett76/system-mania/main/drive-ratings.json";

    private sealed class Entry
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("match")] public List<string> Match { get; set; } = new();
        [JsonPropertyName("read")] public double Read { get; set; }
        [JsonPropertyName("write")] public double Write { get; set; }
    }

    private sealed class RatingList
    {
        [JsonPropertyName("version")] public int Version { get; set; }
        [JsonPropertyName("drives")] public List<Entry> Drives { get; set; } = new();
    }

    private sealed class UserRating
    {
        public double Read { get; set; }
        public double Write { get; set; }
    }

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData");
    private static string CachePath => Path.Combine(Folder, "drive-ratings.json");
    private static string UserPath => Path.Combine(Folder, "my-drive-ratings.json");

    private static RatingList? _list;
    private static Dictionary<string, UserRating>? _user;

    private static RatingList List
    {
        get
        {
            if (_list != null) return _list;
            var builtIn = Parse(ReadEmbedded()) ?? new RatingList();
            var cached = File.Exists(CachePath) ? Parse(SafeRead(CachePath)) : null;
            return _list = cached != null && cached.Version > builtIn.Version ? cached : builtIn;
        }
    }

    private static Dictionary<string, UserRating> User
    {
        get
        {
            if (_user != null) return _user;
            try
            {
                if (File.Exists(UserPath))
                    _user = JsonSerializer.Deserialize<Dictionary<string, UserRating>>(File.ReadAllText(UserPath));
            }
            catch (Exception) { }
            return _user ??= new Dictionary<string, UserRating>();
        }
    }

    /// <summary>The rating for a drive, or null when its model is not known and the user has not given one.</summary>
    public static DriveRating? For(string model, string diskKey)
    {
        if (User.TryGetValue(diskKey, out var mine)) return new DriveRating(model, mine.Read, mine.Write, true);

        var name = Normalise(model);
        var best = List.Drives
            .Where(d => d.Match.Count > 0 && d.Read > 0 && d.Match.All(piece => name.Contains(Normalise(piece))))
            .OrderByDescending(d => d.Match.Sum(piece => piece.Length))
            .FirstOrDefault();
        return best == null ? null : new DriveRating(best.Name, best.Read, best.Write, false);
    }

    /// <summary>Records the user's own rated speeds for a drive; zero or less removes them.</summary>
    public static void SetUserRating(string diskKey, double read, double write)
    {
        if (read > 0 && write > 0) User[diskKey] = new UserRating { Read = read, Write = write };
        else User.Remove(diskKey);
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(UserPath, JsonSerializer.Serialize(User));
        }
        catch (Exception) { }
    }

    /// <summary>
    /// Looks for a newer list in the project's repository, at most once a day. Only the list is
    /// fetched; nothing about this PC or its drives is sent. Returns true when a newer one arrived.
    /// </summary>
    public static async Task<bool> RefreshAsync()
    {
        try
        {
            if (File.Exists(CachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CachePath) < TimeSpan.FromDays(1))
                return false;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SystemMania");
            var text = await http.GetStringAsync(ListUrl);
            var fetched = Parse(text);
            if (fetched == null || fetched.Drives.Count == 0) return false;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CachePath, text); // also records that today's check was made
            if (fetched.Version <= List.Version) return false;
            _list = fetched;
            return true;
        }
        catch (Exception)
        {
            return false; // offline, or the list is not published yet: the built-in one is used
        }
    }

    private static string Normalise(string text) =>
        new string(text.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static RatingList? Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RatingList>(json); }
        catch (JsonException) { return null; }
    }

    private static string? SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch (Exception) { return null; }
    }

    private static string? ReadEmbedded()
    {
        using var stream = typeof(DriveRatings).Assembly.GetManifestResourceStream("SystemMania.drive-ratings.json");
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
