using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

public partial class App : Application
{
    private static IClassicDesktopStyleApplicationLifetime? Desktop => Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

    /// <summary>The main window, once it is open.</summary>
    public static Window? Main => Desktop?.MainWindow;

    public static IReadOnlyList<Window> OpenWindows => Desktop?.Windows.ToList() ?? new();

    public static void Quit() => Desktop?.Shutdown();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // A list too narrow for its columns gets a scroll bar, rather than squeezing the fixed columns to nothing.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<DataGrid>((grid, _) =>
        {
            foreach (var column in grid.Columns)
                if (column.Width.IsAbsolute) column.MinWidth = Math.Max(column.MinWidth, Math.Min(column.Width.Value, 150));
                else column.MinWidth = Math.Max(column.MinWidth, 110);
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Desktop is { } desktop) Start(desktop, desktop.Args ?? Array.Empty<string>());
        base.OnFrameworkInitializationCompleted();
    }

    private async void Start(IClassicDesktopStyleApplicationLifetime desktop, string[] args)
    {
        Dispatcher.UIThread.UnhandledException += (_, problem) =>
        {
            problem.Handled = true;
            _ = MessageBox.ShowAsync(Main, problem.Exception.Message, "System Mania", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        // The saved theme (following Windows by default). "--theme dark", "--theme aqua" … overrides it for this run.
        int themeIndex = Array.IndexOf(args, "--theme");
        Theme.Initialize(this, themeIndex >= 0 && themeIndex + 1 < args.Length ? args[themeIndex + 1] : null);

        // The other Mania programs can see that System Mania is here. It is no trouble when this can't be written.
        _ = Task.Run(() => new Mania.Common.Suite.ManiaSuite(Mania.Common.Suite.SharedFolder.Default).Register(
            "system-mania", "System Mania", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "", Environment.ProcessPath ?? ""));

        // The splash screen closing must not end the app before the main window exists.
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var splash = new SplashWindow();
        splash.Show();
        var shown = System.Diagnostics.Stopwatch.StartNew();

        // --scan is passed when the app relaunches itself as administrator; it has just been
        // through the update check, so go straight to work.
        bool autoScan = args.Contains("--scan");
        if (!autoScan)
        {
            if (await AppUpdater.CheckAndApplyAsync(splash.SetStatus, splash.SetProgress))
            {
                desktop.Shutdown();
                return;
            }
            await Task.Delay(900); // keep the update result readable
        }

        splash.SetProgress(null);
        splash.SetStatus("Reading this PC's drivers and firmware…");
        MachineInfo? machine = null;
        List<InventoryItem>? items = null;
        try
        {
            (machine, items) = await Task.Run(() =>
                ((MachineInfo?)InventoryService.GetMachineInfo(), (List<InventoryItem>?)InventoryService.Collect()));
        }
        catch (Exception)
        {
            // The main window retries and reports the problem itself.
        }

        splash.SetStatus("Opening System Mania…");
        // Loading is quick, so hold the splash screen long enough to be seen. Not when the app
        // has relaunched itself to scan: the user has already seen it and is waiting.
        var remaining = MinimumSplashTime - shown.Elapsed;
        if (!autoScan && remaining > TimeSpan.Zero) await Task.Delay(remaining);
        var window = new MainWindow(autoScan, machine, items);
        desktop.MainWindow = window;
        window.Show();
        AppUpdater.Updates.Ready += version => Dispatcher.UIThread.Post(() => window.OfferUpdate(version));
        AppUpdater.Updates.Watch();
        splash.Close();
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    /// <summary>The shortest time the splash screen stays up on a normal start.</summary>
    private static readonly TimeSpan MinimumSplashTime = TimeSpan.FromSeconds(7);

    public static int WriteReport(string path)
    {
        var text = new StringBuilder();
        int exitCode = 0;
        try
        {
            var machine = InventoryService.GetMachineInfo();
            text.AppendLine($"System Mania report – {DateTime.Now:yyyy-MM-dd HH:mm}");
            text.AppendLine($"{machine.Manufacturer} {machine.Model} – {machine.OsCaption} (build {machine.OsBuild})");
            text.AppendLine();

            var inventory = InventoryService.Collect();
            List<AvailableUpdate> updates = new();
            string? scanError = null;
            try { updates = new UpdateService().Search(); }
            catch (Exception ex) { scanError = UpdateService.Describe(ex); exitCode = 2; }
            string? manufacturerError = null;
            try { updates.InsertRange(0, ManufacturerSources.Scan(inventory)); }
            catch (Exception ex) { manufacturerError = ex.Message; }
            if (scanError == null) UpdateService.Match(inventory, updates);
            text.AppendLine(manufacturerError == null
                ? "Manufacturer sources (LVFS): checked"
                : "Manufacturer sources (LVFS): FAILED – " + manufacturerError);
            text.AppendLine();

            text.AppendLine($"INSTALLED ({inventory.Count})");
            foreach (var i in inventory)
                text.AppendLine($"  [{i.KindText}] {i.DisplayName} | {i.Category} | {i.Version} | {i.DateText} | {i.Provider} | {i.Status}" +
                    (i.SupportUrl.Length > 0 ? $" | {i.SupportUrl}" : ""));

            text.AppendLine();
            if (scanError != null)
            {
                text.AppendLine("UPDATE SCAN FAILED: " + scanError);
            }
            else
            {
                text.AppendLine($"AVAILABLE UPDATES ({updates.Count})");
                foreach (var u in updates)
                {
                    text.AppendLine($"  [{u.KindText}] [{u.Source}] {u.Title} | installed: {u.InstalledVersion} | {u.DriverDateText} | {u.SizeText}");
                    if (u.Description.Length > 0) text.AppendLine("      " + u.Description);
                    foreach (var url in u.MoreInfoUrls) text.AppendLine("      " + url);
                }
            }
        }
        catch (Exception ex)
        {
            text.AppendLine("ERROR: " + ex);
            exitCode = 1;
        }

        File.WriteAllText(path, text.ToString());
        return exitCode;
    }
}
