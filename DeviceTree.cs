using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SystemMania;

/// <summary>Walks the Windows device tree to find the NVMe controller a disk sits behind.</summary>
internal static class DeviceTree
{
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint devInst, char[] buffer, uint length, uint flags);

    /// <summary>
    /// Returns the identifiers manufacturers use for an NVMe drive, e.g. "NVME\VEN_15B7&amp;DEV_5011",
    /// derived from the PCI controller above the disk. Empty when the drive sits behind a RAID/VMD
    /// controller that hides its own identity.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Category;
        public uint Id;
    }

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref PropertyKey key, out uint type,
        byte[] buffer, ref uint size, uint flags);

    private static readonly Guid DeviceContainer = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c");
    private static readonly Guid PciDevice = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");

    private static byte[]? Property(uint devInst, Guid category, uint id)
    {
        var key = new PropertyKey { Category = category, Id = id };
        var buffer = new byte[16];
        uint size = (uint)buffer.Length;
        return CM_Get_DevNode_PropertyW(devInst, ref key, out _, buffer, ref size, 0) == 0 && size > 0 ? buffer : null;
    }

    /// <summary>
    /// How a disk is attached: whether Windows counts it as outside the PC (an enclosure or dock),
    /// and the PCI Express generation and lane count of the link it sits on, where Windows knows it.
    /// </summary>
    public static (bool External, int LinkGeneration, int LinkLanes) Connection(string diskDeviceId)
    {
        bool external = false;
        int generation = 0, lanes = 0;
        if (CM_Locate_DevNodeW(out uint node, diskDeviceId, 0) != 0) return (false, 0, 0);

        // "In the local machine's container" is false for anything in an external enclosure.
        if (Property(node, DeviceContainer, 4) is { } local) external = local[0] == 0;

        for (int depth = 0; depth < 4 && generation == 0; depth++)
        {
            if (CM_Get_Parent(out node, node, 0) != 0) break;
            if (Property(node, PciDevice, 9) is { } speed && Property(node, PciDevice, 10) is { } width)
            {
                generation = BitConverter.ToInt32(speed, 0);
                lanes = BitConverter.ToInt32(width, 0);
            }
        }
        return (external, generation, lanes);
    }

    public static List<string> NvmeIdentifiers(string diskDeviceId)
    {
        var ids = new List<string>();
        try
        {
            if (CM_Locate_DevNodeW(out var node, diskDeviceId, 0) != 0) return ids;

            for (int depth = 0; depth < 4; depth++)
            {
                if (CM_Get_Parent(out node, node, 0) != 0) break;
                var buffer = new char[512];
                if (CM_Get_Device_IDW(node, buffer, (uint)buffer.Length, 0) != 0) break;
                var id = new string(buffer).TrimEnd('\0');

                var match = Regex.Match(id, @"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{4})([0-9A-F]{4})",
                    RegexOptions.IgnoreCase);
                if (!match.Success) continue;

                // Intel VMD and RAID controllers front several drives; their IDs are not the drive's.
                string ven = match.Groups[1].Value.ToUpperInvariant(), dev = match.Groups[2].Value.ToUpperInvariant();
                if (ven == "8086") break;

                string subDevice = match.Groups[3].Value.ToUpperInvariant(), subVendor = match.Groups[4].Value.ToUpperInvariant();
                ids.Add($@"NVME\VEN_{ven}&DEV_{dev}");
                ids.Add($@"NVME\VEN_{ven}&DEV_{dev}&SUBSYS_{subVendor}{subDevice}");
                ids.Add($@"NVME\VEN_{ven}&DEV_{dev}&SUBSYS_{subDevice}{subVendor}");
                break;
            }
        }
        catch (Exception) { }
        return ids;
    }
}
