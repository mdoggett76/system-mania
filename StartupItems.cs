using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SystemMania;

public enum Advice { Disable, Delay, Optional, Keep, None }

/// <summary>Something that starts with Windows: a program, a service or a scheduled task.</summary>
public class StartupItem
{
    public string Kind { get; set; } = "";            // Program, Service, Scheduled task
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string Program { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Status { get; set; } = "";
    public Advice Advice { get; set; } = Advice.None;
    public string Reason { get; set; } = "";

    // Where the on/off switch lives.
    public string Hive { get; set; } = "";
    public string ApprovedKey { get; set; } = "";
    public string ValueName { get; set; } = "";
    public string TaskPath { get; set; } = "";
    public ServiceInfo? Service { get; set; }

    public string AdviceText => !Enabled ? "–" : Advice switch
    {
        Advice.Disable => "Disable",
        Advice.Delay => "Delay",
        Advice.Optional => "Your choice",
        Advice.Keep => "Keep",
        _ => "–",
    };
    /// <summary>Things worth acting on sort first.</summary>
    public int Order => !Enabled ? 5 : Advice switch { Advice.Disable => 0, Advice.Delay => 1, Advice.Optional => 2, Advice.Keep => 3, _ => 4 };
}

/// <summary>Finds what starts with Windows, advises on it, and switches items off and on.</summary>
public static class StartupItems
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string Area = "Startup";

    // ---------- What System Mania knows about common startup items ----------

    private static readonly (string Pattern, Advice Advice, string Reason)[] ProgramAdvice =
    {
        (@"securityhealth|windows defender|msmpeng|avast|avg(ui|tray)|bitdefender|kaspersky|mcafee|norton|eset|egui|malwarebytes|sophos",
            Advice.Keep, "Security software. It should start with Windows."),
        (@"rtkaud|realtek|rthdvcpl|nahimic|dolby|dtsapo|waves|maxxaudio|sound blaster",
            Advice.Keep, "Part of the sound hardware's software. Disabling it can lose audio features or enhancements."),
        (@"synaptics|syntp|etdctrl|elantech|alps|precision touchpad",
            Advice.Keep, "Touchpad software. Disabling it can lose gestures and settings."),
        (@"igfx|intel.*graphics command|nvidia|amd.*(radeon|software)|cncmd",
            Advice.Optional, "Graphics card software. The card works without it at startup; you lose its tray icon and some overlay or hot-key features until you open it."),
        (@"spotify", Advice.Disable, "Music player. It only needs to run when you want to listen."),
        (@"steam|epicgameslauncher|epic games|ea ?desktop|eadm|origin\.exe|ubisoft|upc\.exe|galaxyclient|gog galaxy|battle\.net|riot ?client|rockstar|xbox ?app|gamingservices|overwolf|curseforge|medal",
            Advice.Disable, "Game launcher or gaming companion. It starts when you open it or a game; running it from startup only uses memory and delays sign-in."),
        (@"discord|skype|zoom|whatsapp|telegram|slack|viber|signal|messenger|webex",
            Advice.Disable, "Chat or meeting program. Disable it unless you need to be reachable the moment you sign in."),
        (@"teams", Advice.Disable, "Microsoft Teams. Disable it unless you need to be reachable the moment you sign in."),
        (@"adobe|acrotray|ccxprocess|creative cloud|armsvc|aamupdater|gcinvoker",
            Advice.Disable, "Adobe helper or updater. Adobe programs still work and can update when you open them."),
        (@"jusched|java update|itunes ?helper|quicktime|qttask|ccleaner|cyberlink|wondershare|utorrent|bittorrent|qbittorrent|amazon music|opera.*assistant|browser_assistant",
            Advice.Disable, "A helper that is not needed until you open the program it belongs to."),
        (@"microsoftedgeautolaunch|msedge\.exe.*no-startup-window|chrome\.exe.*no-startup-window|googleupdate|edgeupdate|brave.*update",
            Advice.Disable, "Starts a web browser in the background, or its updater, so that it opens faster later. Browsers update themselves when opened."),
        (@"onedrive|dropbox|googledrivefs|google drive|icloud|nextcloud|pcloud|megasync|synology",
            Advice.Optional, "File syncing. Keep it if you rely on files staying in step with the cloud; otherwise it can be disabled and opened when needed."),
        (@"lghub|logi|razer|corsair|icue|steelseries|armoury|msi ?center|dragon ?center|alienware|hyperx|ngenuity|wallpaper engine|rainmeter|powertoys|sharex|greenshot|lightshot|f\.lux|nordvpn|expressvpn|protonvpn|1password|bitwarden|keepass|grammarly|notion|evernote|phone ?link|yourphone",
            Advice.Optional, "Useful only if you want what it does from the moment you sign in (lighting, key and mouse profiles, shortcuts and the like)."),
        (@"cortana|copilot|widgets|news and interests",
            Advice.Disable, "An assistant or feed that opens just as quickly when you ask for it."),
        (@"ctfmon|sidebar|windows terminal", Advice.Keep, "Part of Windows."),
    };

    private static readonly (string Pattern, Advice Advice, string Reason)[] ServiceAdvice =
    {
        (@"avast|avg|bitdefender|kaspersky|mcafee|norton|eset|malwarebytes|sophos|defender|firewall|vpn|wireguard|openvpn",
            Advice.Keep, "Security or network protection. It should start with Windows, without delay."),
        (@"audio|realtek|nahimic|dolby|dts|waves|sound",
            Advice.Keep, "Belongs to the sound hardware. Delaying it can leave you without sound just after sign-in."),
        (@"nvidia display|nvdisplay|amd external events|amd crash|intel.*(graphics|hd graphics)|igfx|igcc|cplspcon",
            Advice.Keep, "Belongs to the graphics card. Leave it to start normally."),
        (@"thunderbolt|bluetooth|wlan|wi-?fi|killer|rivet|ethernet|fingerprint|biometric|touchpad|synaptics|elan|hotkey|keyboard|sensor|thermal|fan|power|battery|dptf|dynamic tuning|management engine|rapid storage|rst|vmd|optane|chipset|serial io|gna",
            Advice.Keep, "Belongs to the PC's hardware. Leave it to start normally."),
        (@"vmware|virtualbox|vbox|hyper-v|docker|wsl|sql|mysql|postgres|mongo|apache|nginx|iis",
            Advice.Optional, "Server or virtual machine software. If you only use it now and then, setting it to manual saves memory; start it when needed."),
        (@"msi|micro.?star|dragon|mystic|armoury|asus|lenovo|vantage|dell|alienware|hp |omen|acer|predator|nitro ?sense|razer synapse|light ?keeper|lamparray",
            Advice.Optional, "Part of the PC maker's or an accessory's control software (special keys, fan and performance modes, lighting). " +
                             "Delaying it is usually harmless, but those features may not work for the first minute or two after sign-in."),
        (@"update|updater|maintenance|telemetry|crash|report|licens|analytics|feedback|improvement|ceip|helper",
            Advice.Delay, "An updater or reporting helper. Nothing is lost by letting it start a couple of minutes after Windows."),
        (@"adobe|apple mobile device|bonjour|itunes|steam|epic|ea background|origin|ubisoft|gog|rockstar|battle\.net|riot|vanguard|easyanticheat|battleye|xbox|razer|logi|corsair|icue|steelseries|armoury|asus|msi|dragon|mystic|alienware|hp |epson|canon|brother|printer|scan|dropbox|google|teamviewer|anydesk|parsec|nvidia (local|telemetry|app)|nvcontainer",
            Advice.Delay, "Supports a program or accessory, not Windows itself. Delaying it lets Windows finish starting first."),
    };

    /// <summary>What is known about a service that is not part of Windows.</summary>
    public static (Advice Advice, string Reason) AdviseService(ServiceInfo service) =>
        Advise(ServiceAdvice, service.DisplayName + " " + service.Name + " " + service.Company + " " + System.IO.Path.GetFileName(service.Program));

    private static (Advice, string) Advise((string Pattern, Advice Advice, string Reason)[] rules, string text)
    {
        foreach (var rule in rules)
            if (Regex.IsMatch(text, rule.Pattern, RegexOptions.IgnoreCase)) return (rule.Advice, rule.Reason);
        return (Advice.None, "");
    }

    // ---------- Scanning ----------

    public static List<StartupItem> Scan()
    {
        var items = new List<StartupItem>();
        ReadRunKey(items, "HKCU", 64, "Run");
        ReadRunKey(items, "HKLM", 64, "Run");
        ReadRunKey(items, "HKLM", 32, "Run32");
        ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HKCU");
        ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "HKLM");
        try { ReadTasks(items); } catch (Exception) { }
        try { ReadServices(items); } catch (Exception) { }

        foreach (var item in items.Where(i => i.Kind != "Service"))
        {
            if (item.Publisher.Length == 0) item.Publisher = PublisherOf(item.Program);
            (item.Advice, item.Reason) = Advise(ProgramAdvice, item.Name + " " + item.Command + " " + item.Publisher);
            if (item.Advice == Advice.None)
            {
                item.Advice = Advice.Optional;
                item.Reason = "System Mania has no specific advice for this one. Programs rarely need to start with Windows: " +
                              "if you do not need it the moment you sign in, disable it and open it yourself when you want it.";
            }
            item.Status = item.Enabled ? "Starts with Windows" : "Disabled";
        }
        return items.OrderBy(i => i.Order).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string PublisherOf(string program)
    {
        try
        {
            return program.Length > 0 && File.Exists(program) ? FileVersionInfo.GetVersionInfo(program).CompanyName ?? "" : "";
        }
        catch (Exception) { return ""; }
    }

    /// <summary>Task Manager's on/off switch: a value whose first byte is even for on, odd for off.</summary>
    private static bool IsApproved(string hive, string approvedKey, string name)
    {
        try
        {
            using var root = Reg.Base(hive, 64);
            using var key = root.OpenSubKey(Approved + approvedKey);
            return key?.GetValue(name) is not byte[] { Length: > 0 } data || data[0] % 2 == 0;
        }
        catch (Exception) { return true; }
    }

    private static void ReadRunKey(List<StartupItem> items, string hive, int view, string approvedKey)
    {
        try
        {
            using var root = Reg.Base(hive, view);
            using var key = root.OpenSubKey(RunKey);
            if (key == null) return;
            foreach (var name in key.GetValueNames())
            {
                if (name.Length == 0) continue;
                string command = key.GetValue(name)?.ToString() ?? "";
                items.Add(new StartupItem
                {
                    Kind = "Program", Name = name, Command = command,
                    Program = CommandPath.Of(command)?.Path ?? "",
                    Source = "Registry:  " + Reg.Display(hive, view, RunKey),
                    Hive = hive, ApprovedKey = approvedKey, ValueName = name,
                    Enabled = IsApproved(hive, approvedKey, name),
                });
            }
        }
        catch (Exception) { }
    }

    private static void ReadFolder(List<StartupItem> items, string folder, string hive)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            dynamic? shell = null;
            foreach (var file in Directory.GetFiles(folder))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string target = file, arguments = "";
                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        shell ??= Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                        var link = shell!.CreateShortcut(file);
                        target = (string)link.TargetPath;
                        arguments = (string)link.Arguments;
                    }
                    catch (Exception) { }
                }
                items.Add(new StartupItem
                {
                    Kind = "Program", Name = Path.GetFileNameWithoutExtension(file),
                    Command = (target + " " + arguments).Trim(), Program = target,
                    Source = "Startup folder:  " + folder,
                    Hive = hive, ApprovedKey = "StartupFolder", ValueName = name,
                    Enabled = IsApproved(hive, "StartupFolder", name),
                });
            }
        }
        catch (Exception) { }
    }

    /// <summary>Scheduled tasks, other than Windows' own, that run at sign-in or when the PC starts.</summary>
    private static void ReadTasks(List<StartupItem> items)
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        scheduler.Connect();
        void Walk(dynamic folder)
        {
            foreach (dynamic task in folder.GetTasks(1))
            {
                try
                {
                    bool atStart = false;
                    foreach (dynamic trigger in task.Definition.Triggers)
                        if ((int)trigger.Type is 8 or 9) atStart = true; // boot, logon
                    if (!atStart) continue;
                    string command = "";
                    foreach (dynamic action in task.Definition.Actions)
                        if ((int)action.Type == 0 && command.Length == 0)
                            command = ((string)action.Path + " " + (string?)action.Arguments).Trim();
                    string path = (string)task.Path;
                    items.Add(new StartupItem
                    {
                        Kind = "Scheduled task", Name = (string)task.Name, Command = command,
                        Program = CommandPath.Of(command)?.Path ?? "",
                        Source = "Task Scheduler:  " + path, TaskPath = path, Enabled = (bool)task.Enabled,
                    });
                }
                catch (Exception) { }
            }
            foreach (dynamic sub in folder.GetFolders(0))
            {
                string path = (string)sub.Path;
                if (path.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                Walk(sub);
            }
        }
        Walk(scheduler.GetFolder(@"\"));
    }

    /// <summary>Services set to start automatically that are not part of Windows.</summary>
    private static void ReadServices(List<StartupItem> items)
    {
        foreach (var service in Services.Read().Where(s => s.StartMode == "Auto" && !s.IsMicrosoft && s.Program.Length > 0))
        {
            var item = new StartupItem
            {
                Kind = "Service", Name = service.DisplayName, Command = service.Command, Program = service.Program,
                Publisher = service.Company, Source = "Windows service:  " + service.Name, Service = service,
                Status = service.StartText,
            };
            (item.Advice, item.Reason) = AdviseService(service);
            if (service.Delayed)
            {
                if (item.Advice != Advice.Keep) item.Advice = Advice.None;
                item.Reason = "Already set to start after Windows has finished starting." + (item.Reason.Length > 0 ? "  " + item.Reason : "");
            }
            else if (item.Advice == Advice.None)
            {
                item.Advice = Advice.Optional;
                item.Reason = "System Mania has no specific advice for this service. If it belongs to a program or accessory " +
                              "you do not need the moment Windows starts, delaying it is the safe thing to try.";
            }
            items.Add(item);
        }
    }

    // ---------- Changing ----------

    /// <summary>Switches a program or task off or on at startup. Returns null on success.</summary>
    public static string? SetEnabled(StartupItem item, bool enabled)
    {
        try
        {
            string verb = enabled ? "Enabled" : "Disabled";
            if (item.Kind == "Scheduled task")
            {
                string? problem = Tool.Run("schtasks.exe", "/Change", "/TN", item.TaskPath, enabled ? "/ENABLE" : "/DISABLE");
                if (problem != null) return problem;
                ChangeLog.Add(new ChangeEntry
                {
                    Area = Area, Title = $"{verb} the scheduled task “{item.Name}”", Detail = item.Source + "\n" + item.Command,
                    Undo = enabled ? new() : new() { new UndoStep { Type = "Task", TaskPath = item.TaskPath } },
                });
                return null;
            }

            // The same switch Task Manager uses: the entry stays, Windows just skips it.
            var data = new byte[12];
            data[0] = (byte)(enabled ? 2 : 3);
            if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            var undo = Reg.Set(item.Hive, 64, Approved + item.ApprovedKey, item.ValueName, data, RegistryValueKind.Binary);
            ChangeLog.Add(new ChangeEntry
            {
                Area = Area, Title = $"{verb} “{item.Name}” at startup", Detail = item.Source + "\n" + item.Command, Undo = { undo },
            });
            return null;
        }
        catch (Exception ex)
        {
            return Reg.Friendly(ex);
        }
    }

    // ---------- Windows' own delay before startup programs ----------

    private const string SerializeKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize";
    private static readonly string[] DelayValues = { "StartupDelayInMSec", "WaitForIdleState" };

    /// <summary>True when Windows has been told to start programs at once, without waiting.</summary>
    public static bool DelayRemoved()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SerializeKey);
            return key != null && DelayValues.All(v => key.GetValue(v) is int n && n == 0);
        }
        catch (Exception) { return false; }
    }

    public static string DelayLocation => @"HKCU\" + SerializeKey + "  (StartupDelayInMSec and WaitForIdleState)";

    public static string? RemoveDelay()
    {
        try
        {
            var entry = new ChangeEntry
            {
                Area = Area, Title = "Removed Windows' delay before startup programs",
                Detail = "Set StartupDelayInMSec and WaitForIdleState to 0 in\n" + @"HKCU\" + SerializeKey,
            };
            foreach (var value in DelayValues)
                entry.Undo.Add(Reg.Set("HKCU", 64, SerializeKey, value, 0, RegistryValueKind.DWord));
            ChangeLog.Add(entry);
            return null;
        }
        catch (Exception ex)
        {
            return Reg.Friendly(ex);
        }
    }
}
