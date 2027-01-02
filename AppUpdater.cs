using System.Reflection;
using Mania.Common.Suite;
using Mania.Common.Updates;

namespace SystemMania;

/// <summary>Keeps System Mania itself up to date from its GitHub releases.</summary>
public static class AppUpdater
{
    public const string RepositoryUrl = "https://github.com/mdoggett76/system-mania";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// System Mania's own updates, and the settings for when it looks for them. SYSTEM_MANIA_UPDATE_URL names a folder or
    /// address holding a Velopack feed instead of GitHub, to try an update without publishing it.
    /// </summary>
    public static ProgramUpdates Updates { get; } = new(
        new GitHubUpdates(RepositoryUrl, feed: Environment.GetEnvironmentVariable("SYSTEM_MANIA_UPDATE_URL")), new UpdateSettings(SharedFolder.Default, "system-mania"));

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
    /// When the settings want a look now, checks for a newer release and, if there is one, downloads and installs it and restarts
    /// the app. Returns true when a restart into the new version is under way.
    /// Never throws: a failed check must not stop the app from starting.
    /// </summary>
    public static async Task<bool> CheckAndApplyAsync(Action<string> status, Action<int?> progress)
    {
        try
        {
            if (!Updates.IsInstalled)
            {
                status("Update check skipped – not running from an installed copy");
                return false;
            }
            if (!Updates.WantedAtStart) return false;

            status("Checking for updates…");
            var newVersion = await Updates.FindAsync(CheckTimeout);
            if (newVersion == null)
            {
                status($"System Mania {VersionLabel} is up to date");
                return false;
            }

            status($"Downloading update {newVersion}…");
            progress(0);
            await Updates.DownloadAsync(percent => progress(percent));

            progress(null);
            status($"Installing update {newVersion} and restarting…");
            await Task.Delay(800); // let the message be seen before the window goes away
            Updates.ApplyAndRestart();
            return true;
        }
        catch (TimeoutException)
        {
            status("Update check timed out – continuing");
            return false;
        }
        catch (Exception)
        {
            progress(null);
            status("Could not check for updates – continuing");
            return false;
        }
    }

    /// <summary>
    /// The user wants the downloaded update: closes System Mania, updates it and opens it again, as soon as <paramref name="free"/>
    /// says that it can close.
    /// </summary>
    public static async Task InstallAsync(Func<bool> free, Action waiting)
    {
        try
        {
            await Updates.InstallAsync(free, waiting, () =>
            {
                App.Quit();
                return true;
            });
        }
        catch (Exception) { } // it goes in the next time System Mania starts
    }
}
