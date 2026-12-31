using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>One look the app can wear.</summary>
/// <param name="Id">"windows", "light", "dark" or "tm-name" for a Theme Mania theme.</param>
public record ThemeChoice(string Id, string Name, string Description, string[] Swatches);

/// <summary>
/// The app's colours. Three standard looks (follow Windows, light, dark) and the fifteen themes of
/// Theme Mania, each built from that theme's own palette so System Mania matches the desktop,
/// Retro Mania and the other programs wearing it. The choice is kept in settings.json.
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
        ("OnAccent",        "#FFFFFF", "#FFFFFF"),
        ("Link",            "#2563EB", "#7FB0FF"),
        ("HeaderBand",      "#172033", "#0A0F1A"),
        ("ListHead",        "#26355A", "#223054"),
        ("ListHeadHover",   "#32457A", "#2D3F6E"),
        ("ListHeadSorted",  "#34508F", "#34508F"),
        ("ListHeadLine",    "#3B4C78", "#33456F"),
        ("ListHeadInk",     "#FFFFFF", "#FFFFFF"),
        ("SortArrow",       "#8DB8FF", "#8DB8FF"),
        ("Good",            "#15803D", "#4ADE80"),
        ("Warn",            "#B45309", "#FBBF24"),
        ("Bad",             "#C0261C", "#F87171"),
        ("Track",           "#E3E7EF", "#2A3550"),
        ("ScrollThumb",     "#C2C9D6", "#44527A"),
        ("ScrollThumbHover","#9CA6B8", "#5A6A96"),
        // The header is a light band in both standard looks: the wordmark runs from light blue
        // to navy, and its navy half would disappear on a dark background.
        ("HeaderLine",      "#9DB6DC", "#9DB6DC"),
        ("HeaderVersion",   "#1D4FC4", "#1D4FC4"),
        ("HeaderInk",       "#3A4A68", "#3A4A68"),
    };

    /// <summary>A Theme Mania palette, under that theme's own names (see its theme.py).</summary>
    private record Mania(string Name, string About, string Bg0, string Bg1, string Bg2, string Bg3, string Bg4, string Line,
        string Accent, string AccentHi, string GradEnd, string Alert, string Text, string Text2, string UiText,
        string OnAccent, string Selection, string Warn, string Thumb);

    private static readonly Mania[] ManiaThemes =
    {
        new("Aqua", "Turquoise to deep ocean blue", "#040D16", "#081522", "#0C1D2E", "#13293E", "#1B3650", "#284A68", "#00CEE6", "#66F0FF", "#2260E6", "#FF7060", "#EEF6FA", "#A0B8C8", "#C8F2FF", "#02161E", "#00608C", "#FFC440", "#4A6882"),
        new("Aurora", "Northern-lights green to deep teal", "#050B0C", "#091214", "#0E1A1D", "#16282C", "#20373C", "#34565A", "#40F0A4", "#96FFCE", "#0A8074", "#C496FF", "#F0FCF6", "#A0BEB4", "#DCFAEC", "#021C12", "#0A6E56", "#FFC846", "#3E6460"),
        new("Carnival", "Big-top yellow to red on dusk maroon", "#100706", "#1A0C0A", "#24110E", "#381B15", "#4C261D", "#7C422C", "#FFCC14", "#FFE177", "#E22424", "#F37869", "#FFF8EE", "#B3A49C", "#FAE8D2", "#1F1802", "#962818", "#FFBA3C", "#86513D"),
        new("Eclipse", "Corona gold to deep orange on warm black", "#080706", "#0E0C0A", "#15120F", "#221D17", "#302920", "#5E4E36", "#FFDE78", "#FFECB1", "#F07014", "#FF926B", "#FFFAF0", "#AEAAA2", "#F6EAD4", "#1F1B0E", "#8C460C", "#FFBA3C", "#6B5C46"),
        new("Flight", "Sky blue to cloud white on storm grey", "#0C1118", "#131A24", "#1B2431", "#283445", "#37465C", "#546680", "#74C0FF", "#AADAFF", "#E8F0FA", "#FF6068", "#F2F8FF", "#ACB8C8", "#E4EEFA", "#061628", "#2864AA", "#FFBE3C", "#4E6480"),
        new("Frontier", "Hull white to signal red on gunmetal", "#0A0B0D", "#141619", "#1C1F23", "#2A2E34", "#383D44", "#4E545C", "#E2E6EC", "#FFFFFF", "#D62626", "#FF544E", "#F4F6F8", "#AAB0B8", "#E2E8EE", "#0E1014", "#96181C", "#FFAA28", "#5C626C"),
        new("Glacial", "Glacier blue to polar navy", "#070B11", "#0C131D", "#121C29", "#1D2B3D", "#293B52", "#405874", "#56CEF6", "#A0E8FF", "#1C4CC4", "#FF7A7A", "#F2F8FF", "#A6B6C8", "#D6ECFA", "#041622", "#14468C", "#FFBA3C", "#4E6480"),
        new("Jungle", "Sunlit leaf to deep emerald", "#070E09", "#0B150E", "#101E14", "#192C1D", "#233B27", "#345236", "#8ACE3A", "#BEF070", "#147E52", "#F660C4", "#F0F6EA", "#A8BA9E", "#DCF4C8", "#0A1806", "#28681E", "#FFC438", "#4E6C48"),
        new("Jurassic", "Fern green to amber on dark olive", "#090D07", "#0F150B", "#161E10", "#222E19", "#2F3F23", "#4E6838", "#9CE66E", "#C6F0AB", "#F0C42C", "#F2796E", "#F6FCF0", "#A5AE9E", "#E2F0D6", "#131C0D", "#306828", "#FFBA3C", "#5C7448"),
        new("Lava", "Molten orange to magma red on basalt", "#0C0908", "#150F0D", "#1E1613", "#2D211C", "#3D2D26", "#583E32", "#FF7018", "#FFA854", "#AA160E", "#FF4C60", "#FAF2EC", "#BAA89E", "#FFE4D2", "#1C0A02", "#963008", "#FFD640", "#685044"),
        new("Lightning", "Lightning yellow to storm violet", "#070814", "#0C0E20", "#12152E", "#1D2144", "#2A2F5C", "#4A4E8C", "#FFE230", "#FFEE87", "#7046E8", "#FF8A9A", "#F4F4FF", "#A9ABBE", "#E0E0FA", "#1F1B06", "#3A2C96", "#FFBA3C", "#585C95"),
        new("Mountains", "Snow white to alpine blue on slate", "#090C14", "#0F1420", "#161D2E", "#222D46", "#2F3E5E", "#4C6088", "#ECF3FC", "#F4F8FD", "#2C60D6", "#FF7A7A", "#F4F8FF", "#AEB4C1", "#DCE8F8", "#1C1D1E", "#1E46A0", "#FFBA3C", "#5A6D92"),
        new("Nightmare", "Spectral purple to midnight blue", "#080710", "#0E0C1A", "#151226", "#211C38", "#2E274C", "#483C70", "#AA6EFF", "#CEA6FF", "#2838B0", "#FF5474", "#F0ECFF", "#AAA2C8", "#E6E0FF", "#0E061E", "#4C2896", "#FF9628", "#544880"),
        new("Reactor", "Green to red on near-black", "#0B0D10", "#12151A", "#181C22", "#22272F", "#2C323C", "#3A414C", "#00E676", "#40FFA0", "#DA1636", "#FF4560", "#F2F5F7", "#A9B1BC", "#C4FFDE", "#06140C", "#00703C", "#FFB800", "#5C6470"),
        new("Shipwrecked", "Lagoon turquoise to sand gold on navy", "#060D15", "#0A1521", "#0F1E2E", "#182D43", "#223D59", "#3A5A7A", "#28CCDE", "#7CEAF6", "#E8AC28", "#FF8A76", "#F6F8F6", "#ACBAC4", "#E8F6FA", "#021A20", "#0E6482", "#FF8C3C", "#4E6480"),
    };

    /// <summary>Every look on offer, the three standard ones first.</summary>
    public static IReadOnlyList<ThemeChoice> Choices { get; } = new[]
        {
            new ThemeChoice("windows", "Follow Windows", "Light or dark, whichever Windows is set to", new[] { "#F3F5F9", "#FFFFFF", "#2563EB", "#0F1522", "#182033" }),
            new ThemeChoice("light", "Light", "System Mania's own light look", new[] { "#F3F5F9", "#FFFFFF", "#E3E7EF", "#2563EB", "#1B2437" }),
            new ThemeChoice("dark", "Dark", "System Mania's own dark look", new[] { "#0F1522", "#182033", "#2A3550", "#3B82F6", "#E6ECF8" }),
        }
        .Concat(ManiaThemes.Select(m => new ThemeChoice("tm-" + m.Name.ToLowerInvariant(), m.Name, m.About,
            new[] { m.Bg1, m.Bg2, m.Bg3, m.Accent, m.GradEnd }))).ToList();

    public static bool IsDark { get; private set; }

    /// <summary>The id of the look in use ("windows", "light", "dark" or "tm-…").</summary>
    public static string CurrentId { get; private set; } = "windows";

    /// <summary>True while a Theme Mania theme is worn.</summary>
    public static bool IsMania => _mania != null;

    private static Mania? _mania;
    private static Application? _app;

    /// <summary>Raised (on the UI thread) after the palette has been switched.</summary>
    public static event Action? Changed;

    /// <param name="forced">"dark", "light" or a theme's name to ignore the saved choice (the --theme option).</param>
    public static void Initialize(Application app, string? forced = null)
    {
        _app = app;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/SystemMania;component/Controls.xaml", UriKind.Relative),
        });

        Apply(Resolve(forced) ?? Resolve(AppSettings.Current.Theme) ?? "windows");
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                if (CurrentId != "windows" || WindowsPrefersDark() == IsDark) return;
                Apply("windows");
                Changed?.Invoke();
            });
        };
    }

    /// <summary>Wears a look now, in every open window, and remembers it for next time.</summary>
    public static void Set(string id)
    {
        id = Resolve(id) ?? "windows";
        if (_app == null) return;
        Apply(id);
        AppSettings.Current.Theme = id;
        AppSettings.Save();
        Changed?.Invoke();
        foreach (Window window in _app.Windows) ApplyTitleBar(window);
    }

    private static string? Resolve(string? wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted)) return null;
        return Choices.FirstOrDefault(c => c.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                           || c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))?.Id;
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

    private static void Apply(string id)
    {
        var app = _app!;
        CurrentId = id;
        _mania = id.StartsWith("tm-") ? ManiaThemes.First(m => "tm-" + m.Name.ToLowerInvariant() == id) : null;
        var colours = new Dictionary<string, string>();

        if (_mania is { } m)
        {
            IsDark = true;
            colours["WindowBg"] = m.Bg1;
            colours["Surface"] = m.Bg2;
            colours["SurfaceAlt"] = Mix(m.Bg2, m.Bg3, 0.4);
            colours["Ink"] = m.Text;
            colours["Muted"] = m.Text2;
            colours["Line"] = Mix(m.Bg2, m.Line, 0.55);
            colours["ControlBorder"] = m.Line;
            colours["HoverBg"] = m.Bg3;
            colours["SelectedRow"] = Mix(m.Bg2, m.Selection, 0.75);
            colours["Accent"] = m.Accent;
            colours["AccentHover"] = m.AccentHi;
            colours["OnAccent"] = m.OnAccent;
            colours["Link"] = Readable(m.AccentHi, m.Bg2);
            colours["HeaderBand"] = m.Bg0;
            colours["ListHead"] = m.Bg3;
            colours["ListHeadHover"] = m.Bg4;
            colours["ListHeadSorted"] = Mix(m.Bg3, m.Selection, 0.6);
            colours["ListHeadLine"] = m.Line;
            colours["ListHeadInk"] = m.UiText;
            colours["SortArrow"] = m.AccentHi;
            colours["Good"] = "#4ADE80";
            colours["Warn"] = m.Warn;
            colours["Bad"] = m.Alert;
            colours["Track"] = Mix(m.Bg2, m.Line, 0.55);
            colours["ScrollThumb"] = m.Thumb;
            colours["ScrollThumbHover"] = Mix(m.Thumb, m.Text, 0.25);
        }
        else
        {
            IsDark = id == "dark" || (id == "windows" && WindowsPrefersDark());
            foreach (var (key, light, dark) in Palette) colours[key] = IsDark ? dark : light;
        }
        foreach (var (key, value) in colours) app.Resources[key] = Brush(value);

        // The logo keeps its own colours in every look, so the plate behind it is always this light one.
        app.Resources["HeaderBg"] = Gradient(new Point(0, 0), new Point(0, 1), "#FFFFFF", "#D5E5FA");
        // Theme Mania's signature: the accent running into the end of the gradient.
        app.Resources["Signature"] = _mania is { } s
            ? Gradient(new Point(0, 0), new Point(1, 0), s.AccentHi, s.Accent, Readable(s.GradEnd, s.Bg1))
            : Gradient(new Point(0, 0), new Point(1, 0), colours["Accent"], colours["Accent"]);

        // Standard controls that still use system colours (tooltips, text selection, menus)
        // must not pick up a mismatched Windows palette.
        app.Resources[SystemColors.WindowBrushKey] = Brush(colours["Surface"]);
        app.Resources[SystemColors.WindowTextBrushKey] = Brush(colours["Ink"]);
        app.Resources[SystemColors.ControlBrushKey] = Brush(colours["WindowBg"]);
        app.Resources[SystemColors.ControlTextBrushKey] = Brush(colours["Ink"]);
        app.Resources[SystemColors.GrayTextBrushKey] = Brush(Mix(colours["Muted"], colours["Surface"], 0.35));
        app.Resources[SystemColors.HighlightBrushKey] = Brush(_mania?.Selection ?? colours["Accent"]);
        app.Resources[SystemColors.HighlightTextBrushKey] = Brush("#FFFFFF");
        app.Resources[SystemColors.HotTrackBrushKey] = Brush(colours["Link"]);
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Gradient(Point from, Point to, params string[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = from, EndPoint = to };
        for (int i = 0; i < stops.Length; i++)
            brush.GradientStops.Add(new GradientStop(Parse(stops[i]), stops.Length == 1 ? 0 : (double)i / (stops.Length - 1)));
        brush.Freeze();
        return brush;
    }

    private static string Mix(string a, string b, double t)
    {
        Color x = Parse(a), y = Parse(b);
        byte Blend(byte p, byte q) => (byte)Math.Round(p + (q - p) * t);
        return $"#{Blend(x.R, y.R):X2}{Blend(x.G, y.G):X2}{Blend(x.B, y.B):X2}";
    }

    private static double Luminance(string hex)
    {
        Color c = Parse(hex);
        static double Channel(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    /// <summary>How well one colour reads on another (1 = not at all, 21 = black on white).</summary>
    public static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>The colour, lightened only as far as it takes to read against the background.</summary>
    private static string Readable(string colour, string background)
    {
        for (double lift = 0; lift <= 1; lift += 0.05)
        {
            string lifted = Mix(colour, "#FFFFFF", lift);
            if (Contrast(lifted, background) >= 4.5) return lifted;
        }
        return "#FFFFFF";
    }

    /// <summary>Every colour pair that carries words, with its contrast, for the look in use (for checking).</summary>
    public static IEnumerable<(string Pair, double Contrast)> ContrastReport()
    {
        string Hex(string key) { var c = ((SolidColorBrush)_app!.Resources[key]).Color; return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
        foreach (var (ink, ground) in new[]
                 {
                     ("Ink", "WindowBg"), ("Ink", "Surface"), ("Muted", "Surface"), ("Muted", "WindowBg"), ("OnAccent", "Accent"),
                     ("Link", "Surface"), ("ListHeadInk", "ListHead"), ("Good", "Surface"), ("Warn", "Surface"), ("Bad", "Surface"),
                     ("Ink", "SelectedRow"), ("Ink", "HoverBg"),
                 })
            yield return ($"{ink} on {ground}", Contrast(Hex(ink), Hex(ground)));
    }

    // ---------- Title bar ----------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int UseImmersiveDarkMode = 20, CaptionColour = 35, TextColour = 36;

    /// <summary>Makes the window's title bar match the current palette.</summary>
    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
        // Windows 11 can colour the bar itself; 0xFFFFFFFF hands it back to Windows.
        int Ref(string hex) { Color c = Parse(hex); return c.R | c.G << 8 | c.B << 16; }
        int caption = _mania != null ? Ref(_mania.Bg0) : unchecked((int)0xFFFFFFFF);
        int text = _mania != null ? Ref(_mania.UiText) : unchecked((int)0xFFFFFFFF);
        DwmSetWindowAttribute(handle, CaptionColour, ref caption, sizeof(int));
        DwmSetWindowAttribute(handle, TextColour, ref text, sizeof(int));
    }
}

/// <summary>The theme chooser: a card for each look, worn as soon as it is clicked.</summary>
public class ThemeWindow : Window
{
    private readonly WrapPanel _cards = new();

    public ThemeWindow(Window? owner)
    {
        Title = "Theme";
        Width = 800;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Owner = owner;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBg");
        SetResourceReference(ForegroundProperty, "Ink");
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = "Choose a theme", FontSize = 17, FontWeight = FontWeights.SemiBold });
        var about = new TextBlock
        {
            Text = "Click a theme to wear it straight away. The fifteen Theme Mania themes use the same colours as the desktop " +
                   "themes of that name, so System Mania matches Windows and Retro Mania when they wear one.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14),
        };
        about.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(about);
        panel.Children.Add(Heading("STANDARD"));
        var standard = new WrapPanel();
        panel.Children.Add(standard);
        panel.Children.Add(Heading("THEME MANIA"));
        panel.Children.Add(_cards);
        foreach (var choice in Theme.Choices) (choice.Id.StartsWith("tm-") ? _cards : standard).Children.Add(Card(choice));
        var close = new Button
        {
            Content = "Close", Style = (Style)FindResource("FlatButton"), IsCancel = true, IsDefault = true, MinWidth = 90,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0),
        };
        panel.Children.Add(close);
        Content = panel;

        Action mark = MarkCurrent;
        Theme.Changed += mark;
        Closed += (_, _) => Theme.Changed -= mark;
        MarkCurrent();
    }

    private static TextBlock Heading(string text)
    {
        var heading = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 6) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return heading;
    }

    private Button Card(ThemeChoice choice)
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
        foreach (string colour in choice.Swatches)
        {
            var chip = new Rectangle
            {
                Width = 25, Height = 25, RadiusX = 5, RadiusY = 5, Margin = new Thickness(0, 0, 4, 0), StrokeThickness = 1,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)),
            };
            chip.SetResourceReference(Shape.StrokeProperty, "ControlBorder");
            swatches.Children.Add(chip);
        }
        var name = new TextBlock { Text = choice.Name, FontWeight = FontWeights.SemiBold };
        var about = new TextBlock { Text = choice.Description, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var body = new StackPanel { Width = 150 };
        body.Children.Add(swatches);
        body.Children.Add(name);
        body.Children.Add(about);
        var border = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Padding = new Thickness(10), Child = body };
        border.SetResourceReference(Border.BackgroundProperty, "Surface");
        var card = new Button
        {
            Content = border, Tag = choice.Id, Margin = new Thickness(0, 0, 8, 8), Cursor = System.Windows.Input.Cursors.Hand,
            Template = PlainTemplate(), Focusable = true, MinHeight = 96, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        System.Windows.Automation.AutomationProperties.SetName(card, choice.Name);
        card.Click += (_, _) => Theme.Set(choice.Id);
        return card;
    }

    private static ControlTemplate PlainTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        template.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
        return template;
    }

    private void MarkCurrent()
    {
        foreach (var card in ((StackPanel)Content).Children.OfType<WrapPanel>().SelectMany(w => w.Children.OfType<Button>()))
            ((Border)card.Content).SetResourceReference(Border.BorderBrushProperty, (string)card.Tag == Theme.CurrentId ? "Accent" : "Line");
    }
}
