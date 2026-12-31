using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Controls.Templates;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>Colours that follow the theme.</summary>
public static class ThemedExtensions
{
    /// <summary>Ties a property to one of the theme's colours, so it changes with the theme.</summary>
    public static void UseResource(this StyledElement element, AvaloniaProperty property, string key) =>
        element[!property] = new DynamicResourceExtension(key);
}

/// <summary>Small building blocks shared by the screens that are laid out in code.</summary>
public static class Ui
{
    public static TextBlock Text(string text, double size = 13, bool bold = false, string? colour = null, bool wrap = true)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (bold) block.FontWeight = FontWeight.SemiBold;
        if (colour != null) block.UseResource(TextBlock.ForegroundProperty, colour);
        return block;
    }

    public static TextBlock Muted(string text, double size = 13) => Text(text, size, false, "Muted");

    /// <summary>The small capital heading used at the top of a card.</summary>
    public static TextBlock Heading(string text)
    {
        var block = Text(text.ToUpperInvariant(), 11.5, true, "Muted");
        block.Margin = new Thickness(0, 0, 0, 8);
        return block;
    }

    public static Border Card(Control child, Thickness? margin = null)
    {
        var card = new Border { Child = child, Margin = margin ?? new Thickness(0, 0, 0, 10) };
        card.Classes.Add("card");
        return card;
    }

    public static Button Button(string text, Action click, bool primary = false, string? tip = null)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), [ToolTip.TipProperty] = tip };
        button.Classes.Add(primary ? "primary" : "flat");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>"Label:  value" on one line, the label muted.</summary>
    public static TextBlock Fact(string label, string value, string? valueColour = null)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
        var name = new Run(label + ":  ");
        name.UseResource(TextElement.ForegroundProperty, "Muted");
        block.Inlines!.Add(name);
        var shown = new Run(value) { FontWeight = FontWeight.SemiBold };
        if (valueColour != null) shown.UseResource(TextElement.ForegroundProperty, valueColour);
        block.Inlines!.Add(shown);
        return block;
    }

    /// <summary>A tick, warning or cross followed by a line of text. Level: 0 good, 1 note, 2 warning, 3 bad.</summary>
    public static TextBlock Status(int level, string title, string detail = "")
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) };
        var mark = new Run(level switch { 0 => "✓  ", 1 => "•  ", 2 => "▲  ", _ => "✕  " }) { FontWeight = FontWeight.SemiBold };
        mark.UseResource(TextElement.ForegroundProperty, level switch { 0 => "Good", 1 => "Muted", 2 => "Warn", _ => "Bad" });
        block.Inlines!.Add(mark);
        block.Inlines!.Add(new Run(title) { FontWeight = FontWeight.SemiBold });
        if (detail.Length > 0)
        {
            var more = new Run("\n" + detail);
            more.UseResource(TextElement.ForegroundProperty, "Muted");
            block.Inlines!.Add(more);
        }
        return block;
    }

    /// <summary>A horizontal bar filled to a fraction.</summary>
    public static Grid Bar(double fraction, string colour = "Accent", double width = 220, double height = 10)
    {
        var grid = new Grid { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Rectangle { RadiusX = 3, RadiusY = 3 };
        track.UseResource(Shape.FillProperty, "Track");
        var fill = new Rectangle { RadiusX = 3, RadiusY = 3, HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Clamp(fraction, 0, 1) * width };
        fill.UseResource(Shape.FillProperty, colour);
        grid.Children.Add(track);
        grid.Children.Add(fill);
        return grid;
    }

    public static ScrollViewer Scroll(Control child) =>
        new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = child };

    /// <summary>A row of inner tabs with the app's usual look.</summary>
    public static TabControl Tabs(params TabItem[] tabs)
    {
        var control = new TabControl { Padding = new Thickness(0, 10, 0, 0) };
        foreach (var tab in tabs) control.Items.Add(tab);
        return control;
    }

    public static TabItem Tab(string header, Control content)
    {
        var tab = new TabItem { Header = header, Padding = new Thickness(16, 7, 16, 7), Content = content };
        Avalonia.Automation.AutomationProperties.SetName(tab, header);
        return tab;
    }

    /// <summary>A read-only list with the app's usual look. Columns: heading, property, width (0 = the rest).</summary>
    public static DataGrid Grid(params (string Header, string Path, double Width)[] columns)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single };
        foreach (var (header, path, width) in columns)
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = header, Binding = new Binding(path),
                Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star),
            });
        return grid;
    }

    /// <summary>A column of tick boxes, each ticked with one click, bound to a bool property.</summary>
    public static DataGridTemplateColumn TickColumn(string path) => new()
    {
        Header = "", Width = new DataGridLength(40), CanUserResize = false,
        CellTemplate = new FuncDataTemplate<object>((_, _) => new CheckBox
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            [!ToggleButton.IsCheckedProperty] = new Binding(path) { Mode = BindingMode.TwoWay },
        }),
    };

    /// <summary>The window a control is in, to put a dialog over.</summary>
    public static Window? WindowOf(Control control) => TopLevel.GetTopLevel(control) as Window;

    /// <summary>Runs the action the first time the element is shown on screen.</summary>
    public static void OnFirstShow(ManiaPage element, Action action)
    {
        bool done = false;
        element.ShowingChanged += showing =>
        {
            if (done || !showing) return;
            done = true;
            Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
        };
    }

    public static LineChart Chart(double height, params ChartSeries[] series)
    {
        var chart = new LineChart { Height = height };
        foreach (var one in series) chart.Series.Add(one);
        return chart;
    }

    /// <summary>Opens a Windows Settings page, a folder, a file or a web address.</summary>
    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception) { }
    }

    public static void ShowInExplorer(string path)
    {
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception) { }
    }

    public static string Ago(DateTime when)
    {
        var gap = DateTime.Now - when;
        return gap.TotalMinutes < 2 ? "just now" : gap.TotalHours < 1 ? $"{gap.TotalMinutes:0} minutes ago"
            : gap.TotalHours < 36 ? $"{gap.TotalHours:0} hours ago" : gap.TotalDays < 60 ? $"{gap.TotalDays:0} days ago"
            : $"{gap.TotalDays / 30.4:0} months ago";
    }
}

/// <summary>Runs a command-line tool quietly and hands back what it printed.</summary>
public static class Shell
{
    public static (int Code, string Output) Run(string exe, int timeoutMs, params string[] args)
    {
        try
        {
            string path = exe.Contains('\\') ? exe : System.IO.Path.Combine(Environment.SystemDirectory, exe);
            if (!File.Exists(path)) path = exe;
            var start = new ProcessStartInfo(path)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(true); } catch (Exception) { }
                return (-1, "Timed out.");
            }
            return (process.ExitCode, output.Result + error.Result);
        }
        catch (Exception ex)
        {
            return (-2, ex.Message);
        }
    }
}

/// <summary>
/// One of the app's screens. Its text takes the theme's ink, not the colour of the tab it sits in, and it knows when
/// it is on show: a tab that is not chosen takes its screen out of the window.
/// </summary>
public class ManiaPage : UserControl
{
    private bool _told;

    public ManiaPage() => this.UseResource(ForegroundProperty, "Ink");

    protected override Type StyleKeyOverride => typeof(UserControl);

    public bool IsShowing { get; private set; }

    /// <summary>Raised with true when the screen comes into view and false when it goes, once the window has settled.</summary>
    public event Action<bool>? ShowingChanged;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        IsShowing = true;
        Dispatcher.UIThread.Post(Tell);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        IsShowing = false;
        Dispatcher.UIThread.Post(Tell);
    }

    private void Tell()
    {
        if (_told == IsShowing) return;
        _told = IsShowing;
        ShowingChanged?.Invoke(IsShowing);
    }
}

/// <summary>A window whose title bar follows the theme.</summary>
public class ManiaWindow : Window
{
    public ManiaWindow()
    {
        Opened += (_, _) => SystemMania.Theme.ApplyTitleBar(this);
        this.UseResource(BackgroundProperty, "WindowBg");
        this.UseResource(ForegroundProperty, "Ink");
    }

    protected override Type StyleKeyOverride => typeof(Window);

    /// <summary>Shows the window as a dialog over another, or by itself without one, and waits until it is closed.</summary>
    public async Task<bool> ShowOver(Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            return await ShowDialog<bool?>(owner) == true;
        }
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var closed = new TaskCompletionSource();
        Closed += (_, _) => closed.TrySetResult();
        Show();
        await closed.Task;
        return false;
    }
}
