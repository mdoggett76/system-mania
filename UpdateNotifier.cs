using System.Diagnostics;
using System.IO;

namespace SystemMania;

/// <summary>
/// Tells the user that the background check found new driver updates: a notification, and an
/// icon in the notification area that opens System Mania at the updates when clicked.
/// </summary>
public static class UpdateNotifier
{
    public static void Run(int count, string firstTitle)
    {
        string text = count == 1 ? "1 new driver update is available" : $"{count} new driver updates are available";
        using var icon = new NotifyIcon("System Mania – " + text);

        void Open()
        {
            try
            {
                // The app the user installed; this copy belongs to the background service.
                string app = BackgroundSettings.Load().AppPath;
                if (app.Length == 0 || !File.Exists(app)) app = Environment.ProcessPath!;
                Process.Start(new ProcessStartInfo(app) { UseShellExecute = true, Arguments = "--scan" });
            }
            catch (Exception) { }
            NotifyIcon.EndLoop();
        }

        icon.Menu.Add(("Open System Mania", Open));
        icon.Menu.Add(("Dismiss", NotifyIcon.EndLoop));
        icon.BalloonClicked += Open;
        icon.Clicked += Open;
        icon.Notify("System Mania", text + (firstTitle.Length > 0 ? $":\n{firstTitle}" + (count > 1 ? " and more" : "") : "") +
                                    "\nClick to open System Mania.");

        // The icon stays until it is clicked or dismissed, but not for ever.
        NotifyIcon.RunLoop(TimeSpan.FromHours(12));
    }
}
