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
    /// <summary>The whole explanation behind a short status, shown under the list and as a tooltip.</summary>
    public string Detail { get; set; } = "";
    /// <summary>The quiet attempt failed, so the next one shows the program's own installer.</summary>
    public bool ShowInstaller { get; set; }
    /// <summary>The failed installer took the old version away: the next attempt installs afresh.</summary>
    public bool Removed { get; set; }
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

    // winget's own exit codes
    private const int InstallerFailed = unchecked((int)0x8A150006), NotApplicable = unchecked((int)0x8A15002B),
        NoUpdate = unchecked((int)0x8A15002C), InUse = unchecked((int)0x8A150066), HashMismatch = unchecked((int)0x8A150011),
        RestartNeeded = unchecked((int)0x8A15006A), Cancelled = unchecked((int)0x8A15006C);

    /// <summary>What a failed update means, in a few words for the list and in full for the line under it.</summary>
    public record Failure(string Short, string Detail);

    /// <summary>Whether winget finds the program installed. Null when winget could not say.</summary>
    public static bool? IsInstalled(string id)
    {
        if (WingetPath is not string winget) return null;
        var (code, output) = Shell.Run(winget, 60000, "list", "--id", id, "--exact", "--accept-source-agreements", "--disable-interactivity");
        if (code == 0) return output.Contains(id, StringComparison.OrdinalIgnoreCase);
        return code == unchecked((int)0x8A150014) ? false : null; // 0x8A150014: no installed package found
    }

    /// <summary>
    /// Installs one update. Returns null when it worked, otherwise what went wrong. The first attempt
    /// is quiet; after a failure the row is marked so the next attempt shows the program's own installer.
    /// </summary>
    public static Failure? Install(ProgramUpdate update)
    {
        if (WingetPath is not string winget) return new("winget is not installed", "Windows' package manager (winget) was not found on this PC.");
        var args = new List<string> { update.Removed ? "install" : "upgrade", "--id", update.Id, "--exact", update.ShowInstaller ? "--interactive" : "--silent",
            "--accept-package-agreements", "--accept-source-agreements" };
        if (!update.ShowInstaller) args.Add("--disable-interactivity");
        var (code, output) = Shell.Run(winget, 1800000, args.ToArray());
        if (code == 0 || code == RestartNeeded)
        {
            ChangeLog.Add(new ChangeEntry { Area = "Programs", Title = $"Updated {update.Name} from {update.Current} to {update.Available}", Detail = update.Id });
            return null;
        }
        return Explain(update, code, output, code == InstallerFailed ? IsInstalled(update.Id) : true);
    }

    /// <summary>Turns winget's exit code into an explanation, and sets the row up for a second attempt where one can help.</summary>
    public static Failure Explain(ProgramUpdate update, int code, string output, bool? stillInstalled)
    {
        switch (code)
        {
            case NotApplicable:
                return new("Updates itself", $"winget lists a newer {update.Name}, but it cannot be installed over the copy on this PC, which was installed a different way. " +
                                             "Programs like this update themselves: open it and let it update, or use its own “check for updates”.");
            case NoUpdate:
                return new("Already up to date", $"{update.Name} is already on its newest version.");
            case InUse:
                update.ShowInstaller = true;
                return new("The program is open", $"Close {update.Name}, then press “Update the ticked programs” again.");
            case HashMismatch:
                return new("Download did not match", "The downloaded installer did not match its published checksum, so it was not run. This usually means the maker replaced the file; try again in a day or two.");
            case Cancelled:
                update.ShowInstaller = true;
                return new("Cancelled", "The installer was cancelled.");
            case InstallerFailed:
                update.ShowInstaller = true;
                if (stillInstalled == false)
                {
                    update.Removed = true;
                    return new("Its installer removed the old version, then failed",
                        $"{update.Name}'s own installer took the old version off this PC and then stopped before putting the new one on, so the program is NOT installed at the moment. " +
                        "Leave it ticked and press “Update the ticked programs” again: this time its installer opens on screen for you to go through.");
                }
                return new("Its installer failed when run quietly", $"{update.Name}'s own installer reported a failure when run without its window. " +
                    "Leave it ticked and press “Update the ticked programs” again: this time its installer opens on screen for you to go through.");
        }
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l.Contains('\r') ? l[(l.LastIndexOf('\r') + 1)..] : l).Select(l => l.Trim())
            .Where(l => l.Length > 3 && !l.All(c => "-\\|/█▒ ".Contains(c)) && !Regex.IsMatch(l, @"^[█▒\s]*[\d.]+ ?(KB|MB|GB|%)")).ToList();
        update.ShowInstaller = true;
        return new("Failed", (lines.Count > 0 ? lines[^1] + "  " : "") + $"(winget code 0x{code:X8}.)  Pressing “Update the ticked programs” again runs its installer on screen.");
    }
}

/// <summary>App Mania: updates for the programs installed on this PC.</summary>
public class AppManiaView : ManiaPage
{
    private readonly ObservableCollection<ProgramUpdate> _rows = new();
    private readonly DataGrid _grid = Ui.Grid(("Program", "Name", 0), ("Installed", "Current", 140), ("Available", "Available", 140), ("From", "Source", 70), ("", "Status", 290));
    private readonly TextBlock _status = Ui.Muted(""), _detail = Ui.Text("", 13, false, "Warn");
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
        _grid.Columns[1].MinWidth = 200;
        _grid.ItemsSource = _rows;
        _grid.SelectionChanged += (_, _) => ShowDetail();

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
_detail.Margin = new Thickness(0, 8, 0, 0);
        _detail.Visibility = Visibility.Collapsed;
        var layout = new DockPanel();
        DockPanel.SetDock(_detail, Dock.Bottom);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        layout.Children.Add(top);
        layout.Children.Add(note);
        layout.Children.Add(_detail);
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
        ShowDetail();
        _status.Text = problem ?? (found.Count == 0 ? "Every program winget knows about is up to date." : (found.Count == 1 ? "1 program has an update." : $"{found.Count} programs have an update."));
        _check.IsEnabled = true;
        _update.IsEnabled = found.Count > 0;
        _busy = false;
    }

    /// <summary>The full reason for the selected row, or failing that the first row that has one.</summary>
    private void ShowDetail()
    {
        var row = _grid.SelectedItem is ProgramUpdate { Detail.Length: > 0 } chosen ? chosen : _rows.FirstOrDefault(r => r.Detail.Length > 0);
        _detail.Text = row == null ? "" : $"{row.Name}:  {row.Detail}";
        _detail.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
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
            var problem = await Task.Run(() => AppUpdates.Install(update));
            if (problem == null) { update.Detail = ""; update.Status = "Updated"; update.Selected = false; done++; }
            else
            {
                update.Detail = problem.Detail;
                update.Status = problem.Short;
                // Only rows a second attempt can help stay ticked.
                update.Selected = update.ShowInstaller;
                failed++;
            }
        }
        _status.Text = $"{done} updated" + (failed > 0 ? $", {failed} not updated: click a row to see why." : ".");
        ShowDetail();
        _check.IsEnabled = _update.IsEnabled = true;
        _busy = false;
    }
}
