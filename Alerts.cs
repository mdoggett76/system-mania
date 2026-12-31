using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

public class ResourceAlert
{
    public DateTime WhenUtc { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = "";
    public string Program { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string WhenText => WhenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// Watches for a program that hogs the processor or memory for minutes on end, and for the PC running
/// hot for a long spell, and raises an alert (once per program per half hour).
/// </summary>
public static class HogWatch
{
    private static string FilePath => Path.Combine(AppSettings.Folder, "alerts.json");
    private static readonly object Gate = new();
    private static readonly Dictionary<string, List<(DateTime When, double Cpu)>> History = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DateTime> LastRaised = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<(DateTime When, double Temp)> Heat = new();
    private static int _quiet;

    public static event Action<ResourceAlert>? Raised;

    /// <summary>System Mania's own heavy work (benchmarks, stress tests) is not a hog: hold alerts while it runs.</summary>
    public static IDisposable Hold()
    {
        Interlocked.Increment(ref _quiet);
        return new Release();
    }

    private sealed class Release : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref _quiet); }
    }

    public static List<ResourceAlert> Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<ResourceAlert>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch (Exception) { }
            return new();
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            try { File.Delete(FilePath); } catch (Exception) { }
        }
    }

    private static void Raise(ResourceAlert alert)
    {
        var all = Load();
        all.Add(alert);
        if (all.Count > 500) all.RemoveRange(0, all.Count - 500);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all));
            }
            catch (Exception) { }
        }
        Raised?.Invoke(alert);
    }

    /// <summary>Takes one reading. <paramref name="now"/> is only given by tests.</summary>
    public static void Feed(MonitorSample sample, DateTime? now = null, AppSettings? settings = null)
    {
        settings ??= AppSettings.Current;
        if (!settings.AlertsOn || sample.Processes.Count == 0) return;
        DateTime time = now ?? DateTime.Now;
        var window = TimeSpan.FromMinutes(Math.Max(1, settings.AlertMinutes));
        bool quiet = Volatile.Read(ref _quiet) > 0;
        string self = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "SystemMania");

        var byName = sample.Processes.Where(p => p.Id > 4 && p.Name.Length > 0 && !p.Name.Equals(self, StringComparison.OrdinalIgnoreCase)
                                                 && !settings.AlertIgnore.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Cpu: g.Sum(p => p.CpuPercent), Memory: g.Sum(p => p.MemoryBytes)), StringComparer.OrdinalIgnoreCase);

        lock (History)
        {
            foreach (string gone in History.Keys.Where(k => !byName.ContainsKey(k)).ToList()) History.Remove(gone);
            foreach (var (name, use) in byName)
            {
                if (!History.TryGetValue(name, out var list)) History[name] = list = new();
                list.Add((time, use.Cpu));
                list.RemoveAll(p => time - p.When > window + TimeSpan.FromSeconds(30));
                if (quiet) { list.Clear(); continue; }
                bool cooled = !LastRaised.TryGetValue(name, out DateTime last) || time - last > TimeSpan.FromMinutes(30);
                if (!cooled) continue;

                // Busy for the whole window: the record must reach back that far, with no quiet reading in it.
                var recent = list.Where(p => time - p.When <= window).ToList();
                if (list.Count > 0 && time - list[0].When >= window && recent.Count >= 3 && recent.All(p => p.Cpu >= settings.AlertCpuPercent * 0.6)
                    && recent.Average(p => p.Cpu) >= settings.AlertCpuPercent)
                {
                    LastRaised[name] = time;
                    Raise(new ResourceAlert
                    {
                        WhenUtc = time.ToUniversalTime(), Kind = "Processor", Program = name,
                        Title = $"{name} has used {recent.Average(p => p.Cpu):0}% of the processor for {window.TotalMinutes:0} minutes",
                        Detail = "If you are not waiting for it to finish something, it may be stuck. Monitor Mania shows it under Busiest programs.",
                    });
                    continue;
                }
                long limit = settings.AlertMemoryGB > 0 ? (long)settings.AlertMemoryGB << 30 : sample.MemoryTotal / 4;
                if (limit > 0 && use.Memory >= limit && sample.MemoryPercent >= 85)
                {
                    LastRaised[name] = time;
                    Raise(new ResourceAlert
                    {
                        WhenUtc = time.ToUniversalTime(), Kind = "Memory", Program = name,
                        Title = $"{name} is using {SystemMonitor.Size(use.Memory)} and memory is {sample.MemoryPercent:0}% full",
                        Detail = "When memory runs out Windows falls back on the disk and everything slows down. Closing or restarting the program frees it.",
                    });
                }
            }

            // The PC itself running at its heat limit for five minutes, whoever is to blame.
            if (sample.CpuTempC is double temp && !quiet)
            {
                Heat.Add((time, temp));
                Heat.RemoveAll(p => time - p.When > TimeSpan.FromMinutes(5.5));
                bool cooled = !LastRaised.TryGetValue("(heat)", out DateTime last) || time - last > TimeSpan.FromMinutes(60);
                if (cooled && time - Heat[0].When >= TimeSpan.FromMinutes(5) && Heat.All(p => p.Temp >= ThrottleWatch.HotCpu))
                {
                    LastRaised["(heat)"] = time;
                    string busiest = byName.Count > 0 ? byName.MaxBy(p => p.Value.Cpu).Key : "";
                    Raise(new ResourceAlert
                    {
                        WhenUtc = time.ToUniversalTime(), Kind = "Heat", Program = busiest,
                        Title = $"The processor has been at {Heat.Average(p => p.Temp):0} °C for five minutes",
                        Detail = (busiest.Length > 0 ? $"The busiest program is {busiest}.  " : "") + "At this temperature the processor slows itself down. Check that the vents are clear.",
                    });
                }
            }
            else Heat.Clear();
        }
    }

    /// <summary>For tests: forget everything seen so far.</summary>
    public static void Reset()
    {
        lock (History) { History.Clear(); LastRaised.Clear(); Heat.Clear(); }
    }
}

/// <summary>Shows an alert as a Windows notification from an icon by the clock.</summary>
public static class Tray
{
    private static NotifyIcon? _icon;
    private static DispatcherTimer? _hide;

    /// <summary>Starts passing alerts on as notifications. Call once, on the UI thread.</summary>
    public static void Start(Window main, Action<ResourceAlert> open)
    {
        ResourceAlert? shown = null;
        HogWatch.Raised += alert => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_icon == null)
                {
                    _icon = new NotifyIcon("System Mania");
                    _icon.BalloonClicked += () => { if (shown != null) open(shown); };
                    _icon.Clicked += () => { if (shown != null) open(shown); };
                    main.Closed += (_, _) => _icon.Dispose();
                    _hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
                    _hide.Tick += (_, _) => { _hide.Stop(); _icon.Visible = false; };
                }
                shown = alert;
                _icon.Notify("System Mania", alert.Title, warning: true);
                _hide!.Stop();
                _hide.Start();
            }
            catch (Exception) { }
        });
    }
}

/// <summary>Monitor Mania's alerts tab.</summary>
public class AlertsView : ManiaPage
{
    private readonly DataGrid _grid = Ui.Grid(("When", "WhenText", 150), ("About", "Kind", 100), ("Program", "Program", 170), ("What", "Title", 0));
    private readonly CheckBox _on = new() { Content = "Tell me when a program hogs the PC", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
    private readonly ComboBox _cpu = new() { Width = 80 }, _minutes = new() { Width = 110 };
    private readonly TextBlock _detail = Ui.Muted("");
    private readonly TextBlock _ignored = Ui.Muted("", 12);

    public AlertsView()
    {
        var settings = AppSettings.Current;
        foreach (int percent in new[] { 10, 15, 25, 40, 60, 80 }) 
        {
            _cpu.Items.Add(new ComboBoxItem { Content = percent + "%", Tag = percent });
            if (percent == settings.AlertCpuPercent) _cpu.SelectedIndex = _cpu.Items.Count - 1;
        }
        foreach (int minutes in new[] { 2, 5, 10, 20 }) 
        {
            _minutes.Items.Add(new ComboBoxItem { Content = minutes + " minutes", Tag = minutes });
            if (minutes == settings.AlertMinutes) _minutes.SelectedIndex = _minutes.Items.Count - 1;
        }
        if (_cpu.SelectedIndex < 0) _cpu.SelectedIndex = 2;
        if (_minutes.SelectedIndex < 0) _minutes.SelectedIndex = 1;
        _on.IsChecked = settings.AlertsOn;
        void Changed()
        {
            settings.AlertsOn = _on.IsChecked == true;
            settings.AlertCpuPercent = (int)((ComboBoxItem)_cpu.SelectedItem!).Tag!;
            settings.AlertMinutes = (int)((ComboBoxItem)_minutes.SelectedItem!).Tag!;
            AppSettings.Save();
        }
        _on.Click += (_, _) => Changed();
        _cpu.SelectionChanged += (_, _) => { if (IsLoaded) Changed(); };
        _minutes.SelectionChanged += (_, _) => { if (IsLoaded) Changed(); };

        var options = new WrapPanel();
        TextBlock Label(string text) { var t = Ui.Muted(text); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 8, 0); return t; }
        options.Children.Add(_on);
        options.Children.Add(Label("when it uses at least"));
        options.Children.Add(_cpu);
        options.Children.Add(Label("   of the processor for"));
        options.Children.Add(_minutes);
        var top = new StackPanel();
        top.Children.Add(Ui.Heading("Resource hog alerts"));
        top.Children.Add(options);
        var about = Ui.Muted("While System Mania is open it also warns when one program takes a quarter of the memory with memory nearly full, and when the processor " +
                             "sits at its heat limit for five minutes. Each alert appears as a Windows notification and is listed here. System Mania's own benchmarks and stress tests do not count.", 12);
        about.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(about);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Ui.Button("Never alert about this program", () =>
        {
            if (_grid.SelectedItem is not ResourceAlert { Program.Length: > 0 } alert) return;
            if (!settings.AlertIgnore.Contains(alert.Program, StringComparer.OrdinalIgnoreCase)) settings.AlertIgnore.Add(alert.Program);
            AppSettings.Save();
            ShowIgnored();
        }));
        buttons.Children.Add(Ui.Button("Alert about every program again", () => { settings.AlertIgnore.Clear(); AppSettings.Save(); ShowIgnored(); }));
        buttons.Children.Add(Ui.Button("Clear the list", () => { HogWatch.Clear(); Reload(); }));

        _grid.SelectionChanged += (_, _) => _detail.Text = (_grid.SelectedItem as ResourceAlert)?.Detail ?? "";
        var layout = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var card = Ui.Card(top);
        DockPanel.SetDock(card, Dock.Top);
        layout.Children.Add(card);
        var bottom = new StackPanel();
        _detail.Margin = new Thickness(0, 8, 0, 0);
        bottom.Children.Add(_detail);
        bottom.Children.Add(buttons);
        _ignored.Margin = new Thickness(0, 6, 0, 0);
        bottom.Children.Add(_ignored);
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(_grid);
        Content = layout;

        Action<ResourceAlert> raised = _ => Dispatcher.UIThread.Post(Reload);
        Loaded += (_, _) => { HogWatch.Raised += raised; Reload(); ShowIgnored(); };
        Unloaded += (_, _) => HogWatch.Raised -= raised;
    }

    private void Reload() => _grid.ItemsSource = HogWatch.Load().AsEnumerable().Reverse().ToList();

    private void ShowIgnored()
    {
        var ignore = AppSettings.Current.AlertIgnore;
        _ignored.Text = ignore.Count == 0 ? "" : "Never alerted about: " + string.Join(", ", ignore);
    }
}

/// <summary>A small always-on-top readout of the processor, graphics and memory.</summary>
public class MiniMonitorWindow : ManiaWindow
{
    private static MiniMonitorWindow? _open;
    private readonly TextBlock _cpu = Value(), _gpu = Value(), _memory = Value(), _cpuNote = Note(), _gpuNote = Note(), _memoryNote = Note();
    private readonly Avalonia.Controls.Shapes.Rectangle _cpuBar = Fill(), _gpuBar = Fill(), _memoryBar = Fill();
    private const double BarWidth = 150;

    private static TextBlock Value() => new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Width = 44, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 8, 0) };

    private static TextBlock Note()
    {
        var note = new TextBlock { FontSize = 11.5, Width = 86, TextAlignment = TextAlignment.Right };
        note.UseResource(TextBlock.ForegroundProperty, "Muted");
        return note;
    }

    private static Avalonia.Controls.Shapes.Rectangle Fill()
    {
        var fill = new Avalonia.Controls.Shapes.Rectangle { Height = 6, RadiusX = 3, RadiusY = 3, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        fill.UseResource(Avalonia.Controls.Shapes.Shape.FillProperty, "Accent");
        return fill;
    }

    public static bool IsOpen => _open != null;

    /// <summary>Shows or hides the mini monitor and remembers the choice.</summary>
    public static void Toggle(bool? show = null)
    {
        bool want = show ?? _open == null;
        if (want && _open == null)
        {
            _open = new MiniMonitorWindow();
            _open.Show();
        }
        else if (!want && _open != null)
        {
            _open.Close();
        }
        AppSettings.Current.MiniMonitor = want;
        AppSettings.Save();
    }

    private MiniMonitorWindow()
    {
        Title = "System Mania mini monitor";
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;

        var rows = new StackPanel();
        rows.Children.Add(Row("CPU", _cpu, _cpuBar, _cpuNote));
        rows.Children.Add(Row("GPU", _gpu, _gpuBar, _gpuNote));
        rows.Children.Add(Row("RAM", _memory, _memoryBar, _memoryNote));
        var frame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 12, 7), Child = rows, Opacity = 0.96 };
        frame.UseResource(Border.BackgroundProperty, "Surface");
        frame.UseResource(Border.BorderBrushProperty, "ControlBorder");
        Content = frame;
        ToolTip.SetTip(frame, "Drag to move.  Double-click to open System Mania.  Right-click to close.");

        var settings = AppSettings.Current;
        Opened += (_, _) => Place(settings);

        PointerPressed += (_, e) =>
        {
            var pressed = e.GetCurrentPoint(this).Properties;
            if (pressed.IsRightButtonPressed) { _closing = true; return; }
            if (!pressed.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                if (App.Main is { } main)
                {
                    if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
                    main.Activate();
                }
                return;
            }
            BeginMoveDrag(e);
        };
        PointerReleased += (_, _) => { if (_closing) Toggle(false); };
        // Kept in Windows' own units, scaled to this screen, as earlier versions kept it.
        PositionChanged += (_, e) =>
        {
            if (!_placed) return;
            settings.MiniLeft = e.Point.X / RenderScaling;
            settings.MiniTop = e.Point.Y / RenderScaling;
        };
        Closed += (_, _) => AppSettings.Save();

        Action<MonitorSample> sampled = sample => Dispatcher.UIThread.Post(() => Show(sample));
        Loaded += (_, _) => { MonitorHub.Sampled += sampled; MonitorHub.Request("mini", true); if (MonitorHub.Latest is { } latest) Show(latest); };
        Closed += (_, _) => { MonitorHub.Sampled -= sampled; MonitorHub.Request("mini", false); _open = null; };
    }

    private bool _closing, _placed;

    /// <summary>Puts the readout where it was last left, or at the top right when that is no longer on the screen.</summary>
    private void Place(AppSettings settings)
    {
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
        double scale = screen.Scaling;
        var area = screen.WorkingArea;
        double left = area.X / scale, top = area.Y / scale, right = area.Right / scale, bottom = area.Bottom / scale;
        double x = settings.MiniLeft is double savedX && savedX > left - 100 && savedX < right - 60 ? savedX : right - 380;
        double y = settings.MiniTop is double savedY && savedY > top - 20 && savedY < bottom - 40 ? savedY : top + 16;
        Position = new PixelPoint((int)(x * scale), (int)(y * scale));
        _placed = true;
    }

    private static Grid Row(string label, TextBlock value, Avalonia.Controls.Shapes.Rectangle bar, TextBlock note)
    {
        var name = new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Width = 32, VerticalAlignment = VerticalAlignment.Center };
        name.UseResource(TextBlock.ForegroundProperty, "Muted");
        var track = new Avalonia.Controls.Shapes.Rectangle { Height = 6, RadiusX = 3, RadiusY = 3, Width = BarWidth };
        track.UseResource(Avalonia.Controls.Shapes.Shape.FillProperty, "Track");
        var bars = new Grid { Width = BarWidth, VerticalAlignment = VerticalAlignment.Center };
        bars.Children.Add(track);
        bars.Children.Add(bar);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(name);
        row.Children.Add(value);
        row.Children.Add(bars);
        row.Children.Add(note);
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        grid.Children.Add(row);
        return grid;
    }

    private void Show(MonitorSample sample)
    {
        void Set(TextBlock value, Avalonia.Controls.Shapes.Rectangle bar, double percent, bool hot)
        {
            value.Text = $"{percent:0}%";
            bar.Width = BarWidth * Math.Clamp(percent, 0, 100) / 100;
            bar.UseResource(Avalonia.Controls.Shapes.Shape.FillProperty, hot ? "Warn" : "Accent");
        }
        Set(_cpu, _cpuBar, sample.CpuPercent, sample.CpuTempC >= ThrottleWatch.HotCpu);
        _cpuNote.Text = sample.CpuTempC is double c ? $"{c:0} °C" : "";
        var gpu = sample.Gpus.OrderByDescending(g => g.MemoryTotal).FirstOrDefault();
        if (gpu != null)
        {
            Set(_gpu, _gpuBar, gpu.Percent, gpu.SlowdownTempC is double limit && gpu.TempC >= limit - 5);
            _gpuNote.Text = gpu.TempC is double t ? $"{t:0} °C" : "";
        }
        Set(_memory, _memoryBar, sample.MemoryPercent, sample.MemoryPercent >= 90);
        _memoryNote.Text = $"{sample.MemoryUsed / 1073741824.0:0.0} GB";
    }
}
