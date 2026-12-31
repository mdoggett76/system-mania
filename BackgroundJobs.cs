using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SystemMania;

/// <summary>
/// The work the background service asks for, done by a copy of System Mania started in the
/// signed-in user's session with no window: SystemMania.exe --background drivers|disks|benchmark.
/// Results go where the app keeps them, so they appear in its lists and graphs.
/// </summary>
public static class BackgroundJobs
{
    public const string Switch = "--background";
    public const string NotifySwitch = "--notify-updates";

    private static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemManiaData");
    private static string NotifiedPath => Path.Combine(DataFolder, "notified-updates.json");
    private static string LogPath => Path.Combine(DataFolder, "background-log.txt");

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PowerThrottling
    {
        public uint Version, ControlMask, StateMask;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int kind, ref PowerThrottling info, int size);

    /// <summary>
    /// Windows slows programs that have no window to save power. Measurements must not be slowed,
    /// or they would not compare with ones made in the app, so this copy opts out.
    /// </summary>
    private static void RunAtFullSpeed()
    {
        try
        {
            var process = Process.GetCurrentProcess();
            var info = new PowerThrottling { Version = 1, ControlMask = 1, StateMask = 0 }; // execution speed: never throttle
            SetProcessInformation(process.Handle, 4, ref info, System.Runtime.InteropServices.Marshal.SizeOf<PowerThrottling>());
            process.PriorityClass = ProcessPriorityClass.AboveNormal;
        }
        catch (Exception) { }
    }

    /// <summary>Runs one job. Returns 0 when it finished, 1 when it failed.</summary>
    public static int Run(string job)
    {
        try
        {
            if (job != BackgroundSettings.Drivers) RunAtFullSpeed();
            if (job != BackgroundSettings.Drivers) MonitorHub.Start(); // so a slowed-down run is on record
            string outcome = job switch
            {
                BackgroundSettings.Drivers => CheckDrivers(),
                BackgroundSettings.Disks => TestDisks(),
                BackgroundSettings.Benchmark => RunBenchmark(),
                _ => throw new ArgumentException("Unknown job: " + job),
            };
            Log($"{job}: {outcome}");
            return 0;
        }
        catch (Exception ex)
        {
            Log($"{job}: FAILED – {ex.Message}");
            return 1;
        }
    }

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
        }
        catch (Exception) { }
    }

    /// <summary>
    /// Looks for driver and firmware updates. Updates not seen on the previous check (and not
    /// hidden by the user) raise a notification.
    /// </summary>
    private static string CheckDrivers()
    {
        var inventory = InventoryService.Collect();
        var updates = new UpdateService().Search();
        try { updates.InsertRange(0, ManufacturerSources.Scan(inventory)); } catch (Exception) { }
        var offered = updates.Where(u => !u.IsHidden).ToList();

        var seen = new HashSet<string>();
        try
        {
            if (File.Exists(NotifiedPath))
                seen = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(NotifiedPath)) ?? new();
        }
        catch (Exception) { }

        static string Id(AvailableUpdate u) => u.UpdateId.Length > 0 ? u.UpdateId : u.Title;
        var fresh = offered.Where(u => !seen.Contains(Id(u))).ToList();
        // Remember exactly what is on offer now: an update that goes away and comes back is new again.
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(NotifiedPath, JsonSerializer.Serialize(offered.Select(Id).ToHashSet()));

        if (fresh.Count > 0)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add(Program.NoAdminSwitch);
            start.ArgumentList.Add(NotifySwitch);
            start.ArgumentList.Add(fresh.Count.ToString());
            start.ArgumentList.Add(fresh[0].Title);
            Process.Start(start);
        }
        return $"{offered.Count} update(s) on offer, {fresh.Count} new";
    }

    private static string TestDisks()
    {
        int tested = 0;
        var problems = new List<string>();
        foreach (var disk in Disks.Read())
        {
            try
            {
                var result = Disks.RunSpeedTest(disk, new Progress<(string, double)>(_ => { }), CancellationToken.None);
                Disks.SaveResult(result);
                tested++;
            }
            catch (Exception ex)
            {
                problems.Add($"disk {disk.Number}: {ex.Message}");
            }
        }
        if (tested == 0 && problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        return $"{tested} disk(s) tested" + (problems.Count > 0 ? "; skipped " + string.Join("; ", problems) : "");
    }

    private static string RunBenchmark()
    {
        var run = new BenchmarkRun();
        Benchmarks.Describe(run);
        Benchmarks.RunCpu(run, (_, _) => { }, CancellationToken.None);
        Benchmarks.RunMemory(run, (_, _) => { }, CancellationToken.None);
        string gpu = "";
        try
        {
            // The first adapter is the one the app offers by default.
            var adapter = GpuBenchmark.Adapters().FirstOrDefault();
            if (adapter != null) GpuBenchmark.Run(run, adapter, (_, _) => { }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            gpu = "; GPU test could not run: " + ex.Message;
        }
        var all = Benchmarks.LoadRuns();
        all.Add(run);
        Benchmarks.SaveRuns(all);
        return $"CPU {run.CpuSingle:0}/{run.CpuMulti:0}, memory {run.Memory:0}, GPU {run.Gpu:0}{gpu}";
    }
}
