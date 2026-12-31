using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Mania.Common.Suite;
using Mania.Common.Themes;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>One look the app can wear.</summary>
/// <param name="Id">"windows", "light", "dark", "suite" to follow Theme Mania, or "tm-name" for one of its themes.</param>
public record ThemeChoice(string Id, string Name, string Description, string[] Swatches);

/// <summary>
/// The app's colours. Three standard looks (follow Windows, light, dark) and the themes of Theme Mania,
/// each built from that theme's own palette, read from the catalogue the Mania programs share, so System Mania
/// matches the desktop, Retro Mania and the other programs wearing it. The choice is kept in settings.json.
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

    /// <summary>
    /// Theme Mania 2.1.1 and older looks for these names in SystemMania.dll to tell whether it has a theme.
    /// Newer ones look for the catalogue, so a new theme needs no line here.
    /// </summary>
    private static readonly string[] NamesForOldThemeMania =
        "Aqua Aurora Carnival Eclipse Flight Frontier Glacial Jungle Jurassic Lava Lightning Mountains Nightmare Reactor Shipwrecked".Split(' ');

    private static IReadOnlyList<ManiaTheme> _maniaThemes = ThemeCatalogue.Load();

    /// <summary>Reads Theme Mania's catalogue again, for a theme made while System Mania is open.</summary>
    public static void Reload() => _maniaThemes = ThemeCatalogue.Load();

    /// <summary>Every look on offer, the three standard ones first.</summary>
    public static IReadOnlyList<ThemeChoice> Choices => new[]
        {
            new ThemeChoice("windows", "Follow Windows", "Light or dark, whichever Windows is set to", new[] { "#F3F5F9", "#FFFFFF", "#2563EB", "#0F1522", "#182033" }),
            new ThemeChoice("light", "Light", "System Mania's own light look", new[] { "#F3F5F9", "#FFFFFF", "#E3E7EF", "#2563EB", "#1B2437" }),
            new ThemeChoice("dark", "Dark", "System Mania's own dark look", new[] { "#0F1522", "#182033", "#2A3550", "#3B82F6", "#E6ECF8" }),
            FollowSuite(),
        }
        .Concat(_maniaThemes.Select(m => new ThemeChoice(m.ProgramId, m.Name, m.About, Swatches(m)))).ToList();

    private static string[] Swatches(ManiaTheme m) =>
        new[] { m.Colours.Surface1, m.Colours.Surface2, m.Colours.Surface3, m.Colours.Accent, m.Colours.GradientEnd };

    /// <summary>The theme last applied in Theme Mania to every Mania program; null when there is none.</summary>
    private static ManiaTheme? SuiteTheme()
    {
        var id = new ManiaSuite(SharedFolder.Default).Theme;
        return id == null ? null : _maniaThemes.FirstOrDefault(m => m.Id == id);
    }

    private static ThemeChoice FollowSuite() => SuiteTheme() is { } now
        ? new ThemeChoice(ManiaSuite.FollowId, "Follow Theme Mania", $"The theme last applied there, now {now.Name}", Swatches(now))
        : new ThemeChoice(ManiaSuite.FollowId, "Follow Theme Mania", "The theme last applied there; none yet, so this follows Windows",
            new[] { "#F3F5F9", "#FFFFFF", "#2563EB", "#0F1522", "#182033" });

    public static bool IsDark { get; private set; }

    /// <summary>The id of the look in use ("windows", "light", "dark", "suite" or "tm-…").</summary>
    public static string CurrentId { get; private set; } = "windows";

    /// <summary>True while a Theme Mania theme is worn.</summary>
    public static bool IsMania => _mania != null;

    private static ManiaTheme? _mania;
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
        WatchSuite(app);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                // A suite theme that isn't there leaves System Mania following Windows.
                if (_mania != null || CurrentId is "light" or "dark" || WindowsPrefersDark() == IsDark) return;
                Apply(CurrentId);
                Changed?.Invoke();
            });
        };
    }

    private static DateTime _suiteStamp, _themesStamp;

    private static DateTime Stamp(string file)
    {
        try { return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue; }
        catch (Exception) { return DateTime.MinValue; }
    }

    /// <summary>
    /// Follows Theme Mania while System Mania is open: looks every two seconds at the two files the Mania
    /// programs share, and when one has changed wears the suite theme, or the changed colours of the theme
    /// in use. A look that would come out the same is left alone, so nothing flickers.
    /// </summary>
    private static void WatchSuite(Application app)
    {
        var shared = SharedFolder.Default;
        _suiteStamp = Stamp(shared.SuiteFile);
        _themesStamp = Stamp(shared.ThemesFile);
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, app.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        timer.Tick += (_, _) =>
        {
            DateTime suite = Stamp(shared.SuiteFile), themes = Stamp(shared.ThemesFile);
            if (suite == _suiteStamp && themes == _themesStamp) return;
            bool listChanged = themes != _themesStamp;
            _suiteStamp = suite;
            _themesStamp = themes;
            if (listChanged) Reload();
            bool following = CurrentId == ManiaSuite.FollowId;
            if (!following && !(listChanged && _mania != null)) return;
            var next = following ? SuiteTheme() : _maniaThemes.FirstOrDefault(m => m.ProgramId == CurrentId);
            if (Equals(next?.Id, _mania?.Id) && Equals(next?.Colours, _mania?.Colours)) return;
            // The theme in use was deleted in Theme Mania: follow Windows until another is chosen.
            Apply(following || next != null ? CurrentId : "windows");
            Changed?.Invoke();
            foreach (Window window in app.Windows) ApplyTitleBar(window);
        };
        timer.Start();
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
        if (NamesForOldThemeMania.Contains(wanted, StringComparer.OrdinalIgnoreCase)) wanted = ManiaTheme.Prefix + wanted;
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
        _mania = id == ManiaSuite.FollowId ? SuiteTheme() : _maniaThemes.FirstOrDefault(m => m.ProgramId == id);
        var colours = new Dictionary<string, string>();

        if (_mania?.Colours is { } m)
        {
            IsDark = ManiaColour.Luminance(m.Surface1) < 0.18;
            colours["WindowBg"] = m.Surface1;
            colours["Surface"] = m.Surface2;
            colours["SurfaceAlt"] = Mix(m.Surface2, m.Surface3, 0.4);
            colours["Ink"] = m.Text;
            colours["Muted"] = m.TextSecondary;
            colours["Line"] = Mix(m.Surface2, m.Line, 0.55);
            colours["ControlBorder"] = m.Line;
            colours["HoverBg"] = m.Surface3;
            colours["SelectedRow"] = Mix(m.Surface2, m.Selection, 0.75);
            colours["Accent"] = m.Accent;
            colours["AccentHover"] = m.AccentHigh;
            colours["OnAccent"] = m.OnAccent;
            colours["Link"] = Readable(m.AccentHigh, m.Surface2);
            colours["HeaderBand"] = m.Surface0;
            colours["ListHead"] = m.Surface3;
            colours["ListHeadHover"] = m.Surface4;
            colours["ListHeadSorted"] = Mix(m.Surface3, m.Selection, 0.6);
            colours["ListHeadLine"] = m.Line;
            colours["ListHeadInk"] = m.TextControls;
            colours["SortArrow"] = m.AccentHigh;
            colours["Good"] = "#4ADE80";
            colours["Warn"] = m.Warning;
            colours["Bad"] = m.Bad;
            colours["Track"] = Mix(m.Surface2, m.Line, 0.55);
            colours["ScrollThumb"] = m.ScrollThumb;
            colours["ScrollThumbHover"] = Mix(m.ScrollThumb, m.Text, 0.25);
        }
        else
        {
            IsDark = id == "dark" || (id != "light" && WindowsPrefersDark());
            foreach (var (key, light, dark) in Palette) colours[key] = IsDark ? dark : light;
        }
        foreach (var (key, value) in colours) app.Resources[key] = Brush(value);

        // The logo keeps its own colours in every look, so the plate behind it is always this light one.
        app.Resources["HeaderBg"] = Gradient(new Point(0, 0), new Point(0, 1), "#FFFFFF", "#D5E5FA");
        // Theme Mania's signature: the accent running into the end of the gradient.
        app.Resources["Signature"] = _mania?.Colours is { } s
            ? Gradient(new Point(0, 0), new Point(1, 0), s.AccentHigh, s.Accent, Readable(s.GradientEnd, s.Surface1))
            : Gradient(new Point(0, 0), new Point(1, 0), colours["Accent"], colours["Accent"]);

        // Standard controls that still use system colours (tooltips, text selection, menus)
        // must not pick up a mismatched Windows palette.
        app.Resources[SystemColors.WindowBrushKey] = Brush(colours["Surface"]);
        app.Resources[SystemColors.WindowTextBrushKey] = Brush(colours["Ink"]);
        app.Resources[SystemColors.ControlBrushKey] = Brush(colours["WindowBg"]);
        app.Resources[SystemColors.ControlTextBrushKey] = Brush(colours["Ink"]);
        app.Resources[SystemColors.GrayTextBrushKey] = Brush(Mix(colours["Muted"], colours["Surface"], 0.35));
        app.Resources[SystemColors.HighlightBrushKey] = Brush(_mania?.Colours.Selection ?? colours["Accent"]);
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

    private static string Mix(string a, string b, double t) => ManiaColour.Mix(a, b, t);

    /// <summary>How well one colour reads on another (1 = not at all, 21 = black on white).</summary>
    public static double Contrast(string a, string b) => ManiaColour.Contrast(a, b);

    /// <summary>The colour, lightened only as far as it takes to read against the background.</summary>
    private static string Readable(string colour, string background) => ManiaColour.Readable(colour, background);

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
        int caption = _mania != null ? Ref(_mania.Colours.Surface0) : unchecked((int)0xFFFFFFFF);
        int text = _mania != null ? Ref(_mania.Colours.TextControls) : unchecked((int)0xFFFFFFFF);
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
            Text = "Click a theme to wear it straight away. The Theme Mania themes use the same colours as the desktop " +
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
        Theme.Reload();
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
