using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>A named set of settings that is put in place with one click.</summary>
public class Profile
{
    public string Name { get; set; } = "";
    public string About { get; set; } = "";
    /// <summary>Windows' power mode (a GUID), or empty to leave it alone.</summary>
    public string PowerMode { get; set; } = "";
    /// <summary>The power plan (a GUID), or empty to leave it alone.</summary>
    public string PowerPlan { get; set; } = "";
    public bool? GameMode { get; set; }
    /// <summary>A System Mania theme to wear with it, or empty to leave it alone.</summary>
    public string Theme { get; set; } = "";
    public bool? MiniMonitor { get; set; }
    public bool BuiltIn { get; set; }
}

public static class Profiles
{
    private const string GameBar = @"Software\Microsoft\GameBar";

    public static List<Profile> BuiltIn { get; } = new()
    {
        new Profile { BuiltIn = true, Name = "Full speed", About = "For games, benchmarks and heavy work on mains power: Windows holds nothing back.",
            PowerMode = PowerPlans.Performance.ToString(), GameMode = true },
        new Profile { BuiltIn = true, Name = "Everyday", About = "Windows' own balance of speed, noise and power.",
            PowerMode = PowerPlans.Balanced.ToString(), GameMode = true },
        new Profile { BuiltIn = true, Name = "Quiet and long-lasting", About = "For battery or a quiet room: the processor is held back, so fans run less and a charge lasts longer.",
            PowerMode = PowerPlans.Efficiency.ToString() },
    };

    public static List<Profile> All => BuiltIn.Concat(AppSettings.Current.Profiles).ToList();

    public static bool GameModeOn
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(GameBar);
                return key?.GetValue("AutoGameModeEnabled") is not int value || value != 0; // on unless switched off
            }
            catch (Exception) { return true; }
        }
    }

    /// <summary>The settings as they stand now, as a profile to save.</summary>
    public static Profile Capture(string name) => new()
    {
        Name = name, About = "Saved from this PC's settings on " + DateTime.Now.ToString("d MMMM yyyy"),
        PowerMode = PowerPlans.Mode?.ToString() ?? "", PowerPlan = PowerPlans.ActiveId?.ToString() ?? "", GameMode = GameModeOn,
        Theme = Theme.CurrentId, MiniMonitor = MiniMonitorWindow.IsOpen,
    };

    /// <summary>What the profile sets, in words.</summary>
    public static List<string> Describe(Profile p)
    {
        var parts = new List<string>();
        if (Guid.TryParse(p.PowerMode, out Guid mode)) parts.Add($"Power mode: {PowerPlans.ModeName(mode)}");
        if (Guid.TryParse(p.PowerPlan, out Guid plan)) parts.Add($"Power plan: {PowerPlans.List().FirstOrDefault(x => x.Id == plan)?.Name ?? "one that is no longer on this PC"}");
        if (p.GameMode is bool game) parts.Add("Game Mode: " + (game ? "on" : "off"));
        if (p.Theme.Length > 0) parts.Add($"Theme: {Theme.Choices.FirstOrDefault(c => c.Id == p.Theme)?.Name ?? p.Theme}");
        if (p.MiniMonitor is bool mini) parts.Add("Mini monitor: " + (mini ? "shown" : "hidden"));
        return parts;
    }

    /// <summary>True when everything the profile sets in Windows is already so.</summary>
    public static bool IsActive(Profile p) =>
        (!Guid.TryParse(p.PowerMode, out Guid mode) || PowerPlans.Mode == mode)
        && (!Guid.TryParse(p.PowerPlan, out Guid plan) || PowerPlans.ActiveId == plan)
        && (p.GameMode is not bool game || GameModeOn == game);

    /// <summary>Puts the profile in place. Returns null when it all worked, otherwise what did not. Must run on the UI thread (theme, mini monitor).</summary>
    public static string? Apply(Profile p)
    {
        var problems = new List<string>();
        var entry = new ChangeEntry { Area = "Profile", Title = $"Applied the profile “{p.Name}”", Detail = string.Join("; ", Describe(p)) };
        if (Guid.TryParse(p.PowerPlan, out Guid plan) && PowerPlans.ActiveId is Guid oldPlan && oldPlan != plan)
        {
            string? problem = PowerPlans.SetPlan(plan);
            if (problem == null) entry.Undo.Add(PowerPlans.Remember("plan", oldPlan.ToString())); else problems.Add(problem);
        }
        if (Guid.TryParse(p.PowerMode, out Guid mode) && PowerPlans.Mode is Guid oldMode && oldMode != mode)
        {
            string? problem = PowerPlans.SetMode(mode);
            if (problem == null) entry.Undo.Add(PowerPlans.Remember("mode", oldMode.ToString())); else problems.Add(problem);
        }
        if (p.GameMode is bool game && GameModeOn != game)
        {
            try { entry.Undo.Add(Reg.Set("HKCU", 64, GameBar, "AutoGameModeEnabled", game ? 1 : 0, RegistryValueKind.DWord)); }
            catch (Exception ex) { problems.Add(Reg.Friendly(ex)); }
        }
        if (entry.Undo.Count > 0) ChangeLog.Add(entry);
        if (p.Theme.Length > 0 && Theme.CurrentId != p.Theme) Theme.Set(p.Theme);
        if (p.MiniMonitor is bool mini && MiniMonitorWindow.IsOpen != mini) MiniMonitorWindow.Toggle(mini);
        return problems.Count > 0 ? string.Join("  ", problems.Distinct()) : null;
    }
}

/// <summary>Performance Mania's profiles tab.</summary>
public class ProfilesView : ManiaPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 4, 0, 0) };

    public ProfilesView()
    {
        Content = Ui.Scroll(_panel);
        ShowingChanged += showing => { if (showing) Show(); };
    }

    private void Show(string? message = null)
    {
        _panel.Children.Clear();
        var intro = new StackPanel();
        intro.Children.Add(Ui.Heading("Profiles"));
        intro.Children.Add(Ui.Muted("A profile puts several settings in place at once: Windows' power mode and plan, Game Mode, and optionally a System Mania theme and the mini monitor. " +
                                    "Applying one is noted under Change history, where it can be undone."));
        if (message != null)
        {
            var note = Ui.Text(message, 13, true, "Warn");
            note.Margin = new Thickness(0, 8, 0, 0);
            intro.Children.Add(note);
        }
        _panel.Children.Add(Ui.Card(intro));

        foreach (var profile in Profiles.All)
        {
            bool active = Profiles.IsActive(profile);
            var row = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttons, Dock.Right);
            if (!profile.BuiltIn)
                buttons.Children.Add(Ui.Button("Delete", () => { AppSettings.Current.Profiles.Remove(profile); AppSettings.Save(); Show(); }));
            buttons.Children.Add(Ui.Button("Apply", () =>
            {
                string? problem = Profiles.Apply(profile);
                Show(problem ?? $"“{profile.Name}” is in place.");
            }, primary: !active));
            row.Children.Add(buttons);
            var words = new StackPanel();
            var name = new StackPanel { Orientation = Orientation.Horizontal };
            name.Children.Add(Ui.Text(profile.Name, 15, true));
            if (active)
            {
                var tag = Ui.Text("   ✓ in place now", 12, true, "Good");
                tag.VerticalAlignment = VerticalAlignment.Bottom;
                name.Children.Add(tag);
            }
            words.Children.Add(name);
            if (profile.About.Length > 0) words.Children.Add(Ui.Muted(profile.About));
            var sets = Ui.Muted(string.Join("   ·   ", Profiles.Describe(profile)), 12);
            sets.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(sets);
            row.Children.Add(words);
            _panel.Children.Add(Ui.Card(row));
        }

        var save = new StackPanel();
        save.Children.Add(Ui.Heading("Save how this PC is set now as a profile"));
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var box = new TextBox { Width = 260, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 4, 6, 4) };
        line.Children.Add(box);
        line.Children.Add(Ui.Button("Save as a profile", () =>
        {
            string name = (box.Text ?? "").Trim();
            if (name.Length == 0) { Show("Give the profile a name first."); return; }
            if (Profiles.All.Any(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))) { Show($"There is already a profile called “{name}”."); return; }
            AppSettings.Current.Profiles.Add(Profiles.Capture(name));
            AppSettings.Save();
            Show($"Saved “{name}”.");
        }));
        save.Children.Add(line);
        var now = Ui.Muted("Now:  " + string.Join("   ·   ", Profiles.Describe(Profiles.Capture(""))), 12);
        now.Margin = new Thickness(0, 6, 0, 0);
        save.Children.Add(now);
        _panel.Children.Add(Ui.Card(save));
    }
}

/// <summary>Benchmark Mania's before-and-after tab: two runs side by side, with what changed between them.</summary>
public class BeforeAfterView : ManiaPage
{
    private readonly ComboBox _before = new() { MinWidth = 300, DisplayMemberBinding = new Avalonia.Data.Binding("Label") }, _after = new() { MinWidth = 300, DisplayMemberBinding = new Avalonia.Data.Binding("Label") };
    private readonly StackPanel _table = new(), _why = new();
    private readonly TextBox _note = new() { Width = 260, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(6, 4, 6, 4), VerticalContentAlignment = VerticalAlignment.Center };
    private List<BenchmarkRun> _runs = new();
    private bool _filling;
    private int _token;

    public BeforeAfterView()
    {
        var pick = new WrapPanel();
        TextBlock Label(string text) { var t = Ui.Muted(text); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 8, 0); return t; }
        pick.Children.Add(Label("Before"));
        pick.Children.Add(_before);
        pick.Children.Add(Label("      After"));
        pick.Children.Add(_after);
        _before.SelectionChanged += (_, _) => { if (!_filling) Compare(); };
        _after.SelectionChanged += (_, _) => { if (!_filling) Compare(); };

        var top = new StackPanel();
        top.Children.Add(Ui.Heading("Before and after"));
        top.Children.Add(Ui.Muted("To see what a change really did: run the benchmark, make the change (a new driver, a BIOS setting, a Performance Mania clean-up), then run it again. " +
                                  "The two runs are compared here, with everything else that differed between them, so the change is not credited with something it did not do."));
        pick.Margin = new Thickness(0, 10, 0, 0);
        top.Children.Add(pick);
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        label.Children.Add(Label("Label the “before” run"));
        label.Children.Add(_note);
        label.Children.Add(Ui.Button("Save label", SaveNote));
        top.Children.Add(label);

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(Ui.Card(top));
        panel.Children.Add(Ui.Card(_table));
        panel.Children.Add(Ui.Card(_why));
        Content = Ui.Scroll(panel);
        ShowingChanged += showing => { if (showing) Reload(); };
    }

    private void Reload()
    {
        _filling = true;
        var (before, after) = (_before.SelectedItem as BenchmarkRun, _after.SelectedItem as BenchmarkRun);
        _runs = Benchmarks.LoadRuns().OrderBy(r => r.WhenUtc).ToList();
        var newestFirst = _runs.AsEnumerable().Reverse().ToList();
        _before.ItemsSource = newestFirst;
        _after.ItemsSource = newestFirst;
        // Keep the "before" that was chosen; "after" follows the newest run, which is the point of running again.
        _after.SelectedItem = _runs.LastOrDefault();
        _before.SelectedItem = _runs.FirstOrDefault(r => r.WhenUtc == before?.WhenUtc && r.WhenUtc != _runs[^1].WhenUtc) ?? (_runs.Count >= 2 ? _runs[^2] : null);
        _filling = false;
        Compare();
    }

    private void SaveNote()
    {
        if (_before.SelectedItem is not BenchmarkRun chosen) return;
        var all = Benchmarks.LoadRuns();
        var stored = all.FirstOrDefault(r => r.WhenUtc == chosen.WhenUtc);
        if (stored == null) return;
        stored.Note = (_note.Text ?? "").Trim();
        Benchmarks.SaveRuns(all);
        Reload();
    }

    private void Compare()
    {
        _table.Children.Clear();
        _why.Children.Clear();
        _table.Children.Add(Ui.Heading("The scores"));
        _why.Children.Add(Ui.Heading("What else differed between the two runs"));
        if (_before.SelectedItem is not BenchmarkRun before || _after.SelectedItem is not BenchmarkRun after)
        {
            _table.Children.Add(Ui.Muted(_runs.Count < 2 ? "Two benchmark runs are needed. Run the benchmark on the first tab, make your change, and run it again." : "Choose the two runs to compare."));
            _why.Children.Add(Ui.Muted("–"));
            return;
        }
        _note.Text = before.Note;
        if (before.WhenUtc > after.WhenUtc) (before, after) = (after, before);
        if (before.WhenUtc == after.WhenUtc)
        {
            _table.Children.Add(Ui.Muted("Choose two different runs."));
            _why.Children.Add(Ui.Muted("–"));
            return;
        }

        var grid = new Grid();
        foreach (double width in new[] { 200.0, 130, 130, 110 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        void Cell(int column, Control element) { Grid.SetRow(element, row); Grid.SetColumn(element, column); grid.Children.Add(element); }
        void NewRow() { grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
        NewRow();
        Cell(1, Ui.Muted("Before", 12)); Cell(2, Ui.Muted("After", 12)); Cell(3, Ui.Muted("Change", 12));
        bool cpuFell = false, gpuFell = false;
        foreach (var (title, was, now) in new[]
                 {
                     ("CPU – one core", before.CpuSingle, after.CpuSingle), ("CPU – all cores", before.CpuMulti, after.CpuMulti),
                     ("Memory", before.Memory, after.Memory), ("GPU", before.Gpu, after.Gpu),
                 })
        {
            row++;
            NewRow();
            var name = Ui.Text(title, 14, true);
            name.Margin = new Thickness(0, 6, 0, 0);
            Cell(0, name);
            TextBlock Number(double? value) { var t = Ui.Text(value is double v ? v.ToString("N0") : "–", 14); t.Margin = new Thickness(0, 6, 0, 0); return t; }
            Cell(1, Number(was));
            Cell(2, Number(now));
            if (was is double a && now is double b && a > 0)
            {
                double change = b / a - 1;
                // Runs differ by a few per cent by themselves: under 5% is not a result.
                bool real = Math.Abs(change) >= 0.05;
                var shown = Ui.Text($"{change:+0.0%;−0.0%}", 14, true, !real ? "Muted" : change > 0 ? "Good" : "Warn");
                shown.Margin = new Thickness(0, 6, 0, 0);
                Cell(3, shown);
                var verdict = Ui.Muted(!real ? "within normal run-to-run variation" : change > 0 ? "faster" : "slower", 12);
                verdict.Margin = new Thickness(0, 8, 0, 0);
                Cell(4, verdict);
                if (change <= -0.05 && title.StartsWith("GPU")) gpuFell = true;
                if (change <= -0.05 && !title.StartsWith("GPU")) cpuFell = true;
            }
        }
        _table.Children.Add(grid);
        var span = Ui.Muted($"{before.Label}   →   {after.Label}", 12);
        span.Margin = new Thickness(0, 10, 0, 0);
        _table.Children.Add(span);

        var waiting = Ui.Muted("Looking through the driver history, Windows updates, installed programs and your changes…");
        _why.Children.Add(waiting);
        int token = ++_token;
        _ = Task.Run(() => Detective.Benchmark(before, after, cpuFell, gpuFell)).ContinueWith(found =>
        {
            if (token != _token || found.IsFaulted) return;
            _why.Children.Remove(waiting);
            var findings = found.Result;
            if (findings.All(f => f.Weight == 0)) findings = new() { new Finding(0, "Nothing else changed that System Mania records, and the conditions during both runs were alike.") };
            _why.Children.Add(Detective.Render(findings));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
