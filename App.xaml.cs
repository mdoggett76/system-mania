using System.IO;
using System.Text;
using System.Windows;

namespace SystemMania;

public class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // SystemMania.exe --report <file> : write the inventory and available updates to a text file, no window.
        int reportIndex = Array.IndexOf(e.Args, "--report");
        if (reportIndex >= 0 && reportIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int exitCode = WriteReport(e.Args[reportIndex + 1]);
            Shutdown(exitCode);
            return;
        }

        // SystemMania.exe --install-driver <request file> : the elevated copy the app starts to put
        // an earlier driver version back. No window; the result goes to the file the request names.
        int helperIndex = Array.IndexOf(e.Args, DriverRollback.HelperSwitch);
        if (helperIndex >= 0 && helperIndex + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int exitCode = await Task.Run(() => DriverRollback.RunHelper(e.Args[helperIndex + 1]));
            Shutdown(exitCode);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "System Mania", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // The saved theme (following Windows by default). "--theme dark", "--theme aqua" … overrides it for this run.
        int themeIndex = Array.IndexOf(e.Args, "--theme");
        Theme.Initialize(this, themeIndex >= 0 && themeIndex + 1 < e.Args.Length ? e.Args[themeIndex + 1] : null);

        // The other Mania programs can see that System Mania is here. It is no trouble when this can't be written.
        _ = Task.Run(() => new Mania.Common.Suite.ManiaSuite(Mania.Common.Suite.SharedFolder.Default).Register(
            "system-mania", "System Mania", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "", Environment.ProcessPath ?? ""));

        // The splash screen closing must not end the app before the main window exists.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var splash = new SplashWindow();
        splash.Show();
        var shown = System.Diagnostics.Stopwatch.StartNew();

        // --scan is passed when the app relaunches itself as administrator; it has just been
        // through the update check, so go straight to work.
        bool autoScan = e.Args.Contains("--scan");
        if (!autoScan)
        {
            if (await AppUpdater.CheckAndApplyAsync(splash.SetStatus, splash.SetProgress))
            {
                Shutdown();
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
        MainWindow = window;
        window.Show();
        splash.Close();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    /// <summary>The shortest time the splash screen stays up on a normal start.</summary>
    private static readonly TimeSpan MinimumSplashTime = TimeSpan.FromSeconds(7);

    private static int WriteReport(string path)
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
