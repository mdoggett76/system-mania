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
    public long? MediaErrors { get; set; }
    /// <summary>In an enclosure or dock outside the PC, as Windows sees it.</summary>
    public bool IsExternal { get; set; }
    /// <summary>PCI Express generation and lanes of the drive's link, when Windows reports them (0 = unknown).</summary>
    public int LinkGeneration { get; set; }
    public int LinkLanes { get; set; }
    /// <summary>The connection in a few words, for lists.</summary>
    public string ConnectionShort =>
        Bus == "USB" ? "USB"
        : IsExternal ? "Thunderbolt / USB4"
        : Bus == "NVMe" ? "Internal (PCIe)"
        : Bus.Length > 0 ? $"Internal ({Bus})"
        : "Internal";
    public string ConnectionText =>
        (Bus == "USB" ? "External, by USB"
            : IsExternal ? "External enclosure (Thunderbolt or USB4)"
            : "Inside the PC") +
        (LinkGeneration > 0 ? $"  ·  PCI Express {LinkGeneration}.0, {LinkLanes} lane{(LinkLanes == 1 ? "" : "s")}" : "");
    public int? SparePercent { get; set; }
    public double? DataWrittenTB { get; set; }
    public List<VolumeInfo> Volumes { get; } = new();

    /// <summary>Identifies the same drive across runs.</summary>
    public string Key => Serial.Length > 0 ? Serial : Model;
    /// <summary>Drive letters first, since that is how the drive is known: "C:  –  Model  (Disk 1)".</summary>
    public string Name => (Volumes.Count > 0 ? VolumesText + "  –  " : "") + $"{Model}  (Disk {Number})";
    /// <summary>Sorts by drive letter, with disks that have none last.</summary>
    public string VolumeOrder => Volumes.Count > 0 ? Volumes[0].Letter : "~" + Number.ToString("000");
    /// <summary>The kind of drive, for judging whether its measured speed is what such a drive should give.</summary>
    public string SpeedClass =>
        Media == "hard disk" ? (Bus == "USB" ? "USB hard disk" : "Hard disk")
        : Bus == "NVMe" ? (IsExternal ? Disks.ExternalNvme : "NVMe SSD")
        : Bus == "USB" ? "USB SSD"
        : "SATA SSD";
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
    /// <summary>The disk's <see cref="DiskInfo.SpeedClass"/> when it was tested.</summary>
    public string DiskType { get; set; } = "";
    public int TestSizeMB { get; set; }
    /// <summary>Which version of the test produced this (see <see cref="Disks.CurrentMethod"/>).</summary>
    public int Method { get; set; } = 1;
    public double SeqReadMBps { get; set; }
    public double SeqWriteMBps { get; set; }
    public double RandReadMBps { get; set; }
    public double RandWriteMBps { get; set; }
    public double RandReadIops { get; set; }
    public double RandWriteIops { get; set; }

    // The conditions at the time, so a slower result can be explained later (absent in older results).
    public string Connection { get; set; } = "";
    public double? FreePercent { get; set; }
    public int? TemperatureC { get; set; }
    /// <summary>How busy the disk already was when the test began.</summary>
    public double? BusyMBps { get; set; }
    public bool? OnBattery { get; set; }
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

        // How each disk is attached: inside the PC or in an enclosure, and on what kind of link.
        foreach (var mo in Query(@"\\.\root\cimv2", "SELECT Index, PNPDeviceID FROM Win32_DiskDrive"))
        {
            var disk = disks.FirstOrDefault(d => d.Number == (Int(mo, "Index") ?? -1));
            var id = Str(mo, "PNPDeviceID");
            if (disk == null || id.Length == 0) continue;
            (disk.IsExternal, disk.LinkGeneration, disk.LinkLanes) = DeviceTree.Connection(id);
        }

        // Temperature and wear straight from each drive: works without administrator rights, and
        // for drives where Windows' own counters above are empty.
        foreach (var disk in disks) ReadDriveHealth(disk);

        foreach (var disk in disks.Where(d => d.Firmware == "0")) disk.Firmware = ""; // USB bridges report nothing useful
        foreach (var disk in disks) disk.Volumes.Sort((a, b) => string.CompareOrdinal(a.Letter, b.Letter));
        return disks.OrderBy(d => d.VolumeOrder, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- Temperature and wear, asked of the drive itself ----------

    private const uint IoctlStorageQueryProperty = 0x2D1400;

    private static void ReadDriveHealth(DiskInfo disk)
    {
        try
        {
            // No access rights are requested: asking a drive about itself needs none.
            using var handle = CreateFile($@"\\.\PhysicalDrive{disk.Number}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) return;

            // The drive's temperature sensor (property 52). Not every drive or USB adapter answers.
            var query = new byte[12];
            BitConverter.GetBytes(52).CopyTo(query, 0);
            var answer = new byte[512];
            if (DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length, answer, answer.Length, out _, IntPtr.Zero) &&
                BitConverter.ToUInt16(answer, 12) > 0)
            {
                int celsius = BitConverter.ToInt16(answer, 26);
                if (celsius is > 0 and < 150) disk.TemperatureC = celsius;
            }

            // NVMe drives also give their health log (log page 2): wear, running hours, data written.
            const int header = 8, protocol = 40, log = 512;
            var buffer = new byte[header + protocol + log];
            BitConverter.GetBytes(50).CopyTo(buffer, 0);        // protocol-specific property
            BitConverter.GetBytes(3).CopyTo(buffer, 8);         // NVMe
            BitConverter.GetBytes(2).CopyTo(buffer, 12);        // a log page
            BitConverter.GetBytes(2).CopyTo(buffer, 16);        // number 2: SMART / health
            BitConverter.GetBytes(protocol).CopyTo(buffer, 24); // where the log goes
            BitConverter.GetBytes(log).CopyTo(buffer, 28);
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buffer, buffer.Length, buffer, buffer.Length, out _, IntPtr.Zero))
                return;

            int at = header + protocol;
            int kelvin = BitConverter.ToUInt16(buffer, at + 1);
            if (disk.TemperatureC == null && kelvin is > 273 and < 423) disk.TemperatureC = kelvin - 273;
            disk.SparePercent = buffer[at + 3];
            disk.WearPercent = buffer[at + 5];
            disk.DataWrittenTB = BitConverter.ToUInt64(buffer, at + 48) * 512000.0 / 1e12; // units of 1000 × 512 bytes
            disk.PowerOnHours = (long)Math.Min(BitConverter.ToUInt64(buffer, at + 128), long.MaxValue);
            disk.MediaErrors = (long)Math.Min(BitConverter.ToUInt64(buffer, at + 160), long.MaxValue);
        }
        catch (Exception)
        {
            // Health details are a bonus; the disk is still listed without them.
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize,
        byte[] output, int outputSize, out int returned, IntPtr overlapped);

    // ---------- What a drive of each kind should manage ----------

    /// <summary>
    /// The least a healthy drive of each kind normally reaches in this test, in MB/s: sequential
    /// read, sequential write, random 4K read, random 4K write. These are deliberately modest
    /// rules of thumb, not manufacturers' figures: a result under one is worth a look.
    /// </summary>
    private static readonly Dictionary<string, double[]> ExpectedAtLeast = new()
    {
        ["NVMe SSD"] = new[] { 1500, 1000, 30, 40.0 },
        ["SATA SSD"] = new[] { 350, 300, 20, 30.0 },
        [ExternalNvme] = new[] { 900, 800, 20, 10.0 },
        ["USB SSD"] = new[] { 200, 150, 10, 10.0 },
        ["Hard disk"] = new[] { 80, 80, 0.3, 0.5 },
        ["USB hard disk"] = new[] { 60, 60, 0.2, 0.3 },
    };

    public const string ExternalNvme = "External NVMe SSD";

    /// <summary>The expected minimum for one measurement (0–3 as listed above), or null for an unknown kind of drive.</summary>
    public static double? Expected(string diskType, int metric) =>
        ExpectedAtLeast.TryGetValue(diskType, out var values) ? values[metric] : null;

    /// <summary>
    /// The most an external connection lets through, in MB/s, whatever the drive inside could do:
    /// Thunderbolt and USB4 enclosures top out near 2,800; the fastest common USB ports near 1,000.
    /// </summary>
    private static (double Limit, string Name)? ConnectionLimit(string diskType) => diskType switch
    {
        ExternalNvme => (2800, "Thunderbolt/USB4"),
        "USB SSD" or "USB hard disk" => (1000, "USB"),
        _ => null,
    };

    /// <summary>How a measurement compares with what this drive should give.</summary>
    public record Verdict(bool Ok, string Text);

    /// <param name="metric">0 sequential read, 1 sequential write, 2 random 4K read, 3 random 4K write.</param>
    public static Verdict? Judge(DiskTestResult result, int metric, double value)
    {
        static string Speed(double v) => v >= 10 ? v.ToString("N0") : v.ToString("0.#");
        static string Article(string type) =>
            type.StartsWith("External") ? "an e" + type[1..] : (type.StartsWith("NVMe") ? "an " : "a ") + type;
        static string Under(double ratio, double of) => ratio >= of * 0.73 ? "a little under" : "well under";

        // Sequential speeds are judged against the model's own rating, when it is known.
        // (Makers do not publish a comparable figure for one-at-a-time random access.)
        var rating = metric <= 1 ? DriveRatings.For(result.Model, result.DiskKey) : null;
        if (rating != null)
        {
            const double inLine = 0.75;
            double rated = metric == 0 ? rating.Read : rating.Write;
            var limit = ConnectionLimit(result.DiskType);
            if (limit is var (cap, connection) && rated > cap)
            {
                return value >= cap * inLine
                    ? new Verdict(true, $"✓  normal over {connection} (rated {Speed(rated)} MB/s inside a PC)")
                    : new Verdict(false, $"▼  {Under(value / cap, inLine)} the {Speed(cap)} MB/s {connection} allows");
            }
            return value >= rated * inLine
                ? new Verdict(true, $"✓  in line with its rated {Speed(rated)} MB/s")
                : new Verdict(false, $"▼  {Under(value / rated, inLine)} its rated {Speed(rated)} MB/s");
        }

        if (Expected(result.DiskType, metric) is not double floor) return null;
        return value >= floor
            ? new Verdict(true, $"✓  as expected for {Article(result.DiskType)}")
            : new Verdict(false, $"▼  {(value >= floor * 0.7 ? "a little under" : "well under")} the {Speed(floor)} MB/s expected of {Article(result.DiskType)}");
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
    private const int QueueDepth = 8;
    /// <summary>Raised when the test changes in a way that makes older results not comparable.</summary>
    public const int CurrentMethod = 2;

    /// <summary>Memory whose start lies on a sector boundary, as unbuffered access requires.</summary>
    private static Memory<byte> AlignedBuffer(int size)
    {
        var raw = GC.AllocateUninitializedArray<byte>(size + Sector, pinned: true);
        int offset = (int)((Sector - Marshal.UnsafeAddrOfPinnedArrayElement(raw, 0).ToInt64() % Sector) % Sector);
        return new Memory<byte>(raw, offset, size);
    }

    /// <summary>
    /// Measures a drive by writing and reading back a temporary file on one of its volumes,
    /// bypassing Windows' file cache: sequential in 1 MB blocks, then 4 KB blocks at random places.
    /// </summary>
    public static DiskTestResult RunSpeedTest(DiskInfo disk, IProgress<(string Stage, double Fraction)> progress,
        CancellationToken cancel)
    {
        var volume = disk.Volumes.Where(v => v.Free > 2L << 30).OrderByDescending(v => v.Free).FirstOrDefault()
            ?? throw new InvalidOperationException("This disk has no volume with a drive letter and 2 GB of free space.");
        // Fast drives need a bigger file, or the measurement is over in a fraction of a second.
        long wanted = disk.SpeedClass == "NVMe SSD" ? 4L << 30 : 1L << 30;
        long size = volume.Free > wanted * 4 ? wanted : volume.Free > 8L << 30 ? 1L << 30 : 256L << 20;
        string folder = TestFolder(volume.Letter);
        string path = Path.Combine(folder, "SystemMania-speedtest.tmp");

        var buffer = AlignedBuffer(Block);
        Random.Shared.NextBytes(buffer.Span); // random, so a compressing drive gains nothing

        var result = new DiskTestResult
        {
            WhenUtc = DateTime.UtcNow, DiskKey = disk.Key, Model = disk.Model, Volume = volume.Letter,
            DiskType = disk.SpeedClass, Method = CurrentMethod,
            TestSizeMB = (int)(size >> 20),
            Connection = disk.ConnectionText, TemperatureC = disk.TemperatureC,
            FreePercent = volume.Size > 0 ? Math.Round(100.0 * volume.Free / volume.Size, 1) : null,
            OnBattery = Benchmarks.OnBattery,
        };
        try
        {
            if (ReadActivity().TryGetValue(disk.Number, out var busy)) result.BusyMBps = Math.Round(busy.ReadMBps + busy.WriteMBps, 1);
        }
        catch (Exception) { }
        try
        {
            var clock = Stopwatch.StartNew();

            // Sequential: 1 MB blocks with eight requests in flight at once, which is how
            // manufacturers measure the speeds they print on the box.
            using (var stream = File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                       NoBuffering | FileOptions.Asynchronous, preallocationSize: size))
            {
                var buffers = Enumerable.Range(0, QueueDepth).Select(_ =>
                {
                    var b = AlignedBuffer(Block);
                    buffer.CopyTo(b);
                    return b;
                }).ToArray();

                double Sequential(string stage, bool write)
                {
                    long next = 0, done = 0;
                    clock.Restart();
                    var workers = buffers.Select(async b =>
                    {
                        while (true)
                        {
                            long at = Interlocked.Add(ref next, Block) - Block;
                            if (at >= size) break;
                            cancel.ThrowIfCancellationRequested();
                            if (write) await RandomAccess.WriteAsync(stream, b, at, cancel);
                            else await RandomAccess.ReadAsync(stream, b, at, cancel);
                            progress.Report((stage, (double)Interlocked.Add(ref done, Block) / size));
                        }
                    }).ToArray();
                    try { Task.WaitAll(workers); }
                    catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
                    {
                        throw new OperationCanceledException(cancel);
                    }
                    return size / 1e6 / clock.Elapsed.TotalSeconds;
                }

                // The first pass only creates the file: Windows does extra bookkeeping the first time
                // each part of a new file is written, which would make the drive look slower than it is.
                Sequential("Preparing the test file", write: true);
                result.SeqWriteMBps = Sequential("Sequential write", write: true);
                result.SeqReadMBps = Sequential("Sequential read", write: false);
            }

            // Random 4K: one request at a time, which is what starting programs feels like.
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                FileOptions.WriteThrough | NoBuffering | FileOptions.DeleteOnClose);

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

    /// <summary>Saved results from the current version of the test; older ones cannot be compared with them.</summary>
    public static List<DiskTestResult> LoadResults()
    {
        try
        {
            if (File.Exists(StorePath))
                return (JsonSerializer.Deserialize<List<DiskTestResult>>(File.ReadAllText(StorePath)) ?? new())
                    .Where(r => r.Method == CurrentMethod).ToList();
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
