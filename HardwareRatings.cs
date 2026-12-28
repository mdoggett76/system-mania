using System.IO;
using System.Management;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SystemMania;

/// <summary>
/// What a part should score in this benchmark. <see cref="Measured"/> is true when the figure
/// comes from real runs of this benchmark and false when it is an estimate.
/// </summary>
public record Expectation(string Part, double Score, bool Measured);

/// <summary>How a score compares with what the part should manage.</summary>
public record ScoreVerdict(bool Ok, string Text);

/// <summary>
/// Expected benchmark scores by processor, graphics card and memory type. A list ships with the
/// app and a newer copy is picked up from the project's repository when there is one.
/// </summary>
public static class HardwareRatings
{
    private const string ListUrl = "https://raw.githubusercontent.com/mdoggett76/system-mania/main/hardware-ratings.json";

    private sealed class Part
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("match")] public List<string> Match { get; set; } = new();
        [JsonPropertyName("single")] public double Single { get; set; }
        [JsonPropertyName("multi")] public double Multi { get; set; }
        [JsonPropertyName("score")] public double Score { get; set; }
        [JsonPropertyName("measured")] public bool Measured { get; set; }
    }

    private sealed class MemoryKind
    {
        [JsonPropertyName("type")] public string Type { get; set; } = "";
        [JsonPropertyName("smbios")] public List<int> Smbios { get; set; } = new();
        [JsonPropertyName("score")] public double Score { get; set; }
        [JsonPropertyName("atMHz")] public double AtMHz { get; set; }
        [JsonPropertyName("measured")] public bool Measured { get; set; }
    }

    private sealed class RatingList
    {
        [JsonPropertyName("version")] public int Version { get; set; }
        [JsonPropertyName("cpus")] public List<Part> Cpus { get; set; } = new();
        [JsonPropertyName("gpus")] public List<Part> Gpus { get; set; } = new();
        [JsonPropertyName("memory")] public List<MemoryKind> Memory { get; set; } = new();
    }

    /// <summary>Words that tell two otherwise identically named parts apart; an entry must account for each one present.</summary>
    private static readonly HashSet<string> Qualifiers = new()
        { "TI", "SUPER", "XT", "XTX", "LAPTOP", "MOBILE", "MAX", "D" };

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData", "hardware-ratings.json");

    private static RatingList? _list;
    private static (int Type, int MHz)? _memory;
    private static bool _memoryRead;

    private static RatingList List
    {
        get
        {
            if (_list != null) return _list;
            var builtIn = Parse(ReadEmbedded()) ?? new RatingList();
            RatingList? cached = null;
            try { if (File.Exists(CachePath)) cached = Parse(File.ReadAllText(CachePath)); } catch (Exception) { }
            return _list = cached != null && cached.Version > builtIn.Version ? cached : builtIn;
        }
    }

    private static Part? Find(List<Part> parts, string name)
    {
        var words = Regex.Split(name.ToUpperInvariant(), "[^A-Z0-9]+").Where(w => w.Length > 0).ToHashSet();
        return parts
            .Where(p => p.Match.Count > 0 && p.Match.All(m => words.Contains(m.ToUpperInvariant())))
            .Where(p => words.Where(Qualifiers.Contains).All(q => p.Match.Contains(q, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Match.Count)
            .FirstOrDefault();
    }

    public static Expectation? CpuSingle(string cpu) =>
        Find(List.Cpus, cpu) is { Single: > 0 } p ? new Expectation("the " + p.Name, p.Single, p.Measured) : null;

    public static Expectation? CpuMulti(string cpu) =>
        Find(List.Cpus, cpu) is { Multi: > 0 } p ? new Expectation("the " + p.Name, p.Multi, p.Measured) : null;

    public static Expectation? Gpu(string adapter) =>
        Find(List.Gpus, adapter) is { Score: > 0 } p ? new Expectation("the " + p.Name, p.Score, p.Measured) : null;

    /// <summary>Expected memory score for the memory fitted to this PC, from its type and speed.</summary>
    public static Expectation? Memory()
    {
        if (!_memoryRead)
        {
            _memoryRead = true;
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT SMBIOSMemoryType, ConfiguredClockSpeed, Speed FROM Win32_PhysicalMemory");
                foreach (var o in searcher.Get())
                {
                    int type = Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0);
                    int speed = Convert.ToInt32(o["ConfiguredClockSpeed"] ?? 0);
                    if (speed == 0) speed = Convert.ToInt32(o["Speed"] ?? 0);
                    if (type > 0 && speed > 0) { _memory = (type, speed); break; }
                }
            }
            catch (Exception) { }
        }
        if (_memory is not var (kindId, mhz)) return null;
        var kind = List.Memory.FirstOrDefault(m => m.Smbios.Contains(kindId));
        if (kind == null || kind.Score <= 0 || kind.AtMHz <= 0) return null;
        // Faster memory helps, but by much less than its clock speed suggests.
        double scale = Math.Clamp(Math.Sqrt(mhz / kind.AtMHz), 0.7, 1.3);
        return new Expectation($"{kind.Type}-{mhz} memory", kind.Score * scale,
            kind.Measured && Math.Abs(mhz - kind.AtMHz) < 1);
    }

    /// <summary>
    /// Says whether a score is what the part should give. A measured figure counts as met from 85%
    /// of it; an estimate, being rougher, from 75%.
    /// </summary>
    public static ScoreVerdict Judge(Expectation expected, double score)
    {
        double ratio = score / expected.Score, floor = expected.Measured ? 0.85 : 0.75;
        string about = $"about {Round(expected.Score):N0}";
        string basis = expected.Measured ? "what is expected of" : "the estimate for";
        if (ratio >= 1.15) return new ScoreVerdict(true, $"✓  above {basis} {expected.Part} ({about})");
        if (ratio >= floor) return new ScoreVerdict(true, $"✓  in line with {basis} {expected.Part} ({about})");
        return new ScoreVerdict(false,
            $"▼  {(ratio >= floor * 0.8 ? "a little under" : "well under")} {basis} {expected.Part} ({about})");
    }

    private static double Round(double score) => score >= 1000 ? Math.Round(score / 50) * 50 : Math.Round(score / 10) * 10;

    /// <summary>
    /// Looks for a newer list in the project's repository, at most once a day. Only the list is
    /// fetched; nothing about this PC is sent. Returns true when a newer one arrived.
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
            if (fetched == null || fetched.Cpus.Count == 0) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, text);
            if (fetched.Version <= List.Version) return false;
            _list = fetched;
            return true;
        }
        catch (Exception)
        {
            return false; // offline, or the list is not published yet: the built-in one is used
        }
    }

    private static RatingList? Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RatingList>(json); }
        catch (JsonException) { return null; }
    }

    private static string? ReadEmbedded()
    {
        using var stream = typeof(HardwareRatings).Assembly.GetManifestResourceStream("SystemMania.hardware-ratings.json");
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
