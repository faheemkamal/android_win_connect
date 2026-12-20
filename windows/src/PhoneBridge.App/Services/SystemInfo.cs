using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PhoneBridge.App.Services;

public static class SystemInfo
{
    /// <summary>The PC's Bluetooth radio address as "AA:BB:CC:DD:EE:FF", or null without Bluetooth.</summary>
    public static async Task<string?> GetBluetoothAddressAsync()
    {
        try
        {
            var adapter = await Windows.Devices.Bluetooth.BluetoothAdapter.GetDefaultAsync();
            if (adapter is null) return null;
            ulong address = adapter.BluetoothAddress;
            return string.Join(":", Enumerable.Range(0, 6).Select(i => ((address >> (8 * (5 - i))) & 0xFF).ToString("X2")));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>IPv4 addresses a phone could use to reach this PC, Wi-Fi and Ethernet first.</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        static bool IsVirtual(NetworkInterface n) =>
            n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            || n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            || n.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase)
            || n.Description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
            || n.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase);

        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .OrderBy(n => IsVirtual(n) ? 2 : n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                .Select(a => a.Address.ToString())
                .Distinct()
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}
