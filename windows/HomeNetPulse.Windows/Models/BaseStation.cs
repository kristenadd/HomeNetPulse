using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    /// An Apple AirPort base station discovered via Bonjour (`_airport._tcp`).
    public sealed class BaseStation
    {
        public string Name;
        public string HostName;
        public Dictionary<string, string> Txt = new Dictionary<string, string>();
        public string IPAddress;
        public double? AdminPortLatencyMs;
        public string AdminPortError;
        public PingResult Ping;
        public DateTime LastSeen = DateTime.Now;

        public BaseStation(string name, Dictionary<string, string> txt = null) { Name = name; if (txt != null) Txt = txt; }

        public string Id => Name;
        public BaseStation Clone()
        {
            var c = (BaseStation)MemberwiseClone();
            c.Txt = new Dictionary<string, string>(Txt);
            return c;
        }

        string T(string key) => Txt.TryGetValue(key, out var v) ? v : null;

        /// Ethernet MAC address, normalized to `aa:bb:cc:dd:ee:ff`.
        public string EthernetMAC => T("waMA") is string m ? NormalizeMAC(m) : null;
        public string WirelessMAC => T("raMA") is string m ? NormalizeMAC(m) : null;
        public string Firmware => T("syVs");
        public string NetworkName => T("raNm");
        public string Channel5 => T("raCh");
        public string Channel24 => T("rCh2");
        public string ModelCode => T("syAP");
        public string StatusFlags => T("syFl");

        public string ModelName => ModelCode switch
        {
            "102" => "AirPort Express (802.11g)",
            "104" => "AirPort Extreme (802.11g)",
            "108" => "AirPort Extreme (802.11n)",
            "109" => "Time Capsule (802.11n)",
            "113" => "Time Capsule (802.11n)",
            "114" => "AirPort Extreme (802.11n)",
            "115" => "AirPort Express (802.11n)",
            "116" => "Time Capsule (802.11n)",
            "117" => "AirPort Extreme (802.11n)",
            "119" => "AirPort Time Capsule (802.11ac)",
            "120" => "AirPort Extreme (802.11ac)",
            null => "AirPort",
            var code => $"AirPort (model {code})",
        };

        public Health Health
        {
            get
            {
                if (Ping != null && Ping.Received > 0) return Ping.Health;
                if (AdminPortLatencyMs != null) return Health.Degraded;   // admin port reachable but ICMP failing
                if (Ping != null || AdminPortError != null) return Health.Down;
                return Health.Unknown;
            }
        }

        /// How an extender reaches the main router, inferred from the radio channels in Bonjour.
        /// A wireless extender joins the main router's network on one radio, so that radio must share
        /// the router's channel. No shared channel on either band means the link must be Ethernet.
        /// How an extender reaches the main router. Confirmed when the AirPorts' own Wi-Fi client lists
        /// could be read (a wireless extender is a Wi-Fi client of the AirPort it extends); otherwise
        /// inferred from the radio channels in Bonjour.
        public sealed class Backhaul : IEquatable<Backhaul>
        {
            public bool IsEthernet;
            public bool IsConfirmed;
            public string Band;          // possibly wireless / wireless
            public string Via;           // wireless: the AirPort it's connected to
            public int? Rssi, RateMbps;  // wireless
            public List<string> Checked; // confirmed Ethernet: the AirPorts whose client lists were read

            public static Backhaul Ethernet => new Backhaul { IsEthernet = true };
            public static Backhaul PossiblyWireless(string band) => new Backhaul { Band = band };
            public static Backhaul ConfirmedEthernet(List<string> checkedNames) => new Backhaul { IsEthernet = true, IsConfirmed = true, Checked = checkedNames };
            public static Backhaul Wireless(string via, string band, int? rssi, int? rate) =>
                new Backhaul { IsConfirmed = true, Via = via, Band = band, Rssi = rssi, RateMbps = rate };

            public string Label
            {
                get
                {
                    if (IsEthernet) return "Ethernet";
                    if (!IsConfirmed) return "Possibly wireless";
                    var details = new[] { Band, Rssi is int r ? r.Inv() + " dBm" : null, RateMbps is int m ? m.Inv() + " Mbps" : null }.JoinNonEmpty(", ");
                    return details.Length > 0 ? $"Wireless ({details})" : "Wireless";
                }
            }

            public string Explanation
            {
                get
                {
                    if (IsEthernet && IsConfirmed) return $"Confirmed: it isn't connected to the Wi-Fi of {List(Checked)}, so its link is wired.";
                    if (IsEthernet) return "Neither radio shares a channel with the main router, so it can't be extending wirelessly.";
                    if (IsConfirmed)
                        return $"Confirmed: it's connected to {Via}'s Wi-Fi." + (Rssi is int r && r <= AirPortStatus.WeakSignal
                            ? " The signal is weak, which slows everything connected through it." : "");
                    return $"Its {Band} radio is on the main router's channel. That's needed to extend wirelessly, but a wired station can match by chance. Add the AirPort password in Settings to confirm.";
                }
            }

            static string List(List<string> names)
            {
                if (names == null || names.Count == 0) return "the other AirPorts";
                if (names.Count == 1) return names[0];
                if (names.Count == 2) return $"{names[0]} or {names[1]}";
                return string.Join(", ", names.Take(names.Count - 1)) + ", or " + names.Last();
            }

            public bool Equals(Backhaul o) => o != null && o.IsEthernet == IsEthernet && o.IsConfirmed == IsConfirmed && o.Band == Band
                && o.Via == Via && o.Rssi == Rssi && o.RateMbps == RateMbps
                && string.Join("|", o.Checked ?? new List<string>()) == string.Join("|", Checked ?? new List<string>());
            public override bool Equals(object o) => Equals(o as Backhaul);
            public override int GetHashCode() => (IsEthernet, IsConfirmed, Band, Via).GetHashCode();
            public override string ToString() => Label;
        }

        /// Its radio MACs (raMA, raM2), for spotting it in another AirPort's Wi-Fi client list.
        public List<string> RadioMACs => new[] { T("raMA"), T("raM2") }.Where(m => m != null).Select(NormalizeMAC).ToList();

        /// Whether a Wi-Fi client MAC is this base station: one of its own addresses, or the same first
        /// five bytes as one of its radios (each radio's interfaces differ only in the last byte).
        public bool IsClient(string mac)
        {
            var m = NormalizeMAC(mac ?? "");
            if (m == EthernetMAC || RadioMACs.Contains(m)) return true;
            var prefix = string.Join(":", m.Split(':').Take(5));
            return m.Split(':').Length == 6 && RadioMACs.Any(r => string.Join(":", r.Split(':').Take(5)) == prefix);
        }

        public Backhaul BackhaulTo(BaseStation main)
        {
            if (main.Id == Id) return null;
            var pairs = new[] { ("5 GHz", Channel5, main.Channel5), ("2.4 GHz", Channel24, main.Channel24) };
            if (!pairs.Any(p => p.Item2 != null && p.Item3 != null)) return null;
            foreach (var p in pairs)
                if (p.Item2 != null && p.Item2 == p.Item3) return Backhaul.PossiblyWireless(p.Item1);
            return Backhaul.Ethernet;
        }

        public static string NormalizeMAC(string raw) => raw.Replace("-", ":").ToLowerInvariant();
    }

    /// Discovers AirPort base stations on the local network with Bonjour and probes them.
    public sealed class AirPortBrowser
    {
        readonly Dictionary<string, BaseStation> _results = new Dictionary<string, BaseStation>();
        readonly Dictionary<string, int> _misses = new Dictionary<string, int>();
        bool _browsing;
        public Action<List<BaseStation>> OnChange;
        public Action<string> OnError;

        public List<BaseStation> Sorted =>
            _results.Values.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// One Bonjour browse round. Runs on the UI thread between awaits.
        public async Task Browse(double seconds = 3)
        {
            if (_browsing) return;
            _browsing = true;
            try
            {
                List<MdnsService> found;
                try { found = await MdnsBrowser.Browse(new[] { "_airport._tcp" }, seconds); }
                catch (Exception e) { OnError?.Invoke("Bonjour browse failed: " + e.Message); return; }
                var seen = new HashSet<string>();
                foreach (var svc in found)
                {
                    seen.Add(svc.Name);
                    var txt = new Dictionary<string, string>();
                    // AirPort TXT records pack everything into one comma-separated entry.
                    foreach (var entry in svc.Txt)
                    {
                        if (entry.Contains(",")) foreach (var kv in ParseCSV(entry)) txt[kv.Key] = kv.Value;
                        else
                        {
                            int eq = entry.IndexOf('=');
                            if (eq > 0) txt[entry.Substring(0, eq)] = entry.Substring(eq + 1);
                            else txt[entry] = "";
                        }
                    }
                    if (!_results.TryGetValue(svc.Name, out var station)) station = new BaseStation(svc.Name);
                    else station = station.Clone();
                    if (txt.Count > 0) station.Txt = txt;
                    if (svc.Target != null) station.HostName = svc.Target;
                    if (svc.IPv4 != null) station.IPAddress = svc.IPv4;
                    station.LastSeen = DateTime.Now;
                    _results[svc.Name] = station;
                    _misses[svc.Name] = 0;
                }
                // mDNS is lossy: drop a station only after it has been missing from three browses in a row.
                foreach (var key in _results.Keys.ToList())
                {
                    if (seen.Contains(key)) continue;
                    _misses[key] = (_misses.TryGetValue(key, out var n) ? n : 0) + 1;
                    if (_misses[key] >= 3) { _results.Remove(key); _misses.Remove(key); }
                }
                OnChange?.Invoke(Sorted);
            }
            finally { _browsing = false; }
        }

        /// Check each station's admin port (5009), then ICMP ping it.
        public async Task ProbeAll(int pingCount = 4)
        {
            var probed = await Task.WhenAll(_results.Values.Select(s => Probe(s.Clone(), pingCount)));
            foreach (var s in probed) if (_results.ContainsKey(s.Name)) _results[s.Name] = s;
            OnChange?.Invoke(Sorted);
        }

        public static async Task<BaseStation> Probe(BaseStation s, int pingCount)
        {
            if (s.IPAddress == null && s.HostName != null)
            {
                // Windows resolves .local names through its own mDNS resolver.
                var ip = await Pinger.ResolveIPv4(s.HostName.TrimEnd('.')).ConfigureAwait(false);
                if (ip != null) s.IPAddress = ip.ToString();
            }
            if (s.IPAddress == null)
            {
                s.AdminPortLatencyMs = null;
                s.AdminPortError = "Could not resolve the base station's address";
                return s;
            }
            var (latency, error) = await Connect(s.IPAddress, 5009).ConfigureAwait(false);
            s.AdminPortLatencyMs = latency;
            s.AdminPortError = error;
            s.Ping = await Pinger.Ping(s.IPAddress, pingCount).ConfigureAwait(false);
            return s;
        }

        public static async Task<(double?, string)> Connect(string ip, int port, double timeout = 4)
        {
            using (var tcp = new TcpClient(AddressFamily.InterNetwork))
            {
                var sw = Stopwatch.StartNew();
                var connect = tcp.ConnectAsync(ip, port);
                var done = await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(timeout))).ConfigureAwait(false);
                if (done != connect) { _ = connect.ContinueWith(t => { _ = t.Exception; }); return (null, "Timed out"); }
                try { await connect.ConfigureAwait(false); return (sw.Elapsed.TotalMilliseconds, null); }
                catch (SocketException e) { return (null, e.SocketErrorCode == SocketError.ConnectionRefused ? "Connection refused" : e.Message); }
                catch (Exception e) { return (null, e.Message); }
            }
        }

        public static Dictionary<string, string> ParseCSV(string s)
        {
            var output = new Dictionary<string, string>();
            foreach (var pair in s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) output[pair.Substring(0, eq)] = pair.Substring(eq + 1);
            }
            return output;
        }
    }
}
