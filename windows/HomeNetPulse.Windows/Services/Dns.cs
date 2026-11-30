using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    /// A DNS server to test, e.g. the router or the ISP's resolver.
    public sealed class DNSServer
    {
        public string Label, IP;
        public DNSServer(string label, string ip) { Label = label; IP = ip; }
    }

    /// One hostname looked up against one server.
    public sealed class DNSLookup
    {
        public string Host, Server;
        public List<string> Addresses = new List<string>();
        public double? Ms;
        public string Error;
        public bool Ok => Error == null && Addresses.Count > 0;
    }

    /// All lookups against one server.
    public sealed class DNSServerResult
    {
        public DNSServer Server;
        public List<DNSLookup> Lookups;

        public int OkCount => Lookups.Count(l => l.Ok);

        public double? AvgMs
        {
            get
            {
                var t = Lookups.Where(l => l.Ok && l.Ms != null).Select(l => l.Ms.Value).ToList();
                return t.Count == 0 ? (double?)null : t.Average();
            }
        }

        public Health Health
        {
            get
            {
                if (Lookups.Count == 0) return Health.Unknown;
                if (OkCount == 0) return Health.Down;
                if (OkCount < Lookups.Count || (AvgMs ?? 0) > 300) return Health.Degraded;
                return Health.Good;
            }
        }

        public string Summary
        {
            get
            {
                if (Lookups.Count == 0) return "not tested";
                if (OkCount == 0) return Lookups.FirstOrDefault()?.Error ?? "no answers";
                var ms = AvgMs is double a ? (a < 10 ? a.F(1) + " ms" : a.F(0) + " ms") : "";
                return OkCount == Lookups.Count ? ms : $"{OkCount}/{Lookups.Count} · {ms}";
            }
        }
    }

    /// DNS message helpers shared by the DNS check and the mDNS clients.
    public static class DnsWire
    {
        public static int U16(byte[] msg, int i) => i + 1 < msg.Length ? msg[i] << 8 | msg[i + 1] : 0;

        public static void AppendName(List<byte> p, string name)
        {
            foreach (var label in name.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var b = Encoding.UTF8.GetBytes(label);
                int n = Math.Min(b.Length, 63);
                p.Add((byte)n);
                p.AddRange(b.Take(n));
            }
            p.Add(0);
        }

        /// Reads a (possibly compressed) DNS name; returns it without the trailing dot.
        public static (string Name, int Next)? ReadName(byte[] msg, int start)
        {
            var labels = new List<string>();
            int i = start, jumps = 0;
            int? end = null;
            while (i < msg.Length)
            {
                int len = msg[i];
                if (len == 0) { if (end == null) end = i + 1; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    if (i + 1 >= msg.Length || jumps >= 16) return null;
                    if (end == null) end = i + 2;
                    i = (len & 0x3F) << 8 | msg[i + 1]; jumps++;
                    continue;
                }
                if (i + 1 + len > msg.Length) return null;
                labels.Add(Encoding.UTF8.GetString(msg, i + 1, len));
                i += 1 + len;
            }
            if (end == null) return null;
            return (string.Join(".", labels), end.Value);
        }

        public sealed class Record
        {
            public string Owner;
            public int Type;
            public int Class;
            public byte[] Message;
            public int RData, RDLength;
        }

        /// All answer, authority and additional records in a message (null when malformed).
        public static List<Record> Records(byte[] msg)
        {
            if (msg.Length < 12) return null;
            int qd = U16(msg, 4), an = U16(msg, 6), ns = U16(msg, 8), ar = U16(msg, 10);
            int i = 12;
            for (int q = 0; q < qd; q++)
            {
                var n = ReadName(msg, i);
                if (n == null) return null;
                i = n.Value.Next + 4;
            }
            var list = new List<Record>();
            for (int r = 0; r < an + ns + ar; r++)
            {
                var n = ReadName(msg, i);
                if (n == null || n.Value.Next + 10 > msg.Length) break;
                int next = n.Value.Next;
                var rec = new Record
                {
                    Owner = n.Value.Name, Type = U16(msg, next), Class = U16(msg, next + 2) & 0x7FFF,
                    Message = msg, RData = next + 10, RDLength = U16(msg, next + 8),
                };
                if (rec.RData + rec.RDLength > msg.Length) break;
                list.Add(rec);
                i = rec.RData + rec.RDLength;
            }
            return list;
        }

        public static string IPv4(Record r) =>
            r.Type == 1 && r.RDLength == 4 ? $"{r.Message[r.RData]}.{r.Message[r.RData + 1]}.{r.Message[r.RData + 2]}.{r.Message[r.RData + 3]}" : null;

        public static string PtrTarget(Record r) => r.Type == 12 ? ReadName(r.Message, r.RData)?.Name : null;

        /// SRV: priority, weight, port, target.
        public static (int Port, string Target)? Srv(Record r)
        {
            if (r.Type != 33 || r.RDLength < 7) return null;
            var t = ReadName(r.Message, r.RData + 6);
            return t == null ? ((int, string)?)null : (U16(r.Message, r.RData + 4), t.Value.Name);
        }

        /// TXT: the record's character strings.
        public static List<string> Txt(Record r)
        {
            var list = new List<string>();
            if (r.Type != 16) return list;
            int i = r.RData, end = r.RData + r.RDLength;
            while (i < end)
            {
                int len = r.Message[i];
                if (i + 1 + len > end) break;
                if (len > 0) list.Add(Encoding.UTF8.GetString(r.Message, i + 1, len));
                i += 1 + len;
            }
            return list;
        }
    }

    /// Sends plain DNS queries (UDP port 53) straight to a server, bypassing the OS cache,
    /// so a broken resolver shows up even while cached names still work.
    public static class DNSQuery
    {
        static readonly Random Rng = new Random();

        public static async Task<DNSServerResult> Check(List<string> hosts, DNSServer server)
        {
            var lookups = await Task.WhenAll(hosts.Select(h => Lookup(h, server.IP))).ConfigureAwait(false);
            return new DNSServerResult { Server = server, Lookups = lookups.ToList() };
        }

        public static byte[] MakeQuery(ushort id, string host)
        {
            var p = new List<byte> { (byte)(id >> 8), (byte)(id & 0xFF), 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            DnsWire.AppendName(p, host);
            p.AddRange(new byte[] { 0, 1, 0, 1 });   // type A, class IN
            return p.ToArray();
        }

        /// Returns (rcode, IPv4 answers) or null if the message is malformed.
        public static (int Rcode, List<string> Addresses)? ParseResponse(byte[] msg, ushort id)
        {
            if (msg.Length < 12 || (msg[0] << 8 | msg[1]) != id) return null;
            int rcode = msg[3] & 0x0F;
            int qd = DnsWire.U16(msg, 4), an = DnsWire.U16(msg, 6);
            int i = 12;
            for (int q = 0; q < qd; q++)
            {
                var n = DnsWire.ReadName(msg, i);
                if (n == null) return null;
                i = n.Value.Next + 4;
            }
            var addrs = new List<string>();
            for (int a = 0; a < an; a++)
            {
                var n = DnsWire.ReadName(msg, i);
                if (n == null || n.Value.Next + 10 > msg.Length) break;
                int next = n.Value.Next;
                int type = DnsWire.U16(msg, next), rdlen = DnsWire.U16(msg, next + 8), rdata = next + 10;
                if (type == 1 && rdlen == 4 && rdata + 4 <= msg.Length)
                    addrs.Add($"{msg[rdata]}.{msg[rdata + 1]}.{msg[rdata + 2]}.{msg[rdata + 3]}");
                i = rdata + rdlen;
            }
            return (rcode, addrs);
        }

        public static async Task<DNSLookup> Lookup(string host, string server, double timeout = 2.5)
        {
            var result = new DNSLookup { Host = host, Server = server };
            if (!IPAddress.TryParse(server, out var ip)) { result.Error = "bad server address"; return result; }
            ushort id;
            lock (Rng) id = (ushort)Rng.Next(1, 65536);
            var query = MakeQuery(id, host);
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                try { udp.Connect(new IPEndPoint(ip, 53)); }
                catch { result.Error = "unreachable"; return result; }
                var sw = Stopwatch.StartNew();
                try { await udp.SendAsync(query, query.Length).ConfigureAwait(false); }
                catch { result.Error = "send failed"; return result; }
                var deadline = TimeSpan.FromSeconds(timeout);
                while (sw.Elapsed < deadline)
                {
                    var recv = udp.ReceiveAsync();
                    var done = await Task.WhenAny(recv, Task.Delay(deadline - sw.Elapsed)).ConfigureAwait(false);
                    if (done != recv) { _ = recv.ContinueWith(t => { _ = t.Exception; }); break; }
                    UdpReceiveResult packet;
                    try { packet = await recv.ConfigureAwait(false); }
                    catch (SocketException e)
                    {
                        // ICMP port unreachable comes back as a connection reset on Windows UDP sockets.
                        result.Error = e.SocketErrorCode == SocketError.ConnectionReset ? "refused" : "no response";
                        return result;
                    }
                    catch { result.Error = "no response"; return result; }
                    var parsed = ParseResponse(packet.Buffer, id);
                    if (parsed == null) continue;
                    result.Ms = sw.Elapsed.TotalMilliseconds;
                    switch (parsed.Value.Rcode)
                    {
                        case 0:
                            result.Addresses = parsed.Value.Addresses;
                            if (parsed.Value.Addresses.Count == 0) result.Error = "no address";
                            break;
                        case 2: result.Error = "server failure"; break;
                        case 3: result.Error = "name not found"; break;
                        case 5: result.Error = "refused"; break;
                        default: result.Error = "error " + parsed.Value.Rcode; break;
                    }
                    return result;
                }
            }
            result.Error = "timed out";
            return result;
        }
    }
}
