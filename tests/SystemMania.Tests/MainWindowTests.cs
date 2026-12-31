using Avalonia.Controls;
using Avalonia.VisualTree;

namespace SystemMania.Tests;

[Collection("Screens")]
public class MainWindowTests(Screens screens)
{
    private static readonly MachineInfo Machine = new("Test", "PC", "Windows 11", "26100");

    private static List<InventoryItem> Items() => new()
    {
        new() { Name = "Graphics card", Category = "Display adapters", Version = "31.0.15.3623", Date = new DateTime(2026, 5, 1), Provider = "NVIDIA", Status = "Update available" },
        new() { Name = "Network card", Category = "Network adapters", Version = "12.19.2.45", Date = new DateTime(2025, 2, 3), Provider = "Intel", Status = "Up to date" },
        new() { Name = "Audio device", Category = "Sound", Version = "6.0.9549.1", Date = new DateTime(2024, 8, 9), Provider = "Microsoft" },
        new() { Name = "System firmware", Kind = ItemKind.Firmware, Category = "Firmware", Version = "2.04", Provider = "Microsoft" },
    };

    private static MainWindow Open()
    {
        var window = new MainWindow(false, Machine, Items());
        window.Show();
        return window;
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    [InlineData("aqua")]
    public Task Every_tool_and_every_tab_opens(string theme) => screens.Run(async () =>
    {
        Screens.Wear(theme);
        var window = Open();
        var sections = window.FindControl<TabControl>("Sections")!;
        Assert.Equal(10, sections.Items.Count);
        foreach (TabItem section in sections.Items.Cast<TabItem>())
        {
            sections.SelectedItem = section;
            await Screens.Draw(window, $"{theme} {section.Header}");
            Assert.Equal(section.Header, window.FindControl<TextBlock>("SectionTitle")!.Text);
            foreach (var tabs in ((Control)section.Content!).GetVisualDescendants().Prepend((Control)section.Content!).OfType<TabControl>().ToList())
                foreach (TabItem tab in tabs.Items.OfType<TabItem>())
                {
                    if (ReferenceEquals(tab, tabs.SelectedItem) || !tab.IsVisible) continue;
                    tabs.SelectedItem = tab;
                    await Screens.Draw(window, $"{theme} {section.Header} {tab.Header}");
                    Assert.True(((Control)tab.Content!).IsEffectivelyVisible);
                }
        }
        window.Close();
    });

    [Fact]
    public Task The_list_of_drivers_is_sorted_filtered_and_searched() => screens.Run(async () =>
    {
        Screens.Wear("light");
        var window = Open();
        var sections = window.FindControl<TabControl>("Sections")!;
        sections.SelectedIndex = 1;
        await Screens.Draw(window, "drivers");
        var grid = window.FindControl<DataGrid>("InventoryGrid")!;
        string[] Names() => ((System.Collections.IEnumerable)grid.ItemsSource!).Cast<InventoryItem>().Select(i => i.Name).ToArray();
        Assert.Equal(new[] { "Audio device", "Graphics card", "Network card", "System firmware" }, Names());

        var kind = window.FindControl<ComboBox>("KindFilter")!;
        kind.SelectedIndex = 2;
        Assert.Equal(new[] { "System firmware" }, Names());
        kind.SelectedIndex = 3;
        Assert.Equal(new[] { "Graphics card" }, Names());
        kind.SelectedIndex = 0;
        window.FindControl<TextBox>("SearchBox")!.Text = "intel";
        await Screens.Draw(window, "drivers searched");
        Assert.Equal(new[] { "Network card" }, Names());
        window.FindControl<TextBox>("SearchBox")!.Text = "";
        window.FindControl<CheckBox>("HideMicrosoft")!.IsChecked = true;
        Assert.Equal(new[] { "Graphics card", "Network card", "System firmware" }, Names());
        window.Close();
    });

    [Fact]
    public Task The_panel_of_tools_picks_the_tool() => screens.Run(async () =>
    {
        Screens.Wear("dark");
        var window = Open();
        await Screens.Draw(window, "panel");
        var list = window.FindControl<ListBox>("NavList")!;
        Assert.Equal(0, list.SelectedIndex);
        list.SelectedIndex = 4;
        Assert.Equal(4, window.FindControl<TabControl>("Sections")!.SelectedIndex);
        window.FindControl<TabControl>("Sections")!.SelectedIndex = 7;
        Assert.Equal(7, list.SelectedIndex);
        window.Close();
    });
}
