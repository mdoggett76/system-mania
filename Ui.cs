using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SystemMania;

/// <summary>Small building blocks shared by the screens that are laid out in code.</summary>
public static class Ui
{
    public static TextBlock Text(string text, double size = 13, bool bold = false, string? colour = null, bool wrap = true)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (bold) block.FontWeight = FontWeights.SemiBold;
        if (colour != null) block.SetResourceReference(TextBlock.ForegroundProperty, colour);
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

    public static Border Card(UIElement child, Thickness? margin = null)
    {
        var card = new Border { Child = child, Margin = margin ?? new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        return card;
    }

    public static Button Button(string text, Action click, bool primary = false, string? tip = null)
    {
        var button = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), ToolTip = tip };
        button.SetResourceReference(FrameworkElement.StyleProperty, primary ? "PrimaryButton" : "FlatButton");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>"Label:  value" on one line, the label muted.</summary>
    public static TextBlock Fact(string label, string value, string? valueColour = null)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
        var name = new Run(label + ":  ");
        name.SetResourceReference(TextElement.ForegroundProperty, "Muted");
        block.Inlines.Add(name);
        var shown = new Run(value) { FontWeight = FontWeights.SemiBold };
        if (valueColour != null) shown.SetResourceReference(TextElement.ForegroundProperty, valueColour);
        block.Inlines.Add(shown);
        return block;
    }

    /// <summary>A tick, warning or cross followed by a line of text. Level: 0 good, 1 note, 2 warning, 3 bad.</summary>
    public static TextBlock Status(int level, string title, string detail = "")
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) };
        var mark = new Run(level switch { 0 => "✓  ", 1 => "•  ", 2 => "▲  ", _ => "✕  " }) { FontWeight = FontWeights.SemiBold };
        mark.SetResourceReference(TextElement.ForegroundProperty, level switch { 0 => "Good", 1 => "Muted", 2 => "Warn", _ => "Bad" });
        block.Inlines.Add(mark);
        block.Inlines.Add(new Run(title) { FontWeight = FontWeights.SemiBold });
        if (detail.Length > 0)
        {
            var more = new Run("\n" + detail);
            more.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            block.Inlines.Add(more);
        }
        return block;
    }

    /// <summary>A horizontal bar filled to a fraction.</summary>
    public static Grid Bar(double fraction, string colour = "Accent", double width = 220, double height = 10)
    {
        var grid = new Grid { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Rectangle { RadiusX = 3, RadiusY = 3 };
        track.SetResourceReference(Shape.FillProperty, "Track");
        var fill = new Rectangle { RadiusX = 3, RadiusY = 3, HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Clamp(fraction, 0, 1) * width };
        fill.SetResourceReference(Shape.FillProperty, colour);
        grid.Children.Add(track);
        grid.Children.Add(fill);
        return grid;
    }

    public static ScrollViewer Scroll(UIElement child) =>
        new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = child };

    /// <summary>A row of inner tabs with the app's usual look.</summary>
    public static TabControl Tabs(params TabItem[] tabs)
    {
        var control = new TabControl { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 10, 0, 0) };
        foreach (var tab in tabs) control.Items.Add(tab);
        return control;
    }

    public static TabItem Tab(string header, UIElement content)
    {
        var tab = new TabItem { Header = header, Padding = new Thickness(16, 7, 16, 7), Content = content };
        System.Windows.Automation.AutomationProperties.SetName(tab, header);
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

    /// <summary>A tick-box column bound to a bool property.</summary>
    public static DataGridCheckBoxColumn TickColumn(string path) => new()
    {
        Header = "", Width = 38, IsReadOnly = false,
        Binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
    };

    /// <summary>Runs the action the first time the element is shown on screen.</summary>
    public static void OnFirstShow(FrameworkElement element, Action action)
    {
        bool done = false;
        element.IsVisibleChanged += (_, _) =>
        {
            if (done || !element.IsVisible) return;
            done = true;
            element.Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);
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

/// <summary>A screen laid out in code. Its text takes the theme's ink, not the colour of the tab it sits in.</summary>
public class ManiaPage : System.Windows.Controls.UserControl
{
    public ManiaPage() => SetResourceReference(ForegroundProperty, "Ink");
}
