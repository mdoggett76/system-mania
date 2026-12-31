using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>One day's reading of a disk's own health counters.</summary>
public class DiskHealthPoint
{
    public string Key { get; set; } = "";
    public DateTime Day { get; set; }
    public int? WearPercent { get; set; }
    public double? DataWrittenTB { get; set; }
    public long? PowerOnHours { get; set; }
    public int? SparePercent { get; set; }
    public long? MediaErrors { get; set; }
    public int? TemperatureC { get; set; }
}

public record DiskForecast(int Level, string Headline, string Detail, double? YearsLeft);

/// <summary>
/// Keeps a daily record of each disk's wear counters and works out from it how long the disk has left.
/// </summary>
public static class DiskLife
{
    private static string FilePath => Path.Combine(AppSettings.Folder, "disk-health.json");
    private static readonly object Gate = new();

    public static List<DiskHealthPoint> Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<DiskHealthPoint>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch (Exception) { }
            return new();
        }
    }

    /// <summary>Notes today's counters for each disk (once a day; a later reading the same day replaces it).</summary>
    public static void Record(IEnumerable<DiskInfo> disks)
    {
        try
        {
            var all = Load();
            foreach (var disk in disks.Where(d => d.WearPercent != null || d.PowerOnHours != null || d.DataWrittenTB != null))
            {
                all.RemoveAll(p => p.Key == disk.Key && p.Day == DateTime.Today);
                all.Add(new DiskHealthPoint
                {
                    Key = disk.Key, Day = DateTime.Today, WearPercent = disk.WearPercent, DataWrittenTB = disk.DataWrittenTB,
                    PowerOnHours = disk.PowerOnHours, SparePercent = disk.SparePercent, MediaErrors = disk.MediaErrors, TemperatureC = disk.TemperatureC,
                });
            }
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all));
            }
        }
        catch (Exception) { }
    }

    public static DiskForecast Forecast(DiskInfo disk, List<DiskHealthPoint> history)
    {
        var points = history.Where(p => p.Key == disk.Key).OrderBy(p => p.Day).ToList();
        if ((disk.MediaErrors ?? 0) > 0)
            return new(3, $"The disk has recorded {disk.MediaErrors:N0} media errors",
                "Data could not be read or written correctly at least once. Back up anything important now and plan to replace the disk.", null);
        if (disk.SparePercent is int spare && spare < 20)
            return new(3, $"Only {spare}% of the disk's spare blocks are left",
                "The disk has used most of the reserve it keeps for replacing worn-out blocks. Back up and plan to replace it.", null);
        if (disk.Health.Length > 0 && !disk.Health.Equals("Healthy", StringComparison.OrdinalIgnoreCase) && !disk.Health.Equals("OK", StringComparison.OrdinalIgnoreCase))
            return new(3, $"Windows reports the disk's health as “{disk.Health}”", "Back up anything important now.", null);

        if (disk.WearPercent is not int wear)
            return new(1, "This disk does not report a wear gauge",
                disk.PowerOnHours is long on ? $"It has been powered for {Span(on)}. Hard disks give little warning; the error counters above are the thing to watch."
                    : "External drives often hide their health counters behind the USB adapter.", null);

        // How fast it wears: from the daily record once that spans long enough, otherwise from its whole life so far.
        double? perYear = null;
        string basis = "";
        var first = points.FirstOrDefault(p => p.WearPercent != null);
        if (first != null && (DateTime.Today - first.Day).TotalDays >= 60 && wear > first.WearPercent)
        {
            perYear = (wear - first.WearPercent!.Value) / ((DateTime.Today - first.Day).TotalDays / 365.25);
            basis = $"measured since {first.Day:d MMM yyyy}";
        }
        else if (disk.PowerOnHours is long hours && hours >= 200 && wear > 0)
        {
            // Powered-on time understates the calendar age of a PC that is often off, so this is the cautious end.
            perYear = wear / (hours / 8766.0);
            basis = $"from {wear}% used in {Span(hours)} of powered-on time";
        }

        if (wear >= 100) return new(3, "The disk has used all of its rated life", "It may keep working, but it is past what its maker promises. Back up and replace it.", 0);
        if (perYear is double rate && rate > 0)
        {
            double years = (100 - wear) / rate;
            int level = wear >= 90 || years < 1 ? 3 : wear >= 70 || years < 3 ? 2 : 0;
            return new(level, $"{wear}% of its rated life used; about {(years >= 20 ? "20+ years" : years >= 2 ? $"{years:0} years" : $"{years * 12:0} months")} left at this rate",
                $"Wearing at about {rate:0.#}% a year ({basis}). The rated life is the amount of writing the maker guarantees; most disks outlast it.", years);
        }
        return new(wear >= 90 ? 3 : wear >= 70 ? 2 : 0, wear == 0 ? "Practically unused: 0% of its rated life" : $"{wear}% of its rated life used",
            "System Mania notes the disk's counters each day; after about two months it can say how fast it is wearing.", null);
    }

    public static string Span(long hours) => hours >= 8766 ? $"{hours / 8766.0:0.0} years" : hours >= 48 ? $"{hours / 24:N0} days" : $"{hours} hours";
}

/// <summary>Disk Mania's life forecast tab.</summary>
public class DiskLifeView : ManiaPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 4, 0, 0) };

    public DiskLifeView()
    {
        Content = Ui.Scroll(_panel);
        _panel.Children.Add(Ui.Muted("Reading the disks' health counters…"));
        Ui.OnFirstShow(this, () => _ = LoadAsync());
    }

    private async Task LoadAsync()
    {
        var (disks, history) = await Task.Run(() =>
        {
            var read = Disks.Read();
            DiskLife.Record(read);
            return (read, DiskLife.Load());
        });
        _panel.Children.Clear();
        foreach (var disk in disks.OrderBy(d => d.VolumeOrder))
        {
            var forecast = DiskLife.Forecast(disk, history);
            var card = new StackPanel();
            card.Children.Add(Ui.Text(disk.Name, 15, true));
            var type = Ui.Muted($"{disk.TypeText}  ·  {disk.SizeText}  ·  {disk.ConnectionText}", 12);
            type.Margin = new Thickness(0, 2, 0, 8);
            card.Children.Add(type);
            if (disk.WearPercent is int wear)
            {
                var bar = Ui.Bar(wear / 100.0, forecast.Level >= 3 ? "Bad" : forecast.Level == 2 ? "Warn" : "Good", 420, 12);
                bar.Margin = new Thickness(0, 0, 0, 8);
                card.Children.Add(bar);
            }
            card.Children.Add(Ui.Status(forecast.Level, forecast.Headline, forecast.Detail));
            var facts = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            void Fact(string label, string value) { var f = Ui.Fact(label, value); f.Margin = new Thickness(0, 0, 28, 4); facts.Children.Add(f); }
            if (disk.PowerOnHours is long hours) Fact("Powered on for", DiskLife.Span(hours));
            if (disk.DataWrittenTB is double written) Fact("Written so far", written >= 1 ? $"{written:0.0} TB" : $"{written * 1000:0} GB");
            if (disk.SparePercent is int spare) Fact("Spare blocks", $"{spare}%");
            if (disk.MediaErrors is long errors) Fact("Media errors", errors.ToString("N0"));
            if (disk.TemperatureC is int temp) Fact("Temperature", $"{temp} °C");
            var mine = history.Where(p => p.Key == disk.Key).OrderBy(p => p.Day).ToList();
            if (mine.Count > 0) Fact("On record since", mine[0].Day.ToString("d MMM yyyy"));
            if (mine.Count >= 2 && mine[0].DataWrittenTB is double then && disk.DataWrittenTB is double now && (mine[^1].Day - mine[0].Day).TotalDays >= 1)
                Fact("Writing", $"{(now - then) * 1000 / (mine[^1].Day - mine[0].Day).TotalDays:0.#} GB a day");
            card.Children.Add(facts);
            _panel.Children.Add(Ui.Card(card));
        }
        _panel.Children.Add(Ui.Muted("The forecast is an estimate from the disk's own counters, not a promise: disks can also fail suddenly. Keep a backup of anything you cannot replace.", 12));
    }
}
