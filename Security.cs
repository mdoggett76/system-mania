using System.Management;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Win32;

namespace SystemMania;

/// <summary>One protection and how it stands. Level: 0 good, 1 note, 2 warning, 3 bad.</summary>
public record SecurityItem(int Level, string Area, string Title, string Detail, string? OpenText = null, string? Open = null);

/// <summary>
/// Reads how Windows' protections are set. It only looks: every change is left to Windows' own
/// settings pages, which each line can open.
/// </summary>
public static class SecurityCheck
{
    private static IEnumerable<ManagementObject> Query(string scope, string query)
    {
        var found = new List<ManagementObject>();
        try
        {
            using var search = new ManagementObjectSearcher(scope, query);
            foreach (ManagementObject item in search.Get()) found.Add(item);
        }
        catch (Exception) { }
        return found;
    }

    private static object? Value(RegistryKey root, string key, string name)
    {
        try
        {
            using var opened = root.OpenSubKey(key);
            return opened?.GetValue(name);
        }
        catch (Exception) { return null; }
    }

    private static RegistryKey Machine => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    public static List<SecurityItem> Read()
    {
        var list = new List<SecurityItem>();
        const string virus = "windowsdefender://threat/", firewall = "windowsdefender://network/", device = "windowsdefender://devicesecurity/";

        // ----- Antivirus -----
        var products = Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct")
            .Select(p => (Name: p["displayName"]?.ToString() ?? "", State: Convert.ToUInt32(p["productState"] ?? 0u))).ToList();
        // productState: 0x1000 in the middle byte = switched on; 0x10 in the low byte = definitions out of date.
        var active = products.Where(p => (p.State & 0x1000) != 0).ToList();
        var defender = Query(@"root\Microsoft\Windows\Defender", "SELECT * FROM MSFT_MpComputerStatus").FirstOrDefault();
        if (active.Count == 0 && products.Count > 0)
            list.Add(new(3, "Antivirus", "No antivirus is switched on", $"Installed but off: {string.Join(", ", products.Select(p => p.Name).Distinct())}.", "Open Windows Security", virus));
        else if (active.Count == 0 && defender == null)
            list.Add(new(2, "Antivirus", "Windows did not say which antivirus is running", "Check it in Windows Security.", "Open Windows Security", virus));
        else if (active.Count > 0)
        {
            var stale = active.Where(p => (p.State & 0x10) != 0).ToList();
            list.Add(stale.Count > 0
                ? new(2, "Antivirus", $"{stale[0].Name} is on, but its virus definitions are out of date", "It may miss recent threats until it updates.", "Open Windows Security", virus)
                : new(0, "Antivirus", $"{string.Join(" and ", active.Select(p => p.Name).Distinct())} {(active.Select(p => p.Name).Distinct().Count() > 1 ? "are" : "is")} on and up to date", ""));
        }
        if (defender != null)
        {
            bool Flag(string name) { try { return defender[name] is bool b && b; } catch (Exception) { return false; } }
            uint Number(string name) { try { return Convert.ToUInt32(defender[name] ?? 0u); } catch (Exception) { return 0; } }
            if (Flag("AntivirusEnabled"))
            {
                if (!Flag("RealTimeProtectionEnabled"))
                    list.Add(new(3, "Antivirus", "Microsoft Defender's real-time protection is off", "Files are not checked as they are opened or downloaded.", "Open Windows Security", virus));
                uint age = Number("AntivirusSignatureAge");
                if (age is > 7 and < 100000)
                    list.Add(new(2, "Antivirus", $"Microsoft Defender's definitions are {age} days old", "They normally update daily through Windows Update.", "Open Windows Security", virus));
                uint quick = Number("QuickScanAge");
                if (quick is > 30 and < 100000)
                    list.Add(new(1, "Antivirus", $"The last quick scan was {quick} days ago", "Defender normally scans by itself when the PC is idle.", "Open Windows Security", virus));
                if (!Flag("IsTamperProtected"))
                    list.Add(new(1, "Antivirus", "Tamper protection is off", "With it on, other programs cannot switch Defender off behind your back.", "Open Windows Security", virus));
            }
        }

        // ----- Firewall -----
        var profiles = Query(@"root\StandardCimv2", "SELECT Name, Enabled FROM MSFT_NetFirewallProfile")
            .Select(p => (Name: p["Name"]?.ToString() ?? "", On: Convert.ToInt32(p["Enabled"] ?? 0) == 1)).ToList();
        var thirdParty = Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM FirewallProduct")
            .Where(p => (Convert.ToUInt32(p["productState"] ?? 0u) & 0x1000) != 0).Select(p => p["displayName"]?.ToString() ?? "").ToList();
        if (profiles.Count > 0)
        {
            var off = profiles.Where(p => !p.On).Select(p => p.Name).ToList();
            if (off.Count == 0) list.Add(new(0, "Firewall", "Windows Firewall is on for every kind of network", ""));
            else if (thirdParty.Count > 0) list.Add(new(0, "Firewall", $"{thirdParty[0]} is acting as the firewall", $"Windows Firewall is off for: {string.Join(", ", off)}, which is normal when another firewall takes over."));
            else list.Add(new(3, "Firewall", $"Windows Firewall is off for {string.Join(", ", off).ToLowerInvariant()} networks", "Other devices on the network can reach this PC unchecked.", "Open firewall settings", firewall));
        }

        // ----- Windows itself -----
        if (Value(Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA") is int lua && lua == 0)
            list.Add(new(3, "Windows", "User Account Control is switched off", "Any program can change Windows without asking. Turn it back on in Control Panel › User Accounts.", "Open the setting", "UserAccountControlSettings.exe"));
        else if (Value(Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin") is int prompt && prompt == 0)
            list.Add(new(2, "Windows", "User Account Control never asks before a program changes Windows", "It is set to “Never notify”.", "Open the setting", "UserAccountControlSettings.exe"));
        else list.Add(new(0, "Windows", "User Account Control asks before programs change Windows", ""));

        if (Value(Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled") is string smart && smart.Equals("Off", StringComparison.OrdinalIgnoreCase))
            list.Add(new(2, "Windows", "SmartScreen is off", "Windows does not warn about downloaded programs it has never seen before.", "Open Windows Security", "windowsdefender://appbrowser/"));

        object? secureBoot = Value(Machine, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        if (secureBoot is int secure)
            list.Add(secure == 1 ? new(0, "Start-up", "Secure Boot is on", "The PC only starts software its firmware trusts.")
                : new(2, "Start-up", "Secure Boot is off", "Malware that loads before Windows cannot be stopped. It is switched on in the PC's BIOS/UEFI setup; some games' anti-cheat also needs it.", "Open device security", device));
        else list.Add(new(1, "Start-up", "This PC does not report Secure Boot", "It may be using the older BIOS start-up mode.", "Open device security", device));

        if (Value(Machine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled") is int integrity && integrity == 1)
            list.Add(new(0, "Start-up", "Memory integrity (core isolation) is on", "Drivers are checked before they can run in the heart of Windows. It costs a few per cent of speed in some games."));
        else
            list.Add(new(1, "Start-up", "Memory integrity (core isolation) is off", "It stops rogue drivers getting into the heart of Windows. Some people leave it off for a little more game speed; an old driver can also block it.", "Open device security", device));

        // The TPM and BitLocker answer only to administrators.
        var tpm = Query(@"root\cimv2\Security\MicrosoftTpm", "SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm").FirstOrDefault();
        if (tpm != null)
            list.Add(tpm["IsEnabled_InitialValue"] is bool on && on
                ? new(0, "Start-up", $"The security chip (TPM {(tpm["SpecVersion"]?.ToString() ?? "").Split(',')[0]}) is on", "")
                : new(2, "Start-up", "The security chip (TPM) is switched off", "Windows 11, BitLocker and Windows Hello rely on it. It is switched on in the PC's BIOS/UEFI setup.", "Open device security", device));

        var volumes = Query(@"root\cimv2\Security\MicrosoftVolumeEncryption", "SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume")
            .Select(v => (Letter: v["DriveLetter"]?.ToString() ?? "", Status: Convert.ToInt32(v["ProtectionStatus"] ?? 0))).Where(v => v.Letter.Length > 0).ToList();
        string system = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
        if (volumes.Count > 0)
        {
            var mine = volumes.FirstOrDefault(v => v.Letter.Equals(system, StringComparison.OrdinalIgnoreCase));
            bool portable = MonitorHub.Latest?.BatteryPercent != null || Battery.Read(false).Present;
            list.Add(mine.Status == 1 ? new(0, "Disk encryption", $"Drive {system} is encrypted with BitLocker", "If the PC is lost or stolen, the disk cannot be read without your sign-in or recovery key. Keep that key somewhere safe.")
                : new(portable ? 2 : 1, "Disk encryption", $"Drive {system} is not encrypted",
                    portable ? "On a laptop that matters: anyone who takes it can read the disk in another PC. BitLocker (Windows Pro) or Device encryption turns it on." : "Anyone with the disk in their hands can read it. That matters less for a desktop PC that stays at home.",
                    "Open encryption settings", "ms-settings:deviceencryption"));
        }
        else if (!UpdateService.IsElevated)
            list.Add(new(1, "Disk encryption", "Disk encryption and the security chip can only be checked as administrator", "Start System Mania as administrator to see them."));

        // ----- Ways in -----
        if (Value(Machine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") is int deny && deny == 0)
            list.Add(new(2, "Ways in", "Remote Desktop is switched on", "This PC accepts remote sign-ins. Fine if you use it; switch it off if you do not.", "Open the setting", "ms-settings:remotedesktop"));
        else list.Add(new(0, "Ways in", "Remote Desktop is off", ""));
        if (Value(Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "AutoAdminLogon") is string auto && auto == "1")
            list.Add(new(2, "Ways in", "Windows signs in by itself without asking for a password", "Anyone who switches the PC on is in." +
                (Value(Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "DefaultPassword") != null ? " The password is also stored unprotected in the registry." : ""),
                "Open sign-in options", "ms-settings:signinoptions"));
        var guest = Query(@"root\cimv2", "SELECT Name, Disabled FROM Win32_UserAccount WHERE LocalAccount = TRUE AND SID LIKE '%-501'").FirstOrDefault();
        if (guest != null && guest["Disabled"] is bool disabled && !disabled)
            list.Add(new(2, "Ways in", "The Guest account is switched on", "Anyone can sign in without a password.", "Open other users", "ms-settings:otherusers"));
        if (Value(Machine, @"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1") is int smb1 && smb1 == 1)
            list.Add(new(2, "Ways in", "The old SMB1 file-sharing protocol is switched on", "It has known weaknesses that ransomware has used. Only very old network storage still needs it.", "Open Windows features", "optionalfeatures.exe"));

        // ----- Updates -----
        var lastUpdate = Query(@"root\cimv2", "SELECT InstalledOn FROM Win32_QuickFixEngineering")
            .Select(q => DateTime.TryParse(q["InstalledOn"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when) ? when : (DateTime?)null)
            .Where(d => d != null).DefaultIfEmpty(null).Max();
        if (lastUpdate is DateTime updated)
            list.Add((DateTime.Now - updated).TotalDays > 60
                ? new(2, "Updates", $"The last Windows update was installed {Ui.Ago(updated)}", "Security fixes arrive every month. Check that Windows Update is not paused.", "Open Windows Update", "ms-settings:windowsupdate")
                : new(0, "Updates", $"Windows was last updated {Ui.Ago(updated)} ({updated:d MMM yyyy})", ""));
        if (Value(Machine, @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "PauseUpdatesExpiryTime") is string pause && DateTime.TryParse(pause, out var until) && until.ToLocalTime() > DateTime.Now)
            list.Add(new(2, "Updates", $"Windows Update is paused until {until.ToLocalTime():d MMMM}", "Security fixes are not being installed meanwhile.", "Open Windows Update", "ms-settings:windowsupdate"));

        return list.OrderByDescending(i => i.Level).ToList();
    }

    /// <summary>A mark out of 100: each warning costs 8, each serious gap 25.</summary>
    public static int Score(List<SecurityItem> items) => Math.Max(0, 100 - items.Sum(i => i.Level == 3 ? 25 : i.Level == 2 ? 8 : 0));
}

/// <summary>Security Mania: how Windows' protections stand, with a way to each setting.</summary>
public class SecurityManiaView : ManiaPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 4, 0, 0) };

    public SecurityManiaView()
    {
        Content = Ui.Scroll(_panel);
        _panel.Children.Add(Ui.Muted("Checking Windows' protections…"));
        Ui.OnFirstShow(this, () => _ = LoadAsync());
    }

    private async Task LoadAsync()
    {
        var items = await Task.Run(SecurityCheck.Read);
        _panel.Children.Clear();
        int bad = items.Count(i => i.Level == 3), warn = items.Count(i => i.Level == 2);
        var top = new DockPanel();
        var again = Ui.Button("Check again", () => { _panel.Children.Clear(); _panel.Children.Add(Ui.Muted("Checking Windows' protections…")); _ = LoadAsync(); });
        again.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(again, Dock.Right);
        top.Children.Add(again);
        var words = new StackPanel();
        words.Children.Add(Ui.Text(bad > 0 ? $"{bad} serious gap{(bad == 1 ? "" : "s")}" + (warn > 0 ? $" and {warn} thing{(warn == 1 ? "" : "s")} to look at" : "")
            : warn > 0 ? $"{warn} thing{(warn == 1 ? "" : "s")} to look at" : "This PC's protections are all in place", 20, true, bad > 0 ? "Bad" : warn > 0 ? "Warn" : "Good"));
        words.Children.Add(Ui.Muted("System Mania only reads these settings. Nothing here is changed for you: each line opens the Windows page where it is set."));
        top.Children.Add(words);
        _panel.Children.Add(Ui.Card(top));

        foreach (var area in items.GroupBy(i => i.Area).OrderByDescending(g => g.Max(i => i.Level)))
        {
            var card = new StackPanel();
            card.Children.Add(Ui.Heading(area.Key));
            foreach (var item in area)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                if (item.Open != null && item.Level > 0)
                {
                    var open = Ui.Button(item.OpenText ?? "Open", () => Ui.Open(item.Open));
                    open.VerticalAlignment = VerticalAlignment.Top;
                    DockPanel.SetDock(open, Dock.Right);
                    row.Children.Add(open);
                }
                row.Children.Add(Ui.Status(item.Level, item.Title, item.Detail));
                card.Children.Add(row);
            }
            _panel.Children.Add(Ui.Card(card));
        }
    }
}
