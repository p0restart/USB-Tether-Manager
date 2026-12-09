using Microsoft.Win32;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace UsbTetherManager;

internal sealed record UsbPhone(string Serial, string Name, string InstanceId);
internal sealed record UsbAdapter(Guid Id, string InstanceId, string Serial, string Name, string Description,
    OperationalStatus Status, int Index, IPAddress? Address, IPAddress? Gateway, IPAddress[] Dns,
    bool Dhcp, long Received, long Sent);
internal sealed record UsbInventory(UsbPhone[] Phones, UsbAdapter[] Adapters, string Error)
{
    private const uint UsbPresent = 0x101; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
    private const string NetClass = "{4d36e972-e325-11ce-bfc1-08002be10318}";

    public static UsbInventory Read()
    {
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var code = CM_Get_Device_ID_List_SizeW(out var length, "USB", UsbPresent);
                if (code != 0)
                    return new([], [], $"Windows USB 枚举失败（{code:X}）");
                var buffer = new char[length];
                code = CM_Get_Device_ID_ListW("USB", buffer, length, UsbPresent);
                if (code == 0)
                    return Collect(new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries));
                if (code != 0x1A) // CR_BUFFER_SMALL during device arrival
                    return new([], [], $"Windows USB 枚举失败（{code:X}）");
            }
            return new([], [], "USB 设备列表正在变化");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NetworkInformationException)
        {
            return new([], [], ex.Message);
        }
    }

    private static UsbInventory Collect(string[] ids)
    {
        var phones = new Dictionary<string, UsbPhone>(StringComparer.OrdinalIgnoreCase);
        var adapters = new List<UsbAdapter>();
        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => Guid.TryParse(nic.Id, out _)).GroupBy(nic => Guid.Parse(nic.Id))
            .ToDictionary(group => group.Key, group => group.First());
        foreach (var id in ids.Where(id => id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase)))
        {
            using var device = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id);
            if (device == null)
                continue;

            var pieces = id.Split('\\');
            var friendly = (string?)device.GetValue("FriendlyName") ?? (string?)device.GetValue("DeviceDesc") ?? "";
            var compatible = device.GetValue("CompatibleIDs") as string[] ?? [];
            var isAdb = friendly.Contains("ADB", StringComparison.OrdinalIgnoreCase) ||
                compatible.Any(value => value.StartsWith(@"USB\Class_FF&SubClass_42&Prot_01", StringComparison.OrdinalIgnoreCase));
            var isPhone = isAdb || friendly.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
                friendly.Contains("Redmi", StringComparison.OrdinalIgnoreCase) || friendly.Contains("Xiaomi", StringComparison.OrdinalIgnoreCase);
            var driver = (string?)device.GetValue("Driver") ?? "";
            var isNet = driver.StartsWith(NetClass + @"\", StringComparison.OrdinalIgnoreCase);
            if (!isPhone && !isNet && (pieces.Length != 3 || !pieces[1].StartsWith("VID_2717&", StringComparison.OrdinalIgnoreCase)))
                continue;

            var root = PhysicalDevice(id);
            var serial = root.Split('\\')[^1];
            if (serial.Length == 0)
                continue;
            if (isPhone || root.StartsWith(@"USB\VID_2717&", StringComparison.OrdinalIgnoreCase))
            {
                using var parent = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + root);
                var parentName = (string?)parent?.GetValue("FriendlyName") ?? (string?)parent?.GetValue("DeviceDesc") ?? "";
                phones.TryAdd(serial, new(serial, parentName.Length > 0 && !parentName.StartsWith('@') ? parentName : "Android USB 设备", root));
            }

            if (!isNet)
                continue;
            var service = (string?)device.GetValue("Service") ?? "";
            using var driverKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver);
            var description = (string?)driverKey?.GetValue("DriverDesc") ?? friendly;
            var isTether = EvidentlyUsbNetwork(description, service, compatible);
            if (!isTether || !Guid.TryParse((string?)driverKey?.GetValue("NetCfgInstanceId"), out var guid))
                continue;

            // A present PnP adapter can lack an IP interface while disabled or initializing.
            interfaces.TryGetValue(guid, out var nic);
            var properties = nic?.GetIPProperties();
            var ipv4 = nic?.Supports(NetworkInterfaceComponent.IPv4) == true ? properties!.GetIPv4Properties() : null;
            var gateway = properties?.GatewayAddresses.Select(item => item.Address).FirstOrDefault(IsUsableV4);
            var addresses = properties?.UnicastAddresses.Where(item => IsUsableV4(item.Address) &&
                item.DuplicateAddressDetectionState is DuplicateAddressDetectionState.Preferred or DuplicateAddressDetectionState.Deprecated)
                .ToArray() ?? [];
            var address = addresses.FirstOrDefault(item => gateway != null && SameSubnet(item.Address, gateway, item.PrefixLength))?.Address
                ?? addresses.FirstOrDefault()?.Address;
            var dns = properties?.DnsAddresses.Where(IsUsableV4).Distinct().Take(2).ToArray() ?? [];
            var stats = nic?.GetIPStatistics();
            adapters.Add(new(guid, id, serial, nic?.Name ?? description, description,
                nic?.OperationalStatus ?? OperationalStatus.Down, ipv4?.Index ?? 0, address, gateway, dns,
                ipv4?.IsDhcpEnabled ?? false, stats?.BytesReceived ?? 0, stats?.BytesSent ?? 0));
        }
        return new(phones.Values.ToArray(), adapters.DistinctBy(adapter => adapter.Id).ToArray(), "");
    }

    private static bool EvidentlyUsbNetwork(string description, string service, string[] compatible) =>
        description.Contains("NDIS based Internet Sharing", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("RNDIS", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("NCM", StringComparison.OrdinalIgnoreCase) ||
        service.Contains("rndis", StringComparison.OrdinalIgnoreCase) ||
        service.Contains("usbncm", StringComparison.OrdinalIgnoreCase) ||
        compatible.Any(value => value.EndsWith("&Class_02&SubClass_0d", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith("&Class_e0&SubClass_01&Prot_03", StringComparison.OrdinalIgnoreCase));

    private static string PhysicalDevice(string id)
    {
        var current = id;
        if (CM_Locate_DevNodeW(out var node, current, 0) != 0)
            return current;
        for (var level = 0; level < 8; level++)
        {
            var pieces = current.Split('\\');
            if (pieces.Length == 3 && !pieces[1].Contains("&MI_", StringComparison.OrdinalIgnoreCase))
                return current;
            var buffer = new StringBuilder(200);
            if (CM_Get_Parent(out node, node, 0) != 0 ||
                CM_Get_Device_IDW(node, buffer, buffer.Capacity, 0) != 0 ||
                !buffer.ToString().StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase))
                break;
            current = buffer.ToString();
        }
        return current;
    }

    private static bool IsUsableV4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
            return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] is > 0 and < 224 && !(bytes[0] == 169 && bytes[1] == 254);
    }

    private static bool SameSubnet(IPAddress address, IPAddress gateway, int prefix)
    {
        if (prefix is <= 0 or > 32)
            return false;
        var mask = uint.MaxValue << (32 - prefix);
        var ip = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());
        var router = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(gateway.GetAddressBytes());
        return (ip & mask) == (router & mask);
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_IDW(uint node, StringBuilder buffer, int length, uint flags);
}
