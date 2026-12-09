using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    /// Reads settings from an AirPort base station over its admin protocol (TCP 5009, the one AirPort
    /// Utility uses). Read-only: only "getprop" requests are ever sent. The protocol was worked out by
    /// the airpyrt-tools project; firmware 7.9.1 accepts the password in the request header.
    public static class AirPortAdmin
    {
        public sealed class AdminException : Exception
        {
            public readonly bool WrongPassword;
            public AdminException(string message, bool wrongPassword = false) : base(message) { WrongPassword = wrongPassword; }
        }

        /// Firmware, uptime, DHCP leases and settings, problems, Wi-Fi clients and the system log.
        public static async Task<AirPortStatus> Status(string host, string password, double timeout = 15)
        {
            var props = await GetProperties(new[] { "syVs", "syUT", "dhSL", "DRes", "dhBg", "dhEn", "dhLe", "sySt", "raSL", "logm" },
                                            host, password, timeout);
            return AirPortStatus.FromProperties(props);
        }

        // MARK: Messages

        public const int HeaderSize = 128;
        static readonly byte[] StaticKey = { 0x5b, 0x6f, 0xaf, 0x5d, 0x9d, 0x5b, 0x0e, 0x13, 0x51, 0xf2, 0xda, 0x1d, 0xe7, 0xe8, 0xd6, 0x73 };
        public const uint GetPropCommand = 0x14;

        /// The 32-byte header key: the password XORed with a fixed keystream.
        public static byte[] HeaderKey(string password)
        {
            var pw = new byte[32];
            var bytes = Encoding.UTF8.GetBytes(password ?? "");
            Array.Copy(bytes, pw, Math.Min(32, bytes.Length));
            var key = new byte[32];
            for (int i = 0; i < 32; i++) key[i] = (byte)(((i + 0x55) & 0xFF) ^ StaticKey[i % 16] ^ pw[i]);
            return key;
        }

        public static uint Adler32(IEnumerable<byte> data)
        {
            uint a = 1, b = 0;
            foreach (var x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
            return (b << 16) | a;
        }

        /// "acpp" header: magic, version, header checksum, body checksum, body size, flags, unused, command,
        /// error code, 12 zero bytes, 32-byte key, 48 zero bytes. Integers are big-endian.
        public static byte[] Header(uint command, uint flags, byte[] body, string password)
        {
            var h = new List<byte>(HeaderSize);
            h.AddRange(Encoding.ASCII.GetBytes("acpp"));
            h.AddRange(BE(0x00030001));
            h.AddRange(BE(0));                                       // header checksum, filled in below
            h.AddRange(BE(body.Length == 0 ? 1 : Adler32(body)));
            h.AddRange(BE((uint)body.Length));
            h.AddRange(BE(flags));
            h.AddRange(BE(0));
            h.AddRange(BE(command));
            h.AddRange(BE(0));
            h.AddRange(new byte[12]);
            h.AddRange(HeaderKey(password));
            h.AddRange(new byte[48]);
            var bytes = h.ToArray();
            Array.Copy(BE(Adler32(bytes)), 0, bytes, 8, 4);
            return bytes;
        }

        /// getprop body: for each name, the name, flags 0, size 4 and four zero bytes.
        public static byte[] GetPropBody(IEnumerable<string> names) =>
            names.SelectMany(n => Encoding.ASCII.GetBytes(n.PadRight(4).Substring(0, 4)).Concat(BE(0)).Concat(BE(4)).Concat(BE(0))).ToArray();

        /// The error code in a reply header (0 = OK).
        public static int ReplyError(byte[] header)
        {
            if (header.Length != HeaderSize || Encoding.ASCII.GetString(header, 0, 4) != "acpp")
                throw new AdminException("Unexpected reply from the AirPort: no ACP header.");
            return unchecked((int)ReadBE(header, 32));
        }

        /// Reply elements (name, flags, size, data) until the empty terminator; null if the terminator
        /// hasn't arrived yet. Errored properties are left out.
        public static Dictionary<string, byte[]> ParseElements(byte[] body, int length)
        {
            var output = new Dictionary<string, byte[]>();
            int i = 0;
            while (i + 12 <= length)
            {
                bool empty = body[i] == 0 && body[i + 1] == 0 && body[i + 2] == 0 && body[i + 3] == 0;
                var name = Encoding.ASCII.GetString(body, i, 4);
                uint flags = ReadBE(body, i + 4);
                int size = (int)ReadBE(body, i + 8);
                i += 12;
                if (size < 0 || i + size > length) return null;
                var data = new byte[size];
                Array.Copy(body, i, data, 0, size);
                i += size;
                if (empty) return output;
                if ((flags & 1) == 0) output[name] = data;
            }
            return null;
        }

        // MARK: Connection

        public static async Task<Dictionary<string, byte[]>> GetProperties(string[] names, string host, string password, double timeout)
        {
            var body = GetPropBody(names);
            var request = Header(GetPropCommand, 4, body, password).Concat(body).ToArray();
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout)))
            using (var client = new TcpClient())
            {
                try
                {
                    using (cts.Token.Register(() => client.Close()))
                    {
                        await client.ConnectAsync(host, 5009);
                        var stream = client.GetStream();
                        await stream.WriteAsync(request, 0, request.Length, cts.Token);
                        var header = await ReadExactly(stream, HeaderSize, cts.Token);
                        int error = ReplyError(header);
                        if (error == -16) throw new AdminException("The AirPort rejected the password.", wrongPassword: true);
                        if (error != 0) throw new AdminException($"The AirPort refused the request (error {error}).");
                        var buffer = new MemoryStream();
                        var chunk = new byte[65536];
                        while (true)
                        {
                            int n = await stream.ReadAsync(chunk, 0, chunk.Length, cts.Token);
                            if (n == 0) throw new AdminException("Unexpected reply from the AirPort: connection closed early.");
                            buffer.Write(chunk, 0, n);
                            var props = ParseElements(buffer.GetBuffer(), (int)buffer.Length);
                            if (props != null) return props;
                            if (buffer.Length > 4_000_000) throw new AdminException("Unexpected reply from the AirPort: reply too large.");
                        }
                    }
                }
                catch (AdminException) { throw; }
                catch (Exception) when (cts.IsCancellationRequested) { throw new AdminException("The AirPort didn't answer."); }
                catch (Exception e) { throw new AdminException("Couldn't connect to the AirPort: " + e.Message); }
            }
        }

        static async Task<byte[]> ReadExactly(Stream s, int n, CancellationToken token)
        {
            var buf = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = await s.ReadAsync(buf, got, n - got, token);
                if (r == 0) throw new AdminException("Unexpected reply from the AirPort: connection closed early.");
                got += r;
            }
            return buf;
        }

        // MARK: Helpers

        public static byte[] BE(uint v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

        public static uint ReadBE(byte[] b, int at) =>
            at + 4 > b.Length ? 0 : (uint)b[at] << 24 | (uint)b[at + 1] << 16 | (uint)b[at + 2] << 8 | b[at + 3];
    }

    /// The AirPort's own binary format for structured settings ("CFB0" … "END!"): a type nibble and an
    /// info nibble per object. Not Apple's bplist. Integers decode as ulong, strings as string, arrays as
    /// List&lt;object&gt;, dictionaries as Dictionary&lt;string, object&gt;, data as byte[].
    public static class AirPortCFB
    {
        public static object Decode(byte[] b)
        {
            if (b == null || b.Length < 4 || Encoding.ASCII.GetString(b, 0, 4) != "CFB0") return null;
            int i = 4;
            return Read(b, ref i);
        }

        sealed class Null { }
        static readonly object NullValue = new Null();

        static object Read(byte[] b, ref int i)
        {
            if (i >= b.Length) return null;
            byte marker = b[i++];
            int type = marker >> 4, info = marker & 0xF;
            if (marker == 0x00) return NullValue;
            if (marker == 0x08) return false;
            if (marker == 0x09) return true;
            switch (type)
            {
                case 0x1:
                {
                    int n = 1 << info;
                    if (i + n > b.Length) return null;
                    ulong v = 0;
                    for (int k = 0; k < n; k++) v = v << 8 | b[i + k];
                    i += n;
                    return v;
                }
                case 0x2:
                {
                    int n = info == 2 ? 4 : 8;
                    if (i + n > b.Length) return null;
                    var bytes = b.Skip(i).Take(n).Reverse().ToArray();
                    i += n;
                    return n == 4 ? BitConverter.ToSingle(bytes, 0) : BitConverter.ToDouble(bytes, 0);
                }
                case 0x4:
                {
                    int n = info;
                    if (info == 0xF) n = (int)((Read(b, ref i) as ulong?) ?? 0);
                    if (i + n > b.Length) return null;
                    var data = b.Skip(i).Take(n).ToArray();
                    i += n;
                    return data;
                }
                case 0x7:
                {
                    int end = Array.IndexOf(b, (byte)0, i);
                    if (end < 0) return null;
                    var s = Encoding.UTF8.GetString(b, i, end - i);
                    i = end + 1;
                    return s;
                }
                case 0xA:
                {
                    var list = new List<object>();
                    while (i < b.Length && b[i] != 0)
                    {
                        var v = Read(b, ref i);
                        if (v == null) return null;
                        list.Add(v);
                    }
                    i++;
                    return list;
                }
                case 0xD:
                {
                    var dict = new Dictionary<string, object>();
                    while (i < b.Length && b[i] != 0)
                    {
                        var k = Read(b, ref i);
                        var v = Read(b, ref i);
                        if (k == null || v == null) return null;
                        dict[Convert.ToString(k, System.Globalization.CultureInfo.InvariantCulture)] = v;
                    }
                    i++;
                    return dict;
                }
                default:
                    return null;
            }
        }
    }

    /// What the main AirPort says about itself, its DHCP server and its Wi-Fi clients.
    public sealed class AirPortStatus
    {
        public sealed class Lease
        {
            public string IP, MAC, Hostname;
            public DateTime? Ends;
            /// "fixed" = a DHCP reservation; "active" = from the pool.
            public bool Reserved;
        }

        public sealed class WirelessClient
        {
            public string MAC, PhyMode;
            public int? Rssi, TxRateMbps;
            public double? ConnectedFor;
        }

        public sealed class Radio
        {
            public string Name;
            public List<WirelessClient> Clients = new List<WirelessClient>();
            /// "2.4 GHz" when its clients use 802.11b/g, else "5 GHz"; null with no clients.
            public string Band
            {
                get
                {
                    var modes = Clients.Select(c => c.PhyMode).Where(m => m != null).ToList();
                    if (modes.Count == 0) return null;
                    return modes.Any(m => m.Contains("b/g") || m.Contains("802.11g") || m.Contains("802.11b")) ? "2.4 GHz" : "5 GHz";
                }
            }
        }

        /// Signal at or below this is weak enough to cause slow or dropped Wi-Fi.
        public const int WeakSignal = -75;

        public string Firmware;
        public double? Uptime;
        public List<Lease> Leases = new List<Lease>();
        public string RangeStart, RangeEnd;
        public double? LeaseTime;
        public int Reservations;
        /// The AirPort's own problem list (what turns its light amber in AirPort Utility).
        public List<string> Problems = new List<string>();
        public List<Radio> Radios = new List<Radio>();
        /// The AirPort's system log, oldest first. It only holds about 256 lines (roughly half an hour).
        public List<string> Log = new List<string>();
        public DateTime ReadAt = DateTime.Now;

        public DateTime? LastRestart => Uptime is double u ? ReadAt.AddSeconds(-u) : (DateTime?)null;
        public string UptimeText => Uptime is double u ? Durations.Text(u) : null;

        /// Addresses the DHCP pool can hand out.
        public int? PoolSize =>
            IPValue(RangeStart) is uint a && IPValue(RangeEnd) is uint b && b >= a ? (int)(b - a + 1) : (int?)null;

        /// Unexpired leases from the pool (reservations don't use pool addresses).
        public int PoolLeases
        {
            get
            {
                var lo = IPValue(RangeStart);
                var hi = IPValue(RangeEnd);
                return Leases.Count(l =>
                {
                    if (l.Reserved || (l.Ends ?? DateTime.MaxValue) <= ReadAt || !(IPValue(l.IP) is uint v)) return false;
                    return lo == null || hi == null || (v >= lo && v <= hi);
                });
            }
        }

        /// "64 of 190 addresses in use"
        public string PoolSummary => PoolSize is int size ? $"{PoolLeases} of {size} addresses in use" : null;

        /// The pool is (nearly) out of addresses: new devices can't join.
        public bool PoolNearlyFull => PoolSize is int size && size > 0 && (double)PoolLeases / size >= 0.9;

        public string Range => RangeStart != null && RangeEnd != null ? $"{RangeStart} – {RangeEnd}" : null;

        public int WirelessClientCount => Radios.Sum(r => r.Clients.Count);

        public List<WirelessClient> WeakClients =>
            Radios.SelectMany(r => r.Clients).Where(c => (c.Rssi ?? 0) <= WeakSignal).OrderBy(c => c.Rssi ?? 0).ToList();

        /// "5 GHz: 7 · 2.4 GHz: 12"
        public string WirelessSummary =>
            Radios.Count == 0 ? null : string.Join(" · ", Radios.Select(r => $"{r.Band ?? r.Name}: {r.Clients.Count}"));

        /// The log without the AirPort's DHCP-renewal environment dumps (about 40 lines every five minutes)
        /// and the "connection accepted" line each admin read (including this app's) adds.
        public List<string> MeaningfulLog =>
            Log.Where(l => !l.Contains("update-network: environment[]") && !l.Contains("admin: Connection accepted")).ToList();

        /// Hostname from the DHCP leases for a MAC address.
        public string Hostname(string mac) => Leases.FirstOrDefault(l => l.MAC == mac?.ToLowerInvariant())?.Hostname;

        public static uint? IPValue(string s)
        {
            if (s == null) return null;
            var p = s.Split('.');
            if (p.Length != 4) return null;
            uint v = 0;
            foreach (var part in p)
            {
                if (!uint.TryParse(part, out var x) || x > 255) return null;
                v = v << 8 | x;
            }
            return v;
        }

        public static string IPString(uint v) => $"{v >> 24 & 0xFF}.{v >> 16 & 0xFF}.{v >> 8 & 0xFF}.{v & 0xFF}";

        /// A problem entry is usually a dictionary; show its most readable parts.
        public static string ProblemText(object v)
        {
            if (v is string s) return s;
            if (v is Dictionary<string, object> d)
            {
                var preferred = new[] { "problem", "description", "message", "text", "name", "code" }
                    .Where(d.ContainsKey).Select(k => Convert.ToString(d[k], System.Globalization.CultureInfo.InvariantCulture)).ToList();
                if (preferred.Count > 0) return string.Join(" · ", preferred);
                return string.Join(", ", d.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => $"{k}={d[k]}"));
            }
            return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static AirPortStatus FromProperties(Dictionary<string, byte[]> p, DateTime? readAt = null)
        {
            var a = new AirPortStatus { ReadAt = readAt ?? DateTime.Now };
            uint? Number(string k) => p.TryGetValue(k, out var v) && v.Length == 4 ? AirPortAdmin.ReadBE(v, 0) : (uint?)null;
            object Cfb(string k) => p.TryGetValue(k, out var v) ? AirPortCFB.Decode(v) : null;
            int? Signed(object v) => v is ulong u ? (int?)unchecked((long)u) : null;

            if (p.TryGetValue("syVs", out var fw)) a.Firmware = Encoding.UTF8.GetString(fw.Where(x => x != 0).ToArray());
            a.Uptime = Number("syUT");
            if (Number("dhBg") is uint bg) a.RangeStart = IPString(bg);
            if (Number("dhEn") is uint en) a.RangeEnd = IPString(en);
            a.LeaseTime = Number("dhLe");

            if (Cfb("dhSL") is Dictionary<string, object> sl && sl.TryGetValue("leases", out var leases) && leases is List<object> list)
            {
                foreach (var item in list.OfType<Dictionary<string, object>>())
                {
                    if (!(item.TryGetValue("ipAddress", out var ip) && ip is string ipText)) continue;
                    a.Leases.Add(new Lease
                    {
                        IP = ipText,
                        MAC = (item.TryGetValue("macAddress", out var mac) ? mac as string : "")?.ToLowerInvariant() ?? "",
                        Hostname = item.TryGetValue("hostname", out var host) ? host as string : null,
                        Ends = item.TryGetValue("leaseEndsTime", out var ends) && ends is ulong t
                            ? DateTimeOffset.FromUnixTimeSeconds((long)t).LocalDateTime : (DateTime?)null,
                        Reserved = item.TryGetValue("pool", out var pool) && (pool as string) == "fixed",
                    });
                }
            }
            if (Cfb("DRes") is Dictionary<string, object> res && res.TryGetValue("dhcpReservations", out var rl) && rl is List<object> rlist)
                a.Reservations = rlist.Count;
            if (Cfb("sySt") is Dictionary<string, object> st && st.TryGetValue("problems", out var pr) && pr is List<object> plist)
                a.Problems = plist.Select(ProblemText).ToList();
            if (Cfb("raSL") is Dictionary<string, object> radios)
            {
                foreach (var name in radios.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    var radio = new Radio { Name = name };
                    if (radios[name] is List<object> clients)
                        foreach (var c in clients.OfType<Dictionary<string, object>>())
                            radio.Clients.Add(new WirelessClient
                            {
                                MAC = ((c.TryGetValue("macAddress", out var m) ? m as string : "") ?? "").ToLowerInvariant(),
                                Rssi = c.TryGetValue("rssi", out var r) ? Signed(r) : null,
                                TxRateMbps = c.TryGetValue("txrate", out var tx) ? Signed(tx) : null,
                                PhyMode = c.TryGetValue("phy_mode", out var pm) ? pm as string : null,
                                ConnectedFor = c.TryGetValue("timeAssoc", out var ta) && ta is ulong secs ? secs : (double?)null,
                            });
                    a.Radios.Add(radio);
                }
            }
            if (p.TryGetValue("logm", out var log))
                a.Log = Encoding.UTF8.GetString(log).Split(new[] { '\0', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => l.Trim().Length > 0).ToList();
            return a;
        }
    }
}
