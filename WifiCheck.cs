// AssetHub 2.9.7 - Wi-Fi signal strength. Only reads.
#nullable enable
using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace AssetHub
{
    public sealed class WifiInfo
    {
        public bool OnCable;                // Ethernet with a gateway
        public bool HasWifi, Connected, DetailsBlocked;
        public string Ssid = "";
        public int? SignalPercent;
        public int? Rssi;                   // dBm, closer to 0 is better
        public double RxMbps, TxMbps;

        public string Rating => SignalPercent switch
        {
            null => "", >= 80 => "Excellent", >= 60 => "Good", >= 40 => "Fair", >= 25 => "Weak", _ => "Very weak"
        };

        public string Summary
        {
            get
            {
                string wifi = !HasWifi ? "No Wi-Fi adapter found or Wi-Fi service is off"
                    : !Connected ? "Wi-Fi is not connected"
                    : SignalPercent == null ? "Wi-Fi is connected, but the signal could not be read. Turn on Location in Windows settings and try again"
                    : $"{(Ssid == "" ? "Wi-Fi" : Ssid)}: {SignalPercent}% ({Rating})"
                      + (Rssi != null ? $", {Rssi} dBm" : "")
                      + (RxMbps > 0 ? $", link {RxMbps:0} Mbps down / {TxMbps:0} Mbps up" : "");
                return OnCable ? "Using network cable. " + wifi : wifi;
            }
        }
    }

    public static class WifiCheck
    {
        public static WifiInfo Read()
        {
            var w = new WifiInfo();
            try
            {
                w.OnCable = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType is (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet) &&
                    !IsVirtual(n.Name + " " + n.Description) &&
                    n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)));
            }
            catch { }

            IntPtr client = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0) return w;
                if (WlanEnumInterfaces(client, IntPtr.Zero, out list) != 0) return w;
                int count = Marshal.ReadInt32(list);
                w.HasWifi = count > 0;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = list + 8 + i * 532;               // GUID 16 + name 512 + state 4
                    if (Marshal.ReadInt32(item, 528) != 1) continue; // 1 = connected
                    w.Connected = true;
                    var id = Marshal.PtrToStructure<Guid>(item);

                    // Signal in dBm
                    if (Query(client, id, 0x10000102, 4, p => w.Rssi = Marshal.ReadInt32(p)) == 0 && w.Rssi is < 0)
                        w.SignalPercent = FromRssi(w.Rssi.Value);
                    else w.Rssi = null;

                    // Name, quality and link speed. Newer Windows 11 can block this when Location is off.
                    uint err = Query(client, id, 7, 588, p => ReadConnection(p, w));
                    w.DetailsBlocked = err == 5;
                    break;
                }
            }
            catch { }
            finally
            {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (client != IntPtr.Zero) WlanCloseHandle(client, IntPtr.Zero);
            }
            return w;
        }

        // VPN and virtual machine adapters also say "Ethernet"
        private static bool IsVirtual(string name) =>
            new[] { "virtual", "vpn", "hyper-v", "vethernet", "fortinet", "tap-", "wintun", "vmware", "anyconnect" }
                .Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase));

        public static int FromRssi(int dbm) => Math.Max(0, Math.Min(100, 2 * (dbm + 100)));

        // WLAN_CONNECTION_ATTRIBUTES
        public static void ReadConnection(IntPtr p, WifiInfo w)
        {
            int len = Math.Max(0, Math.Min(32, Marshal.ReadInt32(p, 520)));
            var name = new byte[len];
            Marshal.Copy(p + 524, name, 0, len);
            w.Ssid = Encoding.UTF8.GetString(name);
            w.SignalPercent = Math.Max(0, Math.Min(100, Marshal.ReadInt32(p, 576)));
            w.RxMbps = (uint)Marshal.ReadInt32(p, 580) / 1000.0;
            w.TxMbps = (uint)Marshal.ReadInt32(p, 584) / 1000.0;
        }

        private static uint Query(IntPtr client, Guid id, int opcode, int minSize, Action<IntPtr> read)
        {
            IntPtr data = IntPtr.Zero;
            try
            {
                uint err = WlanQueryInterface(client, ref id, opcode, IntPtr.Zero, out int size, out data, IntPtr.Zero);
                if (err != 0) return err;
                if (data == IntPtr.Zero || size < minSize) return 13;
                read(data);
                return 0;
            }
            finally { if (data != IntPtr.Zero) WlanFreeMemory(data); }
        }

        [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, IntPtr r, out uint negotiated, out IntPtr client);
        [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr client, IntPtr r);
        [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr client, IntPtr r, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr client, ref Guid id, int opcode, IntPtr r, out int size, out IntPtr data, IntPtr type);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr p);
    }
}
