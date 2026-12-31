using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace SystemMania.Tests;

[Collection("Screens")]
public class WindowTests(Screens screens)
{
    [Fact]
    public Task The_splash_screen_types_and_shows_progress() => screens.Run(async () =>
    {
        Screens.Wear("light");
        var splash = new SplashWindow();
        splash.Show();
        splash.SetStatus("Reading this PC's drivers and firmware…");
        await Screens.Draw(splash, "splash busy");
        splash.SetProgress(40);
        await Screens.Draw(splash, "splash");
        splash.Close();
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task The_theme_chooser_and_background_checks_open(string theme) => screens.Run(async () =>
    {
        Screens.Wear(theme);
        foreach (var (window, name) in new (Window, string)[]
                 { (new ThemeWindow(), "themes"), (new ScheduleWindow(firstRun: true), "schedule first run"), (new ScheduleWindow(firstRun: false), "schedule") })
        {
            window.Show();
            await Screens.Draw(window, $"{theme} {name}");
            window.Close();
        }
    });

    [Fact]
    public Task The_first_schedule_offers_a_day_and_a_time() => screens.Run(async () =>
    {
        Screens.Wear("light");
        var window = new ScheduleWindow(firstRun: true);
        window.Show();
        await Screens.Draw(window, "schedule times");
        // How often, hour and minute for each of the three jobs, and a day for the two weekly ones.
        Assert.Equal(11, window.GetVisualDescendants().OfType<ComboBox>().Count(box => box.IsVisible));
        window.Close();
    });

    [Theory]
    [InlineData(Key.Enter, MessageBoxResult.Yes)]
    [InlineData(Key.Escape, MessageBoxResult.No)]
    public Task A_question_takes_its_answer_from_the_keyboard(Key key, MessageBoxResult expected) => screens.Run(async () =>
    {
        Screens.Wear("dark");
        var owner = new ManiaWindow { Width = 900, Height = 600 };
        owner.Show();
        var asked = MessageBox.ShowAsync(owner, "Put the earlier version of this driver back?\n\nWindows may ask you to restart.", "System Mania",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        var box = Assert.Single(owner.OwnedWindows);
        await Screens.Draw(box, "message");
        box.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Equal(expected, await asked.WaitAsync(TimeSpan.FromSeconds(5)));
        owner.Close();
    });

    [Fact]
    public Task A_question_closed_with_the_cross_is_answered_no() => screens.Run(async () =>
    {
        var owner = new ManiaWindow();
        owner.Show();
        var asked = MessageBox.ShowAsync(owner, "Delete them?", "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        Assert.Single(owner.OwnedWindows).Close();
        Assert.Equal(MessageBoxResult.No, await asked.WaitAsync(TimeSpan.FromSeconds(5)));
        owner.Close();
    });
}
