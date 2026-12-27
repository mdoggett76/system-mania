using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>
/// Light and dark colour palettes. The app follows the Windows "app mode" setting
/// (Settings › Personalisation › Colours) and switches live when it changes.
/// </summary>
public static class Theme
{
    // key, light, dark
    private static readonly (string Key, string Light, string Dark)[] Palette =
    {
        ("WindowBg",        "#F3F5F9", "#0F1522"),
        ("Surface",         "#FFFFFF", "#182033"),
        ("SurfaceAlt",      "#FAFBFD", "#1C2539"),
        ("Ink",             "#1B2437", "#E6ECF8"),
        ("Muted",           "#667085", "#9AA7C0"),
        ("Line",            "#E3E7EF", "#2A3550"),
        ("ControlBorder",   "#CBD2DF", "#3A4766"),
        ("HoverBg",         "#EEF2F8", "#243049"),
        ("SelectedRow",     "#DCE8FF", "#2A4480"),
        ("Accent",          "#2563EB", "#3B82F6"),
        ("AccentHover",     "#1D4ED8", "#2F6FE0"),
        ("Link",            "#2563EB", "#7FB0FF"),
        ("HeaderBand",      "#172033", "#0A0F1A"),
        ("ListHead",        "#26355A", "#223054"),
        ("ListHeadHover",   "#32457A", "#2D3F6E"),
        ("ListHeadSorted",  "#34508F", "#34508F"),
        ("ListHeadLine",    "#3B4C78", "#33456F"),
        ("Good",            "#15803D", "#4ADE80"),
        ("Warn",            "#B45309", "#FBBF24"),
        ("Track",           "#E3E7EF", "#2A3550"),
        ("ScrollThumb",     "#C2C9D6", "#44527A"),
        ("ScrollThumbHover","#9CA6B8", "#5A6A96"),
    };

    public static bool IsDark { get; private set; }

    /// <summary>Raised (on the UI thread) after the palette has been switched.</summary>
    public static event Action? Changed;

    /// <param name="forced">"dark" or "light" to ignore the Windows setting (the --theme option).</param>
    public static void Initialize(Application app, string? forced = null)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/SystemMania;component/Controls.xaml", UriKind.Relative),
        });

        if (forced != null)
        {
            Apply(app, forced.Equals("dark", StringComparison.OrdinalIgnoreCase));
            return;
        }

        Apply(app, WindowsPrefersDark());
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                bool dark = WindowsPrefersDark();
                if (dark == IsDark) return;
                Apply(app, dark);
                Changed?.Invoke();
            });
        };
    }

    private static bool WindowsPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void Apply(Application app, bool dark)
    {
        IsDark = dark;
        foreach (var (key, light, darkColour) in Palette)
            app.Resources[key] = Brush(dark ? darkColour : light);

        // Standard controls that still use system colours (tooltips, text selection, menus)
        // must not pick up a mismatched Windows palette.
        app.Resources[SystemColors.WindowBrushKey] = Brush(dark ? "#182033" : "#FFFFFF");
        app.Resources[SystemColors.WindowTextBrushKey] = Brush(dark ? "#E6ECF8" : "#1B2437");
        app.Resources[SystemColors.ControlBrushKey] = Brush(dark ? "#0F1522" : "#F3F5F9");
        app.Resources[SystemColors.ControlTextBrushKey] = Brush(dark ? "#E6ECF8" : "#1B2437");
        app.Resources[SystemColors.GrayTextBrushKey] = Brush(dark ? "#6B7896" : "#98A2B3");
        app.Resources[SystemColors.HighlightBrushKey] = Brush(dark ? "#3B82F6" : "#2563EB");
        app.Resources[SystemColors.HighlightTextBrushKey] = Brush("#FFFFFF");
        app.Resources[SystemColors.HotTrackBrushKey] = Brush(dark ? "#7FB0FF" : "#2563EB");
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    // ---------- Title bar ----------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int UseImmersiveDarkMode = 20;

    /// <summary>Makes the window's title bar match the current palette.</summary>
    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }
}
