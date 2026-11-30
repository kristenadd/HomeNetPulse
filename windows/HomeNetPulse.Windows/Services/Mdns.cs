using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    /// Minimal unicast mDNS client: asks a device directly (UDP to its port 5353) for its
    /// host name and advertised services.
    public static class UnicastMDNS
    {
        public sealed class Answer
        {
            public string HostName;
            public List<string> ServiceTypes = new List<string>();                         // e.g. "_airplay._tcp"
            public Dictionary<string, List<string>> Instances = new Dictionary<string, List<string>>();  // type → instance names
        }

        /// Service types whose instance names make good device labels, best first.
        public static readonly string[] NamingTypes = {
            "_companion-link._tcp", "_airplay._tcp", "_raop._tcp", "_hap._tcp", "_sonos._tcp",
            "_ipp._tcp", "_printer._tcp", "_smb._tcp", "_spotify-connect._tcp", "_googlecast._tcp",
            "_airport._tcp", "_matter._tcp", "_http._tcp",
        };

        static readonly Random Rng = new Random();

        public static async Task<Answer> Query(string ip, double timeout = 1.2)
        {
            var parts = ip.Split('.');
            if (parts.Length != 4) return null;
            var reverse = string.Join(".", parts.Reverse()) + ".in-addr.arpa";
            // 1) host name + list of service types
            var first = await Exchange(ip, new[] { reverse, "_services._dns-sd._udp.local" }, timeout).ConfigureAwait(false);
            if (first == null) return null;
            var answer = new Answer();
            foreach (var (owner, target) in first)
            {
                if (owner.ToLowerInvariant() == reverse) answer.HostName = target;
                if (owner.ToLowerInvariant() == "_services._dns-sd._udp.local")
                {
                    var t = target.Replace(".local", "");
                    if (!answer.ServiceTypes.Contains(t)) answer.ServiceTypes.Add(t);
                }
            }
            // 2) instance names for the useful types it offers
            var wanted = NamingTypes.Where(t => answer.ServiceTypes.Contains(t)).ToList();
            if (wanted.Count > 0)
            {
                var second = await Exchange(ip, wanted.Select(t => t + ".local").ToArray(), timeout).ConfigureAwait(false);
                if (second != null)
                {
                    foreach (var (owner, target) in second)
                    {
                        var type = owner.Replace(".local", "");
                        if (!wanted.Contains(type)) continue;
                        // "Office TV._airplay._tcp.local" → "Office TV"
                        var suffix = "." + owner;
                        var instance = target.EndsWith(suffix) ? target.Substring(0, target.Length - suffix.Length) : target;
                        if (!answer.Instances.TryGetValue(type, out var list)) answer.Instances[type] = list = new List<string>();
                        list.Add(instance);
                    }
                }
            }
            return answer;
        }

        /// Sends one query with several PTR questions and returns all PTR records in the reply.
        static async Task<List<(string, string)>> Exchange(string ip, string[] questions, double timeout)
        {
            if (!IPAddress.TryParse(ip, out var addr)) return null;
            ushort id;
            lock (Rng) id = (ushort)Rng.Next(1, 65536);
            var packet = new List<byte> { (byte)(id >> 8), (byte)(id & 0xFF), 0, 0, 0, (byte)questions.Length, 0, 0, 0, 0, 0, 0 };
            foreach (var q in questions)
            {
                DnsWire.AppendName(packet, q);
                packet.AddRange(new byte[] { 0, 12, 0x80, 1 });   // type PTR, class IN with unicast-response bit
            }
            var bytes = packet.ToArray();
            try
            {
                using (var udp = new UdpClient(AddressFamily.InterNetwork))
                {
                    udp.Connect(new IPEndPoint(addr, 5353));
                    await udp.SendAsync(bytes, bytes.Length).ConfigureAwait(false);
                    var sw = Stopwatch.StartNew();
                    var deadline = TimeSpan.FromSeconds(timeout);
                    while (sw.Elapsed < deadline)
                    {
                        var recv = udp.ReceiveAsync();
                        var done = await Task.WhenAny(recv, Task.Delay(deadline - sw.Elapsed)).ConfigureAwait(false);
                        if (done != recv) { _ = recv.ContinueWith(t => { _ = t.Exception; }); return null; }
                        UdpReceiveResult r;
                        try { r = await recv.ConfigureAwait(false); } catch { return null; }
                        var msg = r.Buffer;
                        if (msg.Length < 12) continue;
                        if (!((msg[0] << 8 | msg[1]) == id || (msg[0] == 0 && msg[1] == 0))) continue;
                        return ParsePTRs(msg);
                    }
                }
            }
            catch { }
            return null;
        }

        public static List<(string, string)> ParsePTRs(byte[] msg)
        {
            var list = new List<(string, string)>();
            var records = DnsWire.Records(msg);
            if (records == null) return list;
            foreach (var r in records)
                if (DnsWire.PtrTarget(r) is string target) list.Add((r.Owner, target));
            return list;
        }
    }

    /// A service instance found by multicast DNS-SD browsing.
    public sealed class MdnsService
    {
        public string Type;        // "_airport._tcp"
        public string Name;        // "Living Room"
        public string FullName;    // "Living Room._airport._tcp.local"
        public string Target;      // "Living-Room.local"
        public int Port;
        public List<string> Txt = new List<string>();
        public string IPv4;
    }

    /// Multicast DNS-SD browser. Queries go out from an ordinary (non-5353) port on every LAN
    /// interface, so responders answer with "legacy unicast" replies straight back to us; this
    /// works alongside Windows' own mDNS service, which holds port 5353.
    public static class MdnsBrowser
    {
        static readonly Random Rng = new Random();

        public static async Task<List<MdnsService>> Browse(IEnumerable<string> types, double seconds)
        {
            var typeList = types.Select(t => t.TrimEnd('.')).ToList();
            var store = new Store();
            var clients = new List<UdpClient>();
            foreach (var local in LocalIPv4Addresses())
            {
                try
                {
                    var c = new UdpClient(new IPEndPoint(local, 0));
                    c.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                    c.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    clients.Add(c);
                }
                catch { }
            }
            if (clients.Count == 0) return new List<MdnsService>();

            var end = DateTime.UtcNow.AddSeconds(seconds);
            var receivers = clients.Select(c => ReceiveLoop(c, store, end)).ToList();
            var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            try
            {
                // A few rounds: the first asks for instances; later ones fill in missing SRV/TXT/A records.
                double[] rounds = { 0, 0.9, 1.9 };
                double elapsed = 0;
                foreach (var at in rounds)
                {
                    if (at >= seconds) break;
                    if (at > elapsed) { await Task.Delay(TimeSpan.FromSeconds(at - elapsed)).ConfigureAwait(false); elapsed = at; }
                    var questions = new List<(string, int)>();
                    foreach (var t in typeList) questions.Add((t + ".local", 12));
                    if (at > 0) questions.AddRange(store.MissingQuestions());
                    foreach (var packet in BuildQueries(questions))
                        foreach (var c in clients)
                            try { await c.SendAsync(packet, packet.Length, group).ConfigureAwait(false); } catch { }
                }
                await Task.WhenAll(receivers).ConfigureAwait(false);
            }
            finally
            {
                foreach (var c in clients) try { c.Close(); } catch { }
            }
            return store.Services(typeList);
        }

        static IEnumerable<byte[]> BuildQueries(List<(string Name, int Type)> questions)
        {
            // Keep each packet comfortably below a typical MTU.
            for (int i = 0; i < questions.Count; i += 12)
            {
                var chunk = questions.Skip(i).Take(12).ToList();
                ushort id;
                lock (Rng) id = (ushort)Rng.Next(1, 65536);
                var p = new List<byte> { (byte)(id >> 8), (byte)(id & 0xFF), 0, 0, (byte)(chunk.Count >> 8), (byte)chunk.Count, 0, 0, 0, 0, 0, 0 };
                foreach (var (name, type) in chunk)
                {
                    DnsWire.AppendName(p, name);
                    p.AddRange(new byte[] { (byte)(type >> 8), (byte)type, 0x80, 1 });   // QU bit
                }
                yield return p.ToArray();
            }
        }

        static async Task ReceiveLoop(UdpClient c, Store store, DateTime end)
        {
            while (true)
            {
                var left = end - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) return;
                var recv = c.ReceiveAsync();
                var done = await Task.WhenAny(recv, Task.Delay(left)).ConfigureAwait(false);
                if (done != recv) { _ = recv.ContinueWith(t => { _ = t.Exception; }); return; }
                try { store.Add((await recv.ConfigureAwait(false)).Buffer); }
                catch (ObjectDisposedException) { return; }
                catch { }
            }
        }

        public static List<IPAddress> LocalIPv4Addresses()
        {
            var list = new List<IPAddress>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback
                        || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel || !ni.SupportsMulticast) continue;
                    foreach (var u in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        var b = u.Address.GetAddressBytes();
                        if (b[0] == 169 && b[1] == 254) continue;
                        list.Add(u.Address);
                    }
                }
            }
            catch { }
            return list;
        }

        sealed class Store
        {
            readonly object _lock = new object();
            readonly Dictionary<string, HashSet<string>> _ptr = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, (int, string)> _srv = new Dictionary<string, (int, string)>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, List<string>> _txt = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, List<string>> _a = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            public void Add(byte[] msg)
            {
                var records = DnsWire.Records(msg);
                if (records == null) return;
                lock (_lock)
                {
                    foreach (var r in records)
                    {
                        switch (r.Type)
                        {
                            case 12:
                                var target = DnsWire.PtrTarget(r);
                                if (target == null) break;
                                if (!_ptr.TryGetValue(r.Owner, out var set)) _ptr[r.Owner] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                set.Add(target);
                                break;
                            case 33:
                                if (DnsWire.Srv(r) is (int port, string host)) _srv[r.Owner] = (port, host);
                                break;
                            case 16:
                                _txt[r.Owner] = DnsWire.Txt(r);
                                break;
                            case 1:
                                if (DnsWire.IPv4(r) is string ip)
                                {
                                    if (!_a.TryGetValue(r.Owner, out var ips)) _a[r.Owner] = ips = new List<string>();
                                    if (!ips.Contains(ip)) ips.Add(ip);
                                }
                                break;
                        }
                    }
                }
            }

            public List<(string, int)> MissingQuestions()
            {
                var q = new List<(string, int)>();
                lock (_lock)
                {
                    foreach (var instance in _ptr.Values.SelectMany(s => s))
                    {
                        if (!_srv.ContainsKey(instance) || !_txt.ContainsKey(instance)) q.Add((instance, 255));
                        else if (!_a.ContainsKey(_srv[instance].Item2)) q.Add((_srv[instance].Item2, 1));
                    }
                }
                return q.Distinct().ToList();
            }

            /// Devices often advertise a self-assigned 169.254 address too; prefer a routable one.
            static string Preferred(List<string> ips) =>
                ips.FirstOrDefault(ip => !ip.StartsWith("169.254.")) ?? ips.FirstOrDefault();

            public List<MdnsService> Services(List<string> types)
            {
                var list = new List<MdnsService>();
                lock (_lock)
                {
                    foreach (var type in types)
                    {
                        if (!_ptr.TryGetValue(type + ".local", out var instances)) continue;
                        foreach (var full in instances)
                        {
                            var suffix = "." + type + ".local";
                            var svc = new MdnsService
                            {
                                Type = type, FullName = full,
                                Name = full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? full.Substring(0, full.Length - suffix.Length) : full,
                            };
                            if (_srv.TryGetValue(full, out var srv))
                            {
                                svc.Port = srv.Item1; svc.Target = srv.Item2;
                                if (_a.TryGetValue(srv.Item2, out var ips)) svc.IPv4 = Preferred(ips);
                            }
                            if (_txt.TryGetValue(full, out var txt)) svc.Txt = txt;
                            list.Add(svc);
                        }
                    }
                }
                return list;
            }
        }
    }
}
