using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>
/// Crash Mania: every blue screen, loss of power and failing program Windows has recorded,
/// each explained in plain words with what changed on the PC beforehand.
/// </summary>
public partial class CrashManiaView : ManiaPage
{
    private const int Days = 180;
    /// <summary>How far back to look for a change that might have caused a crash.</summary>
    private static readonly TimeSpan Before = TimeSpan.FromDays(3);

    private List<CrashEvent> _all = new();
    private bool _loaded;
    private int _shown; // guards against a slow answer arriving for a row no longer selected

    public CrashManiaView()
    {
        InitializeComponent();
        ShowingChanged += async showing =>
        {
            if (!showing || _loaded) return;
            _loaded = true;
            await LoadAsync();
        };
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await LoadAsync();

    private void Filter_Click(object? sender, RoutedEventArgs e)
    {
        if (_loaded) ShowList();
    }

    private async Task LoadAsync()
    {
        Headline.Text = "Reading Windows' records…";
        SubLine.Text = "";
        var (crashes, stability) = await Task.Run(() => (Crashes.Load(Days), Crashes.Stability()));
        _all = crashes;

        int blue = crashes.Count(c => c.Kind == CrashKind.BlueScreen), power = crashes.Count(c => c.Kind == CrashKind.UnexpectedShutdown);
        int programs = crashes.Count(c => c.Kind == CrashKind.ProgramCrash), hangs = crashes.Count(c => c.Kind == CrashKind.ProgramHang);
        static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
        Headline.Text = crashes.Count == 0
            ? "✓  Nothing has gone wrong"
            : string.Join(",  ", new[]
            {
                blue > 0 ? Count(blue, "blue screen", "blue screens") : "",
                power > 0 ? Count(power, "loss of power", "losses of power") : "",
                programs > 0 ? Count(programs, "program crash", "program crashes") : "",
                hangs > 0 ? Count(hangs, "program freeze", "program freezes") : "",
            }.Where(t => t.Length > 0));
        Headline.UseResource(ForegroundProperty, blue + power > 0 ? "Warn" : crashes.Count == 0 ? "Good" : "Ink");
        var oldest = crashes.LastOrDefault();
        SubLine.Text = crashes.Count == 0
            ? $"Windows has recorded no blue screens, unexpected shutdowns or failing programs in the last {Days} days."
            : $"Recorded by Windows since {oldest!.When:d MMMM yyyy}. Select one to see what it means" +
              (blue > 0 ? " and what changed on the PC beforehand." : ".") +
              (blue + power == 0 ? "  Windows itself has not failed." : "");

        if (stability.Count > 1)
        {
            StabilityPanel.IsVisible = true;
            var recent = stability.TakeLast(30).ToList();
            StabilityChart.Series.Clear();
            var series = new ChartSeries { Color = LineChart.Green };
            series.Values.AddRange(recent.Select(d => d.Index));
            StabilityChart.Series.Add(series);
            StabilityChart.XStart = recent[0].Day.ToString("d MMM");
            StabilityChart.XEnd = recent[^1].Day.ToString("d MMM");
            StabilityChart.Refresh();
            double now = recent[^1].Index;
            StabilityText.Text = $"Windows' reliability score: {now:0.0} out of 10. It falls with every failure and climbs back over failure-free days.";
        }
        ShowList();
    }

    private void ShowList()
    {
        var list = _all.Where(c => ShowAll.IsChecked == true || (ShowSystem.IsChecked == true) == c.IsSystem).ToList();
        CrashGrid.ItemsSource = list;
        ListNote.Text = list.Count == 0 ? "Nothing of this kind has been recorded." : "";
        // Start on the most serious thing there is.
        CrashGrid.SelectedItem = list.FirstOrDefault(c => c.Kind == CrashKind.BlueScreen) ?? list.FirstOrDefault();
        if (CrashGrid.SelectedItem == null) ShowCrash(null);
    }

    private void CrashGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowCrash(CrashGrid.SelectedItem as CrashEvent);

    // ---------- Building blocks ----------

    private TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 6) };
        block.UseResource(ForegroundProperty, "Muted");
        return block;
    }

    private static TextBlock Para(string text, string? brush = null, bool bold = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        if (bold) block.FontWeight = FontWeight.SemiBold;
        if (brush != null) block.UseResource(ForegroundProperty, brush);
        return block;
    }

    private static TextBlock Fact(string label, string value)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        var name = new Run(label + ":  ");
        name.UseResource(TextElement.ForegroundProperty, "Muted");
        block.Inlines!.Add(name);
        block.Inlines!.Add(new Run(value));
        return block;
    }

    private static TextBlock Bullet(string text) =>
        new() { Text = "•  " + text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };

    // ---------- The explanation ----------

    private void ShowCrash(CrashEvent? crash)
    {
        int shown = ++_shown;
        var panel = Detail.Children;
        panel.Clear();
        if (crash == null)
        {
            panel.Add(Para("Nothing to show. That is good news.", "Muted"));
            return;
        }
        panel.Add(new TextBlock
        {
            Text = crash.Kind switch
            {
                CrashKind.BlueScreen => "Blue screen: " + (crash.StopCode is uint code ? Crashes.StopName(code) : "Windows stopped"),
                CrashKind.UnexpectedShutdown => "The PC went off without shutting down",
                CrashKind.ProgramCrash => $"{crash.Program} crashed",
                _ => $"{crash.Program} stopped responding",
            },
            FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        panel.Add(Fact("When", crash.When.ToString("dddd d MMMM yyyy, HH:mm")));

        switch (crash.Kind)
        {
            case CrashKind.BlueScreen: BlueScreen(crash, shown); break;
            case CrashKind.UnexpectedShutdown: PowerLoss(crash, shown); break;
            default: Program(crash); break;
        }
    }

    private void BlueScreen(CrashEvent crash, int shown)
    {
        var panel = Detail.Children;
        var info = crash.StopCode is uint code ? Crashes.Stop(code) : null;
        if (crash.StopCode is uint stop) panel.Add(Fact("Stop code", $"0x{stop:X}" + (info != null ? $"  ({info.Name})" : "")));

        panel.Add(Heading("What it means"));
        panel.Add(Para(info?.Meaning ?? "Windows hit an error it could not recover from and restarted to protect your data."));
        if (info != null) panel.Add(Para("Usual causes:  " + info.UsualCauses, "Muted"));

        // Who Windows blamed.
        panel.Add(Heading("What was involved"));
        bool core = crash.Suspect.Length == 0 || Crashes.IsWindowsCore(crash.Suspect);
        var driver = Crashes.DriverFile(crash.Suspect);
        if (crash.Suspect.Length == 0)
            panel.Add(Para("Windows did not record which file was running when it failed."));
        else if (core)
            panel.Add(Para($"Windows' own analysis names {crash.Suspect}, which is the core of Windows itself. That does not point at a culprit: " +
                           "the core is simply where the fault surfaced. The cause is more often a driver that damaged something earlier, " +
                           "failing memory, or a fault in Windows."));
        else
        {
            panel.Add(Para($"Windows' own analysis names {crash.Suspect}" +
                           (driver is { } d && (d.Description.Length > 0 || d.Company.Length > 0)
                               ? $":  {d.Description}{(d.Company.Length > 0 ? $", from {d.Company}" : "")}{(d.Version.Length > 0 ? $", version {d.Version}" : "")}."
                               : ".") +
                           "  A named driver is the most likely cause.", "Warn", bold: true));
        }
        if (crash.StopCode == 0x0A || crash.StopCode == 0xD1)
        {
            if (crash.Parameters.Length >= 4)
                panel.Add(Para($"Detail: it tried to {(crash.Parameters[2] switch { 0 => "read", 1 => "write to", 8 => "run code at", _ => "use" })} " +
                               $"memory address 0x{crash.Parameters[0]:X}" +
                               (crash.Parameters[0] < 0x10000 ? ", which is next to zero: the code was following a pointer that had never been set" : "") + ".", "Muted"));
        }

        // Has it happened before?
        panel.Add(Heading("Has it happened before?"));
        var blues = _all.Where(c => c.Kind == CrashKind.BlueScreen).ToList();
        var same = blues.Where(c => c.StopCode == crash.StopCode && c != crash).ToList();
        var first = _all.LastOrDefault()?.When ?? crash.When;
        int span = Math.Max(1, (int)(DateTime.Now - first).TotalDays);
        panel.Add(Para(blues.Count == 1
            ? $"No. This is the only blue screen in the {span} days Windows has records for. A single one is not yet a pattern."
            : same.Count == 0
                ? $"Not this one, but there have been {blues.Count - 1} other blue screens in {span} days with different stop codes. " +
                  "Different codes each time point towards hardware (memory first) rather than one driver."
                : $"Yes: the same stop code {same.Count} more time{(same.Count == 1 ? "" : "s")} " +
                  $"({string.Join(", ", same.Take(4).Select(c => c.When.ToString("d MMM")))}). A repeat with the same code points at one cause" +
                  (same.Any(c => c.Suspect == crash.Suspect && crash.Suspect.Length > 0 && !core) ? $", and {crash.Suspect} was named each time." : "."),
            same.Count > 0 ? "Warn" : null));

        // What changed beforehand.
        panel.Add(Heading($"What changed in the {Before.TotalDays:0} days before"));
        var waiting = Para("Looking through the driver history, Windows updates and installed programs…", "Muted");
        panel.Add(waiting);
        var advice = new StackPanel();
        panel.Add(advice);
        _ = ShowChangesAsync(crash, shown, waiting, advice, core, info);

        if (crash.DumpPath.Length > 0)
        {
            panel.Add(Heading("Windows' crash record"));
            bool exists = false;
            try { exists = File.Exists(crash.DumpPath); } catch (Exception) { }
            panel.Add(Para(crash.DumpPath + (exists ? "" : "   (no longer there: Windows clears these away after a while)"), "Muted"));
            if (exists)
            {
                var open = new Button { Content = "Show the file", Classes = { "flat" }, Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
                open.Click += (_, _) =>
                {
                    try { Process.Start("explorer.exe", $"/select,\"{crash.DumpPath}\""); } catch (Exception) { }
                };
                panel.Add(open);
            }
        }
    }

    private async Task ShowChangesAsync(CrashEvent crash, int shown, TextBlock waiting, StackPanel advice, bool core, StopCodeInfo? info)
    {
        var changes = await Task.Run(() => ChangeFinder.Between(crash.When - Before, crash.When));
        if (shown != _shown) return;
        var panel = Detail.Children;
        int at = panel.IndexOf(waiting);
        panel.Remove(waiting);
        var drivers = changes.Where(c => c.Kind.StartsWith("Driver")).ToList();
        if (changes.Count == 0)
            panel.Insert(at, Para("Nothing: no driver, Windows update or program was installed, and nothing was changed in Performance Mania.", "Muted"));
        else
        {
            foreach (var change in changes.AsEnumerable().Reverse().Take(12).Reverse())
                panel.Insert(at++, Bullet($"{change.WhenText}   {change.Kind}:  {change.Title}" + (change.Detail.Length > 0 ? $"  ({change.Detail})" : "")));
            if (changes.Count > 12) panel.Insert(at++, Para($"… and {changes.Count - 12} earlier ones.", "Muted"));
            var closest = changes[^1];
            var gap = crash.When - closest.When;
            panel.Insert(at, Para(
                $"The last change was {(gap.TotalHours < 48 ? $"{gap.TotalHours:0} hours" : $"{gap.TotalDays:0} days")} before the crash. " +
                "A change shortly before a crash is a suspect, not proof.", "Muted"));
        }

        // What to do.
        advice.Children.Add(Heading("What to do"));
        var blues = _all.Count(c => c.Kind == CrashKind.BlueScreen);
        if (!core && crash.Suspect.Length > 0)
        {
            advice.Children.Add(Bullet($"Look for a newer version of the driver behind {crash.Suspect} in Driver Mania."));
            advice.Children.Add(Bullet("If it started after a driver update, put the previous version back from Driver Mania's Update history."));
        }
        else if (drivers.Count > 0)
            advice.Children.Add(Bullet("If it happens again, put back the driver that changed shortly before (Driver Mania, Update history)."));
        if (blues == 1 && (core || crash.Suspect.Length == 0))
            advice.Children.Add(Bullet("Nothing yet. One blue screen with no driver named is usually a one-off; note whether it returns."));
        if (blues > 1 || crash.StopCode is 0x1A or 0x4E or 0x124 or 0x101 or 0x109)
            advice.Children.Add(Bullet("Test the memory: run “Windows Memory Diagnostic” from the Start menu and let it restart the PC."));
        if (crash.StopCode is 0x7A or 0x77 or 0xF4 or 0x154 or 0xEF)
            advice.Children.Add(Bullet("Check the disks' health in Disk Mania, and run “sfc /scannow” from an administrator command prompt to repair system files."));
        if (crash.StopCode is 0x116 or 0x117 or 0x119 or 0x141 or 0x113)
            advice.Children.Add(Bullet("Update the graphics driver, and watch the graphics temperature in Monitor Mania while the PC is working hard."));
        if (crash.StopCode is 0x124 or 0x101)
            advice.Children.Add(Bullet("Undo any overclock or undervolt, and check temperatures in Monitor Mania."));
        if (Crashes.IsInsiderBuild)
            advice.Children.Add(Bullet("This PC runs a preview (Insider) build of Windows, where faults in Windows itself are more common."));
    }

    private void PowerLoss(CrashEvent crash, int shown)
    {
        var panel = Detail.Children;
        panel.Add(Heading("What it means"));
        panel.Add(Para("Windows started up and found it had not been shut down properly, and there was no blue screen to explain it. " +
                       "The PC lost power, was held off with the power button, froze completely and was switched off, or its battery ran out."));
        panel.Add(Para("Usual causes:  a power cut or a pulled plug, a flat battery, a forced power-off after a freeze, overheating " +
                       "(the PC switches itself off to protect the processor), or a failing power supply.", "Muted"));
        panel.Add(Heading("Has it happened before?"));
        int count = _all.Count(c => c.Kind == CrashKind.UnexpectedShutdown);
        panel.Add(Para(count == 1 ? "No, this is the only one on record."
            : $"Yes: {count} times on record. If you did not switch the PC off yourself, check temperatures in Monitor Mania while it is working hard.",
            count > 2 ? "Warn" : null));
    }

    private void Program(CrashEvent crash)
    {
        var panel = Detail.Children;
        if (crash.Version.Length > 0) panel.Add(Fact("Version", crash.Version));
        if (crash.ProgramPath.Length > 0) panel.Add(Fact("Program", crash.ProgramPath));

        panel.Add(Heading("What it means"));
        if (crash.Kind == CrashKind.ProgramHang)
            panel.Add(Para("The program stopped answering Windows and was closed. It was waiting for something that never finished: " +
                           "a busy disk or network, another program, or a loop inside the program itself. Windows was not affected."));
        else
        {
            string meaning = Crashes.ExceptionMeaning(crash.ExceptionCode);
            panel.Add(Para("The program failed and Windows closed it" + (meaning.Length > 0 ? $":  {meaning}." : ".") + "  Windows itself was not affected."));
            if (crash.ExceptionCode.Length > 0) panel.Add(Fact("Error code", "0x" + crash.ExceptionCode.TrimStart('0', 'x')));
            if (crash.Module.Length > 0)
            {
                bool own = crash.Module.Equals(crash.Program, StringComparison.OrdinalIgnoreCase);
                bool graphics = System.Text.RegularExpressions.Regex.IsMatch(crash.Module, @"^(nv|ig|ati|amd|d3d|dxgi|vulkan|opengl)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                panel.Add(Fact("Failed in", crash.Module));
                panel.Add(Para(own ? "The fault was in the program's own code, so a newer version of the program is the fix to look for."
                    : graphics ? "The fault was in a graphics component. Updating the graphics driver in Driver Mania is the first thing to try."
                    : $"The fault was in {crash.Module}, a component the program uses rather than the program itself.", "Muted"));
            }
        }

        panel.Add(Heading("Has it happened before?"));
        var same = _all.Where(c => !c.IsSystem && c.Program.Equals(crash.Program, StringComparison.OrdinalIgnoreCase)).ToList();
        panel.Add(Para(same.Count == 1 ? "No, this is the only failure of this program on record."
            : $"Yes: {same.Count} failures of this program on record ({string.Join(", ", same.Take(5).Select(c => c.When.ToString("d MMM")))}).",
            same.Count > 2 ? "Warn" : null));

        panel.Add(Heading("What to do"));
        panel.Add(Bullet(same.Count > 1 ? "Update the program, or reinstall it if it is already up to date." : "Nothing, unless it keeps happening. Then update or reinstall the program."));
        if (crash.ProgramPath.Contains(@"\DriverStore\", StringComparison.OrdinalIgnoreCase) || crash.ProgramPath.Contains(@"\drivers\", StringComparison.OrdinalIgnoreCase))
            panel.Add(Bullet("This program came with a driver. Look for an update to that driver in Driver Mania."));
    }
}
