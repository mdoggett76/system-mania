using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SharpCompress.Compressors.Xz;

namespace SystemMania;

/// <summary>
/// Manufacturer-published firmware, in addition to Windows Update:
///  - LVFS (fwupd.org), the open service where PC and drive makers (Dell, Lenovo, HP, Framework…)
///    upload their own UEFI and NVMe firmware. Used for version checks, release notes and downloads.
///  - A directory of official support pages and tools for makers that publish nowhere machine-readable.
/// </summary>
public static class ManufacturerSources
{
    private const string MetadataUrl = "https://cdn.fwupd.org/downloads/firmware.xml.xz";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);

    private static readonly HttpClient Http = CreateHttpClient();
    private static Dictionary<string, List<LvfsRelease>>? _catalog;

    private record LvfsRelease(
        string ComponentId, string Name, string Developer, string Homepage, string VersionFormat,
        string Version, DateTime? Date, string Notes, string Location, string Sha256, long Size);

    // ---------- Scan ----------

    /// <summary>
    /// Checks the inventory against manufacturer firmware. Sets <see cref="InventoryItem.ManufacturerStatus"/>
    /// on every item the manufacturer source knows, and returns the newer releases found.
    /// </summary>
    public static List<AvailableUpdate> Scan(IReadOnlyList<InventoryItem> inventory)
    {
        _catalog = LoadCatalog();
        return Check(inventory);
    }

    /// <summary>Re-applies the last downloaded catalogue to a fresh inventory (no network).</summary>
    public static List<AvailableUpdate> Check(IReadOnlyList<InventoryItem> inventory)
    {
        var updates = new List<AvailableUpdate>();
        if (_catalog == null) return updates;

        foreach (var item in inventory)
        {
            item.ManufacturerStatus = "";
            var releases = item.FirmwareGuids
                .SelectMany(g => _catalog.TryGetValue(g, out var list) ? list : Enumerable.Empty<LvfsRelease>())
                .ToList();
            if (releases.Count == 0) continue;

            var latest = releases.Aggregate((a, b) => CompareVersions(a.Version, b.Version) >= 0 ? a : b);

            // UEFI firmware reports a raw number; format it the way the manufacturer writes versions.
            // Of the formats the component lists, use the one shaped like its published versions.
            string? installed = item.RawVersion is uint raw
                ? latest.VersionFormat.Split(',').Reverse()
                    .Select(f => FormatVersion(raw, f))
                    .Where(v => v != null)
                    .OrderByDescending(v => v!.Count(c => c == '.') == latest.Version.Count(c => c == '.'))
                    .FirstOrDefault()
                : item.Version;

            if (installed == null)
            {
                item.ManufacturerStatus = "Compare manually";
            }
            else if (CompareVersions(latest.Version, installed) <= 0)
            {
                item.ManufacturerStatus = "Up to date";
                continue;
            }
            else
            {
                item.ManufacturerStatus = "Update available";
            }

            var update = new AvailableUpdate
            {
                IsManufacturer = true,
                Source = "Manufacturer (LVFS)",
                UpdateId = "lvfs:" + latest.Location,
                Title = $"{latest.Developer} {latest.Name} – {latest.Version}".Trim(),
                Description = latest.Notes,
                DriverClass = "Firmware",
                Provider = latest.Developer,
                Model = latest.Name,
                NewVersion = latest.Version,
                DriverDate = latest.Date,
                SizeBytes = latest.Size,
                MayRequireReboot = true,
                DownloadUrl = latest.Location,
                Sha256 = latest.Sha256,
                SupportUrl = latest.Homepage,
                DetailsUrl = "https://fwupd.org/lvfs/devices/" + Uri.EscapeDataString(latest.ComponentId),
                InstalledVersion = installed ?? item.Version,
                MatchedDevice = item.Name,
                State = installed == null ? "Available – compare versions manually" : "Available",
            };
            updates.Add(update);
        }
        return updates;
    }

    // ---------- Download ----------

    /// <summary>Downloads a manufacturer package and verifies its SHA-256. Returns the saved file path.</summary>
    public static async Task<string> DownloadAsync(AvailableUpdate update)
    {
        if (!Uri.TryCreate(update.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("The manufacturer did not provide a secure download link.");

        var folder = DownloadFolder;
        Directory.CreateDirectory(folder);
        var fileName = Path.GetFileName(uri.LocalPath);
        // LVFS prefixes file names with the 64-character checksum; drop it for readability.
        fileName = Regex.Replace(fileName, "^[0-9a-f]{64}-", "");
        foreach (var c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
        if (fileName.Length == 0) fileName = "firmware.cab";
        var path = Path.Combine(folder, fileName);
        var temp = path + ".part";

        try
        {
            using (var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(temp);
                await response.Content.CopyToAsync(file);
            }

            if (update.Sha256.Length > 0)
            {
                await using var check = File.OpenRead(temp);
                var actual = System.Convert.ToHexString(await SHA256.HashDataAsync(check));
                if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("the download did not match the manufacturer's checksum and was discarded");
            }

            File.Move(temp, path, overwrite: true);
            return path;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static string DownloadFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "System Mania");

    // ---------- LVFS catalogue ----------

    private static Dictionary<string, List<LvfsRelease>> LoadCatalog()
    {
        var cacheFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData");
        var cacheFile = Path.Combine(cacheFolder, "lvfs-firmware.xml.xz");

        bool fresh = File.Exists(cacheFile) &&
                     DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < CacheLifetime;
        if (!fresh)
        {
            try
            {
                Directory.CreateDirectory(cacheFolder);
                var bytes = Http.GetByteArrayAsync(MetadataUrl).GetAwaiter().GetResult();
                File.WriteAllBytes(cacheFile, bytes);
            }
            catch (Exception) when (File.Exists(cacheFile))
            {
                // Offline: fall back to the older cached copy.
            }
        }

        var catalog = new Dictionary<string, List<LvfsRelease>>(StringComparer.OrdinalIgnoreCase);
        using var compressed = File.OpenRead(cacheFile);
        using var xz = new XZStream(compressed);
        using var reader = XmlReader.Create(xz, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });

        reader.MoveToContent();
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "component")
            {
                var component = (XElement)XNode.ReadFrom(reader);
                AddComponent(catalog, component);
            }
            else
            {
                reader.Read();
            }
        }
        return catalog;
    }

    private static void AddComponent(Dictionary<string, List<LvfsRelease>> catalog, XElement component)
    {
        var guids = component.Element("provides")?.Elements("firmware")
            .Where(f => (string?)f.Attribute("type") == "flashed")
            .Select(f => f.Value.Trim())
            .Where(g => g.Length > 0)
            .ToList();
        if (guids == null || guids.Count == 0) return;

        string Text(string name) => component.Element(name)?.Value.Trim() ?? "";
        // A component can list a generic format and then a more specific one (e.g. quad, dell-bios).
        var format = string.Join(",", component.Element("custom")?.Elements("value")
            .Where(v => (string?)v.Attribute("key") == "LVFS::VersionFormat")
            .Select(v => v.Value.Trim()) ?? Enumerable.Empty<string>());
        var homepage = component.Elements("url")
            .FirstOrDefault(u => (string?)u.Attribute("type") == "homepage")?.Value.Trim() ?? "";

        foreach (var release in component.Element("releases")?.Elements("release") ?? Enumerable.Empty<XElement>())
        {
            var version = (string?)release.Attribute("version") ?? "";
            var location = release.Element("location")?.Value.Trim() ?? "";
            if (version.Length == 0 || location.Length == 0) continue;
            // The full catalogue lists bare file names; they live under LVFS's download folder.
            location = new Uri(new Uri("https://fwupd.org/downloads/"), location).AbsoluteUri;

            DateTime? date = long.TryParse((string?)release.Attribute("timestamp"), out var unix)
                ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : null;
            var sha256 = release.Elements("checksum").FirstOrDefault(c =>
                (string?)c.Attribute("type") == "sha256" && (string?)c.Attribute("target") == "container")?.Value.Trim() ?? "";
            long.TryParse(release.Elements("size")
                .FirstOrDefault(s => (string?)s.Attribute("type") == "download")?.Value, out var size);

            var entry = new LvfsRelease(Text("id"), Text("name"), Text("developer_name"), homepage, format,
                version, date, NotesToText(release.Element("description")), location, sha256, size);

            foreach (var guid in guids)
            {
                if (!catalog.TryGetValue(guid, out var list)) catalog[guid] = list = new List<LvfsRelease>();
                list.Add(entry);
            }
        }
    }

    /// <summary>Turns the release-notes markup (paragraphs and bullet lists) into plain text.</summary>
    private static string NotesToText(XElement? description)
    {
        if (description == null) return "";
        var text = new StringBuilder();
        foreach (var node in description.Elements())
        {
            if (node.Name == "ul" || node.Name == "ol")
            {
                foreach (var li in node.Elements("li"))
                    text.Append("  •  ").AppendLine(Collapse(li.Value));
                text.AppendLine();
            }
            else
            {
                text.AppendLine(Collapse(node.Value)).AppendLine();
            }
        }
        return text.ToString().Trim();
    }

    private static string Collapse(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    // ---------- Versions ----------

    /// <summary>Formats a raw UEFI firmware version number the way the manufacturer writes it.</summary>
    private static string? FormatVersion(uint v, string format) => format switch
    {
        "quad" => $"{v >> 24}.{(v >> 16) & 0xff}.{(v >> 8) & 0xff}.{v & 0xff}",
        "triplet" => $"{v >> 24}.{(v >> 16) & 0xff}.{v & 0xffff}",
        "pair" => $"{v >> 16}.{v & 0xffff}",
        "number" or "plain" => v.ToString(),
        "hex" => $"0x{v:x8}",
        "dell-bios" => $"{(v >> 16) & 0xff}.{(v >> 8) & 0xff}.{v & 0xff}",
        "dell-bios-msb" => $"{v >> 24}.{(v >> 16) & 0xff}.{(v >> 8) & 0xff}",
        "intel-me" => $"{((v >> 29) & 0x07) + 0x0b}.{(v >> 24) & 0x1f}.{(v >> 16) & 0xff}.{v & 0xffff}",
        "surface-legacy" => $"{(v >> 22) & 0x3ff}.{(v >> 10) & 0xfff}.{v & 0x3ff}",
        "surface" => $"{v >> 24}.{(v >> 8) & 0xffff}.{v & 0xff}",
        _ => null, // unknown scheme: do not guess
    };

    /// <summary>Compares version strings segment by segment, numerically where possible.</summary>
    internal static int CompareVersions(string a, string b)
    {
        var partsA = a.Split('.', '-', '_');
        var partsB = b.Split('.', '-', '_');
        for (int i = 0; i < Math.Max(partsA.Length, partsB.Length); i++)
        {
            var x = i < partsA.Length ? partsA[i] : "0";
            var y = i < partsB.Length ? partsB[i] : "0";
            int result = TryNumber(x, out var nx) && TryNumber(y, out var ny)
                ? nx.CompareTo(ny)
                : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (result != 0) return result;
        }
        return 0;
    }

    private static bool TryNumber(string s, out ulong value)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out value);
        return ulong.TryParse(s, out value);
    }

    // ---------- Device identifiers ----------

    /// <summary>
    /// The identifier LVFS uses for a device string such as "NVME\VEN_144D&amp;DEV_A80A" or a drive
    /// model name: a version-5 UUID in the DNS namespace.
    /// </summary>
    public static string GuidFromString(string text)
    {
        byte[] ns = { 0x6b, 0xa7, 0xb8, 0x10, 0x9d, 0xad, 0x11, 0xd1, 0x80, 0xb4, 0x00, 0xc0, 0x4f, 0xd4, 0x30, 0xc8 };
        var hash = SHA1.HashData(ns.Concat(Encoding.UTF8.GetBytes(text)).ToArray());
        hash[6] = (byte)((hash[6] & 0x0f) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        var hex = System.Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    // ---------- Support page directory ----------

    public record SupportLink(string Label, string Url, string Note);

    private static readonly (string Match, string Maker, string Url)[] SystemMakers =
    {
        ("micro-star", "MSI", "https://www.msi.com/support/download"),
        ("msi", "MSI", "https://www.msi.com/support/download"),
        ("asus", "ASUS", "https://www.asus.com/support/download-center/"),
        ("gigabyte", "Gigabyte", "https://www.gigabyte.com/Support"),
        ("asrock", "ASRock", "https://www.asrock.com/support/index.asp"),
        ("dell", "Dell", "https://www.dell.com/support/home"),
        ("alienware", "Dell", "https://www.dell.com/support/home"),
        ("hewlett", "HP", "https://support.hp.com/drivers"),
        ("hp", "HP", "https://support.hp.com/drivers"),
        ("lenovo", "Lenovo", "https://pcsupport.lenovo.com/"),
        ("acer", "Acer", "https://www.acer.com/support"),
        ("microsoft", "Microsoft Surface", "https://support.microsoft.com/surface"),
        ("samsung", "Samsung", "https://www.samsung.com/support/"),
        ("razer", "Razer", "https://mysupport.razer.com/"),
        ("lg electronics", "LG", "https://www.lg.com/support"),
        ("dynabook", "Dynabook", "https://support.dynabook.com/"),
        ("toshiba", "Dynabook", "https://support.dynabook.com/"),
        ("framework", "Framework", "https://frame.work/support"),
        ("intel", "Intel", "https://www.intel.com/content/www/us/en/download-center/home.html"),
    };

    private static readonly (string[] Match, string Maker, string Tool, string Url)[] DriveMakers =
    {
        (new[] { "samsung" }, "Samsung", "Samsung Magician",
            "https://semiconductor.samsung.com/consumer-storage/support/tools/"),
        (new[] { "wd_black", "wd ", "wdc", "wds", "sandisk", "western digital" }, "Western Digital",
            "Western Digital Dashboard", "https://support-en.wd.com/"),
        (new[] { "crucial", "micron", "mtfd", "ct" }, "Crucial / Micron", "Crucial Storage Executive",
            "https://www.crucial.com/support/storage-executive"),
        (new[] { "kingston" }, "Kingston", "Kingston SSD Manager",
            "https://www.kingston.com/support/technical/ssdmanager"),
        (new[] { "seagate", "st" }, "Seagate", "SeaTools", "https://www.seagate.com/support/downloads/"),
        (new[] { "hynix", "skhynix" }, "SK hynix", "SK hynix Drive Manager", "https://ssd.skhynix.com/"),
        (new[] { "solidigm", "intel" }, "Solidigm / Intel", "Solidigm Storage Tool", "https://www.solidigm.com/"),
        (new[] { "kioxia", "toshiba" }, "KIOXIA", "KIOXIA SSD Utility", "https://www.kioxia.com/"),
        (new[] { "corsair" }, "Corsair", "Corsair SSD Toolbox", "https://www.corsair.com/downloads"),
        (new[] { "adata", "xpg" }, "ADATA", "ADATA SSD ToolBox", "https://www.adata.com/support"),
        (new[] { "sabrent" }, "Sabrent", "Sabrent firmware downloads", "https://sabrent.com/"),
        (new[] { "lexar" }, "Lexar", "Lexar support", "https://www.lexar.com/support/"),
        (new[] { "pny" }, "PNY", "PNY support", "https://www.pny.com/support"),
    };

    public static SupportLink ForSystem(string manufacturer, string model)
    {
        var lower = manufacturer.ToLowerInvariant();
        foreach (var (match, maker, url) in SystemMakers)
        {
            if (lower.Split(' ', ',', '.', '-').Contains(match) || lower.StartsWith(match))
                return new SupportLink($"Open {maker} support page", url,
                    $"BIOS/UEFI updates for this PC are published by {maker}. Look up “{model}” on their support page.");
        }
        return SearchLink($"{manufacturer} {model} BIOS update",
            "No official support page is known for this manufacturer; this opens a web search.");
    }

    public static SupportLink ForDrive(string model)
    {
        var lower = model.ToLowerInvariant();
        foreach (var (matches, maker, tool, url) in DriveMakers)
        {
            foreach (var match in matches)
            {
                // Short codes (ct, st) only count as a model-number prefix, e.g. CT1000P5SSD8.
                bool hit = match.Length <= 2
                    ? lower.StartsWith(match) && lower.Length > match.Length && char.IsDigit(lower[match.Length])
                    : lower.Contains(match);
                if (!hit) continue;

                var note = $"Firmware for this drive is published by {maker} and applied with {tool}.";
                if (maker == "Samsung" && lower.Contains("mz"))
                    note += " This looks like an OEM model, which normally receives firmware from the PC maker instead.";
                return new SupportLink($"Open {maker} support page", url, note);
            }
        }
        return SearchLink($"{model} SSD firmware update",
            "No official firmware page is known for this drive maker; this opens a web search.");
    }

    private static SupportLink SearchLink(string query, string note) =>
        new("Search the web for updates", "https://www.bing.com/search?q=" + Uri.EscapeDataString(query), note);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SystemMania/0.1");
        return client;
    }
}
