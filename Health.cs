using System.IO;
using System.Net;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>One side of the PC's condition. Score 0–100; Level 0 good, 1 note, 2 warning, 3 bad.</summary>
public record HealthPart(string Area, int Score, int Level, string Headline, string Detail, string Section);

public record TimelineItem(DateTime When, string Kind, string Group, string Title, string Detail)
{
    public string WhenText => When.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>Pulls every tool's findings together into one mark, a timeline and a report.</summary>
public static class Health
{
    /// <summary>Set by Driver Mania after a scan; null until one has run.</summary>
    public static int? PendingDriverUpdates { get; set; }

    private static HealthPart Part(string area, int score, string headline, string detail, string section) =>
        new(area, Math.Clamp(score, 0, 100), score >= 85 ? 0 : score >= 65 ? 2 : 3, headline, detail, section);

    public static List<HealthPart> Assess(bool withSecurity = true)
    {
        var parts = new List<HealthPart>();
        void Try(Action read) { try { read(); } catch (Exception) { } }

        Try(() =>
        {
            var crashes = Crashes.Load(30);
            int blue = crashes.Count(c => c.Kind == CrashKind.BlueScreen), power = crashes.Count(c => c.Kind == CrashKind.UnexpectedShutdown),
                programs = crashes.Count(c => !c.IsSystem);
            int score = 100 - blue * 25 - power * 10 - Math.Min(20, programs * 2);
            parts.Add(Part("Stability", score,
                blue + power + programs == 0 ? "No crashes in the last 30 days"
                    : string.Join(", ", new[] { blue > 0 ? $"{blue} blue screen{(blue == 1 ? "" : "s")}" : "", power > 0 ? $"{power} sudden shut-down{(power == 1 ? "" : "s")}" : "",
                        programs > 0 ? $"{programs} program crash{(programs == 1 ? "" : "es")}" : "" }.Where(s => s.Length > 0)) + " in the last 30 days",
                blue > 0 ? "Crash Mania explains each blue screen and what changed beforehand." : "", "Crash Mania"));
        });

        Try(() =>
        {
            var disks = Disks.Read();
            DiskLife.Record(disks);
            var history = DiskLife.Load();
            var forecasts = disks.Select(d => (Disk: d, Forecast: DiskLife.Forecast(d, history))).ToList();
            var worst = forecasts.OrderByDescending(f => f.Forecast.Level).First();
            var full = disks.SelectMany(d => d.Volumes).Where(v => v.Size > 0 && 100.0 * v.Free / v.Size < 10).ToList();
            int score = worst.Forecast.Level switch { 3 => 30, 2 => 65, _ => 100 } - full.Count * 12;
            parts.Add(Part("Disks", score,
                worst.Forecast.Level >= 2 ? $"{worst.Disk.Model}: {worst.Forecast.Headline}" : full.Count > 0 ? $"Volume {full[0].Letter} is nearly full ({100.0 * full[0].Free / full[0].Size:0}% free)"
                    : $"{disks.Count} disk{(disks.Count == 1 ? "" : "s")} healthy, with room to spare",
                full.Count > 0 ? "A nearly full disk slows Windows and SSDs alike. Disk Mania shows where the space went." : worst.Forecast.Level >= 2 ? worst.Forecast.Detail : "", "Disk Mania"));
        });

        Try(() =>
        {
            var runs = Benchmarks.LoadRuns().OrderBy(r => r.WhenUtc).ToList();
            if (runs.Count == 0)
            {
                parts.Add(new("Speed", 100, 1, "No benchmark has been run yet", "A first run gives later ones something to be compared with.", "Benchmark Mania"));
                return;
            }
            var last = runs[^1];
            var drops = new List<string>();
            foreach (var (name, value) in new (string, Func<BenchmarkRun, double?>)[] { ("CPU", r => r.CpuMulti), ("memory", r => r.Memory), ("graphics", r => r.Gpu) })
            {
                var earlier = runs.Take(runs.Count - 1).Select(value).Where(v => v != null).Select(v => v!.Value).ToList();
                if (value(last) is double now && earlier.Count > 0 && now < earlier.Max() * 0.9) drops.Add($"{name} {1 - now / earlier.Max():0%} below its best");
            }
            parts.Add(Part("Speed", 100 - drops.Count * 15, drops.Count == 0 ? $"The last benchmark ({last.When:d MMM}) matched this PC's best" : "Last benchmark: " + string.Join(", ", drops),
                drops.Count > 0 ? "Benchmark Mania's “What changed?” lists the likely reasons." : (DateTime.Now - last.When).TotalDays > 45 ? "That was a while ago; a fresh run would show whether anything has slipped." : "", "Benchmark Mania"));
        });

        Try(() =>
        {
            var spells = ThrottleWatch.Load().Where(e => e.StartUtc > DateTime.UtcNow.AddDays(-30)).ToList();
            var now = MonitorHub.Watch.Status.Where(s => s.Level >= 2).ToList();
            int score = 100 - Math.Min(30, spells.Count * 3) - now.Count * 15;
            parts.Add(Part("Heat", score,
                now.Count > 0 ? $"{now[0].Part} is being slowed down right now" : spells.Count == 0 ? "No slowing-down from heat seen in the last 30 days"
                    : $"Slowed down by heat or power limits {spells.Count} time{(spells.Count == 1 ? "" : "s")} in the last 30 days",
                MonitorHub.Latest is { CpuTempC: double temp } ? $"The processor is at {temp:0} °C now." : "", "Monitor Mania"));
        });

        if (PendingDriverUpdates is int pending)
            parts.Add(Part("Drivers", pending == 0 ? 100 : Math.Max(60, 92 - pending * 4), pending == 0 ? "Every driver is up to date" : $"{pending} driver update{(pending == 1 ? " is" : "s are")} waiting", "", "Driver Mania"));
        else
            parts.Add(new("Drivers", 100, 1, "Drivers have not been checked in this session", "Scan for updates in Driver Mania.", "Driver Mania"));

        Try(() =>
        {
            var battery = Battery.Read(false);
            if (battery.HealthPercent is double health)
                parts.Add(Part("Battery", health >= 80 ? 100 : health >= 60 ? 70 : 40, $"The battery holds {health:0}% of its original capacity",
                    health < 60 ? "It is worn out: expect short running times." : "", "Monitor Mania"));
        });

        if (withSecurity)
            Try(() =>
            {
                var items = SecurityCheck.Read();
                int bad = items.Count(i => i.Level == 3), warn = items.Count(i => i.Level == 2);
                parts.Add(Part("Security", SecurityCheck.Score(items),
                    bad > 0 ? items.First(i => i.Level == 3).Title : warn > 0 ? items.First(i => i.Level == 2).Title + (warn > 1 ? $" (and {warn - 1} more to look at)" : "") : "Windows' protections are all in place",
                    "", "Security Mania"));
            });
        return parts;
    }

    /// <summary>One mark out of 100: the average, pulled down hard by anything that is plainly wrong.</summary>
    public static int Overall(List<HealthPart> parts)
    {
        var scored = parts.Where(p => p.Level != 1 || p.Score < 100).ToList();
        if (scored.Count == 0) return 100;
        double average = scored.Average(p => p.Score), worst = scored.Min(p => p.Score);
        return (int)Math.Round(Math.Min(average, worst + 20));
    }

    public static string Word(int score) => score >= 90 ? "Excellent" : score >= 80 ? "Good" : score >= 65 ? "Fair" : score >= 45 ? "Needs attention" : "Poor";

    /// <summary>Everything on record that happened to the PC in the period, newest first.</summary>
    public static List<TimelineItem> Timeline(DateTime from, DateTime to)
    {
        var list = new List<TimelineItem>();
        void Try(Action read) { try { read(); } catch (Exception) { } }
        Try(() =>
        {
            foreach (var change in ChangeFinder.Between(from, to))
                list.Add(new(change.When, change.Kind, "Changes", change.Title, change.Detail));
        });
        Try(() =>
        {
            foreach (var crash in Crashes.Load(Math.Clamp((int)(DateTime.Now - from).TotalDays + 1, 1, 365)).Where(c => c.When >= from && c.When <= to))
                list.Add(new(crash.When, crash.KindText, "Problems", crash.What, ""));
        });
        Try(() =>
        {
            foreach (var spell in ThrottleWatch.Load().Where(e => e.StartUtc.ToLocalTime() >= from && e.StartUtc.ToLocalTime() <= to))
                list.Add(new(spell.StartUtc.ToLocalTime(), "Slowed down", "Problems", $"{spell.Part}: {spell.Cause}", spell.Detail));
        });
        Try(() =>
        {
            foreach (var alert in HogWatch.Load().Where(a => a.WhenUtc.ToLocalTime() >= from && a.WhenUtc.ToLocalTime() <= to))
                list.Add(new(alert.WhenUtc.ToLocalTime(), "Alert", "Problems", alert.Title, alert.Detail));
        });
        Try(() =>
        {
            foreach (var run in Benchmarks.LoadRuns().Where(r => r.When >= from && r.When <= to))
                list.Add(new(run.When, "Benchmark", "Tests", $"CPU {run.CpuMultiText}   Memory {run.MemoryText}   GPU {run.GpuText}" + (run.Note.Length > 0 ? $"   “{run.Note}”" : ""), ""));
        });
        Try(() =>
        {
            foreach (var test in Disks.LoadResults().Where(r => r.WhenUtc.ToLocalTime() >= from && r.WhenUtc.ToLocalTime() <= to))
                list.Add(new(test.WhenUtc.ToLocalTime(), "Disk test", "Tests", $"{test.Volume} {test.Model}:  read {test.SeqReadMBps:N0} MB/s, write {test.SeqWriteMBps:N0} MB/s", ""));
        });
        Try(() =>
        {
            foreach (var test in StressTest.Load().Where(r => r.WhenUtc.ToLocalTime() >= from && r.WhenUtc.ToLocalTime() <= to))
                list.Add(new(test.WhenUtc.ToLocalTime(), "Stress test", "Tests", $"{test.PartsText} for {test.LengthText}:  {test.VerdictText}", test.HeatText));
        });
        Try(() =>
        {
            foreach (var test in Network.Load().Where(r => r.WhenUtc.ToLocalTime() >= from && r.WhenUtc.ToLocalTime() <= to))
                list.Add(new(test.WhenUtc.ToLocalTime(), "Network test", "Tests", $"Download {test.DownText}, upload {test.UpText}, reply time {test.PingText}", test.ViaText));
        });
        return list.OrderByDescending(i => i.When).ToList();
    }

    public static string ReportFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "System Mania Reports");

    /// <summary>Writes a report on the given month as a web page and returns where it is.</summary>
    public static string WriteReport(DateTime month)
    {
        var from = new DateTime(month.Year, month.Month, 1);
        var to = from.AddMonths(1) > DateTime.Now ? DateTime.Now : from.AddMonths(1);
        bool current = from.AddMonths(1) > DateTime.Now;
        var parts = current ? Assess() : new List<HealthPart>();
        var events = Timeline(from, to);
        static string E(string text) => WebUtility.HtmlEncode(text);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>System Mania report – " + E(from.ToString("MMMM yyyy")) + "</title><style>" +
                    "body{font-family:Segoe UI,Arial,sans-serif;max-width:900px;margin:32px auto;padding:0 20px;color:#1b2437;background:#f3f5f9}" +
                    "h1{margin-bottom:0}h2{margin-top:32px;border-bottom:2px solid #d5dcea;padding-bottom:6px}.muted{color:#667085}" +
                    ".card{background:#fff;border:1px solid #e3e7ef;border-radius:8px;padding:16px 20px;margin:12px 0}" +
                    ".score{font-size:56px;font-weight:700}.good{color:#15803d}.warn{color:#b45309}.bad{color:#c0261c}" +
                    "table{border-collapse:collapse;width:100%}td,th{text-align:left;padding:6px 10px;border-bottom:1px solid #e3e7ef;vertical-align:top}th{background:#26355a;color:#fff}" +
                    ".stat{display:inline-block;margin-right:36px}.stat b{display:block;font-size:26px}</style></head><body>");
        html.Append($"<h1>System Mania report</h1><p class=\"muted\">{E(Environment.MachineName)} · {E(from.ToString("MMMM yyyy"))} · written {E(DateTime.Now.ToString("d MMMM yyyy, HH:mm"))}</p>");

        if (parts.Count > 0)
        {
            int score = Overall(parts);
            html.Append($"<div class=\"card\"><span class=\"score {(score >= 80 ? "good" : score >= 65 ? "warn" : "bad")}\">{score}</span> out of 100 – <b>{E(Word(score))}</b><table style=\"margin-top:10px\">");
            foreach (var part in parts)
                html.Append($"<tr><td><b>{E(part.Area)}</b></td><td class=\"{(part.Level == 0 ? "good" : part.Level == 1 ? "muted" : part.Level == 2 ? "warn" : "bad")}\">{(part.Level == 1 ? "–" : part.Score.ToString())}</td><td>{E(part.Headline)}<br><span class=\"muted\">{E(part.Detail)}</span></td></tr>");
            html.Append("</table></div>");
        }

        html.Append("<h2>The month in numbers</h2><div class=\"card\">");
        void Stat(string label, int count) => html.Append($"<span class=\"stat\"><b>{count}</b>{E(label)}</span>");
        Stat("driver changes", events.Count(e => e.Kind.StartsWith("Driver")));
        Stat("Windows updates", events.Count(e => e.Kind == "Windows update"));
        Stat("programs changed", events.Count(e => e.Kind.StartsWith("Program")));
        Stat("crashes and freezes", events.Count(e => e.Group == "Problems" && e.Kind is not ("Alert" or "Slowed down")));
        Stat("times slowed by heat", events.Count(e => e.Kind == "Slowed down"));
        Stat("tests run", events.Count(e => e.Group == "Tests"));
        html.Append("</div>");

        var runs = Benchmarks.LoadRuns().Where(r => r.When >= from && r.When <= to).OrderBy(r => r.WhenUtc).ToList();
        if (runs.Count > 0)
        {
            html.Append("<h2>Benchmarks</h2><table><tr><th>When</th><th>CPU – one core</th><th>CPU – all cores</th><th>Memory</th><th>GPU</th></tr>");
            foreach (var run in runs) html.Append($"<tr><td>{E(run.Label)}</td><td>{E(run.CpuSingleText)}</td><td>{E(run.CpuMultiText)}</td><td>{E(run.MemoryText)}</td><td>{E(run.GpuText)}</td></tr>");
            html.Append("</table>");
            if (runs.Count >= 2 && runs[0].CpuMulti is double first && runs[^1].CpuMulti is double last && first > 0)
                html.Append($"<p class=\"muted\">CPU (all cores) went from {first:N0} to {last:N0} over the month ({last / first - 1:+0.0%;−0.0%}).</p>");
        }

        if (current)
        {
            try
            {
                var disks = Disks.Read();
                var history = DiskLife.Load();
                html.Append("<h2>Disks</h2><table><tr><th>Disk</th><th>Life forecast</th><th>Free space</th></tr>");
                foreach (var disk in disks.OrderBy(d => d.VolumeOrder))
                {
                    var forecast = DiskLife.Forecast(disk, history);
                    html.Append($"<tr><td>{E(disk.Name)}</td><td class=\"{(forecast.Level >= 3 ? "bad" : forecast.Level == 2 ? "warn" : "")}\">{E(forecast.Headline)}</td><td>" +
                                E(string.Join(", ", disk.Volumes.Where(v => v.Size > 0).Select(v => $"{v.Letter} {100.0 * v.Free / v.Size:0}%"))) + "</td></tr>");
                }
                html.Append("</table>");
            }
            catch (Exception) { }
        }

        foreach (var (title, group) in new[] { ("Problems", "Problems"), ("What changed on the PC", "Changes"), ("Tests", "Tests") })
        {
            var rows = events.Where(e => e.Group == group).ToList();
            html.Append($"<h2>{E(title)}</h2>");
            if (rows.Count == 0) { html.Append("<p class=\"muted\">None on record this month.</p>"); continue; }
            html.Append("<table><tr><th style=\"width:140px\">When</th><th style=\"width:150px\">Kind</th><th>What</th></tr>");
            foreach (var row in rows.Take(300))
                html.Append($"<tr><td>{E(row.WhenText)}</td><td>{E(row.Kind)}</td><td>{E(row.Title)}{(row.Detail.Length > 0 ? "<br><span class=\"muted\">" + E(row.Detail) + "</span>" : "")}</td></tr>");
            html.Append("</table>");
            if (rows.Count > 300) html.Append($"<p class=\"muted\">… and {rows.Count - 300} more.</p>");
        }
        html.Append("<p class=\"muted\" style=\"margin-top:40px\">Made by System Mania " + E(AppUpdater.VersionLabel) + " from the records it and Windows keep on this PC. Nothing in this report was sent anywhere.</p></body></html>");

        Directory.CreateDirectory(ReportFolder);
        string path = Path.Combine(ReportFolder, $"System Mania report {from:yyyy-MM}.html");
        File.WriteAllText(path, html.ToString(), Encoding.UTF8);
        return path;
    }
}

/// <summary>The Home screen: one mark for the PC, what is behind it, the recent timeline and the monthly report.</summary>
public class HomeView : ManiaPage
{
    private readonly StackPanel _overview = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly DataGrid _timeline = Ui.Grid(("When", "WhenText", 150), ("Kind", "Kind", 170), ("What", "Title", 0));
    private readonly TextBlock _timelineNote = Ui.Muted("");
    private readonly ComboBox _period = new() { Width = 150, Margin = new Thickness(0, 0, 12, 0) };
    private readonly ComboBox _month = new() { Width = 180, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _reportNote = Ui.Muted("");
    private List<TimelineItem> _items = new();
    private string _group = "";
    private bool _loading;

    /// <summary>Asks the main window to show one of the tools ("Disk Mania", …).</summary>
    public event Action<string>? Navigate;

    public HomeView()
    {
        // ----- Timeline tab -----
        foreach (var (text, days) in new[] { ("Last 7 days", 7), ("Last 30 days", 30), ("Last 90 days", 90), ("Last year", 365) })
            _period.Items.Add(new ComboBoxItem { Content = text, Tag = days });
        _period.SelectedIndex = 1;
        _period.SelectionChanged += (_, _) => { if (IsLoaded) _ = LoadTimelineAsync(); };
        var filter = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
        filter.Children.Add(_period);
        foreach (var (text, group) in new[] { ("Everything", ""), ("Changes", "Changes"), ("Problems", "Problems"), ("Tests", "Tests") })
        {
            var radio = new RadioButton { Content = text, IsChecked = group == "", GroupName = "TimelineFilter" };
            radio.Margin = new Thickness(0, 0, 6, 0);
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked != true) return; _group = group; ShowTimeline(); };
            filter.Children.Add(radio);
        }
        _timelineNote.VerticalAlignment = VerticalAlignment.Center;
        _timelineNote.Margin = new Thickness(14, 0, 0, 0);
        filter.Children.Add(_timelineNote);
        var detail = Ui.Muted("");
        detail.Margin = new Thickness(0, 8, 0, 0);
        _timeline.SelectionChanged += (_, _) => detail.Text = (_timeline.SelectedItem as TimelineItem)?.Detail ?? "";
        var timelineTab = new DockPanel();
        DockPanel.SetDock(filter, Dock.Top);
        DockPanel.SetDock(detail, Dock.Bottom);
        timelineTab.Children.Add(filter);
        timelineTab.Children.Add(detail);
        timelineTab.Children.Add(_timeline);

        // ----- Report tab -----
        for (int back = 0; back < 12; back++)
        {
            var month = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(-back);
            _month.Items.Add(new ComboBoxItem { Content = month.ToString("MMMM yyyy") + (back == 0 ? " (so far)" : ""), Tag = month });
        }
        _month.SelectedIndex = 0;
        var report = new StackPanel();
        report.Children.Add(Ui.Heading("Monthly report"));
        report.Children.Add(Ui.Muted("A page you can keep, print or send: the PC's health mark, what was installed and changed, every crash, the benchmark and disk results, " +
                                     "and the disks' life forecasts for the month. It is saved in Documents › System Mania Reports and opens in your web browser."));
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        line.Children.Add(_month);
        Button? make = null;
        make = Ui.Button("Create the report", async () =>
        {
            var month = (DateTime)((ComboBoxItem)_month.SelectedItem!).Tag!;
            make!.IsEnabled = false;
            _reportNote.Text = "Gathering the month's records…";
            try
            {
                string path = await Task.Run(() => Health.WriteReport(month));
                _reportNote.Text = "Saved: " + path;
                Ui.Open(path);
            }
            catch (Exception ex) { _reportNote.Text = "The report could not be written: " + ex.Message; }
            make.IsEnabled = true;
        }, primary: true);
        line.Children.Add(make);
        line.Children.Add(Ui.Button("Open the reports folder", () => { Directory.CreateDirectory(Health.ReportFolder); Ui.Open(Health.ReportFolder); }));
        report.Children.Add(line);
        _reportNote.Margin = new Thickness(0, 10, 0, 0);
        report.Children.Add(_reportNote);
        var reportTab = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        reportTab.Children.Add(Ui.Card(report));

        _overview.Children.Add(Ui.Muted("Looking the PC over…"));
        Content = Ui.Tabs(Ui.Tab("Health", Ui.Scroll(_overview)), Ui.Tab("Timeline", timelineTab), Ui.Tab("Monthly report", reportTab));
        Ui.OnFirstShow(this, () => { _ = LoadAsync(); _ = LoadTimelineAsync(); });
    }

    public async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            // The quick parts first; the security check takes a while and joins when it is ready.
            var parts = await Task.Run(() => Health.Assess(withSecurity: false));
            ShowHealth(parts, checking: true);
            parts = await Task.Run(() => Health.Assess());
            ShowHealth(parts, checking: false);
        }
        finally { _loading = false; }
    }

    private void ShowHealth(List<HealthPart> parts, bool checking)
    {
        _overview.Children.Clear();
        int score = Health.Overall(parts);
        var top = new DockPanel();
        var again = Ui.Button("Check again", () => _ = LoadAsync());
        again.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(again, Dock.Right);
        top.Children.Add(again);
        var mark = new StackPanel { Orientation = Orientation.Horizontal };
        mark.Children.Add(Ui.Text(score.ToString(), 54, true, score >= 80 ? "Good" : score >= 65 ? "Warn" : "Bad"));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        words.Children.Add(Ui.Text($"out of 100  –  {Health.Word(score)}", 20, true));
        int wrong = parts.Count(p => p.Level >= 2);
        words.Children.Add(Ui.Muted((wrong == 0 ? "Nothing needs attention." : $"{wrong} thing{(wrong == 1 ? "" : "s")} to look at, listed first below.") +
                                    (checking ? "  Still checking security…" : "")));
        mark.Children.Add(words);
        top.Children.Add(mark);
        _overview.Children.Add(Ui.Card(top));

        var list = new StackPanel();
        list.Children.Add(Ui.Heading("What is behind the mark"));
        foreach (var part in parts.OrderByDescending(p => p.Level == 1 ? 1.5 : p.Level).ThenBy(p => p.Score))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var open = Ui.Button(part.Section + "  →", () => Navigate?.Invoke(part.Section));
            open.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(open, Dock.Right);
            row.Children.Add(open);
            var number = Ui.Text(part.Level == 1 ? "–" : part.Score.ToString(), 15, true, part.Level == 0 ? "Good" : part.Level == 1 ? "Muted" : part.Level == 2 ? "Warn" : "Bad");
            number.Width = 44;
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number);
            var area = Ui.Text(part.Area, 13, true);
            area.Width = 90;
            area.Margin = new Thickness(0, 1, 0, 0);
            DockPanel.SetDock(area, Dock.Left);
            row.Children.Add(area);
            var text = new StackPanel { Margin = new Thickness(0, 1, 0, 6) };
            text.Children.Add(Ui.Text(part.Headline));
            if (part.Detail.Length > 0) text.Children.Add(Ui.Muted(part.Detail, 12));
            row.Children.Add(text);
            list.Children.Add(row);
        }
        _overview.Children.Add(Ui.Card(list));

        var recent = new StackPanel();
        recent.Children.Add(Ui.Heading("The last seven days"));
        var week = _items.Where(i => i.When >= DateTime.Now.AddDays(-7)).Take(12).ToList();
        if (week.Count == 0) recent.Children.Add(Ui.Muted(_items.Count == 0 ? "Reading the records…" : "Nothing on record."));
        foreach (var item in week)
            recent.Children.Add(Ui.Fact($"{item.When:ddd d MMM, HH:mm}   {item.Kind}", item.Title, item.Group == "Problems" ? "Warn" : null));
        _overview.Children.Add(Ui.Card(recent));
        _lastParts = parts;
        _lastChecking = checking;
    }

    private List<HealthPart>? _lastParts;
    private bool _lastChecking;

    private async Task LoadTimelineAsync()
    {
        int days = (int)((ComboBoxItem)_period.SelectedItem!).Tag!;
        _timelineNote.Text = "Reading the records…";
        _items = await Task.Run(() => Health.Timeline(DateTime.Now.AddDays(-days), DateTime.Now));
        ShowTimeline();
        if (_lastParts != null) ShowHealth(_lastParts, _lastChecking);
    }

    private void ShowTimeline()
    {
        var shown = _items.Where(i => _group.Length == 0 || i.Group == _group).ToList();
        _timeline.ItemsSource = shown;
        _timelineNote.Text = $"{shown.Count:N0} entries";
    }
}
