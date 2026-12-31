using System.IO;
using System.Management;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace SystemMania;

/// <summary>One shared benchmark result. It names the hardware and the scores, never a person or a PC.</summary>
public class SharedResult
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("cpu")] public string Cpu { get; set; } = "";
    [JsonPropertyName("gpu")] public string Gpu { get; set; } = "";
    [JsonPropertyName("ramGB")] public int RamGB { get; set; }
    [JsonPropertyName("single")] public double? Single { get; set; }
    [JsonPropertyName("multi")] public double? Multi { get; set; }
    [JsonPropertyName("memory")] public double? Memory { get; set; }
    [JsonPropertyName("graphics")] public double? Graphics { get; set; }
    [JsonPropertyName("app")] public string App { get; set; } = "";
    [JsonPropertyName("month")] public string Month { get; set; } = "";

    [JsonIgnore] public string SingleText => Text(Single);
    [JsonIgnore] public string MultiText => Text(Multi);
    [JsonIgnore] public string MemoryText => Text(Memory);
    [JsonIgnore] public string GraphicsText => Text(Graphics);
    [JsonIgnore] public string RamText => RamGB > 0 ? $"{RamGB} GB" : "–";
    private static string Text(double? score) => score is double s ? s.ToString("N0") : "–";
}

public class SharedResultList
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("results")] public List<SharedResult> Results { get; set; } = new();
}

/// <summary>How this PC's score sits among the shared ones for one test.</summary>
public record Standing(int Count, double Typical, double Lowest, double Highest, double Ratio)
{
    /// <summary>0 good, 1 note, 2 worth a look.</summary>
    public int Level => Ratio >= 0.93 ? 0 : Ratio >= 0.85 ? 1 : 2;
    public string Words => Ratio >= 1.07 ? $"{(Ratio - 1) * 100:0}% above typical"
        : Ratio >= 0.93 ? "in line with others"
        : $"{(1 - Ratio) * 100:0}% below typical";
}

/// <summary>
/// Results other System Mania users have shared, kept as a file in the project's repository.
/// Reading it sends nothing about this PC. Sharing is always the user's own act: the app shows the
/// exact text, and the user posts it on GitHub themselves.
/// </summary>
public static class Community
{
    private const string ListUrl = "https://raw.githubusercontent.com/mdoggett76/system-mania/main/community-results.json";
    private const string ShareUrl = "https://github.com/mdoggett76/system-mania/issues/new";
    private static readonly string CachePath = Path.Combine(AppSettings.Folder, "community-results.json");
    private static readonly JsonSerializerOptions OneLine = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static SharedResultList? _list;

    public static SharedResultList List => _list ??= Newest(Parse(ReadFile(CachePath)), Parse(ReadEmbedded())) ?? new();

    private static SharedResultList? Newest(SharedResultList? a, SharedResultList? b) =>
        a == null ? b : b == null ? a : a.Version >= b.Version ? a : b;

    /// <summary>Fetches the list, at most once an hour unless forced. True when it changed.</summary>
    public static async Task<bool> RefreshAsync(bool force = false)
    {
        try
        {
            if (!force && File.Exists(CachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CachePath) < TimeSpan.FromHours(1))
                return false;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SystemMania");
            var text = await http.GetStringAsync(ListUrl);
            var fetched = Parse(text);
            if (fetched == null) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, text);
            if (fetched.Version <= List.Version) return false;
            _list = fetched;
            return true;
        }
        catch (Exception)
        {
            return false; // offline, or the file is not published yet
        }
    }

    /// <summary>Reads a list, dropping entries that cannot be real results.</summary>
    public static SharedResultList? Parse(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var list = JsonSerializer.Deserialize<SharedResultList>(json, new JsonSerializerOptions { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip });
            if (list == null) return null;
            list.Results = (list.Results ?? new()).Where(Plausible).ToList();
            return list;
        }
        catch (JsonException) { return null; }
    }

    private static bool Plausible(SharedResult? r)
    {
        if (r == null || (r.Model.Length == 0 && r.Cpu.Length == 0)) return false;
        var scores = new[] { r.Single, r.Multi, r.Memory, r.Graphics };
        return scores.Any(s => s != null) && scores.All(s => s is null or (> 0 and < 10_000_000));
    }

    /// <summary>Names compared without regard to case, spacing or trademark signs.</summary>
    public static string Key(string name)
    {
        string text = Regex.Replace(name, @"\((R|TM|C)\)|®|™", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"@.*$|\b(CPU|Processor|\d+-Core)\b", "", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"[^A-Za-z0-9]+", " ").Trim().ToLowerInvariant();
    }

    public static bool Same(string a, string b) => a.Length > 0 && Key(a) == Key(b);

    /// <summary>Where a score sits among others' scores; null when there are none to compare with.</summary>
    public static Standing? Stand(double? mine, IEnumerable<double?> others)
    {
        var sorted = others.Where(o => o != null).Select(o => o!.Value).OrderBy(o => o).ToList();
        if (mine is not double score || sorted.Count == 0) return null;
        double typical = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
        return new Standing(sorted.Count, typical, sorted[0], sorted[^1], score / typical);
    }

    /// <summary>This PC's maker and model, and its memory in whole gigabytes.</summary>
    public static (string Model, int RamGB) ThisPc()
    {
        try
        {
            using var search = new ManagementObjectSearcher("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject pc in search.Get())
            {
                string model = $"{pc["Manufacturer"]} {pc["Model"]}".Trim();
                double bytes = Convert.ToDouble(pc["TotalPhysicalMemory"] ?? 0);
                return (model, (int)Math.Round(bytes / (1L << 30)));
            }
        }
        catch (Exception) { }
        return ("", 0);
    }

    /// <summary>What sharing a run would publish: hardware, scores, app version and month. Nothing else.</summary>
    public static SharedResult From(BenchmarkRun run, string model, int ramGB) => new()
    {
        Model = model, Cpu = run.Cpu.Trim(), Gpu = run.GpuName.Trim(), RamGB = ramGB,
        Single = Whole(run.CpuSingle), Multi = Whole(run.CpuMulti), Memory = Whole(run.Memory), Graphics = Whole(run.Gpu),
        App = run.AppVersion, Month = run.WhenUtc.ToString("yyyy-MM"),
    };

    private static double? Whole(double? score) => score is double s ? Math.Round(s) : null;

    /// <summary>The single line that goes into the results file.</summary>
    public static string Line(SharedResult result) => JsonSerializer.Serialize(result, OneLine);

    /// <summary>The GitHub page for posting a result, with the text already filled in.</summary>
    public static string SubmitAddress(SharedResult result)
    {
        string body = "A System Mania benchmark result, shared to be added to community-results.json.\n\n```json\n" + Line(result) + "\n```\n";
        return $"{ShareUrl}?title={Uri.EscapeDataString("Shared benchmark result: " + result.Model)}&body={Uri.EscapeDataString(body)}";
    }

    private static string? ReadFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception) { return null; }
    }

    private static string? ReadEmbedded()
    {
        using var stream = typeof(Community).Assembly.GetManifestResourceStream("SystemMania.community-results.json");
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>Benchmark Mania's "Compare with others" tab.</summary>
public class CompareView : ManiaPage
{
    private readonly StackPanel _mine = new(), _table = new();
    private readonly DataGrid _grid = Ui.Grid(("PC model", "Model", 0), ("Processor", "Cpu", 230), ("Graphics", "Gpu", 230), ("Memory", "RamText", 70),
        ("One core", "SingleText", 80), ("All cores", "MultiText", 80), ("Memory", "MemoryText", 80), ("GPU", "GraphicsText", 80), ("When", "Month", 80));
    private readonly TextBlock _count = Ui.Muted("");
    private readonly CheckBox _onlyLike = new() { Content = "Only PCs like this one", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
    private (string Model, int RamGB)? _pc;
    private BenchmarkRun? _run;

    public CompareView()
    {
        _grid.MinHeight = 120;
        _grid.MaxHeight = 320;
        _onlyLike.SetResourceReference(ForegroundProperty, "Ink");
        _onlyLike.Click += (_, _) => ShowList();

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(_onlyLike);
        bar.Children.Add(Ui.Button("Fetch the latest results", async () => { await Community.RefreshAsync(true); Show(); }));
        _count.VerticalAlignment = VerticalAlignment.Center;
        _count.Margin = new Thickness(12, 0, 0, 0);
        bar.Children.Add(_count);
        var list = new StackPanel();
        list.Children.Add(Ui.Heading("Shared results"));
        list.Children.Add(bar);
        list.Children.Add(_grid);

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(Ui.Card(_mine));
        panel.Children.Add(Ui.Card(_table));
        panel.Children.Add(Ui.Card(list));
        Content = Ui.Scroll(panel);
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible) return;
            _pc ??= await Task.Run(Community.ThisPc);
            Show();
            if (await Community.RefreshAsync()) Show();
        };
    }

    private void Show()
    {
        _run = Benchmarks.LoadRuns().OrderBy(r => r.WhenUtc).LastOrDefault();
        var (model, ram) = _pc ?? ("", 0);
        _mine.Children.Clear();
        _mine.Children.Add(Ui.Heading("This PC"));
        _mine.Children.Add(Ui.Text(model.Length > 0 ? model : "Model not known", 16, true));
        if (_run == null)
        {
            _mine.Children.Add(Ui.Muted("Run the benchmark on the first tab; its scores are then compared here with those other people shared."));
        }
        else
        {
            var facts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var (label, value) in new[] { ("Processor", _run.Cpu), ("Graphics", _run.GpuName), ("Memory", ram > 0 ? $"{ram} GB" : "–"), ("Benchmark run", _run.WhenText) })
            {
                var fact = Ui.Fact(label, value);
                fact.Margin = new Thickness(0, 0, 26, 2);
                facts.Children.Add(fact);
            }
            _mine.Children.Add(facts);
            var share = Ui.Button("Share this result…", () => new ShareWindow(Community.From(_run, model, ram)) { Owner = Window.GetWindow(this) }.ShowDialog(), true);
            share.HorizontalAlignment = HorizontalAlignment.Left;
            share.Margin = new Thickness(0, 10, 0, 6);
            _mine.Children.Add(share);
            _mine.Children.Add(Ui.Muted("Sharing is your choice and nothing is sent by System Mania itself: you are shown the exact text first, and you post it on GitHub yourself. " +
                                        "It holds the PC's model, its parts and the scores – not your name, the PC's name or any serial number.", 12));
        }
        ShowTable(model);
        ShowList();
    }

    private void ShowTable(string model)
    {
        _table.Children.Clear();
        _table.Children.Add(Ui.Heading("How this PC compares"));
        var all = Community.List.Results;
        if (_run == null) { _table.Children.Add(Ui.Muted("–")); return; }
        var sameModel = all.Where(r => Community.Same(r.Model, model)).ToList();
        var sameCpu = all.Where(r => Community.Same(r.Cpu, _run.Cpu)).ToList();
        var sameGpu = all.Where(r => Community.Same(r.Gpu, _run.GpuName)).ToList();
        if (sameModel.Count + sameCpu.Count + sameGpu.Count == 0)
        {
            _table.Children.Add(Ui.Status(1, "Nobody has shared a result for this model or these parts yet",
                all.Count == 0 ? "The shared list is still empty. Sharing yours starts it off." : $"{all.Count:N0} results are on the list, for other hardware. Sharing yours gives the next owner of this model something to compare with."));
            return;
        }

        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foreach (double width in new[] { 150.0, 100, 330 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        void Cell(int column, FrameworkElement element) { element.Margin = new Thickness(0, 3, 14, 3); Grid.SetRow(element, row); Grid.SetColumn(element, column); grid.Children.Add(element); }
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(1, Ui.Muted("This PC", 12));
        Cell(2, Ui.Muted($"Same model  ({sameModel.Count} shared)", 12));
        Cell(3, Ui.Muted("Same part, in any PC", 12));
        foreach (var (title, mine, pick, part, partName) in new (string, double?, Func<SharedResult, double?>, List<SharedResult>, string)[]
                 {
                     ("CPU – one core", _run.CpuSingle, r => r.Single, sameCpu, "processor"),
                     ("CPU – all cores", _run.CpuMulti, r => r.Multi, sameCpu, "processor"),
                     ("Memory", _run.Memory, r => r.Memory, sameCpu, "processor"),
                     ("GPU", _run.Gpu, r => r.Graphics, sameGpu, "graphics"),
                 })
        {
            row++;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(0, Ui.Text(title, 14, true));
            Cell(1, Ui.Text(mine is double m ? m.ToString("N0") : "–", 14, true));
            Cell(2, Describe(Community.Stand(mine, sameModel.Select(pick)), ""));
            Cell(3, Describe(Community.Stand(mine, part.Select(pick)), partName));
        }
        _table.Children.Add(grid);
        _table.Children.Add(Ui.Muted("“Typical” is the middle shared score. A few per cent either way is ordinary variation between runs; the same model can also differ in memory fitted and in the maker's performance setting.", 12));
    }

    private static TextBlock Describe(Standing? standing, string partName)
    {
        if (standing == null) return Ui.Muted("–");
        string range = standing.Count > 1 ? $", {standing.Lowest:N0}–{standing.Highest:N0}" : "";
        string from = partName.Length > 0 ? $"{standing.Count} with this {partName}" : $"{standing.Count} shared";
        return Ui.Status(standing.Level, standing.Words, $"typical {standing.Typical:N0}{range}  ({from})");
    }

    private void ShowList()
    {
        var all = Community.List.Results;
        var (model, _) = _pc ?? ("", 0);
        var shown = _onlyLike.IsChecked == true
            ? all.Where(r => Community.Same(r.Model, model) || (_run != null && (Community.Same(r.Cpu, _run.Cpu) || Community.Same(r.Gpu, _run.GpuName)))).ToList()
            : all;
        _grid.ItemsSource = shown.OrderByDescending(r => r.Month).ToList();
        _count.Text = _onlyLike.IsChecked == true ? $"{shown.Count:N0} of {all.Count:N0} shared results" : $"{all.Count:N0} shared results";
    }
}

/// <summary>Shows exactly what would be shared, and lets the user post it themselves.</summary>
public class ShareWindow : Window
{
    public ShareWindow(SharedResult result)
    {
        Title = "Share this result";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg");
        SetResourceReference(ForegroundProperty, "Ink");
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);

        string line = Community.Line(result);
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(Ui.Text("This is everything that would be shared", 18, true));
        var intro = Ui.Muted("It becomes public on the project's GitHub page, and is added by hand to the list every copy of System Mania reads. It names the hardware and the scores only.");
        intro.Margin = new Thickness(0, 4, 0, 12);
        panel.Children.Add(intro);
        foreach (var (label, value) in new[]
                 {
                     ("PC model", result.Model), ("Processor", result.Cpu), ("Graphics", result.Gpu), ("Memory", result.RamText),
                     ("Scores", $"one core {result.SingleText},  all cores {result.MultiText},  memory {result.MemoryText},  GPU {result.GraphicsText}"),
                     ("System Mania version", result.App), ("Month of the run", result.Month),
                 })
            panel.Children.Add(Ui.Fact(label, value.Length > 0 ? value : "–"));
        var box = new TextBox
        {
            Text = line, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12), Padding = new Thickness(8),
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12,
        };
        panel.Children.Add(box);
        var note = Ui.Muted("“Open the GitHub page” opens your web browser on a new report with this text filled in; press its Submit button there to share. A free GitHub account is needed. Closing the page shares nothing.", 12);
        panel.Children.Add(note);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var copied = Ui.Muted("");
        copied.VerticalAlignment = VerticalAlignment.Center;
        copied.Margin = new Thickness(0, 0, 12, 0);
        buttons.Children.Add(copied);
        var copy = Ui.Button("Copy the text", () => { try { Clipboard.SetText(line); copied.Text = "Copied"; } catch (Exception) { copied.Text = "Could not copy"; } });
        copy.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(copy);
        var open = Ui.Button("Open the GitHub page", () => { Ui.Open(Community.SubmitAddress(result)); Close(); }, true);
        open.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(open);
        buttons.Children.Add(Ui.Button("Cancel", Close));
        panel.Children.Add(buttons);
        Content = panel;
    }
}
