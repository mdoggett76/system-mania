using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SystemMania.Tests;

/// <summary>Runs the app's screens without a display, one test at a time, on one interface thread.</summary>
public sealed class Screens : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(Screens));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>Runs a test on the interface thread. An error raised in an event handler fails it too.</summary>
    public async Task Run(Func<Task> test)
    {
        var problems = new List<Exception>();
        await _session.Dispatch(async () =>
        {
            void Failed(object? sender, DispatcherUnhandledExceptionEventArgs e) 
            {
                e.Handled = true;
                // Off Windows its own parts are missing; the screens still have to open.
                if (!OperatingSystem.IsWindows() && (e.Exception is PlatformNotSupportedException or DllNotFoundException)) return;
                problems.Add(e.Exception);
            }
            Dispatcher.UIThread.UnhandledException += Failed;
            try { await test(); }
            finally { Dispatcher.UIThread.UnhandledException -= Failed; }
            return true;
        }, CancellationToken.None);
        if (problems.Count > 0) throw new AggregateException(problems);
    }

    /// <summary>Wears a theme without saving it as the user's choice.</summary>
    public static void Wear(string theme) => Theme.Initialize(Application.Current!, theme);

    /// <summary>
    /// Lets the window lay itself out and draws it. With SYSTEM_MANIA_SHOTS set to a folder the picture is kept there.
    /// </summary>
    public static async Task Draw(Window window, string name)
    {
        for (int i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("SYSTEM_MANIA_SHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            frame.Save(Path.Combine(folder, name.Replace(' ', '-').ToLowerInvariant() + ".png"), new PngBitmapEncoderOptions());
        }
    }

    public void Dispose() => _session.Dispose();
}

[CollectionDefinition("Screens")]
public class ScreensCollection : ICollectionFixture<Screens>;
