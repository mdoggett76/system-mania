using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Velopack;

namespace SystemMania;

public static class Program
{
    /// <summary>Starts System Mania without asking for administrator rights.</summary>
    public const string NoAdminSwitch = "--no-admin";

    [STAThread]
    public static void Main(string[] args)
    {
        // The background service: Windows starts this copy, from its own folder, with no user.
        if (args.Contains(ManiaService.Switch))
        {
            System.ServiceProcess.ServiceBase.Run(new ManiaService());
            return;
        }

        // Work the service asks for, done in the user's session with no window.
        int job = Array.IndexOf(args, BackgroundJobs.Switch);
        if (job >= 0 && job + 1 < args.Length)
        {
            Environment.Exit(BackgroundJobs.Run(args[job + 1]));
            return;
        }
        int notify = Array.IndexOf(args, BackgroundJobs.NotifySwitch);
        if (notify >= 0 && notify + 1 < args.Length)
        {
            UpdateNotifier.Run(int.TryParse(args[notify + 1], out int count) ? count : 1,
                notify + 2 < args.Length ? args[notify + 2] : "");
            return;
        }

        // Must run before anything else in the app proper: handles the installer's install /
        // update / uninstall hooks. On uninstall the background service goes too.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => ServiceInstaller.RemoveOnUninstall())
            .Run();

        // Much of what System Mania does (installing drivers, changing services, system-wide
        // settings) needs administrator rights, so it asks for them once, as it starts.
        if (WantsElevation(args) && RelaunchElevated(args)) return;

        // SystemMania.exe --report <file> : write the inventory and available updates to a text file, no window.
        int report = Array.IndexOf(args, "--report");
        if (report >= 0 && report + 1 < args.Length)
        {
            Environment.Exit(App.WriteReport(args[report + 1]));
            return;
        }

        // SystemMania.exe --install-driver <request file> : the elevated copy the app starts to put
        // an earlier driver version back. No window; the result goes to the file the request names.
        int helper = Array.IndexOf(args, DriverRollback.HelperSwitch);
        if (helper >= 0 && helper + 1 < args.Length)
        {
            Environment.Exit(Task.Run(() => DriverRollback.RunHelper(args[helper + 1])).GetAwaiter().GetResult());
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    private static bool WantsElevation(string[] args) =>
        !UpdateService.IsElevated &&
        !args.Contains(NoAdminSwitch) &&
        !args.Contains("--report") &&                     // headless report: no prompt
        !args.Contains(BackgroundJobs.Switch) &&          // background work runs as the plain user
        !args.Contains(DriverRollback.HelperSwitch);      // helper is started elevated already

    /// <summary>
    /// Starts a second copy with administrator rights (Windows asks the user to allow it).
    /// Returns false when the user says no, and this copy then carries on without them.
    /// </summary>
    public static bool RelaunchElevated(string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            Process.Start(start);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
