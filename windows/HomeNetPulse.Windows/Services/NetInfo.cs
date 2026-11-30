using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HomeNetPulse
{
    /// This device's address on the LAN.
    public sealed class LocalInterface
    {
        public string Name;
        public string IP;
        public string Netmask;
        public string MAC;
        public string Gateway;
        public List<string> DnsServers = new List<string>();
        public List<string> Hosts = new List<string>();
        public bool IsWiFi;

        public string Cidr
        {
            get
            {
                uint mask = Pinger.ToUInt(IPAddress.Parse(Netmask)), ip = Pinger.ToUInt(IPAddress.Parse(IP));
                int bits = 0; for (uint m = mask; m != 0; m <<= 1) bits++;
                return $"{Pinger.FromUInt(ip & mask)}/{bits}";
            }
        }
    }

    /// Windows network facts: the LAN interface, its default gateway, DNS servers and the ARP table.
    public static class NetInfo
    {
        [DllImport("iphlpapi.dll")]
        static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

        [DllImport("iphlpapi.dll")]
        static extern int GetIpNetTable(IntPtr table, ref int size, bool order);

        static int BestIfIndex()
        {
            // 8.8.8.8 in network byte order; any internet address picks the default route's interface.
            return GetBestInterface(0x08080808, out var idx) == 0 ? (int)idx : -1;
        }

        static bool IsLanType(NetworkInterfaceType t) =>
            t == NetworkInterfaceType.Wireless80211 || t == NetworkInterfaceType.Ethernet || t == NetworkInterfaceType.GigabitEthernet
            || t == NetworkInterfaceType.FastEthernetT || t == NetworkInterfaceType.FastEthernetFx || t == NetworkInterfaceType.Ethernet3Megabit;

        static bool LooksVirtual(NetworkInterface ni)
        {
            var d = (ni.Description + " " + ni.Name).ToLowerInvariant();
            return new[] { "hyper-v", "vethernet", "virtualbox", "vmware", "wsl", "tap-", "wintun", "wireguard", "vpn", "loopback", "bluetooth" }
                .Any(d.Contains);
        }

        /// The Wi-Fi or Ethernet interface carrying the default route, with the host addresses on
        /// its subnet (capped at a /22). Never VPN, virtual or cellular adapters.
        public static LocalInterface LocalInterface()
        {
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); } catch { return null; }
            int best = BestIfIndex();
            var candidates = new List<(NetworkInterface ni, IPInterfaceProperties props, UnicastIPAddressInformation addr, string gw, int index)>();
            foreach (var ni in all)
            {
                if (ni.OperationalStatus != OperationalStatus.Up || !IsLanType(ni.NetworkInterfaceType) || LooksVirtual(ni)) continue;
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); } catch { continue; }
                var addr = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork
                    && !u.Address.ToString().StartsWith("169.254.") && u.IPv4Mask != null);
                if (addr == null) continue;
                var gw = props.GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))?.ToString();
                int index = -1;
                try { index = props.GetIPv4Properties()?.Index ?? -1; } catch { }
                candidates.Add((ni, props, addr, gw, index));
            }
            var c = candidates.FirstOrDefault(x => x.index == best && x.gw != null);
            if (c.ni == null) c = candidates.FirstOrDefault(x => x.gw != null && x.ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            if (c.ni == null) c = candidates.FirstOrDefault(x => x.gw != null);
            if (c.ni == null) return null;

            uint ip = Pinger.ToUInt(c.addr.Address), realMask = Pinger.ToUInt(c.addr.IPv4Mask);
            uint mask = realMask;
            int bits = 0; for (uint m = mask; m != 0; m <<= 1) bits++;
            if (bits < 22) mask = 0xFFFFFC00;   // don't sweep huge networks
            uint net = ip & mask, broadcast = net | ~mask;
            if (broadcast <= net + 1) return null;   // /31 and /32 have no host range
            var hosts = new List<string>();
            for (uint h = net + 1; h < broadcast; h++) hosts.Add(Pinger.FromUInt(h));

            var macBytes = c.ni.GetPhysicalAddress().GetAddressBytes();
            return new LocalInterface
            {
                Name = c.ni.Name,
                IP = c.addr.Address.ToString(),
                Netmask = c.addr.IPv4Mask.ToString(),
                MAC = macBytes.Length == 6 ? string.Join(":", macBytes.Select(b => b.ToString("x2"))) : null,
                Gateway = c.gw,
                DnsServers = c.props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).Distinct().ToList(),
                Hosts = hosts,
                IsWiFi = c.ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
            };
        }

        /// This device's IPv4 default gateway, used to work out which AirPort is the main router.
        public static string DefaultGateway() => LocalInterface()?.Gateway;

        /// The DNS servers this device is configured to use (DHCP, manual, VPN…), IPv4 only.
        public static List<string> SystemDNS()
        {
            var list = new List<string>(LocalInterface()?.DnsServers ?? new List<string>());
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = ni.GetIPProperties();
                    if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
                    foreach (var a in props.DnsAddresses)
                        if (a.AddressFamily == AddressFamily.InterNetwork && !list.Contains(a.ToString())) list.Add(a.ToString());
                }
            }
            catch { }
            return list;
        }

        /// IPv4 → MAC from Windows' neighbour (ARP) cache. Unlike macOS, any process may read it.
        public static Dictionary<string, string> ArpTable()
        {
            var output = new Dictionary<string, string>();
            int size = 0;
            GetIpNetTable(IntPtr.Zero, ref size, false);
            if (size <= 0) return output;
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpNetTable(buf, ref size, false) != 0) return output;
                int count = Marshal.ReadInt32(buf);
                // MIB_IPNETROW: index, physAddrLen, physAddr[8], addr, type = 24 bytes.
                for (int i = 0; i < count; i++)
                {
                    var row = buf + 4 + i * 24;
                    int len = Marshal.ReadInt32(row, 4);
                    int type = Marshal.ReadInt32(row, 20);
                    if (len != 6 || type == 2) continue;   // 2 = invalid
                    var mac = new byte[6];
                    Marshal.Copy(row + 8, mac, 0, 6);
                    var macText = string.Join(":", mac.Select(b => b.ToString("x2")));
                    if (macText == "ff:ff:ff:ff:ff:ff" || macText == "00:00:00:00:00:00" || macText.StartsWith("01:00:5e")) continue;
                    var ip = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 16))).ToString();
                    output[ip] = macText;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return output;
        }
    }

    /// Tracks whether this PC is on a Wi-Fi or wired network. HomeNet Pulse only makes sense there.
    public sealed class LocalNetworkMonitor
    {
        public Action<bool> OnChange;
        public bool? IsOnLocalNetwork { get; private set; }
        Dispatcher _dispatcher;
        DispatcherTimer _debounce;

        public void Start()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Evaluate(); };
            NetworkChange.NetworkAddressChanged += (s, e) => Schedule();
            NetworkChange.NetworkAvailabilityChanged += (s, e) => Schedule();
            Evaluate();
        }

        void Schedule() => _dispatcher.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); }));

        void Evaluate()
        {
            bool local = NetInfo.LocalInterface() != null;
            if (IsOnLocalNetwork == local) return;
            IsOnLocalNetwork = local;
            OnChange?.Invoke(local);
        }
    }
}
