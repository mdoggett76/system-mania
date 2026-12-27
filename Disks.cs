using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace SystemMania;

public class VolumeInfo
{
    public string Letter { get; set; } = "";
    public string Label { get; set; } = "";
    public string FileSystem { get; set; } = "";
    public long Size { get; set; }
    public long Free { get; set; }
    public double UsedPercent => Size > 0 ? 100.0 * (Size - Free) / Size : 0;
}

public class DiskInfo
{
    public int Number { get; set; }
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string Bus { get; set; } = "";
    public string Media { get; set; } = "";
    public string Health { get; set; } = "";
    public string PartitionStyle { get; set; } = "";
    public bool IsSystem { get; set; }
    public long Size { get; set; }
    public int? SpindleRpm { get; set; }
    public int? TemperatureC { get; set; }
    public int? WearPercent { get; set; }
    public long? PowerOnHours { get; set; }
    public long? ReadErrors { get; set; }
    public long? WriteErrors { get; set; }
    public List<VolumeInfo> Volumes { get; } = new();

    /// <summary>Identifies the same drive across runs.</summary>
    public string Key => Serial.Length > 0 ? Serial : Model;
    public string Name => $"Disk {Number}  –  {Model}";
    public string TypeText => string.Join(" ", new[] { Bus, Media }.Where(t => t.Length > 0));
    public string SizeText => Disks.FormatSize(Size);
    public string VolumesText => Volumes.Count == 0 ? "–" : string.Join("  ", Volumes.Select(v => v.Letter));
    public string TemperatureText => TemperatureC is int t ? $"{t} °C" : "–";
    public override string ToString() => Name;
}

/// <summary>One reading of how busy a disk is.</summary>
public record DiskActivity(double ReadMBps, double WriteMBps, double ActivePercent);

public class DiskTestResult
{
    public DateTime WhenUtc { get; set; }
    public string DiskKey { get; set; } = "";
    public string Model { get; set; } = "";
    public string Volume { get; set; } = "";
    public int TestSizeMB { get; set; }
    public double SeqReadMBps { get; set; }
    public double SeqWriteMBps { get; set; }
    public double RandReadMBps { get; set; }
    public double RandWriteMBps { get; set; }
    public double RandReadIops { get; set; }
    public double RandWriteIops { get; set; }
}

/// <summary>Information about the PC's disks, how busy they are, and a speed test for comparing them.</summary>
public static class Disks
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "–";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1) { value /= 1000; unit++; } // drives are sold in decimal units
        return $"{value:0.#} {units[unit]}";
    }

    // ---------- Information ----------

    public static List<DiskInfo> Read()
    {
        var disks = new List<DiskInfo>();
        foreach (var mo in Query(StorageScope, "SELECT * FROM MSFT_Disk"))
        {
            disks.Add(new DiskInfo
            {
                Number = Int(mo, "Number") ?? 0,
                Model = Str(mo, "FriendlyName"),
                Serial = Str(mo, "SerialNumber").TrimEnd('.'),
                Firmware = Str(mo, "FirmwareVersion"),
                Bus = BusName(Int(mo, "BusType")),
                Health = Int(mo, "HealthStatus") switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" },
                PartitionStyle = Int(mo, "PartitionStyle") switch { 1 => "MBR", 2 => "GPT", _ => "" },
                IsSystem = mo["IsSystem"] is true || mo["IsBoot"] is true,
                Size = Long(mo, "Size") ?? 0,
            });
        }

        // The physical-disk view adds what kind of drive it is.
        foreach (var mo in Query(StorageScope, "SELECT * FROM MSFT_PhysicalDisk"))
        {
            if (!int.TryParse(Str(mo, "DeviceId"), out int number)) continue;
            var disk = disks.FirstOrDefault(d => d.Number == number);
            if (disk == null) continue;
            disk.Media = Int(mo, "MediaType") switch { 3 => "hard disk", 4 => "SSD", 5 => "storage-class memory", _ => "" };
            if (Int(mo, "SpindleSpeed") is int rpm && rpm > 0 && rpm != int.MaxValue && disk.Media == "hard disk")
                disk.SpindleRpm = rpm;
            if (disk.Firmware.Length == 0) disk.Firmware = Str(mo, "FirmwareVersion");
            if (Int(mo, "BusType") is int bus && bus == 17) disk.Bus = "NVMe";
        }

        // Temperature, wear and running hours: Windows only gives these to administrators.
        foreach (var mo in Query(StorageScope, "SELECT * FROM MSFT_StorageReliabilityCounter"))
        {
            if (!int.TryParse(Str(mo, "DeviceId"), out int number)) continue;
            var disk = disks.FirstOrDefault(d => d.Number == number);
            if (disk == null) continue;
            if (Int(mo, "Temperature") is int t && t > 0) disk.TemperatureC = t;
            disk.WearPercent = Int(mo, "Wear");
            disk.PowerOnHours = Long(mo, "PowerOnHours");
            disk.ReadErrors = Long(mo, "ReadErrorsTotal");
            disk.WriteErrors = Long(mo, "WriteErrorsTotal");
        }

        foreach (var mo in Query(StorageScope, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition"))
        {
            char letter = mo["DriveLetter"] is { } raw ? Convert.ToChar(raw) : '\0';
            if (!char.IsLetter(letter)) continue;
            var disk = disks.FirstOrDefault(d => d.Number == (Int(mo, "DiskNumber") ?? -1));
            if (disk == null) continue;
            var volume = new VolumeInfo { Letter = letter + ":" };
            try
            {
                var drive = new DriveInfo(volume.Letter);
                if (drive.IsReady)
                {
                    volume.Label = drive.VolumeLabel;
                    volume.FileSystem = drive.DriveFormat;
                    volume.Size = drive.TotalSize;
                    volume.Free = drive.AvailableFreeSpace;
                }
            }
            catch (Exception) { }
            disk.Volumes.Add(volume);
        }

        foreach (var disk in disks.Where(d => d.Firmware == "0")) disk.Firmware = ""; // USB bridges report nothing useful
        foreach (var disk in disks) disk.Volumes.Sort((a, b) => string.CompareOrdinal(a.Letter, b.Letter));
        return disks.OrderBy(d => d.Number).ToList();
    }

    private static string BusName(int? type) => type switch
    {
        1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD card",
        13 => "MMC", 14 or 15 => "Virtual", 16 => "Storage Spaces", 17 => "NVMe", _ => "",
    };

    // ---------- Activity ----------

    /// <summary>How busy each disk is right now, by disk number. Averages over the last second or so.</summary>
    public static Dictionary<int, DiskActivity> ReadActivity()
    {
        var result = new Dictionary<int, DiskActivity>();
        foreach (var mo in Query(@"\\.\root\cimv2",
                     "SELECT Name, DiskReadBytesPersec, DiskWriteBytesPersec, PercentIdleTime " +
                     "FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk"))
        {
            // Name is the disk number followed by its drive letters, e.g. "0 C:".
            var name = Str(mo, "Name");
            if (!int.TryParse(name.Split(' ')[0], out int number)) continue;
            double idle = Math.Clamp(Convert.ToDouble(mo["PercentIdleTime"] ?? 100), 0, 100);
            result[number] = new DiskActivity(
                Convert.ToDouble(mo["DiskReadBytesPersec"] ?? 0) / 1e6,
                Convert.ToDouble(mo["DiskWriteBytesPersec"] ?? 0) / 1e6,
                100 - idle);
        }
        return result;
    }

    // ---------- Speed test ----------

    private const FileOptions NoBuffering = (FileOptions)0x20000000; // straight to the drive, not Windows' cache
    private const int Sector = 4096;
    private const int Block = 1 << 20;

    /// <summary>
    /// Measures a drive by writing and reading back a temporary file on one of its volumes,
    /// bypassing Windows' file cache: sequential in 1 MB blocks, then 4 KB blocks at random places.
    /// </summary>
    public static DiskTestResult RunSpeedTest(DiskInfo disk, IProgress<(string Stage, double Fraction)> progress,
        CancellationToken cancel)
    {
        var volume = disk.Volumes.Where(v => v.Free > 2L << 30).OrderByDescending(v => v.Free).FirstOrDefault()
            ?? throw new InvalidOperationException("This disk has no volume with a drive letter and 2 GB of free space.");
        long size = volume.Free > 8L << 30 ? 1L << 30 : 256L << 20;
        string folder = TestFolder(volume.Letter);
        string path = Path.Combine(folder, "SystemMania-speedtest.tmp");

        // A pinned buffer whose start lies on a sector boundary, as unbuffered access requires.
        var raw = GC.AllocateUninitializedArray<byte>(Block + Sector, pinned: true);
        int offset = (int)((Sector - Marshal.UnsafeAddrOfPinnedArrayElement(raw, 0).ToInt64() % Sector) % Sector);
        var buffer = new Memory<byte>(raw, offset, Block);
        Random.Shared.NextBytes(buffer.Span); // random, so a compressing drive gains nothing

        var result = new DiskTestResult
        {
            WhenUtc = DateTime.UtcNow, DiskKey = disk.Key, Model = disk.Model, Volume = volume.Letter,
            TestSizeMB = (int)(size >> 20),
        };
        try
        {
            using var file = File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                FileOptions.WriteThrough | NoBuffering | FileOptions.DeleteOnClose, preallocationSize: size);
            var clock = Stopwatch.StartNew();

            for (long at = 0; at < size; at += Block)
            {
                cancel.ThrowIfCancellationRequested();
                RandomAccess.Write(file, buffer.Span, at);
                progress.Report(("Sequential write", (double)at / size));
            }
            result.SeqWriteMBps = size / 1e6 / clock.Elapsed.TotalSeconds;

            clock.Restart();
            for (long at = 0; at < size; at += Block)
            {
                cancel.ThrowIfCancellationRequested();
                RandomAccess.Read(file, buffer.Span, at);
                progress.Report(("Sequential read", (double)at / size));
            }
            result.SeqReadMBps = size / 1e6 / clock.Elapsed.TotalSeconds;

            long places = size / Sector;
            var random = new Random(12345);

            (double mbps, double iops) Random4K(string stage, double seconds, bool write)
            {
                long count = 0;
                clock.Restart();
                var span = buffer.Span[..Sector];
                while (clock.Elapsed.TotalSeconds < seconds)
                {
                    cancel.ThrowIfCancellationRequested();
                    for (int i = 0; i < 64; i++)
                    {
                        long at = random.NextInt64(places) * Sector;
                        if (write) RandomAccess.Write(file, span, at); else RandomAccess.Read(file, span, at);
                    }
                    count += 64;
                    progress.Report((stage, clock.Elapsed.TotalSeconds / seconds));
                }
                double elapsed = clock.Elapsed.TotalSeconds;
                return (count * (double)Sector / 1e6 / elapsed, count / elapsed);
            }

            (result.RandReadMBps, result.RandReadIops) = Random4K("Random 4K read", 4, write: false);
            (result.RandWriteMBps, result.RandWriteIops) = Random4K("Random 4K write", 3, write: true);
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
            try { if (folder.EndsWith("SystemManiaTest")) Directory.Delete(folder); } catch (Exception) { }
        }
        return result;
    }

    /// <summary>Somewhere on the volume that an ordinary user may write.</summary>
    private static string TestFolder(string letter)
    {
        var temp = Path.GetTempPath();
        if (temp.StartsWith(letter, StringComparison.OrdinalIgnoreCase)) return temp;
        var folder = letter + @"\SystemManiaTest";
        Directory.CreateDirectory(folder);
        return folder;
    }

    // ---------- Saved test results ----------

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData", "disk-tests.json");

    public static List<DiskTestResult> LoadResults()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<List<DiskTestResult>>(File.ReadAllText(StorePath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    public static void SaveResult(DiskTestResult result)
    {
        var all = LoadResults();
        all.Add(result);
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, JsonSerializer.Serialize(all));
    }

    // ---------- WMI helpers ----------

    private static List<ManagementBaseObject> Query(string scope, string wql)
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            using var results = searcher.Get();
            foreach (ManagementBaseObject mo in results) list.Add(mo);
        }
        catch (Exception)
        {
            // Not available, or (reliability counters) not allowed without administrator rights.
        }
        return list;
    }

    private static string Str(ManagementBaseObject mo, string name)
    {
        try { return (mo[name] as string)?.Trim() ?? ""; } catch (ManagementException) { return ""; }
    }

    private static long? Long(ManagementBaseObject mo, string name)
    {
        try { return mo[name] is { } v ? Convert.ToInt64(v) : null; } catch (Exception) { return null; }
    }

    private static int? Int(ManagementBaseObject mo, string name) => Long(mo, name) is long v ? (int)Math.Min(v, int.MaxValue) : null;
}
