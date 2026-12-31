using Avalonia.Controls;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>
/// Start-up screen: icon, logo and loading status on a semi-transparent box, over a black
/// terminal where commands appear to be typed in blue.
/// </summary>
public partial class SplashWindow : Window
{
    /// <summary>
    /// What scrolls past in the background. Purely decorative: nothing here is run, and the
    /// devices, versions and identifiers are invented, not read from the PC. Lines that
    /// start with a prompt are "typed" a few characters at a time; the rest appear at once, like output.
    /// </summary>
    private static readonly string[] Script =
    {
        @"C:\> sysmania --init",
        "loading device tree ............................................ ok",
        @"C:\> pnputil /enum-devices /connected",
        @"  PCI\VEN_8086&DEV_7A84   System device             started",
        @"  PCI\VEN_10DE&DEV_1F82   Display adapter           started",
        @"  USB\VID_046D&PID_C52B   Human interface device    started",
        @"  ACPI\PNP0C0A            Battery                   started",
        @"C:\> pnputil /enum-drivers",
        "  oem12.inf    netadapter.inf  12.19.2.45      Network vendor",
        "  oem27.inf    chipset.inf     10.1.19.6       Chipset vendor",
        "  oem31.inf    audio.inf       6.0.9549.1      Audio vendor",
        "  oem44.inf    display.inf     31.0.15.3623    Graphics vendor",
        @"C:\> query firmware --uefi --esrt",
        "  {3f1a9c20-7b4e-4d18-a6c5-90e2d1f4b8a7}   system firmware   rev 0x204",
        "  {b82d06e1-55c9-4f3a-8e71-2ac4d9076f13}   device firmware   rev 0x1A30",
        @"C:\> query storage --firmware-revision",
        "  nvme0   4B2QGXA7      nvme1   SN09812       nvme2   731100WD",
        @"C:\> wuauclt /detectnow --category drivers",
        "contacting update service ...................................... ok",
        "comparing installed components against catalogue ........... done",
        @"C:\> fwupd --refresh lvfs",
        "fetching firmware.xml.xz ........ verifying signature ........... ok",
        @"C:\> sysmania --history --since boot",
        "  netadapter.inf   12.18.9.23 -> 12.19.2.45",
        "  display.inf      31.0.15.3598 -> 31.0.15.3623",
        @"C:\> sysmania --ready",
        "all subsystems nominal ......................................... ok",
    };

    private const int VisibleLines = 23;
    private const int CharsPerTick = 3;

    private readonly List<string> _lines = new();
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(28) };
    private int _scriptLine;
    private int _typed;
    private int _pause;
    private int _tick;

    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = "Version " + AppUpdater.VersionLabel.TrimStart('V');

        // Start with part of the screen already filled, as if the session were under way.
        for (int i = 0; i < 16; i++) _lines.Add(Script[_scriptLine++ % Script.Length]);
        _lines.Add("");
        RenderTerminal();

        _typing.Tick += (_, _) => Type();
        _typing.Start();
        Closed += (_, _) => _typing.Stop();
    }

    private void Type()
    {
        _tick++;
        if (_pause > 0)
        {
            _pause--;
            if (_tick % 9 == 0) RenderTerminal(); // keep the cursor blinking while "thinking"
            return;
        }

        var full = Script[_scriptLine % Script.Length];
        bool isCommand = full.StartsWith(@"C:\>");

        if (isCommand && _typed < full.Length)
        {
            // The prompt is already there; the command after it is typed.
            _typed = Math.Max(_typed, 5);
            _typed = Math.Min(full.Length, _typed + CharsPerTick);
            _lines[^1] = full[.._typed];
        }
        else
        {
            _lines[^1] = full;
            _lines.Add("");
            if (_lines.Count > VisibleLines) _lines.RemoveRange(0, _lines.Count - VisibleLines);
            _scriptLine++;
            _typed = 0;
            // A beat after a command is entered; output lines follow each other quickly.
            _pause = isCommand ? 7 : 2;
        }
        RenderTerminal();
    }

    private void RenderTerminal()
    {
        bool cursorOn = (_tick / 9) % 2 == 0;
        Terminal.Text = string.Join("\n", _lines) + (cursorOn ? "█" : " ");
    }

    /// <summary>Safe to call from any thread.</summary>
    public void SetStatus(string text) => Dispatcher.UIThread.Invoke(() => StatusText.Text = text);

    /// <summary>A percentage, or null for "busy, amount unknown". Safe to call from any thread.</summary>
    public void SetProgress(int? percent) => Dispatcher.UIThread.Invoke(() =>
    {
        Progress.IsIndeterminate = percent == null;
        if (percent is int value) Progress.Value = value;
    });
}
