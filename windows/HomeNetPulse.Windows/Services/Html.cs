using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace HomeNetPulse
{
    /// Minimal, regex-based helpers for the AT&T / Arris gateway's server-rendered pages.
    public static class HTML
    {
        const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Singleline;

        public static string DecodeEntities(string s)
        {
            var map = new[] { ("&nbsp;", " "), ("&amp;", "&"), ("&quot;", "\""), ("&lt;", "<"), ("&gt;", ">"), ("&#39;", "'"), ("&apos;", "'") };
            foreach (var (k, v) in map) s = s.Replace(k, v);
            return s;
        }

        public static string StripTags(string s)
        {
            var noTags = Regex.Replace(s, "<[^>]+>", " ");
            return Regex.Replace(DecodeEntities(noTags), @"\s+", " ").Trim();
        }

        public static List<string[]> Matches(string pattern, string s)
        {
            var list = new List<string[]>();
            if (s == null) return list;
            foreach (Match m in Regex.Matches(s, pattern, Opts))
            {
                var groups = new string[m.Groups.Count];
                for (int i = 0; i < m.Groups.Count; i++) groups[i] = m.Groups[i].Success ? m.Groups[i].Value : "";
                list.Add(groups);
            }
            return list;
        }

        public static string FirstMatch(string pattern, string s)
        {
            var m = Matches(pattern, s).FirstOrDefault();
            return m != null && m.Length > 1 ? m[1] : null;
        }

        public static string Nonce(string s) => FirstMatch(@"name=""nonce""\s+value=""([^""]*)""", s);

        public static string Attribute(string name, string tag) =>
            FirstMatch(@"\b" + Regex.Escape(name) + @"\s*=\s*""([^""]*)""", tag);

        /// All `<input type="submit">` buttons as (name, value).
        public static List<(string Name, string Value)> SubmitButtons(string s)
        {
            var list = new List<(string, string)>();
            foreach (var m in Matches(@"<input\b[^>]*>", s))
            {
                var tag = m[0];
                if (!"submit".EqualsCI(Attribute("type", tag))) continue;
                var name = Attribute("name", tag);
                if (name == null) continue;
                list.Add((name, Attribute("value", tag) ?? name));
            }
            return list;
        }

        public static string Textarea(string name, string s)
        {
            var v = FirstMatch(@"<textarea[^>]*name=""" + Regex.Escape(name) + @"""[^>]*>(.*?)</textarea>", s);
            return v == null ? null : DecodeEntities(v);
        }

        public static string Title(string s)
        {
            var h1 = FirstMatch(@"<h1[^>]*>(.*?)</h1>", s);
            if (h1 != null) return StripTags(h1);
            var t = FirstMatch(@"<title>(.*?)</title>", s);
            return t == null ? null : StripTags(t);
        }

        public static bool IsLoginPage(string s) =>
            Regex.IsMatch(s ?? "", @"action=""/cgi-bin/login\.ha""") || (s ?? "").Contains("Access Code Required");
    }

    /// A labeled group of key/value rows from a gateway status page.
    public sealed class StatSection
    {
        public string Title;
        public List<StatRow> Rows;
        public StatSection(string title, List<StatRow> rows) { Title = title; Rows = rows; }
    }

    public sealed class StatRow
    {
        public string Key, Value;
        public StatRow(string key, string value) { Key = key; Value = value; }
    }

    public static class BroadbandParser
    {
        /// Splits the page into `<h2>` sections and collects `<th>` / `<td>` pairs in each.
        public static List<StatSection> Parse(string html)
        {
            string body = html;
            int start = html.IndexOf("<form", StringComparison.OrdinalIgnoreCase);
            int end = html.LastIndexOf("</form>", StringComparison.OrdinalIgnoreCase);
            if (start >= 0 && end >= start) body = html.Substring(start, end + "</form>".Length - start);

            var sections = new List<StatSection>();
            var currentTitle = "Summary";
            int cursor = 0;
            foreach (Match h in Regex.Matches(body, @"<h2[^>]*>(.*?)</h2>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                var rows = Pairs(body.Substring(cursor, h.Index - cursor));
                if (rows.Count > 0) sections.Add(new StatSection(currentTitle, rows));
                cursor = h.Index + h.Length;
                currentTitle = HTML.StripTags(h.Groups[1].Value);
            }
            var last = Pairs(body.Substring(cursor));
            if (last.Count > 0) sections.Add(new StatSection(currentTitle, last));
            return sections;
        }

        public static List<StatRow> Pairs(string chunk) =>
            HTML.Matches(@"<th[^>]*>(.*?)</th>\s*<td[^>]*>(.*?)</td>", chunk)
                .Select(m => new StatRow(HTML.StripTags(m[1]), HTML.StripTags(m[2])))
                .Where(r => r.Key.Length > 0)
                .ToList();
    }

    /// Key facts extracted from the broadband statistics page.
    public sealed class BroadbandSummary
    {
        public List<StatSection> Sections;
        public string WanIPv4, GatewayIPv4, PrimaryDNS, SecondaryDNS, WanMAC, LineState, SpeedMbps, PonStatus, ReceiveErrors, ReceiveDrops;

        public BroadbandSummary(List<StatSection> sections)
        {
            Sections = sections;
            // IPv4 values live in the first ("Primary Broadband") section; IPv6 has its own DNS rows.
            var primary = sections.FirstOrDefault(s => s.Title.ContainsCI("Primary")) ?? sections.FirstOrDefault();
            string Value(string key, StatSection section) =>
                section?.Rows.FirstOrDefault(r => r.Key.EqualsCI(key))?.Value.NilIfEmpty();
            string Anywhere(string key)
            {
                foreach (var s in sections) { var v = Value(key, s); if (v != null) return v; }
                return null;
            }
            WanIPv4 = Value("Broadband IPv4 Address", primary) ?? Anywhere("Broadband IPv4 Address");
            GatewayIPv4 = Value("Gateway IPv4 Address", primary) ?? Anywhere("Gateway IPv4 Address");
            PrimaryDNS = Value("Primary DNS", primary);
            SecondaryDNS = Value("Secondary DNS", primary);
            var mac = Value("MAC Address", primary);
            WanMAC = mac == null ? null : BaseStation.NormalizeMAC(mac);
            LineState = Anywhere("Line State") ?? Anywhere("Broadband Connection");
            SpeedMbps = Anywhere("Current Speed (Mbps)");
            PonStatus = Anywhere("PON Link Status");
            var ipv4Stats = sections.FirstOrDefault(s => s.Title.ContainsCI("IPv4 Statistics"));
            ReceiveErrors = Value("Receive Errors", ipv4Stats);
            ReceiveDrops = Value("Receive Drops", ipv4Stats);
        }

        /// GPON ONU activation state (ITU-T G.984.3), e.g. "O5".
        public string PonStateCode => PonStatus == null ? null : HTML.FirstMatch(@"\((O[1-7])\)", PonStatus);

        public string PonFriendly
        {
            get
            {
                var code = PonStateCode;
                if (code == null) return PonStatus;
                var name = code switch
                {
                    "O1" => "Initializing",
                    "O2" => "Standby",
                    "O3" => "Identifying",
                    "O4" => "Ranging",
                    "O5" => "Connected",
                    "O6" => "Signal lost",
                    "O7" => "Disabled by ISP",
                    _ => "Unknown",
                };
                return $"{name} ({code})";
            }
        }

        public string PonExplanation => PonStateCode switch
        {
            "O1" => "The fiber terminal just powered on and is starting up.",
            "O2" => "The terminal hears the ISP's equipment and is waiting to register.",
            "O3" => "The terminal is sending its serial number to the ISP.",
            "O4" => "The ISP is measuring the fiber distance and timing.",
            "O5" => "Fully registered with the ISP and carrying traffic. This is the healthy state.",
            "O6" => "Intermittent loss of downstream signal. Check the fiber cable and connectors.",
            "O7" => "The ISP has stopped this terminal. Contact the ISP.",
            _ => null,
        };

        public bool? PonHealthy => PonStateCode == null ? (bool?)null : PonStateCode == "O5";
    }

    /// Parses busybox-style ping output from the gateway's diag page.
    public static class DiagPingParser
    {
        public static PingResult Parse(string output, string host)
        {
            var r = new PingResult(host);
            r.ResolvedAddress = HTML.FirstMatch(@"PING [^ ]+ \(([^)]+)\)", output);
            r.RttsMs = HTML.Matches(@"time=([0-9.]+) ?ms", output)
                .Select(m => Ext.ParseDouble(m[1])).Where(d => d != null).Select(d => d.Value).ToList();
            var stats = HTML.Matches(@"(\d+) packets transmitted, (\d+) (?:packets )?received", output).FirstOrDefault();
            if (stats != null)
            {
                r.Sent = Ext.ParseInt(stats[1]) ?? 0;
                r.Received = Ext.ParseInt(stats[2]) ?? 0;
            }
            else
            {
                r.Sent = Math.Max(r.RttsMs.Count, 1);
                r.Received = r.RttsMs.Count;
            }
            if (r.Received == 0) r.Error = string.IsNullOrEmpty(output) ? "No output from gateway" : "No replies";
            return r;
        }
    }

    // MARK: Fiber optics (cgi-bin/fiberstat.ha)

    public enum OpticalStatus { Ok = 0, Warning = 1, Alarm = 2 }

    public static class OpticalStatusExt
    {
        public static string Label(this OpticalStatus s) => s switch { OpticalStatus.Ok => "OK", OpticalStatus.Warning => "Warning", _ => "Alarm" };
        public static Health Health(this OpticalStatus s) => s switch { OpticalStatus.Ok => HomeNetPulse.Health.Good, OpticalStatus.Warning => HomeNetPulse.Health.Degraded, _ => HomeNetPulse.Health.Down };
    }

    /// One digital-optical-monitoring reading (temperature, Tx/Rx power…), with the module's own thresholds.
    public sealed class OpticalMetric
    {
        public string Name;       // as on the page, e.g. "Rx Power"
        public double Value;      // scaled to Unit
        public string Unit;
        public double? AlarmLow, AlarmHigh, WarnLow, WarnHigh;
        public bool AlarmLowFlag, AlarmHighFlag, WarnLowFlag, WarnHighFlag;

        public OpticalMetric Clone() => (OpticalMetric)MemberwiseClone();

        public OpticalStatus Status
        {
            get
            {
                if (AlarmLowFlag || AlarmHighFlag) return OpticalStatus.Alarm;
                if (AlarmLow is double al && AlarmHigh is double ah && al < ah && (Value < al || Value > ah)) return OpticalStatus.Alarm;
                if (WarnLowFlag || WarnHighFlag) return OpticalStatus.Warning;
                if (WarnLow is double wl && WarnHigh is double wh && wl < wh && (Value < wl || Value > wh)) return OpticalStatus.Warning;
                return OpticalStatus.Ok;
            }
        }

        public string DisplayName => Name.ToLowerInvariant() switch
        {
            "tx power" => "Transmit power",
            "rx power" => "Receive power",
            "tx bias" => "Transmit bias",
            "vcc" => "Supply voltage",
            _ => Name,
        };

        public string ValueText => Format(Value, Unit);

        /// e.g. "normal −27.9 to −10.0 dBm"
        public string RangeText
        {
            get
            {
                if (!(WarnLow is double l && WarnHigh is double h && l < h)) return null;
                return ("normal " + Format(l, "") + " to " + Format(h, Unit)).Replace("  ", " ");
            }
        }

        /// Distance to the nearest warning threshold, e.g. "5.3 dB above the low limit".
        public string MarginText
        {
            get
            {
                if (!(WarnLow is double l && WarnHigh is double h && l < h) || Status != OpticalStatus.Ok || string.IsNullOrEmpty(Unit)) return null;
                double below = Value - l, above = h - Value;
                var u = Unit == "dBm" ? "dB" : Unit;
                return below <= above ? Format(below, u) + " above the low limit" : Format(above, u) + " below the high limit";
            }
        }

        public static string Format(double v, string unit)
        {
            string num = Math.Round(v) == v && unit != "dBm" && unit != "dB"
                ? ((long)v).ToString(CultureInfo.InvariantCulture)
                : v.F(1);
            var signed = num.Replace("-", "−");
            if (string.IsNullOrEmpty(unit)) return signed;
            return signed + " " + unit;
        }
    }

    public sealed class FiberStatus
    {
        public List<StatRow> Info = new List<StatRow>();
        public List<OpticalMetric> Metrics = new List<OpticalMetric>();

        public string Value(string key) => Info.FirstOrDefault(r => r.Key.EqualsCI(key))?.Value.NilIfEmpty();
        public OpticalMetric Metric(string name) => Metrics.FirstOrDefault(m => m.Name.EqualsCI(name));

        public bool? LinkUp => Value("Link State") is string s ? s.ToLowerInvariant() == "up" : (bool?)null;
        public bool? OperationalUp => Value("Optical WAN Operational Status") is string s ? s.ToLowerInvariant() == "up" : (bool?)null;
        public string Wavelength => Value("Wave Length");
        public string Module => new[] { Value("Vendor Name"), Value("Vendor PN") }.JoinNonEmpty(" ").NilIfEmpty();

        /// The module's link: "Up" when the link and optical WAN report up, "Down" if either is down.
        public bool? ModuleUp
        {
            get
            {
                if (LinkUp == false || OperationalUp == false) return false;
                if (LinkUp == null && OperationalUp == null) return null;
                return true;
            }
        }

        public OpticalStatus Status
        {
            get
            {
                if (LinkUp == false || OperationalUp == false) return OpticalStatus.Alarm;
                return Metrics.Count == 0 ? OpticalStatus.Ok : Metrics.Max(m => m.Status);
            }
        }

        /// "OK · Rx −22.6 dBm · 42 °C"
        public string Summary
        {
            get
            {
                var parts = new List<string> { Status.Label() };
                if (Metric("Rx Power") is OpticalMetric rx) parts.Add("Rx " + rx.ValueText);
                if (Metric("Temperature") is OpticalMetric t) parts.Add(t.ValueText);
                return string.Join(" · ", parts);
            }
        }
    }

    public static class FiberStatusParser
    {
        public static FiberStatus Parse(string html)
        {
            var status = new FiberStatus { Info = BroadbandParser.Pairs(html) };
            foreach (var m in HTML.Matches(@"<h1>\s*([^<]*?)(?:&nbsp;|\s)+Currently\s+(-?[0-9.]+)\s*</h1>(.*?)</table>", html))
            {
                var name = HTML.StripTags(m[1]);
                if (!(Ext.ParseDouble(m[2]) is double raw)) continue;
                var (scale, unit) = Units(name);
                var metric = new OpticalMetric { Name = name, Value = raw * scale, Unit = unit };
                foreach (var row in HTML.Matches(@"<tr[^>]*>\s*<td[^>]*>\s*(Alarm|Warning)\s*</td>\s*<td[^>]*>\s*(\d+)\s*\(Threshold\s*(-?[0-9.]+)\)\s*</td>\s*<td[^>]*>\s*(\d+)\s*\(Threshold\s*(-?[0-9.]+)\)\s*</td>", m[3]))
                {
                    bool lowFlag = row[2] != "0", highFlag = row[4] != "0";
                    var low = Ext.ParseDouble(row[3]) * scale;
                    var high = Ext.ParseDouble(row[5]) * scale;
                    if (row[1].ToLowerInvariant() == "alarm")
                    {
                        metric.AlarmLowFlag = lowFlag; metric.AlarmHighFlag = highFlag;
                        metric.AlarmLow = low; metric.AlarmHigh = high;
                    }
                    else
                    {
                        metric.WarnLowFlag = lowFlag; metric.WarnHighFlag = highFlag;
                        metric.WarnLow = low; metric.WarnHigh = high;
                    }
                }
                status.Metrics.Add(metric);
            }
            return status;
        }

        /// The gateway reports optical power in tenths of a dBm; temperature in °C.
        public static (double, string) Units(string name) => name.ToLowerInvariant() switch
        {
            "tx power" => (0.1, "dBm"),
            "rx power" => (0.1, "dBm"),
            "temperature" => (1, "°C"),
            "vcc" => (1, "V"),
            _ => (1, ""),
        };
    }

    // MARK: Speed test (cgi-bin/speed.ha)

    public sealed class SpeedTestEntry
    {
        public string TimeText;
        public DateTime? Time;
        public string Direction;   // "downstream" / "upstream"
        public double? Mbps;
        public string Overhead;
        public double? LatencyMs;
        public string Status;

        public string Id => TimeText + "|" + Direction;
        public bool IsDownload => Direction.ToLowerInvariant().StartsWith("down");
        public bool Succeeded => Status.ToLowerInvariant() == "success";
    }

    /// A downstream + upstream pair run together.
    public sealed class SpeedTestRun
    {
        public SpeedTestEntry Download, Upload;
        public string Id => (Download?.Id ?? "") + (Upload?.Id ?? "");

        public DateTime? Time
        {
            get
            {
                var t = new[] { Download?.Time, Upload?.Time }.Where(x => x != null).ToList();
                return t.Count == 0 ? null : t.Max();
            }
        }

        public string TimeText => Download?.TimeText ?? Upload?.TimeText ?? "";

        public double? LatencyMs
        {
            get
            {
                var l = new[] { Download?.LatencyMs, Upload?.LatencyMs }.Where(x => x != null).Select(x => x.Value).ToList();
                return l.Count == 0 ? (double?)null : l.Average();
            }
        }

        public bool Succeeded => (Download?.Succeeded ?? true) && (Upload?.Succeeded ?? true);

        /// "↓1296 ↑1290 Mbps"
        public string Summary
        {
            get
            {
                var parts = new List<string>();
                if (Download?.Mbps is double d) parts.Add("↓" + Math.Round(d, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture));
                if (Upload?.Mbps is double u) parts.Add("↑" + Math.Round(u, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture));
                parts.Add("Mbps");
                return string.Join(" ", parts);
            }
        }
    }

    public static class SpeedTestParser
    {
        public static List<SpeedTestEntry> Parse(string html)
        {
            var table = HTML.FirstMatch(@"(<table[^>]*Speed Test[^>]*>.*?</table>)", html)
                     ?? HTML.FirstMatch(@"(<table[^>]*grid[^>]*>.*?</table>)", html);
            var list = new List<SpeedTestEntry>();
            if (table == null) return list;
            var body = HTML.FirstMatch(@"<tbody[^>]*>(.*?)</tbody>", table) ?? table;
            foreach (var row in HTML.Matches(@"<tr[^>]*>(.*?)</tr>", body))
            {
                var cells = HTML.Matches(@"<td[^>]*>(.*?)</td>", row[1]).Select(c => HTML.StripTags(c[1])).ToList();
                if (cells.Count < 6 || cells[0].Length == 0) continue;
                DateTime? time = DateTime.TryParseExact(cells[0], "MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out var t) ? t : (DateTime?)null;
                list.Add(new SpeedTestEntry
                {
                    TimeText = cells[0], Time = time, Direction = cells[1], Mbps = Ext.ParseDouble(cells[2]),
                    Overhead = cells[3], LatencyMs = Ext.ParseDouble(cells[4]), Status = cells[5],
                });
            }
            return list;
        }

        /// Pair adjacent up/down entries completed within two minutes of each other, newest first.
        public static List<SpeedTestRun> Runs(List<SpeedTestEntry> entries)
        {
            var runs = new List<SpeedTestRun>();
            int i = 0;
            while (i < entries.Count)
            {
                var a = entries[i];
                var run = new SpeedTestRun();
                if (a.IsDownload) run.Download = a; else run.Upload = a;
                if (i + 1 < entries.Count)
                {
                    var b = entries[i + 1];
                    bool close = a.Time != null && b.Time != null && Math.Abs((a.Time.Value - b.Time.Value).TotalSeconds) < 120;
                    if (close && b.IsDownload != a.IsDownload)
                    {
                        if (b.IsDownload) run.Download = b; else run.Upload = b;
                        i++;
                    }
                }
                runs.Add(run);
                i++;
            }
            return runs.OrderByDescending(r => r.Time ?? DateTime.MinValue).ToList();
        }
    }
}
