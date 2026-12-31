using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

public class NetAdapter
{
    public string Name { get; set; } = "";
    public string Device { get; set; } = "";
    public bool Wireless { get; set; }
    public long LinkBps { get; set; }
    public string Address { get; set; } = "";
    public string Gateway { get; set; } = "";
    public string Dns { get; set; } = "";
    // Wi-Fi only
    public string Network { get; set; } = "";
    public int? SignalPercent { get; set; }
    public string Radio { get; set; } = "";
    public string Band { get; set; } = "";
    public string Channel { get; set; } = "";

    public string LinkText => LinkBps >= 1_000_000_000 ? $"{LinkBps / 1e9:0.#} Gb/s" : LinkBps > 0 ? $"{LinkBps / 1e6:0} Mb/s" : "–";
}

public class PingResult
{
    public string Target { get; set; } = "";
    public int Sent { get; set; }
    public int Lost { get; set; }
    public double AverageMs { get; set; }
    public double JitterMs { get; set; }
    public double WorstMs { get; set; }
    public double LossPercent => Sent > 0 ? 100.0 * Lost / Sent : 0;
    public bool Answered => Sent > Lost;
}

public class NetTest
{
    public DateTime WhenUtc { get; set; } = DateTime.UtcNow;
    public string Adapter { get; set; } = "";
    public bool Wireless { get; set; }
    public string Network { get; set; } = "";
    public int? SignalPercent { get; set; }
    public long LinkBps { get; set; }
    public PingResult? Router { get; set; }
    public PingResult? Internet { get; set; }
    public double? DnsMs { get; set; }
    public double? DownMbps { get; set; }
    public double? UpMbps { get; set; }
    public string Problem { get; set; } = "";

    public string WhenText => WhenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string DownText => DownMbps is double d ? $"{d:0.#} Mb/s" : "–";
    public string UpText => UpMbps is double u ? $"{u:0.#} Mb/s" : "–";
    public string PingText => Internet is { Answered: true } p ? $"{p.AverageMs:0} ms" : "–";
    public string LossText => Internet is { } p ? $"{p.LossPercent:0.#}%" : "–";
    public string ViaText => Wireless ? $"Wi-Fi {Network}" + (SignalPercent is int s ? $" ({s}%)" : "") : Adapter;
}

public static class Network
{
    private static string FilePath => Path.Combine(AppSettings.Folder, "network-tests.json");
    /// <summary>Cloudflare's public speed-test service: it sends and takes meaningless bytes, nothing about this PC.</summary>
    private const string SpeedHost = "https://speed.cloudflare.com";

    public static List<NetTest> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<NetTest>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception) { }
        return new();
    }

    private static void Save(NetTest test)
    {
        try
        {
            var all = Load();
            all.Add(test);
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
    }

    /// <summary>The connections that are up, the one carrying internet traffic first.</summary>
    public static List<NetAdapter> Adapters()
    {
        var list = new List<NetAdapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var ip = nic.GetIPProperties();
            var address = ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
            if (address == null) continue;
            list.Add(new NetAdapter
            {
                Name = nic.Name, Device = nic.Description, Wireless = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                LinkBps = nic.Speed > 0 ? nic.Speed : 0, Address = address.ToString(),
                Gateway = ip.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))?.Address.ToString() ?? "",
                Dns = string.Join(", ", ip.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Select(d => d.ToString()).Take(2)),
            });
        }
        if (list.Any(a => a.Wireless))
        {
            // Windows' own description of the Wi-Fi link: signal, band and radio type.
            var (_, text) = Shell.Run("netsh.exe", 8000, "wlan", "show", "interfaces");
            NetAdapter? current = null;
            foreach (string line in text.Split('\n'))
            {
                var match = Regex.Match(line, @"^\s*([^:]+?)\s*:\s(.*)$");
                if (!match.Success) continue;
                string key = match.Groups[1].Value.Trim(), value = match.Groups[2].Value.Trim();
                if (key == "Name") current = list.FirstOrDefault(a => a.Name == value);
                if (current == null) continue;
                switch (key)
                {
                    case "SSID": current.Network = value; break;
                    case "Signal": if (int.TryParse(value.TrimEnd('%'), out int signal)) current.SignalPercent = signal; break;
                    case "Radio type": current.Radio = value; break;
                    case "Band": current.Band = value; break;
                    case "Channel": current.Channel = value; break;
                }
            }
        }
        return list.OrderByDescending(a => a.Gateway.Length > 0).ThenBy(a => a.Wireless).ToList();
    }

    public static PingResult PingHost(string target, int count, CancellationToken cancel)
    {
        var result = new PingResult { Target = target };
        var times = new List<double>();
        using var ping = new Ping();
        for (int i = 0; i < count && !cancel.IsCancellationRequested; i++)
        {
            result.Sent++;
            try
            {
                var reply = ping.Send(target, 1500);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
                else result.Lost++;
            }
            catch (Exception) { result.Lost++; }
            Thread.Sleep(120);
        }
        if (times.Count > 0)
        {
            result.AverageMs = times.Average();
            result.WorstMs = times.Max();
            result.JitterMs = times.Count > 1 ? times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
        }
        return result;
    }

    private static double? DnsLookup()
    {
        var times = new List<double>();
        foreach (string host in new[] { "www.microsoft.com", "www.wikipedia.org", "www.cloudflare.com" })
        {
            try
            {
                // The quickest of three names is taken, which is close to what a cached look-up costs.
                var watch = Stopwatch.StartNew();
                Dns.GetHostAddresses(host);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            catch (Exception) { }
        }
        return times.Count > 0 ? times.Min() : null;
    }

    private static double? Download(TimeSpan length, Action<double> live, CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        long bytes = 0;
        var watch = Stopwatch.StartNew();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(length);
        var streams = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            var buffer = new byte[1 << 16];
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var response = await http.GetAsync($"{SpeedHost}/__down?bytes=50000000", HttpCompletionOption.ResponseHeadersRead, stop.Token);
                    response.EnsureSuccessStatusCode();
                    await using var body = await response.Content.ReadAsStreamAsync(stop.Token);
                    int read;
                    while ((read = await body.ReadAsync(buffer, stop.Token)) > 0) Interlocked.Add(ref bytes, read);
                }
            }
            catch (Exception) { }
        })).ToArray();
        while (!Task.WaitAll(streams, 400))
            if (watch.Elapsed.TotalSeconds > 0.5) live(Interlocked.Read(ref bytes) * 8 / 1e6 / watch.Elapsed.TotalSeconds);
        double seconds = watch.Elapsed.TotalSeconds;
        return bytes > 100_000 && seconds > 0 ? bytes * 8 / 1e6 / seconds : null;
    }

    private static double? Upload(TimeSpan length, Action<double> live, CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        long bytes = 0;
        var watch = Stopwatch.StartNew();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(length);
        var payload = new byte[1 << 20];
        Random.Shared.NextBytes(payload);
        var streams = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var content = new ByteArrayContent(payload);
                    using var response = await http.PostAsync($"{SpeedHost}/__up", content, stop.Token);
                    response.EnsureSuccessStatusCode();
                    Interlocked.Add(ref bytes, payload.Length);
                }
            }
            catch (Exception) { }
        })).ToArray();
        while (!Task.WaitAll(streams, 400))
            if (watch.Elapsed.TotalSeconds > 0.5) live(Interlocked.Read(ref bytes) * 8 / 1e6 / watch.Elapsed.TotalSeconds);
        double seconds = watch.Elapsed.TotalSeconds;
        return bytes > 0 && seconds > 0 ? bytes * 8 / 1e6 / seconds : null;
    }

    public static NetTest Run(bool withSpeed, Action<string> stage, CancellationToken cancel)
    {
        var test = new NetTest();
        var adapter = Adapters().FirstOrDefault(a => a.Gateway.Length > 0);
        if (adapter == null)
        {
            test.Problem = "This PC is not connected to a network.";
            return test;
        }
        test.Adapter = adapter.Name;
        test.Wireless = adapter.Wireless;
        test.Network = adapter.Network;
        test.SignalPercent = adapter.SignalPercent;
        test.LinkBps = adapter.LinkBps;

        stage("Checking the link to the router…");
        test.Router = PingHost(adapter.Gateway, 12, cancel);
        stage("Checking the link to the internet…");
        var first = PingHost("1.1.1.1", 12, cancel);
        // One service not answering pings says nothing; try a second before calling the internet down.
        test.Internet = first.Answered ? first : PingHost("8.8.8.8", 12, cancel);
        stage("Timing name look-ups…");
        test.DnsMs = DnsLookup();
        if (withSpeed && test.Internet.Answered && !cancel.IsCancellationRequested)
        {
            test.DownMbps = Download(TimeSpan.FromSeconds(8), rate => stage($"Measuring download speed…  {rate:0.#} Mb/s"), cancel);
            if (!cancel.IsCancellationRequested)
                test.UpMbps = Upload(TimeSpan.FromSeconds(7), rate => stage($"Measuring upload speed…  {rate:0.#} Mb/s"), cancel);
        }
        if (!cancel.IsCancellationRequested) Save(test);
        return test;
    }

    /// <summary>What the figures mean, worst first (Finding weights: 3 bad, 2 warning, 1 note, 0 good).</summary>
    public static List<Finding> Diagnose(NetTest t)
    {
        var list = new List<Finding>();
        if (t.Problem.Length > 0) return new() { new(3, t.Problem) };
        bool routerBad = t.Router is { } r && (!r.Answered || r.LossPercent >= 5 || r.AverageMs >= 30 || r.JitterMs >= 20);

        if (t.Router is { Answered: false } && t.Internet is { Answered: true })
            list.Add(new(1, "The router does not answer pings", "Some routers are set that way. The internet tests below are what matter."));
        else if (t.Router is { } router && routerBad && router.Answered)
            list.Add(new(3, $"The link to your own router is poor: {router.AverageMs:0} ms, {router.LossPercent:0}% lost, jitter {router.JitterMs:0} ms",
                t.Wireless ? "This part is inside your home, before the internet is involved: weak Wi-Fi signal, interference from neighbours, or a busy router. " +
                             "Move closer, use the 5 GHz or 6 GHz band, or use a cable."
                    : "On a cable this points at the cable itself, the port, or an overloaded router."));
        else if (t.Router is { Answered: true } good)
            list.Add(new(0, $"The link to your router is good ({good.AverageMs:0} ms, nothing lost)"));

        if (t.Internet is { Answered: false })
            list.Add(new(3, "The internet does not answer", routerBad ? "The fault is most likely between this PC and the router." : "The router answers, so the fault is the router's connection to your provider. Restart the router; if it stays down, it is the provider."));
        else if (t.Internet is { } net)
        {
            if (net.LossPercent >= 3)
                list.Add(new(3, $"{net.LossPercent:0}% of test messages to the internet were lost",
                    routerBad ? "They are being lost on the way to your router (see above)." : "The link to the router is clean, so they are being lost on your provider's side. Lost messages cause stutter in games and calls."));
            if (net.AverageMs >= 80) list.Add(new(2, $"Replies from the internet take {net.AverageMs:0} ms", "Fine for browsing and video; noticeable in games and video calls. Typical of satellite, mobile and long-distance links."));
            else if (net.LossPercent < 3) list.Add(new(0, $"Replies from the internet take {net.AverageMs:0} ms" + (net.JitterMs < 10 ? ", steadily" : "")));
            if (net.JitterMs >= 20) list.Add(new(2, $"The delay varies a lot (jitter {net.JitterMs:0} ms)", "An uneven connection: something else is using it heavily, or the Wi-Fi is contended."));
        }

        if (t.DnsMs is double dns)
            list.Add(dns >= 150 ? new(2, $"Looking up a website's name takes {dns:0} ms", "Every new site waits for this first. A faster DNS service (for example 1.1.1.1 or 8.8.8.8, set in the router or in Windows) shortens it.")
                : new(0, $"Looking up a website's name takes {dns:0} ms"));
        else if (t.Internet is { Answered: true })
            list.Add(new(3, "Website names cannot be looked up", "The internet answers but DNS does not: websites will not open. Try another DNS service (1.1.1.1 or 8.8.8.8)."));

        if (t.Wireless && t.SignalPercent is int signal)
            list.Add(signal < 50 ? new(2, $"The Wi-Fi signal is weak ({signal}%)", "A weak signal lowers the speed and makes the connection drop. Move closer to the router or add an access point.")
                : new(0, $"The Wi-Fi signal is {(signal >= 75 ? "strong" : "adequate")} ({signal}%)"));
        if (t.DownMbps is double down && t.LinkBps > 0 && down > t.LinkBps / 1e6 * 0.8)
            list.Add(new(1, $"The download speed is as fast as the {(t.Wireless ? "Wi-Fi link" : "network port")} allows ({t.LinkBps / 1e6:0} Mb/s)",
                "The internet connection may be faster than this PC's link to the router can carry."));
        return list.OrderByDescending(f => f.Weight).ToList();
    }
}

/// <summary>Network Mania: the connection in use, a test of each leg of it, and the history.</summary>
public class NetworkManiaView : ManiaPage
{
    private readonly StackPanel _adapters = new();
    private readonly StackPanel _result = new();
    private readonly TextBlock _status = Ui.Muted("");
    private readonly Button _test, _quick, _stop;
    private readonly DataGrid _history = Ui.Grid(("When", "WhenText", 150), ("Download", "DownText", 110), ("Upload", "UpText", 110), ("Reply time", "PingText", 100), ("Lost", "LossText", 80), ("Through", "ViaText", 0));
    private readonly LineChart _chart;
    private readonly ChartSeries _down = new() { Name = "Download", Color = LineChart.Blue }, _up = new() { Name = "Upload", Color = LineChart.Orange };
    private CancellationTokenSource? _cancel;

    public NetworkManiaView()
    {
        _test = Ui.Button("Test the connection", () => _ = RunAsync(true), primary: true);
        _quick = Ui.Button("Quick check (no speed test)", () => _ = RunAsync(false));
        _stop = Ui.Button("Stop", () => _cancel?.Cancel());
        _stop.IsVisible = false;

        var top = new StackPanel();
        top.Children.Add(Ui.Heading("This PC's connection"));
        top.Children.Add(_adapters);
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(_test);
        buttons.Children.Add(_quick);
        buttons.Children.Add(_stop);
        _status.VerticalAlignment = VerticalAlignment.Center;
        buttons.Children.Add(_status);
        top.Children.Add(buttons);
        var about = Ui.Muted("The test checks each leg in turn: this PC to your router, the router to the internet, and looking up website names; then it measures " +
                             "download and upload speed against Cloudflare's public speed-test service (about 25 seconds, and it uses a few hundred megabytes of data on a fast line).", 12);
        about.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(about);

        _result.Children.Add(Ui.Heading("Result"));
        _result.Children.Add(Ui.Muted("Not tested yet in this session."));

        _chart = Ui.Chart(150, _down, _up);
        _chart.ShowDots = true;
        var past = new StackPanel();
        past.Children.Add(Ui.Heading("Earlier tests (Mb/s)"));
        past.Children.Add(_chart);
        past.Children.Add(Ui.Muted("Blue: download.  Orange: upload.", 12));
        _history.MaxHeight = 220;
        _history.Margin = new Thickness(0, 8, 0, 0);
        _history.SelectionChanged += (_, _) => { if (_history.SelectedItem is NetTest chosen) ShowResult(chosen); };
        past.Children.Add(_history);

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(Ui.Card(top));
        panel.Children.Add(Ui.Card(_result));
        panel.Children.Add(Ui.Card(past));
        Content = Ui.Scroll(panel);
        Ui.OnFirstShow(this, () => { _ = ShowAdaptersAsync(); ShowHistory(); });
    }

    private async Task ShowAdaptersAsync()
    {
        var adapters = await Task.Run(Network.Adapters);
        _adapters.Children.Clear();
        if (adapters.Count == 0) _adapters.Children.Add(Ui.Status(3, "Not connected to any network"));
        foreach (var adapter in adapters)
        {
            var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            var name = Ui.Text((adapter.Wireless ? "Wi-Fi" : "Cable") + (adapter.Network.Length > 0 ? $"  “{adapter.Network}”" : $"  {adapter.Name}"), 15, true);
            name.Margin = new Thickness(0, 0, 24, 0);
            line.Children.Add(name);
            void Fact(string label, string value) { if (value.Length == 0) return; var f = Ui.Fact(label, value); f.Margin = new Thickness(0, 3, 24, 0); line.Children.Add(f); }
            Fact("Link speed", adapter.LinkText);
            if (adapter.SignalPercent is int signal) Fact("Signal", $"{signal}%");
            Fact("Band", string.Join("  ", new[] { adapter.Band, adapter.Radio, adapter.Channel.Length > 0 ? "channel " + adapter.Channel : "" }.Where(s => s.Length > 0)));
            Fact("Address", adapter.Address);
            Fact("Router", adapter.Gateway);
            Fact("DNS", adapter.Dns);
            _adapters.Children.Add(line);
            var device = Ui.Muted(adapter.Device, 12);
            device.Margin = new Thickness(0, -4, 0, 8);
            _adapters.Children.Add(device);
        }
    }

    private void ShowHistory()
    {
        var all = Network.Load();
        _history.ItemsSource = all.AsEnumerable().Reverse().ToList();
        var timed = all.Where(t => t.DownMbps != null).ToList();
        _down.Values.Clear();
        _up.Values.Clear();
        _down.Values.AddRange(timed.Select(t => t.DownMbps!.Value));
        _up.Values.AddRange(timed.Select(t => t.UpMbps ?? 0));
        _chart.XStart = timed.Count > 0 ? timed[0].WhenUtc.ToLocalTime().ToString("d MMM yyyy") : "";
        _chart.XEnd = timed.Count > 0 ? timed[^1].WhenUtc.ToLocalTime().ToString("d MMM yyyy") : "";
        _chart.Refresh();
    }

    private void ShowResult(NetTest test)
    {
        _result.Children.Clear();
        _result.Children.Add(Ui.Heading($"Result  ·  {test.WhenText}  ·  {test.ViaText}"));
        if (test.DownMbps != null || test.UpMbps != null)
        {
            var speeds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            void Big(string label, string value)
            {
                var box = new StackPanel { Margin = new Thickness(0, 0, 40, 0) };
                box.Children.Add(Ui.Muted(label, 12));
                box.Children.Add(Ui.Text(value, 22, true));
                speeds.Children.Add(box);
            }
            Big("Download", test.DownText);
            Big("Upload", test.UpText);
            Big("Reply time", test.PingText);
            _result.Children.Add(speeds);
        }
        foreach (var finding in Network.Diagnose(test)) _result.Children.Add(Ui.Status(finding.Weight, finding.Title, finding.Detail));
    }

    private async Task RunAsync(bool withSpeed)
    {
        _cancel = new CancellationTokenSource();
        _test.IsEnabled = _quick.IsEnabled = false;
        _stop.IsVisible = true;
        var progress = new Progress<string>(text => _status.Text = text);
        try
        {
            var test = await Task.Run(() => Network.Run(withSpeed, text => ((IProgress<string>)progress).Report(text), _cancel.Token));
            _status.Text = _cancel.IsCancellationRequested ? "Stopped." : "";
            ShowResult(test);
            ShowHistory();
            _ = ShowAdaptersAsync();
        }
        catch (Exception ex)
        {
            _status.Text = "The test failed: " + ex.Message;
        }
        finally
        {
            _test.IsEnabled = _quick.IsEnabled = true;
            _stop.IsVisible = false;
        }
    }
}
