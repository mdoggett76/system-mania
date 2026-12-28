using System.IO;
using System.Runtime.InteropServices;

namespace SystemMania;

/// <summary>One kind of file that can be cleared out, and where it lives.</summary>
public class JunkCategory
{
    public string Name { get; set; } = "";
    public string About { get; set; } = "";
    /// <summary>The folders (or file patterns) the files come from, as shown to the user.</summary>
    public List<string> Sources { get; set; } = new();
    public bool Selected { get; set; }
    public long Bytes { get; set; }
    public int Files { get; set; }
    public bool IsRecycleBin { get; set; }
    /// <summary>Lists the files, freshly each time.</summary>
    public Func<IEnumerable<FileInfo>> Find { get; set; } = () => Enumerable.Empty<FileInfo>();

    public string SizeText => JunkFiles.Size(Bytes);
}

/// <summary>Measures temporary and leftover files, and deletes the kinds the user picks.</summary>
public static class JunkFiles
{
    public const string Area = "Junk files";

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct RecycleBinInfo
    {
        public int Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? root, ref RecycleBinInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr window, string? root, uint flags);

    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.00} GB"
        : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0} KB"
        : $"{bytes} bytes";

    private static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>Every file under a folder; with minAge, only those untouched for that long.</summary>
    private static IEnumerable<FileInfo> Under(string folder, TimeSpan? minAge = null, string pattern = "*", bool deep = true)
    {
        if (!Directory.Exists(folder)) yield break;
        var options = deep ? Deep : new EnumerationOptions { IgnoreInaccessible = true };
        IEnumerator<FileInfo> files;
        try { files = new DirectoryInfo(folder).EnumerateFiles(pattern, options).GetEnumerator(); }
        catch (Exception) { yield break; }
        using (files)
        {
            while (true)
            {
                FileInfo file;
                try
                {
                    if (!files.MoveNext()) break;
                    file = files.Current;
                    if (minAge is TimeSpan age && DateTime.UtcNow - file.LastWriteTimeUtc < age) continue;
                }
                catch (Exception) { continue; }
                yield return file;
            }
        }
    }

    public static List<JunkCategory> Categories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string userTemp = Path.GetTempPath().TrimEnd('\\');
        var day = TimeSpan.FromDays(1);

        var list = new List<JunkCategory>();
        void Add(string name, string about, bool selected, params (string Folder, TimeSpan? Age, string Pattern, bool Deep)[] places)
        {
            var real = places.Where(p => Directory.Exists(p.Folder)).ToList();
            if (real.Count == 0) return;
            list.Add(new JunkCategory
            {
                Name = name, About = about, Selected = selected,
                Sources = real.Select(p => p.Pattern == "*" ? p.Folder : Path.Combine(p.Folder, p.Pattern)).ToList(),
                Find = () => real.SelectMany(p => Under(p.Folder, p.Age, p.Pattern, p.Deep)),
            });
        }

        Add("Your temporary files", "Working files programs left behind. Files used in the last day are kept, in case something is still using them.",
            true, (userTemp, day, "*", true));
        Add("Windows temporary files", "Working files left by Windows and installers. Files used in the last day are kept.",
            true, (Path.Combine(windows, "Temp"), day, "*", true));
        Add("Windows Update downloads", "Update files Windows has already installed. Windows downloads again anything it still needs.",
            true, (Path.Combine(windows, @"SoftwareDistribution\Download"), day, "*", true));
        Add("Delivery Optimisation cache", "Copies of updates kept to share with other PCs.",
            true, (Path.Combine(windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), null, "*", true));
        Add("Error reports and crash dumps", "Records of crashes. Keep them while a crash is still being looked into; otherwise they are of no use.",
            false,
            (Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"), null, "*", true),
            (Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue"), null, "*", true),
            (Path.Combine(programData, @"Microsoft\Windows\WER\Temp"), null, "*", true),
            (Path.Combine(local, @"Microsoft\Windows\WER"), null, "*", true),
            (Path.Combine(local, "CrashDumps"), null, "*", true),
            (Path.Combine(windows, "Minidump"), null, "*", true),
            (Path.Combine(windows, "LiveKernelReports"), null, "*.dmp", true),
            (windows, null, "MEMORY.DMP", false));
        Add("Thumbnail and icon cache", "Small pictures of your files and icons. Windows rebuilds them as you browse folders.",
            false,
            (Path.Combine(local, @"Microsoft\Windows\Explorer"), null, "thumbcache_*.db", false),
            (Path.Combine(local, @"Microsoft\Windows\Explorer"), null, "iconcache_*.db", false));

        var browsers = new List<(string, TimeSpan?, string, bool)>();
        foreach (var data in new[] { @"Microsoft\Edge\User Data", @"Google\Chrome\User Data", @"BraveSoftware\Brave-Browser\User Data", @"Vivaldi\User Data" })
        {
            string root = Path.Combine(local, data);
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var profile in Directory.GetDirectories(root))
                    foreach (var cache in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache" })
                        browsers.Add((Path.Combine(profile, cache), null, "*", true));
            }
            catch (Exception) { }
        }
        string firefox = Path.Combine(local, @"Mozilla\Firefox\Profiles");
        if (Directory.Exists(firefox))
            try { foreach (var profile in Directory.GetDirectories(firefox)) browsers.Add((Path.Combine(profile, "cache2"), null, "*", true)); }
            catch (Exception) { }
        Add("Web browser caches", "Copies of web pages kept to load them faster. Sign-ins, history and bookmarks are not touched; pages load a little slower the first time afterwards.",
            false, browsers.ToArray());

        Add("Graphics shader caches", "Compiled graphics code kept by games and the graphics driver. Games rebuild it, with some stutter the first time.",
            false,
            (Path.Combine(local, "D3DSCache"), null, "*", true),
            (Path.Combine(local, @"NVIDIA\DXCache"), null, "*", true),
            (Path.Combine(local, @"NVIDIA\GLCache"), null, "*", true),
            (Path.Combine(local, @"AMD\DxCache"), null, "*", true),
            (Path.Combine(local, @"AMD\DxcCache"), null, "*", true));

        list.Add(new JunkCategory
        {
            Name = "Recycle Bin", About = "Files you have already deleted, on every drive. Emptying it makes them unrecoverable.",
            Sources = { "Recycle Bin (all drives)" }, IsRecycleBin = true,
        });
        return list;
    }

    /// <summary>Adds up each category's files.</summary>
    public static void Measure(List<JunkCategory> categories, CancellationToken cancel = default)
    {
        foreach (var category in categories)
        {
            cancel.ThrowIfCancellationRequested();
            long bytes = 0;
            int files = 0;
            if (category.IsRecycleBin)
            {
                var info = new RecycleBinInfo { Size = Marshal.SizeOf<RecycleBinInfo>() };
                if (SHQueryRecycleBinW(null, ref info) == 0) { bytes = info.Bytes; files = (int)Math.Min(info.Items, int.MaxValue); }
            }
            else
            {
                foreach (var file in category.Find())
                {
                    try { bytes += file.Length; files++; } catch (Exception) { }
                }
            }
            category.Bytes = bytes;
            category.Files = files;
        }
    }

    /// <summary>
    /// Deletes the files of the given categories for good. Files in use are skipped. Returns the
    /// space freed and how many files could not be removed, and records it in the change history.
    /// </summary>
    public static (long Freed, int Deleted, int Skipped) Delete(List<JunkCategory> categories, IProgress<string>? progress = null)
    {
        long freed = 0;
        int deleted = 0, skipped = 0;
        var lines = new List<string>();
        foreach (var category in categories)
        {
            progress?.Report(category.Name);
            long before = freed;
            if (category.IsRecycleBin)
            {
                var info = new RecycleBinInfo { Size = Marshal.SizeOf<RecycleBinInfo>() };
                SHQueryRecycleBinW(null, ref info);
                // No confirmation, progress window or sound: the user has already confirmed.
                if (info.Items > 0 && SHEmptyRecycleBinW(IntPtr.Zero, null, 0x7) == 0)
                {
                    freed += info.Bytes;
                    deleted += (int)Math.Min(info.Items, int.MaxValue);
                }
            }
            else
            {
                var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in category.Find().ToList())
                {
                    try
                    {
                        long size = file.Length;
                        if (file.IsReadOnly) file.IsReadOnly = false;
                        file.Delete();
                        freed += size;
                        deleted++;
                        if (file.DirectoryName != null) folders.Add(file.DirectoryName);
                    }
                    catch (Exception) { skipped++; }
                }
                // Tidy away folders the deletions left empty (deepest first), never the source folders themselves.
                foreach (var folder in folders.OrderByDescending(f => f.Length))
                {
                    if (category.Sources.Any(s => s.Equals(folder, StringComparison.OrdinalIgnoreCase))) continue;
                    try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); } catch (Exception) { }
                }
            }
            lines.Add($"{category.Name}: {Size(freed - before)}\n    " + string.Join("\n    ", category.Sources));
        }
        ChangeLog.Add(new ChangeEntry
        {
            Area = Area, Title = $"Deleted {deleted:N0} junk files, freeing {Size(freed)}",
            Detail = string.Join("\n", lines) + (skipped > 0 ? $"\n{skipped:N0} files were in use or protected and were left." : ""),
        });
        return (freed, deleted, skipped);
    }
}
