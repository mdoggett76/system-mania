using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace SystemMania;

public class ProgramUpdate : INotifyPropertyChanged
{
    private bool _selected;
    private string _status = "";
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Current { get; set; } = "";
    public string Available { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Selected { get => _selected; set { _selected = value; Raise(nameof(Selected)); } }
    public string Status { get => _status; set { _status = value; Raise(nameof(Status)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Updates for installed programs, found and installed through Windows' own package manager (winget).</summary>
public static class AppUpdates
{
    public static string? WingetPath
    {
        get
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>Turns winget's table into rows. Columns are found from where the headings start.</summary>
    public static List<ProgramUpdate> Parse(string output)
    {
        var list = new List<ProgramUpdate>();
        // The progress spinner overwrites itself with carriage returns: only what follows the last one is the line.
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l).ToList();
        for (int i = 1; i < lines.Count; i++)
        {
            if (lines[i].Length < 10 || lines[i].Trim().Any(c => c != '-')) continue;
            string header = lines[i - 1];
            var starts = Regex.Matches(header, @"\S+").Select(m => m.Index).ToList();
            if (starts.Count < 4) continue;
            for (int row = i + 1; row < lines.Count; row++)
            {
                string line = lines[row];
                if (line.Trim().Length == 0 || line.Length < starts[3]) break; // the table ends at a blank or a summary line
                string Cell(int column)
                {
                    int from = starts[column], to = column + 1 < starts.Count ? starts[column + 1] : line.Length;
                    return from >= line.Length ? "" : line[from..Math.Min(to, line.Length)].Trim();
                }
                var update = new ProgramUpdate { Name = Cell(0), Id = Cell(1), Current = Cell(2), Available = Cell(3), Source = starts.Count > 4 ? Cell(4) : "" };
                // A long name is cut short with "…" and can push the id over; an id never has spaces.
                if (update.Id.Length == 0 || update.Id.Contains(' ') || update.Available.Length == 0)
                {
                    // Wide or cut-off characters shifted the columns: fall back on the gaps between the cells.
                    var cells = Regex.Split(line.Trim(), @"\s{2,}|(?<=…)\s").Where(c => c.Length > 0).ToList();
                    if (cells.Count < 4 || cells[1].Contains(' ')) continue;
                    update = new ProgramUpdate { Name = cells[0], Id = cells[1], Current = cells[2], Available = cells[3], Source = cells.Count > 4 ? cells[4] : "" };
                }
                list.Add(update);
            }
            i += 1;
        }
        return list.GroupBy(u => u.Id).Select(g => g.First()).OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<ProgramUpdate> Check(out string? problem)
    {
        problem = null;
        if (WingetPath is not string winget)
        {
            problem = "Windows' package manager (winget) is not installed. It comes with “App Installer” from the Microsoft Store.";
            return new();
        }
        var (code, output) = Shell.Run(winget, 180000, "upgrade", "--include-unknown", "--accept-source-agreements", "--disable-interactivity");
        var found = Parse(output);
        if (found.Count == 0 && code != 0 && !output.Contains("No installed package", StringComparison.OrdinalIgnoreCase) && !output.Contains("No available upgrade", StringComparison.OrdinalIgnoreCase))
            problem = "winget could not check for updates: " + string.Join(" ", output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).TakeLast(30));
        return found;
    }

    /// <summary>Installs one update. Returns null when it worked, otherwise what winget said.</summary>
    public static string? Install(ProgramUpdate update)
    {
        if (WingetPath is not string winget) return "winget is not installed.";
        var (code, output) = Shell.Run(winget, 1800000, "upgrade", "--id", update.Id, "--exact", "--silent",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity");
        if (code == 0)
        {
            ChangeLog.Add(new ChangeEntry { Area = "Programs", Title = $"Updated {update.Name} from {update.Current} to {update.Available}", Detail = update.Id });
            return null;
        }
        var lines = output.Split('\n').Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l).Select(l => l.Trim())
            .Where(l => l.Length > 3 && !l.All(c => "-\\|/█▒ ".Contains(c)) && !Regex.IsMatch(l, @"^[█▒\s]*[\d.]+ ?(KB|MB|GB|%)")).ToList();
        return lines.Count > 0 ? lines[^1] : $"winget failed (code {code}).";
    }
}

/// <summary>App Mania: updates for the programs installed on this PC.</summary>
public class AppManiaView : ManiaPage
{
    private readonly ObservableCollection<ProgramUpdate> _rows = new();
    private readonly DataGrid _grid = Ui.Grid(("Program", "Name", 0), ("Installed", "Current", 200), ("Available", "Available", 200), ("From", "Source", 80), ("", "Status", 240));
    private readonly TextBlock _status = Ui.Muted("");
    private readonly Button _check, _update;
    private bool _busy;

    public AppManiaView()
    {
        _check = Ui.Button("Check for program updates", () => _ = CheckAsync(), primary: true);
        _update = Ui.Button("Update the ticked programs", () => _ = UpdateAsync());
        _update.IsEnabled = false;
        _grid.IsReadOnly = false;
        foreach (var column in _grid.Columns) column.IsReadOnly = true;
        _grid.Columns.Insert(0, Ui.TickColumn("Selected"));
        _grid.ItemsSource = _rows;

        var top = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        top.Children.Add(_check);
        top.Children.Add(_update);
        top.Children.Add(Ui.Button("Tick all", () => { foreach (var row in _rows) row.Selected = true; }));
        top.Children.Add(Ui.Button("Untick all", () => { foreach (var row in _rows) row.Selected = false; }));
        _status.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_status);

        var note = Ui.Muted("Updates come through winget, Windows' own package manager, from each program's maker or the Microsoft Store. Updating a program accepts " +
                            "its licence terms, as installing it by hand would. Close a program before updating it; some updates show their own installer or ask for administrator rights.", 12);
        note.Margin = new Thickness(0, 8, 0, 0);
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        layout.Children.Add(top);
        layout.Children.Add(note);
        layout.Children.Add(_grid);
        Content = layout;
        Ui.OnFirstShow(this, () => _ = CheckAsync());
    }

    private async Task CheckAsync()
    {
        if (_busy) return;
        _busy = true;
        _check.IsEnabled = _update.IsEnabled = false;
        _status.Text = "Asking winget which programs have updates… this can take half a minute.";
        string? problem = null;
        var found = await Task.Run(() => AppUpdates.Check(out problem));
        _rows.Clear();
        foreach (var update in found) _rows.Add(update);
        _status.Text = problem ?? (found.Count == 0 ? "Every program winget knows about is up to date." : $"{found.Count} programs have an update.");
        _check.IsEnabled = true;
        _update.IsEnabled = found.Count > 0;
        _busy = false;
    }

    private async Task UpdateAsync()
    {
        if (_busy) return;
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var chosen = _rows.Where(r => r.Selected && r.Status != "Updated").ToList();
        if (chosen.Count == 0) return;
        _busy = true;
        _check.IsEnabled = _update.IsEnabled = false;
        int done = 0, failed = 0;
        foreach (var update in chosen)
        {
            update.Status = "Updating…";
            _status.Text = $"Updating {update.Name} ({done + failed + 1} of {chosen.Count})…";
            string? problem = await Task.Run(() => AppUpdates.Install(update));
            if (problem == null) { update.Status = "Updated"; update.Selected = false; done++; }
            else { update.Status = "Failed: " + problem; failed++; }
        }
        _status.Text = $"{done} updated" + (failed > 0 ? $", {failed} failed (the reason is on each row)." : ".");
        _check.IsEnabled = _update.IsEnabled = true;
        _busy = false;
    }
}
