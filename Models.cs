using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SystemMania;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>For a property worked out from another one.</summary>
    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum ItemKind { Driver, Firmware }

/// <summary>One installed driver or firmware component on this machine.</summary>
public class InventoryItem : Observable
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public ItemKind Kind { get; set; }
    public string Version { get; set; } = "";
    public DateTime? Date { get; set; }
    public string Provider { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string InfName { get; set; } = "";

    /// <summary>How many identical devices share this driver (e.g. several USB hubs).</summary>
    public int Count { get; set; } = 1;

    /// <summary>Hardware and compatible IDs, used to match Windows Update results.</summary>
    public HashSet<string> HardwareIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False for items Windows Update cannot service (e.g. disk firmware).</summary>
    public bool Trackable { get; set; } = true;

    /// <summary>Identifiers this firmware is published under by manufacturers (LVFS GUIDs).</summary>
    public List<string> FirmwareGuids { get; } = new();

    /// <summary>Raw UEFI firmware version number, when the device reports one.</summary>
    public uint? RawVersion { get; set; }

    /// <summary>Result of the manufacturer-source check; empty when the manufacturer source does not know it.</summary>
    public string ManufacturerStatus { get; set; } = "";

    /// <summary>Official support page or tool for items only the manufacturer can update.</summary>
    public string SupportUrl { get; set; } = "";
    public string SupportLabel { get; set; } = "";
    public string SupportNote { get; set; } = "";

    public bool IsMicrosoft =>
        Provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
        Provider.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase);

    public string DisplayName => Count > 1 ? $"{Name}  (×{Count})" : Name;
    public string KindText => Kind == ItemKind.Firmware ? "Firmware" : "Driver";
    public string DateText => Date?.ToString("yyyy-MM-dd") ?? "";

    private string _status = "Not scanned";
    public string Status
    {
        get => _status;
        set
        {
            Set(ref _status, value);
            Raise(nameof(NeedsUpdate));
            Raise(nameof(IsCurrent));
        }
    }

    /// <summary>For the colour of the status.</summary>
    public bool NeedsUpdate => _status == "Update available";
    public bool IsCurrent => _status is "No update found" or "Up to date";
}

/// <summary>A driver or firmware update offered for this machine.</summary>
public class AvailableUpdate : Observable
{
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>Where the update comes from: Windows Update or the manufacturer.</summary>
    public string Source { get; set; } = "Windows Update";
    public bool IsManufacturer { get; set; }
    public string NewVersion { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string DetailsUrl { get; set; } = "";

    public string UpdateId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string DriverClass { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string HardwareId { get; set; } = "";
    public DateTime? DriverDate { get; set; }
    public long SizeBytes { get; set; }
    public bool MayRequireReboot { get; set; }
    public string SupportUrl { get; set; } = "";
    public List<string> MoreInfoUrls { get; } = new();

    /// <summary>Filled in by matching against the inventory.</summary>
    public string InstalledVersion { get; set; } = "";
    public string MatchedDevice { get; set; } = "";

    public bool IsFirmware => DriverClass.Equals("Firmware", StringComparison.OrdinalIgnoreCase);
    public string KindText => IsFirmware ? "Firmware" : "Driver";
    public string DriverDateText => DriverDate?.ToString("yyyy-MM-dd") ?? "";
    public string SizeText => SizeBytes <= 0 ? "" :
        SizeBytes < 1024 * 1024 ? $"{SizeBytes / 1024.0:0} KB" : $"{SizeBytes / (1024.0 * 1024.0):0.0} MB";
    public string CatalogUrl =>
        "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(UpdateId);

    /// <summary>
    /// When Windows Update last reported installing this very update successfully. An update that
    /// is offered again after that did not stay installed.
    /// </summary>
    public DateTime? InstalledBefore { get; set; }
    public const string OfferedAgain = "Installed, offered again";

    /// <summary>Hidden from the list by the user (see <see cref="HiddenUpdates"/>).</summary>
    public bool IsHidden => HiddenUpdates.Contains(UpdateId);

    private string _state = "Available";
    public string State { get => _state; set => Set(ref _state, value); }

    /// <summary>The underlying Windows Update Agent IUpdate COM object.</summary>
    internal object? Com { get; set; }
}

public record MachineInfo(string Manufacturer, string Model, string OsCaption, string OsBuild);

public record InstallOutcome(int Succeeded, int Failed, bool RebootRequired, List<string> Messages);
