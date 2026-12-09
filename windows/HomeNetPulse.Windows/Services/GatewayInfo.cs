using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HomeNetPulse
{
    /// The gateway's System Information page (cgi-bin/sysinfo.ha; no login needed).
    public sealed class GatewaySystemInfo
    {
        public string Manufacturer, Model, Firmware, HardwareVersion;
        /// Seconds since the gateway last restarted, as of ReadAt.
        public double? Uptime;
        public DateTime ReadAt = DateTime.Now;

        /// When the gateway last restarted.
        public DateTime? LastRestart => Uptime is double u ? ReadAt.AddSeconds(-u) : (DateTime?)null;
        /// "2 days, 4 hours" / "4 hours, 19 minutes" / "3 minutes"
        public string UptimeText => Uptime is double u ? Durations.Text(u) : null;
    }

    public static class Durations
    {
        /// The two largest units: "2 days, 4 hours", "4 hours, 19 minutes", "45 seconds".
        public static string Text(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            if (t.TotalMinutes < 1) return Unit((int)t.TotalSeconds, "second");
            var parts = new List<string>();
            if (t.Days > 0) parts.Add(Unit(t.Days, "day"));
            if (t.Hours > 0) parts.Add(Unit(t.Hours, "hour"));
            if (t.Minutes > 0) parts.Add(Unit(t.Minutes, "minute"));
            return string.Join(", ", parts.Take(2));
        }

        static string Unit(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
    }

    public static class GatewaySystemInfoParser
    {
        public static GatewaySystemInfo Parse(string html, DateTime? readAt = null)
        {
            var info = new GatewaySystemInfo { ReadAt = readAt ?? DateTime.Now };
            foreach (var row in BroadbandParser.Pairs(html))
            {
                var v = row.Value.Trim();
                if (v.Length == 0) continue;
                switch (row.Key.ToLowerInvariant())
                {
                    case "manufacturer": info.Manufacturer = v; break;
                    case "model number": info.Model = v; break;
                    case "software version": info.Firmware = v; break;
                    case "hardware version": info.HardwareVersion = v; break;
                    case "time since last reboot": info.Uptime = Uptime(v); break;
                }
            }
            return info;
        }

        /// "Days:Hours:Minutes:Seconds", e.g. "00:04:19:00".
        public static double? Uptime(string s)
        {
            var p = s.Split(':').Select(x => Ext.ParseDouble(x.Trim())).ToList();
            if (p.Count != 4 || p.Any(x => x == null)) return null;
            return ((p[0].Value * 24 + p[1].Value) * 60 + p[2].Value) * 60 + p[3].Value;
        }
    }

    /// Connections the gateway is tracking (Diagnostics ▸ NAT Table, needs the access code). With IP
    /// Passthrough most aren't translated, but every connection still takes a slot in this table.
    public sealed class NATTableSummary
    {
        /// Sessions in use.
        public int Sessions;
        /// The gateway's limit ("Total sessions available").
        public int? Limit;
        /// Busiest source addresses, most sessions first.
        public List<(string IP, int Count)> TopHosts = new List<(string, int)>();
        public DateTime ReadAt = DateTime.Now;

        public string Summary => Limit is int l ? $"{Sessions} of {l} sessions" : $"{Sessions} sessions";
    }

    public static class NATTableParser
    {
        /// cgi-bin/nattable.ha on the BGW320: a summary table ("Total sessions available" / "Total sessions in
        /// use"), then one row per session with "Source Address", "Destination Address", "NAT Source Address"...
        public static NATTableSummary Parse(string html, DateTime? readAt = null)
        {
            int? inUse = null, available = null;
            foreach (var row in BroadbandParser.Pairs(html))
            {
                var digits = new string(row.Value.Where(char.IsDigit).ToArray());
                var n = Ext.ParseInt(digits);
                switch (row.Key.ToLowerInvariant())
                {
                    case "total sessions in use": inUse = n; break;
                    case "total sessions available": available = n; break;
                }
            }
            var counts = new Dictionary<string, int>();
            int listed = 0;
            foreach (var table in HTML.Matches(@"<table[^>]*>(.*?)</table>", html))
            {
                var headers = HTML.Matches(@"<th[^>]*scope=""col""[^>]*>(.*?)</th>", table[1])
                    .Select(m => HTML.StripTags(m[1]).ToLowerInvariant()).ToList();
                int source = headers.IndexOf("source address");
                if (source < 0)
                    source = headers.FindIndex(h => (h.Contains("address") || h.Contains(" ip")) && !h.Contains("nat") && !h.Contains("dest"));
                if (source < 0) continue;
                foreach (var row in HTML.Matches(@"<tr[^>]*>(.*?)</tr>", table[1]))
                {
                    var cells = HTML.Matches(@"<td[^>]*>(.*?)</td>", row[1]).Select(m => HTML.StripTags(m[1])).ToList();
                    if (cells.Count <= source || cells[source].Length == 0) continue;
                    listed++;
                    counts[cells[source]] = counts.TryGetValue(cells[source], out var c) ? c + 1 : 1;
                }
                break;
            }
            int? sessions = inUse ?? (listed > 0 ? listed : (int?)null);
            if (sessions == null) return null;
            return new NATTableSummary
            {
                Sessions = sessions.Value,
                Limit = available,
                TopHosts = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                    .Take(5).Select(kv => (kv.Key, kv.Value)).ToList(),
                ReadAt = readAt ?? DateTime.Now,
            };
        }
    }
}
