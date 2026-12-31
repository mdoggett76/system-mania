using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>
/// The panel of tools down the left of the window. Pinned, it keeps its place. Unpinned, it slides
/// away and a bar with the logo stands in for it; the pointer over the bar, or a click on it,
/// slides the panel out over the tools, and it slides away again once the pointer has left.
/// </summary>
public partial class MainWindow
{
    private const double NavWidth = 272, NavStripWidth = 36, NavAway = -(NavWidth + 30);
    private static readonly TimeSpan NavSlideTime = TimeSpan.FromMilliseconds(220);
    private readonly DispatcherTimer _hideNav = new() { Interval = TimeSpan.FromMilliseconds(350) };
    /// <summary>True while the unpinned panel is out, or on its way out.</summary>
    private bool _navOut;
    /// <summary>True when the panel was brought out without the pointer, so the pointer's absence must not send it away.</summary>
    private bool _navByKeyboard;

    private static readonly Dictionary<string, string> NavGlyphs = new()
    {
        ["Home"] = "\uE80F", ["Driver Mania"] = "\uE950", ["App Mania"] = "\uE71D", ["Disk Mania"] = "\uEDA2",
        ["Benchmark Mania"] = "\uEC4A", ["Performance Mania"] = "\uE945", ["Monitor Mania"] = "\uE9D9",
        ["Crash Mania"] = "\uE7BA", ["Network Mania"] = "\uE701", ["Security Mania"] = "\uEA18",
    };

    private void SetUpNav()
    {
        foreach (var section in Sections.Items.OfType<TabItem>())
        {
            string name = (string)section.Header!;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = NavGlyphs.GetValueOrDefault(name, "\uE7C3"), FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16, FontWeight = FontWeight.Normal, Width = 30, VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row, Tag = section, Theme = this.FindResource("NavItem") as ControlTheme };
            AutomationProperties.SetName(item, name);
            NavList.Items.Add(item);
        }
        // With no row of tabs drawn, nothing picks the first tool by itself.
        if (Sections.SelectedIndex < 0) Sections.SelectedIndex = 0;
        ShowSectionInNav();

        _hideNav.Tick += (_, _) => HideNavIfLeft();
        NavStrip.PointerEntered += (_, _) => OpenNav();
        NavStrip.PointerExited += (_, _) => _hideNav.Start();
        NavStrip.Click += (_, _) =>
        {
            if (_navOut) { CloseNav(); return; }
            // Opened from the keyboard (or by a screen reader): it stays until a tool is chosen, Escape is pressed or focus moves on.
            _navByKeyboard = !NavStrip.IsPointerOver;
            OpenNav();
            if (_navByKeyboard) (NavList.SelectedItem as ListBoxItem)?.Focus();
        };
        NavHost.PropertyChanged += (_, e) => { if (e.Property == IsKeyboardFocusWithinProperty && _navByKeyboard && !NavHost.IsKeyboardFocusWithin) CloseNav(); };
        NavHost.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (AppSettings.Current.NavPinned || !_navOut) return;
            if (e.Key is Key.Escape or Key.Enter) { CloseNav(); NavStrip.Focus(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        NavPanel.PointerEntered += (_, _) => _hideNav.Stop();
        NavPanel.PointerExited += (_, _) => { if (!AppSettings.Current.NavPinned) _hideNav.Start(); };
        Deactivated += (_, _) => { if (!AppSettings.Current.NavPinned && _navOut) CloseNav(); };
        ShowPin(false);
    }

    /// <summary>The panel follows the tool in view, however it was chosen.</summary>
    private void ShowSectionInNav()
    {
        if (Sections.SelectedItem is not TabItem section) return;
        SectionTitle.Text = (string)section.Header!;
        NavList.SelectedItem = NavList.Items.OfType<ListBoxItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, section));
    }

    private void NavList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is ListBoxItem { Tag: TabItem section } && !ReferenceEquals(Sections.SelectedItem, section))
            Sections.SelectedItem = section;
    }

    private void Pin_Click(object? sender, RoutedEventArgs e)
    {
        AppSettings.Current.NavPinned = !AppSettings.Current.NavPinned;
        AppSettings.Save();
        ShowPin(true);
    }

    /// <summary>Lays the window out for the panel pinned or unpinned.</summary>
    private void ShowPin(bool justPressed)
    {
        bool pinned = AppSettings.Current.NavPinned;
        _hideNav.Stop();
        Panes.ColumnDefinitions[0].Width = new GridLength(pinned ? NavWidth : NavStripWidth);
        NavStrip.IsVisible = !pinned;
        NavShadow.IsVisible = !pinned;
        PinMark.UseResource(Avalonia.Controls.Shapes.Shape.StrokeProperty, pinned ? "Accent" : "Muted");
        PinMark.RenderTransform = pinned ? null : new RotateTransform(45);
        ToolTip.SetTip(PinButton, pinned
            ? "Pinned: the list of tools stays in view. Click to let it slide away."
            : "Not pinned: the list slides away when the pointer leaves it. Click to keep it in view.");
        if (pinned)
        {
            _navOut = false;
            NavHost.IsVisible = true;
            PlaceNav(0);
        }
        else if (justPressed)
        {
            // Unpinned with the pointer still on it: it stays until the pointer leaves.
            _navOut = true;
            PlaceNav(0);
            _hideNav.Start();
        }
        else
        {
            _navOut = false;
            NavHost.IsVisible = false;
            PlaceNav(NavAway);
        }
    }

    /// <summary>Slides the unpinned panel out from the left.</summary>
    private void OpenNav()
    {
        _hideNav.Stop();
        if (AppSettings.Current.NavPinned || _navOut) return;
        _navOut = true;
        NavHost.IsVisible = true;
        Slide(0, null);
    }

    private void HideNavIfLeft()
    {
        _hideNav.Stop();
        if (AppSettings.Current.NavPinned || !_navOut) return;
        if (_navByKeyboard) return;
        if (NavPanel.IsPointerOver || NavStrip.IsPointerOver) { _hideNav.Start(); return; }
        CloseNav();
    }

    private void CloseNav()
    {
        _hideNav.Stop();
        if (!_navOut) return;
        _navOut = false;
        _navByKeyboard = false;
        Slide(NavAway, () => { if (!_navOut && !AppSettings.Current.NavPinned) NavHost.IsVisible = false; });
    }

    private static TransformOperations Moved(double x) =>
        TransformOperations.Parse(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"translateX({x}px)"));

    /// <summary>Puts the panel somewhere at once.</summary>
    private void PlaceNav(double x)
    {
        NavHost.Transitions = null;
        NavHost.RenderTransform = Moved(x);
    }

    private void Slide(double to, Action? then)
    {
        NavHost.Transitions = new Transitions
        {
            new TransformOperationsTransition { Property = RenderTransformProperty, Duration = NavSlideTime, Easing = new CubicEaseOut() },
        };
        NavHost.RenderTransform = Moved(to);
        if (then != null) DispatcherTimer.RunOnce(then, NavSlideTime);
    }
}
