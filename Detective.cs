using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace SystemMania;

/// <summary>One possible reason a result changed.</summary>
/// <param name="Weight">3 = most likely, 2 = possible, 1 = also changed, 0 = nothing found.</param>
public record Finding(int Weight, string Title, string Detail = "");

/// <summary>
/// The "What changed?" detective: when a benchmark or disk test comes out lower than the one
/// before, it gathers everything that differed – the conditions during the run, and what was
/// installed, updated or changed on the PC in between – and ranks it by how likely it is to matter.
/// </summary>
public static class Detective
{
    public const string GpuPower = "GPU power during the test (W)", GpuTemp = "GPU temperature at the end of the test (°C)",
        GpuHeat = "GPU slowed by heat during the test (1 = yes)", CpuTempAfter = "Processor temperature after the CPU test (°C)";

    private static readonly Regex Graphics = new("NVIDIA|GeForce|Radeon|Graphics|Display|Arc\\b", RegexOptions.IgnoreCase);
    private static readonly Regex Storage = new("NVMe|Storage|SATA|AHCI|RAID|Rapid Storage|SCSI|Disk|Thunderbolt|USB|SSD", RegexOptions.IgnoreCase);
    private static readonly Regex Processor = new("Processor|Chipset|Management Engine|Thermal|Platform Framework|Dynamic Tuning|Power", RegexOptions.IgnoreCase);

    private static double? Get(Dictionary<string, double> details, string key) => details.TryGetValue(key, out double v) ? v : null;

    /// <summary>Why the later benchmark run may differ from the earlier one, most likely first.</summary>
    public static List<Finding> Benchmark(BenchmarkRun before, BenchmarkRun after, bool cpuFell, bool gpuFell)
    {
        var list = new List<Finding>();

        // ----- How the PC was during the run -----
        if (after.OnBattery && !before.OnBattery)
            list.Add(new(3, "This run was on battery; the one before was on mains power",
                "On battery a laptop holds back both the processor and the graphics processor."));
        else if (!after.OnBattery && before.OnBattery)
            list.Add(new(1, "This run was on mains power; the one before was on battery"));

        double? busyCpu = Get(after.Details, MonitorHub.ConditionCpu), busyCpuBefore = Get(before.Details, MonitorHub.ConditionCpu);
        if (busyCpu >= 8 && busyCpu > (busyCpuBefore ?? 0) + 4)
            list.Add(new(3, $"Other programs were using {busyCpu:0}% of the processor when the run started",
                (after.BusyProgram.Length > 0 ? $"The busiest was {after.BusyProgram}.  " : "") +
                "Whatever they use is not available to the benchmark." +
                (busyCpuBefore != null ? $"  The time before it was {busyCpuBefore:0}%." : "")));
        double? busyGpu = Get(after.Details, MonitorHub.ConditionGpu), busyGpuBefore = Get(before.Details, MonitorHub.ConditionGpu);
        if (busyGpu >= 8 && busyGpu > (busyGpuBefore ?? 0) + 4)
            list.Add(new(gpuFell ? 3 : 2, $"Other programs were using {busyGpu:0}% of the graphics processor when the run started",
                (after.BusyProgram.Length > 0 ? $"The busiest program was {after.BusyProgram}.  " : "") +
                "The graphics test has to share with them." + (busyGpuBefore != null ? $"  The time before it was {busyGpuBefore:0}%." : "")));

        foreach (var spell in ThrottleWatch.Load().Where(e => e.EndUtc >= after.WhenUtc.AddSeconds(-5) && e.StartUtc <= after.WhenUtc.AddSeconds(120)))
            list.Add(new(3, $"{(spell.Part == "Processor" ? "The processor" : spell.Part)}: {char.ToLower(spell.Cause[0]) + spell.Cause[1..]} during the run", spell.Detail));

        if (Get(after.Details, GpuHeat) >= 1 && !(Get(before.Details, GpuHeat) >= 1))
            list.Add(new(3, "The graphics processor slowed itself down because of heat during the test",
                Get(after.Details, GpuTemp) is double hot ? $"It reached {hot:0} °C." : ""));
        double? watts = Get(after.Details, GpuPower), wattsBefore = Get(before.Details, GpuPower);
        if (watts > 0 && wattsBefore > 0 && watts < wattsBefore * 0.9)
            list.Add(new(gpuFell ? 3 : 2, $"The graphics processor drew {watts:0} W during the test, against {wattsBefore:0} W the time before",
                "Less power means fewer frames. A laptop shares its power between the processor and the graphics processor, and the " +
                "share changes with the power mode, the charger and what else is running."));

        double? cpuTemp = Get(after.Details, MonitorHub.ConditionCpuTemp), cpuTempBefore = Get(before.Details, MonitorHub.ConditionCpuTemp);
        if (cpuTemp >= 90 && cpuTemp >= (cpuTempBefore ?? 0) + 8)
            list.Add(new(2, $"The processor was already hot ({cpuTemp:0} °C) before the run started",
                "A processor that starts hot reaches its limit sooner and slows down." + (cpuTempBefore != null ? $"  The time before it started at {cpuTempBefore:0} °C." : "")));
        double? gpuTemp = Get(after.Details, MonitorHub.ConditionGpuTemp), gpuTempBefore = Get(before.Details, MonitorHub.ConditionGpuTemp);
        if (gpuTemp >= 75 && gpuTemp >= (gpuTempBefore ?? 0) + 10)
            list.Add(new(2, $"The graphics processor was already hot ({gpuTemp:0} °C) before the run started",
                gpuTempBefore != null ? $"The time before it started at {gpuTempBefore:0} °C." : ""));

        // ----- What differs about the PC -----
        if (before.GpuName == after.GpuName && before.GpuDriver.Length > 0 && after.GpuDriver.Length > 0 && before.GpuDriver != after.GpuDriver)
            list.Add(new(gpuFell ? 3 : 2, $"The graphics driver changed:  {before.GpuDriver}  →  {after.GpuDriver}",
                "If the graphics score stays lower, the previous driver can be put back from Driver Mania's Update history."));
        if (before.OsBuild != after.OsBuild && before.OsBuild.Length > 0)
            list.Add(new(2, $"Windows was updated:  build {before.OsBuild}  →  {after.OsBuild}"));
        if (before.AppVersion != after.AppVersion && before.AppVersion.Length > 0)
            list.Add(new(1, $"System Mania was updated between the runs ({before.AppVersion} → {after.AppVersion})",
                "The benchmark itself is meant to stay the same between versions."));

        AddChanges(list, before.When, after.When,
            title => Graphics.IsMatch(title) ? (gpuFell ? 3 : 2) : Processor.IsMatch(title) ? (cpuFell ? 3 : 2) : 1);
        return Finish(list);
    }

    /// <summary>Why the later disk test may differ from the earlier one of the same disk, most likely first.</summary>
    public static List<Finding> Disk(DiskTestResult before, DiskTestResult after)
    {
        var list = new List<Finding>();
        if (before.Connection.Length > 0 && after.Connection.Length > 0 && before.Connection != after.Connection)
            list.Add(new(3, "The drive was connected differently",
                $"Before:  {before.Connection}\nNow:  {after.Connection}\nA different port or cable can change the speed a great deal."));
        if (after.BusyMBps >= 5)
            list.Add(new(3, $"Something else was using the disk when the test started ({after.BusyMBps:0} MB/s)",
                "The test shares the disk with it. Test again when the disk is idle."));
        if (after.TemperatureC >= 70)
            list.Add(new(3, $"The drive was hot ({after.TemperatureC} °C)",
                "SSDs slow themselves down when hot to protect their memory chips." +
                (before.TemperatureC != null ? $"  The time before it was {before.TemperatureC} °C." : "")));
        else if (after.TemperatureC != null && before.TemperatureC != null && after.TemperatureC >= before.TemperatureC + 15)
            list.Add(new(2, $"The drive was warmer: {after.TemperatureC} °C against {before.TemperatureC} °C"));
        if (after.FreePercent is < 15)
            list.Add(new(3, $"The volume was nearly full ({after.FreePercent:0}% free)",
                "SSDs write more slowly when they have little free space to work with." +
                (before.FreePercent != null ? $"  The time before, {before.FreePercent:0}% was free." : "")));
        else if (after.FreePercent != null && before.FreePercent != null && before.FreePercent - after.FreePercent >= 25)
            list.Add(new(2, $"The volume is much fuller: {after.FreePercent:0}% free against {before.FreePercent:0}%"));
        if (after.OnBattery != null && before.OnBattery != null && after.OnBattery != before.OnBattery)
            list.Add(new(after.OnBattery == true ? 2 : 1, after.OnBattery == true
                ? "This test was on battery; the one before was on mains power"
                : "This test was on mains power; the one before was on battery"));
        if (after.TestSizeMB != before.TestSizeMB)
            list.Add(new(2, $"A different size of test file was used ({after.TestSizeMB:N0} MB against {before.TestSizeMB:N0} MB)",
                "The size follows the free space on the volume. Short tests of fast drives give less steady figures."));
        if (!after.Volume.Equals(before.Volume, StringComparison.OrdinalIgnoreCase))
            list.Add(new(1, $"The test file was on volume {after.Volume} this time and {before.Volume} before"));
        foreach (var spell in ThrottleWatch.Load().Where(e => e.Part == "Processor" && e.EndUtc >= after.WhenUtc.AddSeconds(-5) && e.StartUtc <= after.WhenUtc.AddSeconds(60)))
            list.Add(new(2, "The processor was being slowed down during the test", spell.Cause + ".  " + spell.Detail));

        AddChanges(list, before.WhenUtc.ToLocalTime(), after.WhenUtc.ToLocalTime(), title => Storage.IsMatch(title) ? 3 : 1);
        return Finish(list);
    }

    /// <summary>Drivers, Windows updates, programs and Performance Mania changes made between two moments.</summary>
    private static void AddChanges(List<Finding> list, DateTime from, DateTime to, Func<string, int> driverWeight)
    {
        var changes = ChangeFinder.Between(from, to);
        foreach (var driver in changes.Where(c => c.Kind.StartsWith("Driver")).GroupBy(c => driverWeight(c.Title)).OrderByDescending(g => g.Key))
        {
            var items = driver.ToList();
            list.Add(new(driver.Key,
                items.Count == 1 ? $"A driver changed:  {items[0].Title}" : $"{items.Count} drivers changed",
                (items.Count == 1 ? $"On {items[0].WhenText}." : string.Join("\n", items.Take(8).Select(c => $"{c.WhenText}   {c.Title}")) +
                                                               (items.Count > 8 ? $"\n… and {items.Count - 8} more" : "")) +
                (driver.Key == 3 ? "\nA driver for the part that got slower is a prime suspect; the previous version can be put back from Driver Mania's Update history." : "")));
        }
        var performance = changes.Where(c => c.Kind == "Performance Mania").ToList();
        if (performance.Count > 0)
            list.Add(new(2, performance.Count == 1 ? $"A change was made in Performance Mania:  {performance[0].Title}" : $"{performance.Count} changes were made in Performance Mania",
                (performance.Count == 1 ? $"On {performance[0].WhenText}." : string.Join("\n", performance.Take(8).Select(c => $"{c.WhenText}   {c.Title}")) +
                                                                            (performance.Count > 8 ? $"\n… and {performance.Count - 8} more" : "")) +
                "\nEach can be undone under Performance Mania's Change history."));
        var windows = changes.Where(c => c.Kind == "Windows update").ToList();
        if (windows.Count > 0)
            list.Add(new(2, windows.Count == 1 ? $"A Windows update was installed:  {windows[0].Title}" : $"{windows.Count} Windows updates were installed",
                windows.Count == 1 ? $"On {windows[0].WhenText}." : string.Join("\n", windows.Take(6).Select(c => $"{c.WhenText}   {c.Title}")) +
                                                                    (windows.Count > 6 ? $"\n… and {windows.Count - 6} more" : "")));
        var programs = changes.Where(c => c.Kind.StartsWith("Program")).ToList();
        if (programs.Count > 0)
            list.Add(new(1, programs.Count == 1 ? $"{programs[0].Kind}:  {programs[0].Title}" : $"{programs.Count} programs were installed, updated or removed",
                (programs.Count == 1 ? $"On {programs[0].WhenText}." : string.Join("\n", programs.Take(6).Select(c => $"{c.WhenText}   {c.Kind.Replace("Program ", "")}:  {c.Title}")) +
                                                                      (programs.Count > 6 ? $"\n… and {programs.Count - 6} more" : "")) +
                "\nA new program matters only if it runs in the background; Performance Mania's Startup tab shows what does."));

        try
        {
            var crashes = Crashes.Load(Math.Clamp((int)(DateTime.Now - from).TotalDays + 1, 1, 365))
                .Where(c => c.Kind == CrashKind.BlueScreen && c.When > from && c.When <= to).ToList();
            if (crashes.Count > 0)
                list.Add(new(1, crashes.Count == 1 ? $"Windows crashed with a blue screen in between ({crashes[0].When:d MMM HH:mm})" : $"Windows crashed with a blue screen {crashes.Count} times in between",
                    "Crash Mania explains each one."));
        }
        catch (Exception) { }
    }

    private static List<Finding> Finish(List<Finding> list)
    {
        if (list.Count == 0)
            list.Add(new(0, "Nothing was recorded that explains it",
                "No driver, Windows update, program or setting changed in between, and the conditions during both runs were alike as far as " +
                "System Mania recorded them. A difference of a few per cent between runs is normal. Run it again: if the lower figure " +
                "repeats, watch temperatures in Monitor Mania while it runs."));
        return list.OrderByDescending(f => f.Weight).ToList();
    }

    /// <summary>The findings drawn as a list, grouped by how likely each is to matter.</summary>
    public static StackPanel Render(List<Finding> findings)
    {
        var panel = new StackPanel();
        int group = -1;
        foreach (var finding in findings)
        {
            if (finding.Weight != group && finding.Weight > 0)
            {
                group = finding.Weight;
                var heading = new TextBlock
                {
                    Text = group == 3 ? "MOST LIKELY" : group == 2 ? "POSSIBLE" : "ALSO CHANGED", FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 10, 0, 5),
                };
                heading.SetResourceReference(TextBlock.ForegroundProperty, group == 3 ? "Warn" : "Muted");
                panel.Children.Add(heading);
            }
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) };
            block.Inlines.Add(new Run((finding.Weight > 0 ? "•  " : "") + finding.Title) { FontWeight = FontWeights.SemiBold });
            if (finding.Detail.Length > 0)
            {
                var detail = new Run("\n" + finding.Detail);
                detail.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                block.Inlines.Add(detail);
            }
            panel.Children.Add(block);
        }
        return panel;
    }
}

/// <summary>A small window that shows the detective's findings for one result.</summary>
public class FindingsWindow : Window
{
    public FindingsWindow(Window? owner, string title, string intro, Func<List<Finding>> find)
    {
        Title = "What changed?";
        Width = 640;
        MaxHeight = 720;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = false;
        Owner = owner;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBg");
        SetResourceReference(ForegroundProperty, "Ink");
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var about = new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(about);
        var waiting = new TextBlock { Text = "Looking through the driver history, Windows updates, installed programs and your changes…" };
        waiting.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(waiting);
        var close = new Button
        {
            Content = "Close", Style = (Style)FindResource("FlatButton"), IsCancel = true, IsDefault = true, MinWidth = 90,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0),
        };
        panel.Children.Add(close);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };

        Loaded += async (_, _) =>
        {
            List<Finding> findings;
            try { findings = await Task.Run(find); }
            catch (Exception ex) { findings = new() { new Finding(0, "The records could not be read", ex.Message) }; }
            int at = panel.Children.IndexOf(waiting);
            panel.Children.Remove(waiting);
            panel.Children.Insert(at, Detective.Render(findings));
        };
    }
}
