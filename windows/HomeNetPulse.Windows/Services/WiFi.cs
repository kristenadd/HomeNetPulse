using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    public enum WiFiBand { Ghz24, Ghz5, Ghz6 }

    /// This PC's current Wi-Fi association.
    public sealed class WiFiStatus
    {
        public string SSID;
        public string BSSID;
        public int? Channel;
        public WiFiBand? Band;
        public int? ChannelWidthMHz;
        public int? RSSI;            // dBm
        public int? Noise;           // dBm (Windows doesn't report it)
        public double? TxRateMbps;
        public double? SignalFraction;   // 0…1, Windows' signal quality

        public static string BandText(WiFiBand? b) => b switch
        {
            WiFiBand.Ghz24 => "2.4 GHz",
            WiFiBand.Ghz5 => "5 GHz",
            WiFiBand.Ghz6 => "6 GHz",
            _ => null,
        };

        public int? SNR => RSSI != null && Noise != null ? RSSI - Noise : null;

        public string SignalQuality
        {
            get
            {
                if (RSSI is int r) return r >= -60 ? "Excellent" : r >= -67 ? "Good" : r >= -75 ? "Fair" : "Poor";
                if (SignalFraction is double f) return f > 0.75 ? "Excellent" : f > 0.5 ? "Good" : f > 0.25 ? "Fair" : "Poor";
                return null;
            }
        }

        /// 0…4 bars for the signal glyph.
        public int Bars
        {
            get
            {
                if (RSSI is int r) return r >= -60 ? 4 : r >= -67 ? 3 : r >= -75 ? 2 : 1;
                if (SignalFraction is double f) return Math.Max(1, (int)Math.Ceiling(f * 4));
                return 0;
            }
        }

        public string SignalText
        {
            get
            {
                if (RSSI is int r) return $"{r} dBm".Replace("-", "−");
                if (SignalFraction is double f) return (f * 100).F(0) + "%";
                return null;
            }
        }

        /// Centre frequency of the current channel.
        public int? FrequencyMHz
        {
            get
            {
                if (!(Channel is int ch)) return null;
                return Band switch
                {
                    WiFiBand.Ghz24 => ch == 14 ? 2484 : 2407 + 5 * ch,
                    WiFiBand.Ghz5 => 5000 + 5 * ch,
                    WiFiBand.Ghz6 => 5950 + 5 * ch,
                    _ => (int?)null,
                };
            }
        }

        /// e.g. "5 GHz · 5560 MHz"
        public string FrequencyText =>
            Band == null ? null : new[] { BandText(Band), FrequencyMHz is int f ? $"{f} MHz" : null }.JoinNonEmpty(" · ");

        /// Short summary for badges: "5 GHz · −37 dBm"
        public string BadgeText => new[] { BandText(Band), SignalText }.JoinNonEmpty(" · ");

        public string ChannelText => Channel is int ch ? new[] { BandText(Band), $"channel {ch}" }.JoinNonEmpty(" ") : null;
    }

    /// Reads the Wi-Fi connection through the Native Wifi API (wlanapi.dll).
    /// Windows 11 24H2 and later only reveal the network name and access point address to desktop
    /// apps that Location Services allows; `AccessDenied` reports when it has been refused.
    public static class WiFiReader
    {
        public static bool AccessDenied { get; private set; }
        public static bool HasWiFiAdapter { get; private set; }

        public static Task<WiFiStatus> Current() => Task.Run(() =>
        {
            try { return Read(); }
            catch { return null; }
        });

        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr valueType);
        [DllImport("wlanapi.dll")] static extern int WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr mem);

        const int OpcodeCurrentConnection = 7, OpcodeChannelNumber = 8, OpcodeRssi = 0x10000102;
        const int ErrorAccessDenied = 5;

        static WiFiStatus Read()
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out var handle) != 0) { HasWiFiAdapter = false; return null; }
            try
            {
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out var list) != 0) return null;
                var guids = new List<(Guid, int)>();
                try
                {
                    int n = Marshal.ReadInt32(list);
                    // WLAN_INTERFACE_INFO: GUID (16) + WCHAR[256] (512) + state (4) = 532 bytes, after an 8-byte header.
                    for (int i = 0; i < n; i++)
                    {
                        var item = list + 8 + i * 532;
                        var g = (Guid)Marshal.PtrToStructure(item, typeof(Guid));
                        int state = Marshal.ReadInt32(item, 16 + 512);
                        guids.Add((g, state));
                    }
                }
                finally { WlanFreeMemory(list); }
                HasWiFiAdapter = guids.Count > 0;
                foreach (var (g0, state) in guids)
                {
                    if (state != 1) continue;   // wlan_interface_state_connected
                    var g = g0;
                    var s = new WiFiStatus();
                    int rc = WlanQueryInterface(handle, ref g, OpcodeCurrentConnection, IntPtr.Zero, out _, out var data, IntPtr.Zero);
                    AccessDenied = rc == ErrorAccessDenied;
                    if (rc == 0)
                    {
                        try
                        {
                            const int assoc = 520;
                            int ssidLen = Math.Min(32, Marshal.ReadInt32(data, assoc));
                            var ssid = new byte[ssidLen];
                            Marshal.Copy(data + assoc + 4, ssid, 0, ssidLen);
                            s.SSID = Encoding.UTF8.GetString(ssid).NilIfEmpty();
                            var bssid = new byte[6];
                            Marshal.Copy(data + assoc + 40, bssid, 0, 6);
                            if (bssid.Any(b => b != 0)) s.BSSID = string.Join(":", bssid.Select(b => b.ToString("x2")));
                            int quality = Marshal.ReadInt32(data, assoc + 56);
                            s.SignalFraction = quality > 0 ? quality / 100.0 : (double?)null;
                            int txKbps = Marshal.ReadInt32(data, assoc + 64);
                            s.TxRateMbps = txKbps > 0 ? txKbps / 1000.0 : (double?)null;
                        }
                        finally { WlanFreeMemory(data); }
                    }
                    if (WlanQueryInterface(handle, ref g, OpcodeChannelNumber, IntPtr.Zero, out _, out var chData, IntPtr.Zero) == 0)
                    {
                        int ch = Marshal.ReadInt32(chData);
                        WlanFreeMemory(chData);
                        if (ch > 0) s.Channel = ch;
                    }
                    if (WlanQueryInterface(handle, ref g, OpcodeRssi, IntPtr.Zero, out _, out var rssiData, IntPtr.Zero) == 0)
                    {
                        int rssi = Marshal.ReadInt32(rssiData);
                        WlanFreeMemory(rssiData);
                        if (rssi < 0) s.RSSI = rssi;
                    }
                    // The band (6 GHz shares channel numbers with 2.4 GHz) comes from the access point's frequency.
                    if (s.BSSID != null) ReadBss(handle, g, s);
                    if (s.Band == null && s.Channel is int c) s.Band = c <= 14 ? WiFiBand.Ghz24 : WiFiBand.Ghz5;
                    if (s.Channel == null && s.RSSI == null && s.SSID == null) continue;
                    return s;
                }
                return null;
            }
            finally { WlanCloseHandle(handle, IntPtr.Zero); }
        }

        static void ReadBss(IntPtr handle, Guid g, WiFiStatus s)
        {
            if (WlanGetNetworkBssList(handle, ref g, IntPtr.Zero, 3, false, IntPtr.Zero, out var list) != 0) return;
            try
            {
                int n = Marshal.ReadInt32(list, 4);
                // WLAN_BSS_ENTRY is 360 bytes, after an 8-byte header.
                for (int i = 0; i < n; i++)
                {
                    var e = list + 8 + i * 360;
                    var mac = new byte[6];
                    Marshal.Copy(e + 40, mac, 0, 6);
                    if (string.Join(":", mac.Select(b => b.ToString("x2"))) != s.BSSID) continue;
                    int rssi = Marshal.ReadInt32(e, 56);
                    if (s.RSSI == null && rssi < 0) s.RSSI = rssi;
                    long khz = (uint)Marshal.ReadInt32(e, 92);
                    double ghz = khz / 1_000_000.0;
                    s.Band = ghz < 3 ? WiFiBand.Ghz24 : ghz < 5.93 ? WiFiBand.Ghz5 : WiFiBand.Ghz6;
                    break;
                }
            }
            finally { WlanFreeMemory(list); }
        }
    }

    /// How the connected base station was identified.
    public enum ConnectionMatch { BSSID, Channel }

    public static class ConnectionMatcher
    {
        public static string Label(this ConnectionMatch m) => m == ConnectionMatch.BSSID
            ? "matched by access point address (BSSID)" : "matched by Wi-Fi channel";

        /// AirPorts advertise radio MACs in raMA / raM2; each SSID's BSSID is that MAC or a nearby one.
        public static bool Matches(string bssid, BaseStation station)
        {
            var radios = new[] { "raMA", "raM2" }.Select(k => station.Txt.TryGetValue(k, out var v) ? BaseStation.NormalizeMAC(v) : null).Where(v => v != null);
            foreach (var radio in radios)
            {
                if (radio == bssid) return true;
                var a = radio.Split(':'); var b = bssid.Split(':');
                if (a.Length != 6 || b.Length != 6 || !a.Take(5).SequenceEqual(b.Take(5))) continue;
                try
                {
                    int x = Convert.ToInt32(a[5], 16), y = Convert.ToInt32(b[5], 16);
                    if (Math.Abs(x - y) <= 3) return true;
                }
                catch { }
            }
            return false;
        }

        public static (BaseStation, ConnectionMatch)? Match(WiFiStatus wifi, IList<BaseStation> stations)
        {
            if (wifi.BSSID != null)
            {
                var s = stations.FirstOrDefault(st => Matches(wifi.BSSID, st));
                if (s != null) return (s, ConnectionMatch.BSSID);
            }
            if (!(wifi.Channel is int c)) return null;
            var ch = c.Inv();
            var candidates = stations.Where(s => wifi.Band switch
            {
                WiFiBand.Ghz5 => s.Channel5 == ch,
                WiFiBand.Ghz24 => s.Channel24 == ch,
                _ => s.Channel5 == ch || s.Channel24 == ch,
            }).ToList();
            // Only trust a channel match when it is unambiguous.
            return candidates.Count == 1 ? (candidates[0], ConnectionMatch.Channel) : ((BaseStation, ConnectionMatch)?)null;
        }
    }
}
