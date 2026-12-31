using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>One start-up of Windows as Windows itself timed it.</summary>
public class BootRecord
{
    public DateTime When { get; set; }
    /// <summary>From power-on of Windows to a usable, settled desktop.</summary>
    public double TotalSeconds { get; set; }
    /// <summary>Until the desktop appears.</summary>
    public double MainSeconds { get; set; }
    /// <summary>Start-up programs and background work after the desktop appears.</summary>
    public double AfterSeconds { get; set; }
    public double KernelSeconds { get; set; }
    public double DriverSeconds { get; set; }
    public double DeviceSeconds { get; set; }
    public double ServiceSeconds { get; set; }
    public double ProfileSeconds { get; set; }
    public double ExplorerSeconds { get; set; }
    public int StartupApps { get; set; }
    public bool AfterUpdate { get; set; }
    public string WhenText => When.ToString("yyyy-MM-dd HH:mm");
    public string TotalText => $"{TotalSeconds:0.0} s";
    public string MainText => $"{MainSeconds:0.0} s";
    public string AfterText => $"{AfterSeconds:0.0} s";
    public string Note => AfterUpdate ? "after an update" : "";
}

/// <summary>Something Windows blamed for slowing a start-up.</summary>
public class BootCulprit
{
    public DateTime When { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public double TotalSeconds { get; set; }
    public double ExtraSeconds { get; set; }
    public int Times { get; set; } = 1;
    public string TotalText => $"{TotalSeconds:0.0} s";
    public string ExtraText => ExtraSeconds > 0 ? $"+{ExtraSeconds:0.0} s" : "";
    public string TimesText => Times == 1 ? "once" : $"{Times} times";
    public string LastText => When.ToString("yyyy-MM-dd");
}

public static class BootTime
{
    private const string Log = "Microsoft-Windows-Diagnostics-Performance/Operational";

    /// <summary>Seconds the PC's firmware took before Windows began ("Last BIOS time").</summary>
    public static double? FirmwareSeconds
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
                return key?.GetValue("FwPOSTTime") is int ms && ms > 0 ? ms / 1000.0 : null;
            }
            catch (Exception) { return null; }
        }
    }

    public static DateTime LastStart => DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Reads Windows' boot timings. <paramref name="problem"/> says why when there are none.</summary>
    public static (List<BootRecord> Boots, List<BootCulprit> Culprits) Read(out string? problem, int days = 365)
    {
        var boots = new List<BootRecord>();
        var culprits = new List<BootCulprit>();
        problem = null;
        try
        {
            string query = $"*[System[(EventID=100 or (EventID>=101 and EventID<=110)) and TimeCreated[timediff(@SystemTime) <= {(long)days * 86400000}]]]";
            using var reader = new EventLogReader(new EventLogQuery(Log, PathType.LogName, query));
            for (EventRecord? record = reader.ReadEvent(); record != null; record = reader.ReadEvent())
            {
                using (record)
                {
                    var data = XDocument.Parse(record.ToXml()).Descendants().Where(e => e.Name.LocalName == "Data")
                        .GroupBy(e => (string?)e.Attribute("Name") ?? "").ToDictionary(g => g.Key, g => g.First().Value);
                    double Seconds(string name) => data.TryGetValue(name, out string? text) && double.TryParse(text, out double ms) ? ms / 1000 : 0;
                    DateTime when = record.TimeCreated ?? DateTime.Now;
                    if (record.Id == 100)
                    {
                        boots.Add(new BootRecord
                        {
                            When = when, TotalSeconds = Seconds("BootTime"), MainSeconds = Seconds("MainPathBootTime"), AfterSeconds = Seconds("BootPostBootTime"),
                            KernelSeconds = Seconds("BootKernelInitTime"), DriverSeconds = Seconds("BootDriverInitTime"), DeviceSeconds = Seconds("BootDevicesInitTime"),
                            ServiceSeconds = Seconds("BootCriticalServicesInitTime"),
                            ProfileSeconds = Seconds("BootUserProfileProcessingTime") + Seconds("BootMachineProfileProcessingTime"),
                            ExplorerSeconds = Seconds("BootExplorerInitTime"),
                            StartupApps = data.TryGetValue("BootNumStartupApps", out string? apps) && int.TryParse(apps, out int n) ? n : 0,
                            AfterUpdate = data.TryGetValue("BootIsRebootAfterInstall", out string? after) && after.Equals("true", StringComparison.OrdinalIgnoreCase),
                        });
                    }
                    else
                    {
                        string name = data.GetValueOrDefault("FriendlyName") is { Length: > 0 } friendly ? friendly : data.GetValueOrDefault("Name") ?? "";
                        if (name.Length == 0) continue;
                        culprits.Add(new BootCulprit
                        {
                            When = when, Name = name, TotalSeconds = Seconds("TotalTime"), ExtraSeconds = Seconds("DegradationTime"),
                            Kind = record.Id switch { 101 => "Program", 102 => "Driver", 103 => "Service", 106 => "Background tidy-up", 109 => "Device", _ => "Windows" },
                        });
                    }
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            problem = "Windows only shows its boot timings to administrators. Start System Mania as administrator to see them.";
        }
        catch (EventLogNotFoundException)
        {
            problem = "This PC does not keep Windows' boot performance log.";
        }
        catch (Exception ex)
        {
            problem = "Windows' boot timings could not be read: " + ex.Message;
        }
        if (problem == null && boots.Count == 0)
            problem = "Windows has not recorded any start-up timings yet. It notes one after each full restart (not after waking from sleep).";
        // The same culprit on several boots becomes one line with its worst time.
        var merged = culprits.GroupBy(c => (c.Kind, c.Name.ToLowerInvariant())).Select(g =>
        {
            var worst = g.OrderByDescending(c => c.TotalSeconds).First();
            return new BootCulprit { Kind = worst.Kind, Name = worst.Name, TotalSeconds = worst.TotalSeconds, ExtraSeconds = g.Max(c => c.ExtraSeconds), Times = g.Count(), When = g.Max(c => c.When) };
        }).OrderByDescending(c => c.Times * c.TotalSeconds).ToList();
        return (boots.OrderBy(b => b.When).ToList(), merged);
    }
}

/// <summary>Performance Mania's boot time tab.</summary>
public class BootTimeView : ManiaPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 4, 0, 0) };

    public BootTimeView()
    {
        Content = Ui.Scroll(_panel);
        _panel.Children.Add(Ui.Muted("Reading Windows' boot timings…"));
        Ui.OnFirstShow(this, () => _ = LoadAsync());
    }

    private async Task LoadAsync()
    {
        string? problem = null;
        var (boots, culprits) = await Task.Run(() => BootTime.Read(out problem));
        _panel.Children.Clear();

        var top = new StackPanel();
        top.Children.Add(Ui.Heading("Starting up"));
        if (boots.Count > 0)
        {
            var last = boots[^1];
            var usual = boots.Count >= 3 ? boots.Select(b => b.TotalSeconds).OrderBy(s => s).ElementAt(boots.Count / 2) : (double?)null;
            top.Children.Add(Ui.Text($"{last.TotalSeconds:0} seconds", 22, true, last.TotalSeconds > 90 ? "Warn" : "Ink"));
            top.Children.Add(Ui.Muted($"The last full start-up Windows timed ({last.When:d MMMM, HH:mm}), from Windows starting to the desktop being settled." +
                                      (usual != null ? $"  The usual figure on this PC is {usual:0} seconds." : "")));
            var parts = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            void Part(string label, double seconds) { if (seconds < 0.05) return; var f = Ui.Fact(label, $"{seconds:0.0} s"); f.Margin = new Thickness(0, 0, 28, 4); parts.Children.Add(f); }
            Part("Until the desktop appears", last.MainSeconds);
            Part("Start-up programs and settling", last.AfterSeconds);
            Part("Windows core", last.KernelSeconds);
            Part("Drivers", last.DriverSeconds);
            Part("Devices", last.DeviceSeconds);
            Part("Signing in", last.ProfileSeconds);
            Part("Desktop (Explorer)", last.ExplorerSeconds);
            if (last.StartupApps > 0) { var f = Ui.Fact("Start-up programs", last.StartupApps.ToString()); f.Margin = new Thickness(0, 0, 28, 4); parts.Children.Add(f); }
            top.Children.Add(parts);
            if (last.AfterSeconds > last.MainSeconds && last.AfterSeconds > 20)
                top.Children.Add(Ui.Status(2, "Most of the time goes after the desktop appears", "That is start-up programs and services. The Startup and Background services tabs show which can be switched off or delayed."));
        }
        else top.Children.Add(Ui.Status(1, problem ?? "No timings.", ""));
        var extra = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (BootTime.FirmwareSeconds is double firmware)
        {
            var f = Ui.Fact("Before Windows starts (the PC's firmware)", $"{firmware:0.0} s");
            f.Margin = new Thickness(0, 0, 28, 4);
            extra.Children.Add(f);
        }
        extra.Children.Add(Ui.Fact("Running since", $"{BootTime.LastStart:d MMM, HH:mm}  ({Ui.Ago(BootTime.LastStart)})"));
        top.Children.Add(extra);
        if (BootTime.FirmwareSeconds > 20)
            top.Children.Add(Ui.Status(1, "The firmware takes a long time before Windows even starts",
                "That part is set in the PC's BIOS/UEFI setup (fast boot, memory checks, waiting for devices), not in Windows."));
        _panel.Children.Add(Ui.Card(top));

        if (boots.Count >= 2)
        {
            var history = new StackPanel();
            history.Children.Add(Ui.Heading($"The last {boots.Count} start-ups (seconds)"));
            var total = new ChartSeries { Name = "Whole start-up", Color = LineChart.Blue };
            total.Values.AddRange(boots.Select(b => b.TotalSeconds));
            var main = new ChartSeries { Name = "Until the desktop appears", Color = LineChart.Orange };
            main.Values.AddRange(boots.Select(b => b.MainSeconds));
            var chart = Ui.Chart(170, total, main);
            chart.ShowDots = boots.Count <= 40;
            chart.XStart = boots[0].When.ToString("d MMM yyyy");
            chart.XEnd = boots[^1].When.ToString("d MMM yyyy");
            history.Children.Add(chart);
            history.Children.Add(Ui.Muted("Blue: the whole start-up.  Orange: until the desktop appears.", 12));
            var grid = Ui.Grid(("When", "WhenText", 150), ("Whole start-up", "TotalText", 120), ("To desktop", "MainText", 110), ("After desktop", "AfterText", 110), ("", "Note", 0));
            grid.ItemsSource = boots.AsEnumerable().Reverse().Take(30).ToList();
            grid.MaxHeight = 230;
            grid.Margin = new Thickness(0, 10, 0, 0);
            history.Children.Add(grid);
            _panel.Children.Add(Ui.Card(history));
        }

        if (culprits.Count > 0)
        {
            var slow = new StackPanel();
            slow.Children.Add(Ui.Heading("What Windows blamed for slow start-ups"));
            var grid = Ui.Grid(("What", "Name", 0), ("Kind", "Kind", 140), ("Took", "TotalText", 90), ("Slower than usual by", "ExtraText", 150), ("How often", "TimesText", 100), ("Last", "LastText", 100));
            grid.ItemsSource = culprits.Take(40).ToList();
            grid.MaxHeight = 300;
            slow.Children.Add(grid);
            slow.Children.Add(Ui.Muted("Windows notes these itself when a start-up is slower than it should be. A program here can be switched off under Startup; a service under Background services.", 12));
            _panel.Children.Add(Ui.Card(slow));
        }
    }
}
