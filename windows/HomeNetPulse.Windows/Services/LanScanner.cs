using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    /// A device seen on the local network.
    public sealed class LANDevice
    {
        public string IP;
        public string MAC;
        public string HostName;
        /// Friendly kinds from Bonjour, e.g. "AirPlay", "HomeKit", "Printer".
        public List<string> Services = new List<string>();
        public double? LatencyMs;
        public DateTime LastSeen = DateTime.Now;

        public LANDevice(string ip) { IP = ip; }

        /// Phones and computers often use a randomized ("private") Wi-Fi address.
        public bool IsPrivateMAC
        {
            get
            {
                var first = MAC?.Split(':').FirstOrDefault();
                if (first == null) return false;
                try { return (Convert.ToByte(first, 16) & 0x02) != 0; } catch { return false; }
            }
        }

        /// From the MAC prefix; null for private addresses.
        public string Manufacturer => Manufacturers.Name(MAC);

        public uint SortKey => IPAddress.TryParse(IP, out var a) ? Pinger.ToUInt(a) : uint.MaxValue;
    }

    /// MAC prefix → manufacturer, from the bundled manuf.tsv (Wireshark's copy of the IEEE registry).
    public static class Manufacturers
    {
        static readonly Lazy<Dictionary<string, string>> Table = new Lazy<Dictionary<string, string>>(() =>
        {
            var dict = new Dictionary<string, string>(60000);
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("manuf.tsv"))
                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.StartsWith("#")) continue;
                        int tab = line.IndexOf('\t');
                        if (tab > 0) dict[line.Substring(0, tab)] = line.Substring(tab + 1);
                    }
                }
            }
            catch { }
            return dict;
        });

        /// Manufacturer for a MAC like "88:1f:a1:28:58:6b". Randomized (private) addresses have none.
        public static string Name(string mac)
        {
            if (mac == null) return null;
            var hex = mac.Replace(":", "").Replace("-", "").ToUpperInvariant();
            if (hex.Length != 12) return null;
            try { if ((Convert.ToByte(hex.Substring(0, 2), 16) & 0x02) != 0) return null; } catch { return null; }
            // Most specific block first: /36 (MA-S), /28 (MA-M), /24 (MA-L)
            foreach (var digits in new[] { 9, 7, 6 })
                if (Table.Value.TryGetValue(hex.Substring(0, digits), out var n)) return n;
            return null;
        }

        /// Load the table off the UI thread ahead of the first lookup.
        public static Task Preload() => Task.Run(() => Table.Value.Count);
    }

    public static class LANScanner
    {
        /// Ping every address (which also fills the ARP cache), then merge ARP entries and look up names.
        public static async Task<List<LANDevice>> Scan(LocalInterface iface, Action<double> progress = null)
        {
            await Manufacturers.Preload().ConfigureAwait(false);
            var found = new Dictionary<string, LANDevice>();
            var hosts = iface.Hosts;
            const int batch = 48;
            int done = 0;
            for (int start = 0; start < hosts.Count; start += batch)
            {
                var slice = hosts.Skip(start).Take(batch).ToList();
                var results = await Task.WhenAll(slice.Select(h => Pinger.Ping(h, 1, 0.8))).ConfigureAwait(false);
                foreach (var r in results.Where(r => r.Received > 0))
                    found[r.Host] = new LANDevice(r.Host) { LatencyMs = r.AvgMs };
                done += slice.Count;
                progress?.Invoke((double)done / hosts.Count);
            }

            // Devices that ignore ping still answer ARP; Windows' neighbour cache has them now.
            var hostSet = new HashSet<string>(hosts);
            foreach (var kv in NetInfo.ArpTable())
            {
                if (!hostSet.Contains(kv.Key)) continue;
                if (!found.TryGetValue(kv.Key, out var d)) found[kv.Key] = d = new LANDevice(kv.Key);
                d.MAC = kv.Value;
            }
            // Ourselves
            if (!found.TryGetValue(iface.IP, out var me)) found[iface.IP] = me = new LANDevice(iface.IP) { LatencyMs = 0 };
            me.MAC = iface.MAC;

            // Names: ask each device directly over unicast mDNS (friendly names like "Kristen's iPad"),
            // then browse Bonjour, then reverse DNS / NetBIOS.
            var direct = await Task.WhenAll(found.Keys.ToList().Select(async ip =>
            {
                // Retry once with a longer wait for slow (sleepy) responders.
                var a = await UnicastMDNS.Query(ip).ConfigureAwait(false) ?? await UnicastMDNS.Query(ip, 2.5).ConfigureAwait(false);
                return (ip, a);
            })).ConfigureAwait(false);
            foreach (var (ip, a) in direct)
            {
                if (a == null) continue;
                if (BonjourNamer.BestName(a) is string name) found[ip].HostName = name;
                found[ip].Services = BonjourNamer.Kinds(a.ServiceTypes);
            }
            var bonjour = await BonjourNamer.Discover(hostSet).ConfigureAwait(false);
            foreach (var kv in bonjour)
            {
                if (!found.TryGetValue(kv.Key, out var d)) found[kv.Key] = d = new LANDevice(kv.Key);
                if (d.HostName == null) d.HostName = kv.Value.Name;
                foreach (var k in kv.Value.Kinds) if (!d.Services.Contains(k)) d.Services.Add(k);
            }
            var unnamed = found.Values.Where(d => d.HostName == null).Select(d => d.IP).ToList();
            var names = await Task.WhenAll(unnamed.Select(async ip => (ip, await ReverseName(ip).ConfigureAwait(false)))).ConfigureAwait(false);
            foreach (var (ip, name) in names) if (name != null) found[ip].HostName = name;
            return found.Values.OrderBy(d => d.SortKey).ToList();
        }

        /// Reverse DNS (and, on Windows, NetBIOS / LLMNR) name for an address.
        public static Task<string> ReverseName(string ip, double timeout = 2.5)
        {
            var lookup = Task.Run(async () =>
            {
                try
                {
                    var entry = await Dns.GetHostEntryAsync(IPAddress.Parse(ip)).ConfigureAwait(false);
                    var n = entry.HostName ?? "";
                    foreach (var suffix in new[] { ".local.", ".local", "." })
                        if (n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - suffix.Length);
                    return n.Length > 0 && n != ip ? n : null;
                }
                catch { return null; }
            });
            return lookup.WithTimeout(TimeSpan.FromSeconds(timeout), null);
        }
    }

    /// Finds friendly device names by browsing common Bonjour services and resolving them to IPv4 addresses.
    public static class BonjourNamer
    {
        /// Service type → (friendly kind, name priority; lower wins).
        public static readonly (string Type, string Kind, int Priority)[] ServiceTypes = {
            ("_companion-link._tcp", "Apple device", 0),
            ("_airplay._tcp", "AirPlay", 1),
            ("_raop._tcp", "AirPlay audio", 2),
            ("_googlecast._tcp", "Chromecast", 1),
            ("_hap._tcp", "HomeKit", 1),
            ("_sonos._tcp", "Sonos", 1),
            ("_spotify-connect._tcp", "Spotify Connect", 3),
            ("_ipp._tcp", "Printer", 1),
            ("_printer._tcp", "Printer", 2),
            ("_smb._tcp", "File sharing", 2),
            ("_ssh._tcp", "SSH", 4),
            ("_http._tcp", "Web", 5),
            ("_matter._tcp", "Matter", 3),
            ("_amzn-wplay._tcp", "Amazon", 3),
            ("_airport._tcp", "AirPort", 0),
        };

        public sealed class Info { public string Name; public List<string> Kinds = new List<string>(); public int Priority; }

        /// Friendly kinds for advertised service types, in priority order, deduplicated.
        public static List<string> Kinds(List<string> types)
        {
            var output = new List<string>();
            foreach (var t in ServiceTypes)
                if (types.Contains(t.Type) && !output.Contains(t.Kind)) output.Add(t.Kind);
            return output;
        }

        /// Best label from a unicast mDNS answer: a service instance name, else the host name.
        public static string BestName(UnicastMDNS.Answer a)
        {
            foreach (var type in UnicastMDNS.NamingTypes)
            {
                if (a.Instances.TryGetValue(type, out var list) && list.Count > 0)
                {
                    var clean = CleanName(list[0]);
                    if (!IsOpaque(clean) && clean.Length > 0) return clean;
                }
            }
            var host = a.HostName;
            if (host == null) return null;
            foreach (var suffix in new[] { ".local", "." })
                if (host.EndsWith(suffix)) host = host.Substring(0, host.Length - suffix.Length);
            // "Kristen-iPad-Mini" → "Kristen iPad Mini"
            if (IsOpaque(host)) return null;
            host = CleanName(host.Replace("-", " "));
            return host.Length == 0 ? null : host;
        }

        public static async Task<Dictionary<string, Info>> Discover(HashSet<string> hosts, double seconds = 3.5)
        {
            var services = await MdnsBrowser.Browse(ServiceTypes.Select(t => t.Type), seconds).ConfigureAwait(false);
            var byIP = new Dictionary<string, Info>();
            foreach (var svc in services)
            {
                var ip = svc.IPv4;
                if (ip == null && svc.Target != null) ip = (await Pinger.ResolveIPv4(svc.Target.TrimEnd('.')).ConfigureAwait(false))?.ToString();
                if (ip == null || !hosts.Contains(ip)) continue;
                var meta = ServiceTypes.First(t => t.Type == svc.Type);
                var clean = CleanName(svc.Name);
                // Opaque IDs only name a device when nothing better is found.
                var name = IsOpaque(clean) ? meta.Kind + " device" : clean;
                var prio = IsOpaque(clean) ? 9 : meta.Priority;
                if (!byIP.TryGetValue(ip, out var info)) byIP[ip] = info = new Info { Name = name, Priority = prio };
                if (prio < info.Priority) { info.Name = name; info.Priority = prio; }
                if (!info.Kinds.Contains(meta.Kind)) info.Kinds.Add(meta.Kind);
            }
            return byIP;
        }

        /// "AA1122BBCC@Living Room" (RAOP) → "Living Room"; drop typographic quirks.
        public static string CleanName(string name)
        {
            var n = name;
            int at = n.IndexOf('@');
            if (at >= 0) n = n.Substring(at + 1);
            // Chromecast-style "Model-<32 hex id>" → "Model"
            n = Regex.Replace(n, "-[0-9a-fA-F]{32}$", "");
            // "iRobot 381488D5B4AE…" / "hubv2 0d052a83…" → drop trailing hex IDs
            n = Regex.Replace(n, "[ _-][0-9a-fA-F]{12,}$", "");
            return n.Trim();
        }

        /// Names that are just hex identifiers (e.g. Matter) aren't useful labels.
        public static bool IsOpaque(string name) => Regex.IsMatch(name, "^[0-9A-Fa-f-]{12,}$");
    }
}
