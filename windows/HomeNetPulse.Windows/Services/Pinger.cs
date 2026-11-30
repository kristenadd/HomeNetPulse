using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    public enum Health { Unknown = 0, Good = 1, Degraded = 2, Down = 3 }

    public static class HealthExt
    {
        public static string Label(this Health h) => h switch
        {
            Health.Good => "Healthy",
            Health.Degraded => "Degraded",
            Health.Down => "Down",
            _ => "Unknown",
        };

        public static Health Max(this Health a, Health b) => (Health)Math.Max((int)a, (int)b);

        public static Health MaxOf(this IEnumerable<Health> list, Health fallback = Health.Unknown)
        {
            var any = false; var m = Health.Unknown;
            foreach (var h in list) { any = true; m = m.Max(h); }
            return any ? m : fallback;
        }
    }

    /// Result of pinging a single host a few times.
    public sealed class PingResult
    {
        public string Host;
        public string ResolvedAddress;
        public int Sent;
        public int Received;
        public List<double> RttsMs = new List<double>();
        public string Error;
        public DateTime Timestamp = DateTime.Now;

        public PingResult(string host) { Host = host; }

        public double LossPercent => Sent == 0 ? 100 : (double)(Sent - Received) / Sent * 100;
        public double? AvgMs => RttsMs.Count == 0 ? (double?)null : RttsMs.Average();
        public double? MinMs => RttsMs.Count == 0 ? (double?)null : RttsMs.Min();
        public double? MaxMs => RttsMs.Count == 0 ? (double?)null : RttsMs.Max();

        public double? JitterMs
        {
            get
            {
                if (RttsMs.Count < 2) return null;
                double sum = 0;
                for (int i = 1; i < RttsMs.Count; i++) sum += Math.Abs(RttsMs[i] - RttsMs[i - 1]);
                return sum / (RttsMs.Count - 1);
            }
        }

        public Health Health
        {
            get
            {
                if (Received == 0) return Health.Down;
                if (LossPercent > 20 || (AvgMs ?? 0) > 150) return Health.Degraded;
                return Health.Good;
            }
        }

        public string ShortSummary
        {
            get
            {
                if (Received <= 0 || AvgMs == null) return "no reply";
                var avg = AvgMs.Value;
                var ms = avg < 10 ? avg.F(1) + " ms" : avg.F(0) + " ms";
                return LossPercent > 0 ? $"{ms} · {LossPercent.F(0)}% loss" : ms;
            }
        }
    }

    /// ICMP echo through Windows' ICMP API (no administrator rights needed).
    public static class Pinger
    {
        static readonly byte[] Payload = Encoding.ASCII.GetBytes("HomeNetPulse-ping-payload-0123456789abcdef");

        public static async Task<PingResult> Ping(string host, int count = 4, double timeout = 1.0, double interval = 0.2)
        {
            var result = new PingResult(host);
            var addr = await ResolveIPv4(host).ConfigureAwait(false);
            if (addr == null) { result.Error = $"Could not resolve {host}"; return result; }
            result.ResolvedAddress = addr.ToString();
            int timeoutMs = Math.Max(50, (int)(timeout * 1000));
            using (var ping = new Ping())
            {
                for (int seq = 0; seq < count; seq++)
                {
                    result.Sent++;
                    try
                    {
                        var sw = Stopwatch.StartNew();
                        var reply = await ping.SendPingAsync(addr, timeoutMs, Payload).ConfigureAwait(false);
                        var measured = sw.Elapsed.TotalMilliseconds;
                        if (reply.Status == IPStatus.Success)
                        {
                            // Windows reports whole milliseconds; the stopwatch adds sub-millisecond detail
                            // but also scheduling overhead, so keep it within the reported bucket.
                            double rtt = Math.Max(reply.RoundtripTime, Math.Min(measured, reply.RoundtripTime + 0.999));
                            result.Received++;
                            result.RttsMs.Add(rtt);
                        }
                        else if (reply.Status != IPStatus.TimedOut)
                        {
                            result.Error = StatusText(reply.Status);
                        }
                    }
                    catch (PingException e)
                    {
                        result.Error = "Send failed: " + (e.InnerException?.Message ?? e.Message);
                    }
                    catch (Exception e)
                    {
                        result.Error = "Send failed: " + e.Message;
                    }
                    if (seq < count - 1) await Task.Delay(TimeSpan.FromSeconds(interval)).ConfigureAwait(false);
                }
            }
            if (result.Received > 0) result.Error = null;
            return result;
        }

        static string StatusText(IPStatus s) => s switch
        {
            IPStatus.DestinationHostUnreachable => "Host unreachable",
            IPStatus.DestinationNetworkUnreachable => "Network unreachable",
            IPStatus.DestinationUnreachable => "Destination unreachable",
            IPStatus.TtlExpired => "TTL expired",
            IPStatus.BadRoute => "No route to host",
            _ => s.ToString(),
        };

        public static async Task<IPAddress> ResolveIPv4(string host)
        {
            if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork) return ip;
            try
            {
                var all = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            }
            catch { return null; }
        }

        public static uint ToUInt(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        }

        public static string FromUInt(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";
    }
}
