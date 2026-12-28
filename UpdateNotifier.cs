using System.Diagnostics;
using System.IO;
using Forms = System.Windows.Forms;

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
        var done = new Forms.ApplicationContext();
        using var icon = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Information,
            Text = "System Mania – " + text, // tooltip (63 characters at most)
            Visible = true,
            BalloonTipTitle = "System Mania",
            BalloonTipText = text + (firstTitle.Length > 0 ? $":\n{firstTitle}" + (count > 1 ? " and more" : "") : "") +
                             "\nClick to open System Mania.",
            BalloonTipIcon = Forms.ToolTipIcon.Info,
        };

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
            done.ExitThread();
        }

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open System Mania", null, (_, _) => Open());
        menu.Items.Add("Dismiss", null, (_, _) => done.ExitThread());
        icon.ContextMenuStrip = menu;
        icon.BalloonTipClicked += (_, _) => Open();
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Open(); };
        icon.ShowBalloonTip(20000);

        // The icon stays until it is clicked or dismissed, but not for ever.
        var expiry = new Forms.Timer { Interval = (int)TimeSpan.FromHours(12).TotalMilliseconds };
        expiry.Tick += (_, _) => done.ExitThread();
        expiry.Start();

        Forms.Application.Run(done);
        icon.Visible = false;
    }
}
