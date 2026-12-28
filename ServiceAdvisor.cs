namespace SystemMania;

/// <summary>A service that runs in the background, with what it is for and whether it can go.</summary>
public class BackgroundService
{
    public ServiceInfo Info { get; set; } = new();
    /// <summary>What the service provides, in plain words (known services only).</summary>
    public string Feature { get; set; } = "";
    /// <summary>When it is safe to disable.</summary>
    public string SafeIf { get; set; } = "";
    public bool Known => SafeIf.Length > 0;
    /// <summary>Part of Windows, or something the PC's hardware or security depends on.</summary>
    public bool Essential { get; set; }

    public string Name => Info.DisplayName;
    public string StateText => Info.StateText;
    public string StartText => Info.StartText;
    public bool Active => Info.Running || Info.StartMode == "Auto";
    public string AdviceText =>
        Info.StartMode == "Disabled" ? "Already disabled"
        : Known ? "Can be disabled if not needed"
        : Essential ? "Leave as it is"
        : "Your choice";
    public int Order => Info.StartMode == "Disabled" ? 3 : Known ? 0 : Essential ? 2 : 1;
}

/// <summary>
/// Knows which Windows services only matter to people who use a particular feature, and lists
/// them with the other services running in the background.
/// </summary>
public static class ServiceAdvisor
{
    public const string Area = "Background services";

    private static readonly Dictionary<string, (string Feature, string SafeIf)> Optional = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Fax"] = ("Sending and receiving faxes.", "you never fax from this PC."),
        ["Spooler"] = ("Printing, including “print to PDF”.", "you never print from this PC, to paper or to PDF."),
        ["PrintNotify"] = ("Printer notifications and extensions.", "you never print from this PC."),
        ["bthserv"] = ("Bluetooth: finding and connecting wireless devices.", "you use no Bluetooth mouse, keyboard, headphones, controller or phone link."),
        ["BTAGService"] = ("Bluetooth hands-free calling through headsets.", "you use no Bluetooth headset."),
        ["BthAvctpSvc"] = ("Bluetooth audio and remote controls.", "you use no Bluetooth headphones or speakers."),
        ["WSearch"] = ("Keeps an index so searching files and the Start menu is quick.", "you rarely search for files; searches still work, only slower."),
        ["SysMain"] = ("Preloads programs you use often into memory.", "Windows is on an SSD and you prefer less background disk activity; programs may open a touch slower."),
        ["DiagTrack"] = ("Sends usage and diagnostic data to Microsoft.", "you do not want to send optional diagnostic data. Some Feedback Hub and Insider features rely on it."),
        ["dmwappushservice"] = ("Routes device management messages; used with diagnostic data.", "the PC is not managed by an employer or school."),
        ["WerSvc"] = ("Reports program crashes to Microsoft and looks for solutions.", "you do not want crash reports sent."),
        ["PcaSvc"] = ("Watches older programs for compatibility problems.", "you run no old programs that needed compatibility fixes."),
        ["RemoteRegistry"] = ("Lets other computers change this PC's registry.", "nobody administers this PC over the network (true for most home PCs)."),
        ["TermService"] = ("Remote Desktop: connecting to this PC from another.", "you never connect to this PC with Remote Desktop."),
        ["SessionEnv"] = ("Remote Desktop configuration.", "you never connect to this PC with Remote Desktop."),
        ["UmRdpService"] = ("Shares printers and drives during Remote Desktop sessions.", "you never connect to this PC with Remote Desktop."),
        ["XblAuthManager"] = ("Signing in to Xbox Live.", "you do not use the Xbox app, Game Pass or Xbox Live games."),
        ["XblGameSave"] = ("Syncing saved games with Xbox Live.", "you do not use the Xbox app, Game Pass or Xbox Live games."),
        ["XboxNetApiSvc"] = ("Xbox Live networking.", "you do not use the Xbox app, Game Pass or Xbox Live games."),
        ["XboxGipSvc"] = ("Xbox controllers and accessories.", "you never connect an Xbox controller or accessory."),
        ["GamingServices"] = ("Installing and running Game Pass and Microsoft Store games.", "you play no Game Pass or Microsoft Store games."),
        ["PhoneSvc"] = ("Telephone features for apps.", "you make no calls through this PC."),
        ["lfsvc"] = ("Works out where the PC is, for maps, weather and “find my device”.", "no app needs your location."),
        ["MapsBroker"] = ("Downloads and updates offline maps.", "you do not use the Maps app offline."),
        ["SCardSvr"] = ("Smart cards.", "you never sign in or sign documents with a smart card."),
        ["ScDeviceEnum"] = ("Smart card readers.", "you have no smart card reader."),
        ["WbioSrvc"] = ("Fingerprint and face sign-in (Windows Hello).", "you sign in with a password or PIN only."),
        ["WpcMonSvc"] = ("Parental controls.", "no child accounts with family safety are used on this PC."),
        ["RetailDemo"] = ("Shop display mode.", "always: it is for PCs on display in shops."),
        ["TrkWks"] = ("Keeps shortcuts working when files move between network drives.", "you do not use shortcuts to files on network drives."),
        ["iphlpsvc"] = ("IPv6 transition technologies.", "your network does not rely on IPv6 tunnelling (most home networks do not)."),
        ["CscService"] = ("Offline copies of network files.", "you do not use Offline Files."),
        ["stisvc"] = ("Scanners and cameras.", "you connect no scanner and import from no camera."),
        ["WiaRpc"] = ("Scanner and camera events.", "you connect no scanner and import from no camera."),
        ["SensrSvc"] = ("Light sensors and screen rotation.", "the PC does not adjust brightness or rotate its screen by itself."),
        ["SensorService"] = ("Sensors such as screen rotation.", "the PC has no rotating screen."),
        ["SensorDataService"] = ("Collects data from sensors.", "no app uses the PC's sensors."),
        ["SEMgrSvc"] = ("Contactless (NFC) payments.", "you make no contactless payments with this PC."),
        ["WalletService"] = ("The Wallet app.", "you do not use Microsoft Wallet."),
        ["icssvc"] = ("Sharing this PC's internet connection as a mobile hotspot.", "you never use the PC as a hotspot."),
        ["SharedAccess"] = ("Internet Connection Sharing.", "you do not share this PC's internet connection."),
        ["AJRouter"] = ("Talking to some smart-home devices.", "you control no smart-home devices from this PC."),
        ["WMPNetworkSvc"] = ("Sharing Windows Media Player libraries on the network.", "you do not stream your media library to other devices."),
        ["SSDPSRV"] = ("Discovering devices on the network, such as media players.", "you do not cast or stream to network devices. Network discovery relies on it."),
        ["upnphost"] = ("Hosting UPnP devices.", "you do not cast or stream to network devices."),
        ["LanmanServer"] = ("Sharing this PC's files and printers with others on the network.", "you share nothing from this PC to other computers."),
        ["lmhosts"] = ("Finding old-style network names.", "you connect to no older network shares or printers by name."),
        ["WebClient"] = ("Opening WebDAV folders on the internet as drives.", "you map no WebDAV folders."),
        ["TabletInputService"] = ("Touch keyboard and handwriting.", "the PC has no touch screen or pen."),
        ["FrameServer"] = ("Lets several apps share the camera.", "you use no webcam."),
        ["wisvc"] = ("The Windows Insider Programme.", "this PC is not enrolled in the Insider Programme."),
        ["vmicheartbeat"] = ("Hyper-V guest services.", "this PC is not itself a virtual machine."),
        ["HvHost"] = ("Hyper-V host support.", "you run no virtual machines, Windows Sandbox or WSL 2."),
        ["WSAIFabricSvc"] = ("AI features built into Windows.", "you do not use Windows' AI features."),
    };

    public static List<BackgroundService> Scan(bool everything)
    {
        var list = new List<BackgroundService>();
        foreach (var info in Services.Read())
        {
            var item = new BackgroundService { Info = info };
            if (Optional.TryGetValue(info.Name, out var known))
            {
                // On a PC enrolled in the Insider Programme, its service is not a candidate.
                if (info.Name.Equals("wisvc", StringComparison.OrdinalIgnoreCase) && InsiderEnrolled()) continue;
                (item.Feature, item.SafeIf) = known;
                if (!item.Active && info.StartMode != "Disabled") continue; // idle and on demand: nothing to gain
            }
            else if (!info.Running) continue;
            else
            {
                // Services with no program of their own are part of Windows itself.
                bool windows = info.IsMicrosoft || info.Program.Length == 0;
                if (windows && !everything) continue;
                var (advice, reason) = windows ? (Advice.Keep, "Part of Windows.") : StartupItems.AdviseService(info);
                item.Essential = advice == Advice.Keep;
                item.Feature = reason;
            }
            list.Add(item);
        }
        return list.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool InsiderEnrolled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsSelfHost\Applicability");
            return key?.GetValue("BranchName") is string branch && branch.Length > 0;
        }
        catch (Exception) { return false; }
    }
}
