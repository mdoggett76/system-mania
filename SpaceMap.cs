using System.Collections.ObjectModel;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SystemMania;

public class FolderNode
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public long OwnSize { get; set; }
    public int Files { get; set; }
    public FolderNode? Parent { get; set; }
    public List<FolderNode> Children { get; } = new();
}

public record FileEntry(string Path, long Size, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Disks.FormatSize(Size);
    public string ModifiedText => Modified.ToString("yyyy-MM-dd");
}

/// <summary>Measures where the space on a volume has gone, and finds its largest and duplicated files.</summary>
public class SpaceScan
{
    public FolderNode Root { get; private set; } = new();
    public List<FileEntry> Largest { get; } = new();
    /// <summary>Files big enough to be worth checking for duplicates.</summary>
    public List<FileEntry> Sizeable { get; } = new();
    public long FilesSeen { get; private set; }
    public const long SizeableFrom = 1 << 20;
    private const int KeepLargest = 300;
    private readonly PriorityQueue<FileEntry, long> _largest = new();

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false,
    };

    public void Scan(string root, Action<string, long> progress, CancellationToken cancel)
    {
        Root = new FolderNode { Name = root, Path = root };
        var pending = new Stack<FolderNode>();
        pending.Push(Root);
        var order = new List<FolderNode>();
        long lastReport = 0;
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var node = pending.Pop();
            order.Add(node);
            try
            {
                var entries = new FileSystemEnumerable<(string Path, long Size, bool Folder, bool Link, DateTime Modified)>(node.Path,
                    (ref FileSystemEntry e) => (e.ToFullPath(), e.Length, e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0, e.LastWriteTimeUtc.LocalDateTime),
                    Options);
                foreach (var (path, size, folder, link, modified) in entries)
                {
                    if (folder)
                    {
                        if (link) continue; // a junction points somewhere already counted
                        var child = new FolderNode { Name = System.IO.Path.GetFileName(path), Path = path, Parent = node };
                        node.Children.Add(child);
                        pending.Push(child);
                    }
                    else
                    {
                        node.OwnSize += size;
                        node.Files++;
                        FilesSeen++;
                        if (size >= SizeableFrom) Sizeable.Add(new FileEntry(path, size, modified));
                        if (_largest.Count < KeepLargest) _largest.Enqueue(new FileEntry(path, size, modified), size);
                        else if (size > _largest.Peek().Size) _largest.EnqueueDequeue(new FileEntry(path, size, modified), size);
                    }
                }
            }
            catch (Exception) { } // a folder Windows will not let anyone read
            if (FilesSeen - lastReport >= 20000)
            {
                lastReport = FilesSeen;
                progress(node.Path, FilesSeen);
            }
        }
        // Children were visited after their parents, so walking backwards adds each folder up before its parent needs it.
        for (int i = order.Count - 1; i >= 0; i--)
        {
            var node = order[i];
            node.Size += node.OwnSize;
            if (node.Parent != null)
            {
                node.Parent.Size += node.Size;
                node.Parent.Files += node.Files;
            }
        }
        Largest.AddRange(_largest.UnorderedItems.Select(i => i.Element).OrderByDescending(f => f.Size));
    }

    /// <summary>Groups of identical files, biggest waste first. Compares sizes, then the first part, then the whole file.</summary>
    public List<List<FileEntry>> FindDuplicates(Action<string, double> progress, CancellationToken cancel)
    {
        var groups = new List<List<FileEntry>>();
        var sameSize = Sizeable.GroupBy(f => f.Size).Where(g => g.Count() > 1).OrderByDescending(g => g.Key).ToList();
        long total = sameSize.Sum(g => g.Key * g.Count()), done = 0;
        foreach (var group in sameSize)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var start in group.GroupBy(f => Hash(f.Path, 256 * 1024)).Where(g => g.Key != null && g.Count() > 1))
            {
                foreach (var whole in start.GroupBy(f =>
                         {
                             cancel.ThrowIfCancellationRequested();
                             progress(f.Path, total > 0 ? (double)done / total : 0);
                             string? hash = f.Size <= 256 * 1024 ? start.Key : Hash(f.Path, long.MaxValue, cancel);
                             done += f.Size;
                             return hash;
                         }).Where(g => g.Key != null && g.Count() > 1))
                    groups.Add(whole.OrderBy(f => f.Modified).ToList());
            }
        }
        return groups.OrderByDescending(g => g[0].Size * (g.Count - 1)).ToList();
    }

    private static string? Hash(string path, long limit, CancellationToken cancel = default)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 20];
            long left = limit;
            int read;
            while (left > 0 && (read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0)
            {
                cancel.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
                left -= read;
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; } // in use or not readable: leave it out
    }
}

/// <summary>Sends files to the Recycle Bin, where they can be put back.</summary>
public static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    /// <summary>Returns true when the file went to the Recycle Bin.</summary>
    public static bool Send(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3 /* delete */, pFrom = path + "\0\0",
            fFlags = 0x0040 /* allow undo */ | 0x0010 /* no confirmation */ | 0x0400 /* no error box */ | 0x0004 /* silent */,
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
    }
}

/// <summary>Disk Mania's "Where the space went" tab.</summary>
public class SpaceMapView : ManiaPage
{
    private sealed class Row
    {
        public FolderNode? Node;
        public string Name { get; set; } = "";
        public string SizeText { get; set; } = "";
        public string ShareText { get; set; } = "";
        public double BarWidth { get; set; }
        public string FilesText { get; set; } = "";
    }

    private sealed class DuplicateRow
    {
        public bool Selected { get; set; }
        public FileEntry File = null!;
        public string Group { get; set; } = "";
        public string Name { get; set; } = "";
        public string Folder { get; set; } = "";
        public string SizeText { get; set; } = "";
        public string ModifiedText { get; set; } = "";
    }

    private readonly ComboBox _volume = new() { MinWidth = 240, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _scan, _up, _duplicates, _recycle, _cancelButton;
    private readonly TextBlock _status = Ui.Muted("Choose a volume and scan it to see which folders and files take up the space.");
    private readonly TextBlock _where = Ui.Text("", 13, true);
    private readonly DataGrid _folders, _files, _dupes;
    private readonly TabControl _tabs = new() { Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 8, 0, 0) };
    private readonly ObservableCollection<DuplicateRow> _dupeRows = new();
    private SpaceScan? _result;
    private FolderNode? _current;
    private CancellationTokenSource? _cancel;

    public SpaceMapView()
    {
        _scan = Ui.Button("Scan", () => _ = ScanAsync(), primary: true);
        _cancelButton = Ui.Button("Stop", () => _cancel?.Cancel());
        _cancelButton.Visibility = Visibility.Collapsed;
        _up = Ui.Button("↑  Up", () => { if (_current?.Parent != null) Show(_current.Parent); });
        _duplicates = Ui.Button("Find duplicates", () => _ = FindDuplicatesAsync(), tip: "Compares the contents of every file of 1 MB or more on the scanned volume");
        _recycle = Ui.Button("Send ticked files to the Recycle Bin", RecycleTicked);
        _up.IsEnabled = _duplicates.IsEnabled = _recycle.IsEnabled = false;

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
        top.Children.Add(_volume);
        top.Children.Add(_scan);
        top.Children.Add(_cancelButton);
        _status.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_status);

        _folders = Ui.Grid(("Folder", "Name", 0), ("Size", "SizeText", 110), ("Share", "ShareText", 70), ("Files", "FilesText", 100));
        _folders.Columns.Insert(2, new DataGridTemplateColumn { Header = "", Width = 190, CellTemplate = BarTemplate() });
        _folders.MouseDoubleClick += (_, _) => { if (_folders.SelectedItem is Row { Node: { Children.Count: > 0 } node }) Show(node); };
        _folders.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && _folders.SelectedItem is Row { Node: { Children.Count: > 0 } node }) { Show(node); e.Handled = true; } };
        var folderBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        folderBar.Children.Add(_up);
        var open = Ui.Button("Open in Explorer", () => { if (_current != null) Ui.Open(_folders.SelectedItem is Row { Node: { } n } ? n.Path : _current.Path); });
        DockPanel.SetDock(open, Dock.Right);
        folderBar.Children.Add(open);
        _where.VerticalAlignment = VerticalAlignment.Center;
        _where.TextTrimming = TextTrimming.CharacterEllipsis;
        folderBar.Children.Add(_where);
        var folderTab = new DockPanel();
        DockPanel.SetDock(folderBar, Dock.Top);
        folderTab.Children.Add(folderBar);
        var hint = Ui.Muted("Double-click a folder to look inside it.", 12);
        hint.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(hint, Dock.Bottom);
        folderTab.Children.Add(hint);
        folderTab.Children.Add(_folders);

        _files = Ui.Grid(("File", "Name", 280), ("Size", "SizeText", 100), ("Changed", "ModifiedText", 100), ("Folder", "Folder", 0));
        _files.MouseDoubleClick += (_, _) => { if (_files.SelectedItem is FileEntry file) Ui.ShowInExplorer(file.Path); };
        var filesTab = new DockPanel();
        var filesHint = Ui.Muted("The 300 largest files on the volume. Double-click one to show it in Explorer.", 12);
        filesHint.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(filesHint, Dock.Bottom);
        filesTab.Children.Add(filesHint);
        filesTab.Children.Add(_files);

        _dupes = Ui.Grid(("Set", "Group", 60), ("File", "Name", 250), ("Size", "SizeText", 100), ("Changed", "ModifiedText", 100), ("Folder", "Folder", 0));
        _dupes.IsReadOnly = false;
        foreach (var column in _dupes.Columns) column.IsReadOnly = true;
        _dupes.Columns.Insert(0, Ui.TickColumn("Selected"));
        _dupes.ItemsSource = _dupeRows;
        _dupes.MouseDoubleClick += (_, _) => { if (_dupes.SelectedItem is DuplicateRow row) Ui.ShowInExplorer(row.File.Path); };
        var dupeBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        dupeBar.Children.Add(_duplicates);
        dupeBar.Children.Add(Ui.Button("Tick all but the oldest of each set", () => TickExtras()));
        dupeBar.Children.Add(_recycle);
        var dupeTab = new DockPanel();
        DockPanel.SetDock(dupeBar, Dock.Top);
        dupeTab.Children.Add(dupeBar);
        var dupeHint = Ui.Muted("Files in the same set have exactly the same contents. Nothing is ticked for you, and ticked files go to the Recycle Bin, " +
                                "where they can be put back. Leave alone anything inside Windows or Program Files: programs keep their own copies on purpose.", 12);
        dupeHint.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(dupeHint, Dock.Bottom);
        dupeTab.Children.Add(dupeHint);
        dupeTab.Children.Add(_dupes);

        _tabs.Items.Add(Ui.Tab("Folders", folderTab));
        _tabs.Items.Add(Ui.Tab("Largest files", filesTab));
        _tabs.Items.Add(Ui.Tab("Duplicate files", dupeTab));

        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(_tabs);
        Content = layout;
        Ui.OnFirstShow(this, LoadVolumes);
    }

    private static DataTemplate BarTemplate()
    {
        var bar = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
        bar.SetValue(HeightProperty, 9.0);
        bar.SetValue(System.Windows.Shapes.Rectangle.RadiusXProperty, 3.0);
        bar.SetValue(System.Windows.Shapes.Rectangle.RadiusYProperty, 3.0);
        bar.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        bar.SetBinding(WidthProperty, new System.Windows.Data.Binding("BarWidth"));
        bar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
        return new DataTemplate { VisualTree = bar };
    }

    private void LoadVolumes()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady))
            _volume.Items.Add(new ComboBoxItem
            {
                Tag = drive.RootDirectory.FullName,
                Content = $"{drive.Name.TrimEnd('\\')}  {drive.VolumeLabel}   {Disks.FormatSize(drive.TotalSize - drive.TotalFreeSpace)} used of {Disks.FormatSize(drive.TotalSize)}",
            });
        if (_volume.Items.Count > 0) _volume.SelectedIndex = 0;
    }

    private async Task ScanAsync()
    {
        if (_volume.SelectedItem is not ComboBoxItem { Tag: string root }) return;
        _cancel = new CancellationTokenSource();
        _scan.IsEnabled = _duplicates.IsEnabled = false;
        _cancelButton.Visibility = Visibility.Visible;
        var scan = new SpaceScan();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<(string Path, long Files)>(p => _status.Text = $"{p.Files:N0} files…  {p.Path}");
        try
        {
            await Task.Run(() => scan.Scan(root, (path, files) => ((IProgress<(string, long)>)progress).Report((path, files)), _cancel.Token));
            _result = scan;
            _files.ItemsSource = scan.Largest;
            _dupeRows.Clear();
            Show(scan.Root);
            _status.Text = $"{scan.FilesSeen:N0} files, {Disks.FormatSize(scan.Root.Size)}, measured in {watch.Elapsed.TotalSeconds:0} seconds." +
                           (UpdateService.IsElevated ? "" : "  Folders that need administrator rights were not counted.");
            _duplicates.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Stopped.";
        }
        finally
        {
            _scan.IsEnabled = true;
            _cancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void Show(FolderNode node)
    {
        _current = node;
        _up.IsEnabled = node.Parent != null;
        _where.Text = $"{node.Path}    {Disks.FormatSize(node.Size)}";
        var rows = node.Children.OrderByDescending(c => c.Size).Select(c => new Row
        {
            Node = c, Name = c.Name, SizeText = Disks.FormatSize(c.Size), FilesText = c.Files.ToString("N0"),
            ShareText = node.Size > 0 ? $"{100.0 * c.Size / node.Size:0.#}%" : "", BarWidth = node.Size > 0 ? 170.0 * c.Size / node.Size : 0,
        }).ToList();
        if (node.OwnSize > 0)
            rows.Add(new Row
            {
                Name = "(files in this folder itself)", SizeText = Disks.FormatSize(node.OwnSize),
                ShareText = node.Size > 0 ? $"{100.0 * node.OwnSize / node.Size:0.#}%" : "", BarWidth = node.Size > 0 ? 170.0 * node.OwnSize / node.Size : 0,
            });
        _folders.ItemsSource = rows.OrderByDescending(r => r.BarWidth).ToList();
    }

    private async Task FindDuplicatesAsync()
    {
        if (_result == null) return;
        _cancel = new CancellationTokenSource();
        _duplicates.IsEnabled = _scan.IsEnabled = false;
        _cancelButton.Visibility = Visibility.Visible;
        var progress = new Progress<(string Path, double Done)>(p => _status.Text = $"Comparing files… {p.Done:0%}   {p.Path}");
        try
        {
            var found = await Task.Run(() => _result.FindDuplicates((path, done) => ((IProgress<(string, double)>)progress).Report((path, done)), _cancel.Token));
            _dupeRows.Clear();
            int set = 0;
            foreach (var group in found.Take(500))
            {
                set++;
                foreach (var file in group)
                    _dupeRows.Add(new DuplicateRow { File = file, Group = set.ToString(), Name = file.Name, Folder = file.Folder, SizeText = file.SizeText, ModifiedText = file.ModifiedText });
            }
            long waste = found.Sum(g => g[0].Size * (g.Count - 1));
            _status.Text = found.Count == 0 ? "No duplicate files of 1 MB or more were found."
                : $"{found.Count:N0} sets of identical files; the extra copies take up {Disks.FormatSize(waste)}.";
            _recycle.IsEnabled = found.Count > 0;
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Stopped.";
        }
        finally
        {
            _duplicates.IsEnabled = _scan.IsEnabled = true;
            _cancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void TickExtras()
    {
        foreach (var group in _dupeRows.GroupBy(r => r.Group))
        {
            bool first = true;
            foreach (var row in group)
            {
                row.Selected = !first;
                first = false;
            }
        }
        _dupes.Items.Refresh();
    }

    private void RecycleTicked()
    {
        _dupes.CommitEdit(DataGridEditingUnit.Row, true);
        var ticked = _dupeRows.Where(r => r.Selected).ToList();
        if (ticked.Count == 0)
        {
            _status.Text = "Tick the copies to remove first.";
            return;
        }
        // Never remove every copy of a file.
        var whole = ticked.GroupBy(r => r.Group).Where(g => g.Count() == _dupeRows.Count(r => r.Group == g.Key)).ToList();
        if (whole.Count > 0)
        {
            MessageBox.Show(Window.GetWindow(this), $"In {whole.Count} set(s) every copy is ticked, which would remove the file altogether. Untick one copy in each set.",
                "System Mania", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        long size = ticked.Sum(r => r.File.Size);
        if (MessageBox.Show(Window.GetWindow(this), $"Send {ticked.Count:N0} files ({Disks.FormatSize(size)}) to the Recycle Bin?\n\nThey can be put back from the Recycle Bin until it is emptied.",
                "System Mania", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        int moved = 0;
        foreach (var row in ticked)
            if (RecycleBin.Send(row.File.Path))
            {
                moved++;
                _dupeRows.Remove(row);
            }
        foreach (var lone in _dupeRows.GroupBy(r => r.Group).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) _dupeRows.Remove(lone);
        _status.Text = $"{moved:N0} of {ticked.Count:N0} files sent to the Recycle Bin." + (moved < ticked.Count ? "  The rest were in use or protected." : "");
    }
}
