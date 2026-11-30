using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HomeNetPulse
{
    /// Plain-text reports of what the app currently knows, written to be pasted into a chat with an
    /// AI assistant (or a support ticket) when diagnosing a network problem. Never includes the
    /// gateway's access code.
    public static class NetworkReport
    {
        /// Everything: the whole chain from this PC out to the internet, plus the LAN devices.
        public static string Network(DashboardModel m)
        {
            var r = new Report();
            r.Title("Home network diagnostic report");
            r.Line("Generated", Fmt.Timestamp(DateTime.Now));
            r.Line("App", $"{AppInfo.DisplayName} {AppInfo.VersionString} for Windows");
            r.Line("Overall", $"{m.OverallHealth.Label()}: {m.OverallSummary}");
            r.Line("Network verification", VerificationText(m.Verification));
            r.Line("Topology", $"This device → Wi-Fi base station → main AirPort router → fiber gateway ({m.Settings.RouterHost ?? "?"}) → ISP → internet");
            r.Blank();
            ThisDevice(m, r);
            Internet(m, r);
            Gateway(m, r);
            if (m.MainRouter is BaseStation main) Station(main, m, r);
            foreach (var s in m.Extenders) Station(s, m, r);
            if (m.BaseStations.Count == 0)
            {
                r.Section("AirPort base stations");
                r.Line("Status", m.DiscoveryError ?? "None found on Bonjour");
            }
            Devices(m, r);
            return r.Text;
        }

        /// A health change with the whole-network report as it was at that moment.
        public static string Event(List<HealthChange> changes, DashboardModel m)
        {
            var r = new Report();
            r.Title("Network change: " + string.Join(", ", changes.Select(c => c.Title)));
            foreach (var c in changes) r.Line(c.Component, $"{c.FromHealth.Label()} → {c.ToHealth.Label()}");
            r.Blank();
            return r.Text + Network(m);
        }

        public static string Internet(DashboardModel m) { var r = Header("Internet"); Internet(m, r); return r.Text; }
        public static string Gateway(DashboardModel m) { var r = Header("Fiber gateway"); Gateway(m, r); return r.Text; }
        public static string Station(BaseStation s, DashboardModel m) { var r = Header("AirPort base station " + s.Name); Station(s, m, r); return r.Text; }
        public static string Devices(DashboardModel m) { var r = Header("Devices on the local network"); Devices(m, r); return r.Text; }

        // MARK: Sections

        static void ThisDevice(DashboardModel m, Report r)
        {
            r.Section("This device");
            r.Line("Platform", "PC, " + OSInfo.Description);
            r.Line("On local network", m.OnLocalNetwork == null ? null : m.OnLocalNetwork == true ? "Yes (Wi-Fi or Ethernet)" : "No (offline or not on Wi-Fi / Ethernet)");
            r.Line("IP address", m.LanInterface == null ? null : $"{m.LanInterface.IP} ({m.LanInterface.Cidr}, {m.LanInterface.Name})");
            r.Line("Default gateway", m.DefaultGateway);
            r.Line("Configured DNS servers", m.SystemDNS.Count == 0 ? null : string.Join(", ", m.SystemDNS));
            if (m.WiFi is WiFiStatus w)
            {
                r.Line("Wi-Fi network", w.SSID);
                r.Line("Access point (BSSID)", w.BSSID);
                r.Line("Band / channel", new[] { WiFiStatus.BandText(w.Band), w.Channel is int ch ? $"channel {ch}" : null, w.ChannelWidthMHz is int cw ? $"{cw} MHz wide" : null }.JoinNonEmpty(", ").NilIfEmpty());
                r.Line("Signal", new[] { w.SignalText, w.SignalQuality }.JoinNonEmpty(" ").NilIfEmpty());
                r.Line("Noise", w.Noise is int n ? $"{n} dBm" : null);
                r.Line("Signal-to-noise", w.SNR is int snr ? $"{snr} dB" : null);
                r.Line("Link rate", w.TxRateMbps is double rate ? rate.F(0) + " Mbps" : null);
                var station = m.BaseStations.FirstOrDefault(m.IsConnected);
                r.Line("Connected base station", station == null ? null : new[] { station.Name, m.ConnectionMatch?.Label() }.JoinNonEmpty(", "));
            }
            else
            {
                r.Line("Wi-Fi", WiFiReader.AccessDenied ? "Not readable (Windows Location access is off for desktop apps)" : "Not connected or not readable");
            }
            r.Blank();
        }

        static void Internet(DashboardModel m, Report r)
        {
            r.Section("Internet");
            r.Line("Health", $"{m.InternetHealth.Label()} (pings {m.PingHealth.Label()}, DNS {m.DnsHealth.Label()})");
            r.Sub("Pings from this device");
            foreach (var target in m.Settings.PingTargets)
                r.Item(target, m.InternetPings.TryGetValue(target, out var p) ? PingText(p) : "not run yet");
            if (m.DnsResults.Count > 0)
            {
                r.Sub("DNS checks (direct queries to each server, bypassing the cache)");
                foreach (var d in m.DnsResults)
                {
                    r.Item($"{d.Server.Label} {d.Server.IP}", $"{d.Health.Label()}, {d.Summary}");
                    foreach (var l in d.Lookups)
                    {
                        var result = l.Ok
                            ? string.Join(", ", l.Addresses) + (l.Ms is double ms ? $" in {ms.F(0)} ms" : "")
                            : "FAILED: " + (l.Error ?? "no answer");
                        r.Item("  " + l.Host, result);
                    }
                }
            }
            r.Blank();
        }

        static void Gateway(DashboardModel m, Report r)
        {
            r.Section("Fiber gateway (ISP-provided)");
            r.Line("Address", m.Settings.RouterBaseURL?.AbsoluteUri);
            r.Line("Health", m.GatewayHealth.Label());
            r.Line("Web interface", m.RouterReachable == null ? null : m.RouterReachable == true ? "Reachable" + (m.RouterLatencyMs is double l ? $", {l.F(0)} ms" : "") : "Unreachable");
            r.Line("Ping from this device", m.RouterPing == null ? null : PingText(m.RouterPing));
            r.Line("Error", m.RouterError);
            if (m.Broadband is BroadbandSummary b)
            {
                r.Sub("Broadband");
                r.Item("Line state", b.LineState);
                r.Item("Link speed", b.SpeedMbps == null ? null : b.SpeedMbps + " Mbps");
                r.Item("Fiber (PON) state", new[] { b.PonFriendly, b.PonExplanation }.JoinNonEmpty(": ").NilIfEmpty());
                r.Item("WAN IPv4", b.WanIPv4);
                r.Item("ISP gateway", b.GatewayIPv4);
                r.Item("ISP primary DNS", b.PrimaryDNS);
                r.Item("ISP secondary DNS", b.SecondaryDNS);
                r.Item("WAN MAC", b.WanMAC);
                r.Item("Receive errors", b.ReceiveErrors);
                r.Item("Receive drops", b.ReceiveDrops);
            }
            if (m.LatestSpeedRun is SpeedTestRun run)
            {
                r.Sub("Latest speed test (run by the gateway)");
                r.Item("When", run.Time is DateTime t ? Fmt.Timestamp(t) : run.TimeText);
                r.Item("Download", run.Download == null ? null : SpeedText(run.Download));
                r.Item("Upload", run.Upload == null ? null : SpeedText(run.Upload));
                r.Item("Latency", run.LatencyMs is double lat ? lat.F(0) + " ms" : null);
                var runs = m.SpeedRuns;
                if (runs.Count > 1)
                {
                    var older = runs.Skip(1).Take(4).Select(o =>
                        $"{(o.Time is DateTime ot ? Fmt.Timestamp(ot) : o.TimeText)}: ↓{(o.Download?.Mbps is double d ? d.F(0) : "?")} ↑{(o.Upload?.Mbps is double u ? u.F(0) : "?")} Mbps");
                    r.Item("Earlier tests", string.Join("; ", older));
                }
            }
            if (m.DevicePings.Any(p => p.Result != null || p.Error != null))
            {
                r.Sub("Pings run by the gateway itself");
                foreach (var p in m.DevicePings)
                    r.Item($"{p.Label} {p.Host}", p.Error != null ? "FAILED: " + p.Error : p.Result != null ? PingText(p.Result) : "not run");
            }
            if (m.Fiber is FiberStatus f)
            {
                r.Sub($"Fiber optics ({f.Status.Label()})");
                foreach (var metric in f.Metrics)
                    r.Item(metric.DisplayName, $"{metric.ValueText}, {metric.Status.Label()}{(metric.RangeText is string range ? ", " + range : "")}");
                r.Sub($"Optical module ({(f.ModuleUp == null ? "unknown" : f.ModuleUp == true ? "Up" : "Down")})");
                r.Item("Link", f.Value("Link State"));
                r.Item("Optical WAN", f.Value("Optical WAN Operational Status"));
                r.Item("Wavelength", f.Wavelength);
                r.Item("Module", f.Module);
            }
            r.Blank();
        }

        static void Station(BaseStation s, DashboardModel m, Report r)
        {
            bool isMain = m.MainRouter?.Id == s.Id;
            r.Section($"AirPort: {s.Name} ({(isMain ? "main router" : "extender")})");
            r.Line("Model", s.ModelName);
            r.Line("Firmware", s.Firmware);
            r.Line("Health", s.Health.Label());
            r.Line("IP address", s.IPAddress);
            r.Line("Ping", s.Ping == null ? null : PingText(s.Ping));
            r.Line("Admin port 5009", s.AdminPortError != null ? "FAILED: " + s.AdminPortError : s.AdminPortLatencyMs is double l ? $"reachable, {l.F(0)} ms" : null);
            if (!isMain && m.MainRouter is BaseStation main && s.BackhaulTo(main) is BaseStation.Backhaul backhaul)
                r.Line("Backhaul", $"{backhaul.Label}. {backhaul.Explanation}");
            r.Line("Wi-Fi network", s.NetworkName);
            r.Line("5 GHz channel", s.Channel5);
            r.Line("2.4 GHz channel", s.Channel24);
            r.Line("Ethernet MAC", s.EthernetMAC);
            r.Line("Wireless MAC", s.WirelessMAC);
            r.Line("This device is connected to it", m.IsConnected(s) ? "Yes" : "No");
            r.Line("Bonjour TXT", string.Join(", ", s.Txt.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => $"{k}={s.Txt[k]}")).NilIfEmpty());
            r.Blank();
        }

        static void Devices(DashboardModel m, Report r)
        {
            r.Section("Devices on the local network");
            if (m.LanDevices.Count == 0)
            {
                r.Line("Status", m.LanScanning ? "Scan in progress" : "Not scanned yet");
                r.Blank();
                return;
            }
            r.Line("Last scan", m.LastLANScan is DateTime t ? Fmt.Timestamp(t) : null);
            r.Line("Subnet", m.LanInterface?.Cidr);
            r.Line("Count", m.LanDevices.Count.Inv());
            foreach (var d in m.LanDevices)
            {
                var parts = new[]
                {
                    m.DisplayName(d),
                    d.MAC == null ? null : "MAC " + d.MAC + (d.IsPrivateMAC ? " (private)" : ""),
                    d.Manufacturer,
                    d.LatencyMs is double ms ? ms.F(0) + " ms" : null,
                    d.Services.Count == 0 ? null : string.Join(", ", d.Services),
                };
                r.Item(d.IP, parts.JoinNonEmpty(" · "));
            }
            r.Blank();
        }

        // MARK: Helpers

        static Report Header(string title)
        {
            var r = new Report();
            r.Title(title);
            r.Line("Generated", Fmt.Timestamp(DateTime.Now));
            r.Line("App", $"{AppInfo.DisplayName} {AppInfo.VersionString} for Windows");
            r.Blank();
            return r;
        }

        public static string PingText(PingResult p)
        {
            if (p.Received <= 0) return $"no reply ({p.Sent} sent)" + (p.Error != null ? ", " + p.Error : "");
            var s = $"{p.Received}/{p.Sent} replies";
            if (p.AvgMs is double avg) s += $", avg {avg.F(1)} ms";
            if (p.MinMs is double lo && p.MaxMs is double hi) s += $" (min {lo.F(1)}, max {hi.F(1)})";
            if (p.JitterMs is double j) s += $", jitter {j.F(1)} ms";
            if (p.LossPercent > 0) s += $", {p.LossPercent.F(0)}% loss";
            return s;
        }

        static string SpeedText(SpeedTestEntry e)
        {
            if (!e.Succeeded) return $"failed ({e.Status})";
            return e.Mbps is double mbps ? mbps.F(0) + " Mbps" : e.Status;
        }

        static string VerificationText(NetworkVerification v) => v.Kind switch
        {
            VerificationKind.Checking => "Checking",
            VerificationKind.NotConfigured => "Not set up",
            VerificationKind.Verified => $"Verified ({v.Detail})",
            _ => $"MISMATCH: {v.Detail}",
        };

        /// Builds the indented "Key: value" text. Lines with no value are left out.
        sealed class Report
        {
            readonly StringBuilder _sb = new StringBuilder();
            public string Text => _sb.ToString();
            public void Title(string s) => _sb.Append("# ").Append(s).Append('\n');
            public void Section(string s) => _sb.Append("## ").Append(s).Append('\n');
            public void Sub(string s) => _sb.Append("### ").Append(s).Append('\n');
            public void Blank() => _sb.Append('\n');
            public void Line(string key, string value)
            {
                if (string.IsNullOrEmpty(value)) return;
                _sb.Append("- ").Append(key).Append(": ").Append(value).Append('\n');
            }
            public void Item(string key, string value) => Line(key, value);
        }
    }
}
