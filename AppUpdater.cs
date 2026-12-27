using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace SystemMania;

/// <summary>Keeps System Mania itself up to date from its GitHub releases.</summary>
public static class AppUpdater
{
    public const string RepositoryUrl = "https://github.com/mdoggett76/system-mania";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The running version as shown to the user, e.g. "V0.1" or "V0.1.2".</summary>
    public static string VersionLabel
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
            return v.Build > 0 ? $"V{v.Major}.{v.Minor}.{v.Build}" : $"V{v.Major}.{v.Minor}";
        }
    }

    /// <summary>
    /// Checks for a newer release and, if there is one, downloads and installs it and restarts
    /// the app. Returns true when a restart into the new version is under way.
    /// Never throws: a failed check must not stop the app from starting.
    /// </summary>
    public static async Task<bool> CheckAndApplyAsync(Action<string> status, Action<int?> progress)
    {
        try
        {
            var manager = new UpdateManager(new GithubSource(RepositoryUrl, null, prerelease: false));
            if (!manager.IsInstalled)
            {
                status("Update check skipped – not running from an installed copy");
                return false;
            }

            status("Checking for updates…");
            var check = manager.CheckForUpdatesAsync();
            if (await Task.WhenAny(check, Task.Delay(CheckTimeout)) != check)
            {
                status("Update check timed out – continuing");
                return false;
            }

            var update = await check;
            if (update == null)
            {
                status($"System Mania {VersionLabel} is up to date");
                return false;
            }

            var newVersion = update.TargetFullRelease.Version;
            status($"Downloading update {newVersion}…");
            progress(0);
            await manager.DownloadUpdatesAsync(update, percent => progress(percent));

            progress(null);
            status($"Installing update {newVersion} and restarting…");
            await Task.Delay(800); // let the message be seen before the window goes away
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
            return true;
        }
        catch (Exception)
        {
            progress(null);
            status("Could not check for updates – continuing");
            return false;
        }
    }
}
