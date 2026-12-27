using System.Management;

namespace SystemMania;

/// <summary>Builds the inventory of drivers and firmware installed on this machine (via WMI).</summary>
public static class InventoryService
{
    private static readonly Dictionary<string, string> ClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DISPLAY"] = "Display adapters",
        ["NET"] = "Network adapters",
        ["MEDIA"] = "Sound, video and game controllers",
        ["AUDIOENDPOINT"] = "Audio endpoints",
        ["AUDIOPROCESSINGOBJECT"] = "Audio processing objects",
        ["SYSTEM"] = "System devices",
        ["FIRMWARE"] = "Firmware",
        ["USB"] = "USB controllers",
        ["USBDEVICE"] = "USB devices",
        ["HDC"] = "IDE/ATA controllers",
        ["SCSIADAPTER"] = "Storage controllers",
        ["DISKDRIVE"] = "Disk drives",
        ["CDROM"] = "Optical drives",
        ["VOLUME"] = "Storage volumes",
        ["HIDCLASS"] = "Human interface devices",
        ["KEYBOARD"] = "Keyboards",
        ["MOUSE"] = "Mice and pointing devices",
        ["MONITOR"] = "Monitors",
        ["BLUETOOTH"] = "Bluetooth",
        ["PROCESSOR"] = "Processors",
        ["COMPUTER"] = "Computer",
        ["PRINTER"] = "Printers",
        ["PRINTQUEUE"] = "Print queues",
        ["IMAGE"] = "Imaging devices",
        ["CAMERA"] = "Cameras",
        ["BIOMETRIC"] = "Biometric devices",
        ["PORTS"] = "Ports (COM & LPT)",
        ["BATTERY"] = "Batteries",
        ["SECURITYDEVICES"] = "Security devices",
        ["SOFTWAREDEVICE"] = "Software devices",
        ["SOFTWARECOMPONENT"] = "Software components",
        ["EXTENSION"] = "Driver extensions",
        ["SENSOR"] = "Sensors",
        ["SMARTCARDREADER"] = "Smart card readers",
        ["MTD"] = "Memory technology devices",
        ["WPD"] = "Portable devices",
        ["NETSERVICE"] = "Network services",
        ["NETCLIENT"] = "Network clients",
        ["NETTRANS"] = "Network protocols",
        ["LEGACYDRIVER"] = "Legacy drivers",
        ["UCM"] = "USB connector managers",
        ["THUNDERBOLT"] = "Thunderbolt",
    };

    public static MachineInfo GetMachineInfo()
    {
        string manufacturer = "", model = "", os = "", build = "";
        try
        {
            foreach (var mo in Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
            {
                manufacturer = Str(mo, "Manufacturer");
                model = Str(mo, "Model");
            }
            foreach (var mo in Query("SELECT Caption, BuildNumber FROM Win32_OperatingSystem"))
            {
                os = Str(mo, "Caption");
                build = Str(mo, "BuildNumber");
            }
        }
        catch (ManagementException) { }
        return new MachineInfo(manufacturer, model, os, build);
    }

    public static List<InventoryItem> Collect()
    {
        // Every hardware/compatible ID per device, so update results can be matched back.
        var idsByDevice = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mo in Query("SELECT DeviceID, HardwareID, CompatibleID FROM Win32_PnPEntity"))
        {
            var ids = new List<string>();
            if (mo["HardwareID"] is string[] hw) ids.AddRange(hw);
            if (mo["CompatibleID"] is string[] compat) ids.AddRange(compat);
            var deviceId = Str(mo, "DeviceID");
            if (deviceId.Length > 0) idsByDevice[deviceId] = ids;
        }

        var grouped = new Dictionary<string, InventoryItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var mo in Query(
            "SELECT DeviceName, DeviceClass, DeviceID, DriverVersion, DriverDate, DriverProviderName, " +
            "Manufacturer, HardWareID, InfName FROM Win32_PnPSignedDriver"))
        {
            var version = Str(mo, "DriverVersion");
            var name = Str(mo, "DeviceName");
            if (version.Length == 0 || name.Length == 0) continue; // nothing installed to version

            var deviceClass = Str(mo, "DeviceClass");
            var inf = Str(mo, "InfName");
            bool isFirmware = deviceClass.Equals("FIRMWARE", StringComparison.OrdinalIgnoreCase);
            // Identical devices share a row, but each firmware component is its own thing.
            var key = isFirmware ? Str(mo, "DeviceID") : $"{deviceClass}|{name}|{version}|{inf}";

            if (!grouped.TryGetValue(key, out var item))
            {
                item = new InventoryItem
                {
                    Name = name,
                    Category = FriendlyClass(deviceClass),
                    Kind = deviceClass.Equals("FIRMWARE", StringComparison.OrdinalIgnoreCase)
                        ? ItemKind.Firmware : ItemKind.Driver,
                    Version = version,
                    Date = ParseCimDate(Str(mo, "DriverDate")),
                    Provider = Str(mo, "DriverProviderName"),
                    Manufacturer = Str(mo, "Manufacturer"),
                    InfName = inf,
                    Count = 0,
                };
                grouped[key] = item;
            }

            item.Count++;
            var primaryId = Str(mo, "HardWareID");
            if (primaryId.Length > 0) item.HardwareIds.Add(primaryId);
            if (idsByDevice.TryGetValue(Str(mo, "DeviceID"), out var ids))
                foreach (var id in ids) item.HardwareIds.Add(id);

            if (isFirmware) DescribeUefiFirmware(item);
        }

        var items = grouped.Values.ToList();
        items.AddRange(CollectBios());
        items.AddRange(CollectDiskFirmware());

        return items
            .OrderBy(i => i.Kind == ItemKind.Firmware ? 0 : 1)
            .ThenBy(i => i.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// UEFI firmware devices are identified as UEFI\RES_{guid}&amp;REV_version. The GUID is what
    /// manufacturers publish updates under; REV is the real firmware version.
    /// </summary>
    private static void DescribeUefiFirmware(InventoryItem item)
    {
        foreach (var id in item.HardwareIds)
        {
            var match = System.Text.RegularExpressions.Regex.Match(id,
                @"^UEFI\\RES_\{([0-9a-f\-]{36})\}(?:&REV_([0-9a-f]+))?$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success) continue;

            var guid = match.Groups[1].Value.ToLowerInvariant();
            if (!item.FirmwareGuids.Contains(guid)) item.FirmwareGuids.Add(guid);
            if (match.Groups[2].Success &&
                uint.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, null, out var raw))
                item.RawVersion = raw;
        }

        // With Windows' generic firmware driver, the driver version says nothing about the firmware;
        // show the firmware's own version number and tell the otherwise identical rows apart.
        if (item.IsMicrosoft && item.RawVersion is uint version && item.FirmwareGuids.Count > 0)
        {
            item.Name = $"{item.Name} {{{item.FirmwareGuids[0][..8]}}}";
            item.Version = $"0x{version:X}";
            item.Date = null;
        }
    }

    private static IEnumerable<InventoryItem> CollectBios()
    {
        var result = new List<InventoryItem>();
        try
        {
            var machine = GetMachineInfo();
            var support = ManufacturerSources.ForSystem(machine.Manufacturer, machine.Model);
            foreach (var mo in Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
            {
                var version = Str(mo, "SMBIOSBIOSVersion");
                if (version.Length == 0) continue;
                result.Add(new InventoryItem
                {
                    Name = "System BIOS / UEFI",
                    Category = "Firmware",
                    Kind = ItemKind.Firmware,
                    Version = version,
                    Date = ParseCimDate(Str(mo, "ReleaseDate")),
                    Provider = Str(mo, "Manufacturer"),
                    Manufacturer = Str(mo, "Manufacturer"),
                    Trackable = false,
                    SupportUrl = support.Url,
                    SupportLabel = support.Label,
                    SupportNote = support.Note,
                });
            }
        }
        catch (ManagementException) { }
        return result;
    }

    private static IEnumerable<InventoryItem> CollectDiskFirmware()
    {
        var result = new List<InventoryItem>();
        try
        {
            foreach (var mo in Query("SELECT Model, FirmwareRevision, Manufacturer, PNPDeviceID FROM Win32_DiskDrive"))
            {
                var version = Str(mo, "FirmwareRevision");
                var model = Str(mo, "Model");
                var pnpId = Str(mo, "PNPDeviceID");
                if (model.StartsWith("NVMe ", StringComparison.OrdinalIgnoreCase)) model = model[5..].Trim();
                // Some drives (e.g. behind USB/SATA bridges) report no real firmware revision.
                if (version.Length == 0 || version == "0" || model.Length == 0) continue;
                var maker = Str(mo, "Manufacturer");
                if (maker.StartsWith('(')) maker = ""; // "(Standard disk drives)" is a placeholder
                var support = ManufacturerSources.ForDrive(model);
                var item = new InventoryItem
                {
                    Name = model + " (drive firmware)",
                    Category = "Storage firmware",
                    Kind = ItemKind.Firmware,
                    Version = version,
                    Provider = maker,
                    Manufacturer = maker,
                    Trackable = false,
                    SupportUrl = support.Url,
                    SupportLabel = support.Label,
                    SupportNote = support.Note,
                };

                // Manufacturers publish NVMe firmware under the drive's model name and its PCI identity.
                if (pnpId.Contains("VEN_NVME", StringComparison.OrdinalIgnoreCase))
                {
                    item.FirmwareGuids.Add(ManufacturerSources.GuidFromString(model));
                    foreach (var nvmeId in DeviceTree.NvmeIdentifiers(pnpId))
                        item.FirmwareGuids.Add(ManufacturerSources.GuidFromString(nvmeId));
                }
                result.Add(item);
            }
        }
        catch (ManagementException) { }
        return result;
    }

    /// <summary>Asks Windows to create a System Restore point. Returns false if it could not.</summary>
    public static bool TryCreateRestorePoint(string description)
    {
        try
        {
            using var cls = new ManagementClass(@"\\.\root\default:SystemRestore");
            using var args = cls.GetMethodParameters("CreateRestorePoint");
            args["Description"] = description;
            args["RestorePointType"] = 10; // DEVICE_DRIVER_INSTALL
            args["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
            using var result = cls.InvokeMethod("CreateRestorePoint", args, null);
            return result != null && Convert.ToInt32(result["ReturnValue"]) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IEnumerable<ManagementObject> Query(string wql)
    {
        using var searcher = new ManagementObjectSearcher(wql);
        using var results = searcher.Get();
        foreach (ManagementObject mo in results)
        {
            using (mo) yield return mo;
        }
    }

    private static string Str(ManagementBaseObject mo, string property) =>
        (mo[property] as string)?.Trim() ?? "";

    internal static string FriendlyClass(string deviceClass)
    {
        if (deviceClass.Length == 0) return "Other devices";
        if (ClassNames.TryGetValue(deviceClass, out var friendly)) return friendly;
        return char.ToUpperInvariant(deviceClass[0]) + deviceClass[1..].ToLowerInvariant();
    }

    private static DateTime? ParseCimDate(string cim)
    {
        if (cim.Length >= 8 &&
            DateTime.TryParseExact(cim[..8], "yyyyMMdd", null,
                System.Globalization.DateTimeStyles.None, out var date))
            return date;
        return null;
    }
}
