using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static HomeNetPulse.UI.Ui;
using static HomeNetPulse.UI.C;

namespace HomeNetPulse.UI
{
    public static class DetailViews
    {
        static DashboardModel M => App.Model;
        static AppSettings S => App.Settings;

        public static FrameworkElement Build(Route route, Action onClose)
        {
            FrameworkElement page;
            switch (route.Kind)
            {
                case RouteKind.Internet: page = Internet(onClose); break;
                case RouteKind.Devices: page = Devices(onClose); break;
                case RouteKind.Gateway: page = Gateway(onClose); break;
                default:
                    var s = M.BaseStations.FirstOrDefault(x => x.Id == route.StationId);
                    page = s != null ? Station(s, onClose) : NotFound(onClose);
                    break;
            }
            page.Margin = new Thickness(18);
            return page;
        }

        static FrameworkElement NotFound(Action onClose) =>
            V(22, DetailHeader(Glyph.Router, "Base station not found", null, Health.Unknown, onClose: onClose),
                  Caption("It may have gone offline or been renamed. It reappears here once Bonjour sees it again."));

        static FrameworkElement Warning(string text) =>
            Box(Label(text, Glyph.Warning, 13, color: Palette.Orange, wrap: true), 12, new Thickness(12), B(Palette.Orange, 0.1));

        /// Uptime, DHCP pool use, problems and Wi-Fi clients, read from an AirPort with its password.
        static void AddAirPortStatus(Panel page, BaseStation station, bool isMain)
        {
            if (M.AirPortStatuses.TryGetValue(station.Id, out var a))
            {
                var rows = new List<UIElement>
                {
                    DetailRow("Up for", a.UptimeText, mono: false),
                    DetailRow("Last restart", a.LastRestart is DateTime lr ? Fmt.DateTimeAbbrev(lr) : null, mono: false),
                };
                if (a.PoolSize != null && (isMain || a.Leases.Count > 0))
                {
                    rows.Add(DetailRow("DHCP pool", a.PoolSummary, mono: false, tint: a.PoolNearlyFull ? Palette.Red : (Color?)null));
                    rows.Add(DetailRow("DHCP range", a.Range));
                    rows.Add(DetailRow("Lease time", a.LeaseTime is double lt ? Durations.Text(lt) : null, mono: false));
                    rows.Add(DetailRow("Reservations", a.Reservations.Inv()));
                }
                rows.Add(DetailRow("Problems", a.Problems.Count == 0 ? "None" : string.Join("; ", a.Problems), mono: false,
                                   tint: a.Problems.Count == 0 ? Palette.Green : Palette.Red));
                if (a.WirelessSummary is string w) rows.Add(DetailRow("Wi-Fi clients", $"{a.WirelessClientCount.Inv()} ({w})", mono: false));
                var weak = a.WeakClients;
                rows.Add(DetailRow("Weak signal", a.Radios.Count == 0 ? null : weak.Count.Inv(), mono: false,
                                   tint: weak.Count == 0 ? (Color?)null : Palette.Orange, last: weak.Count == 0));
                var shown = weak.Take(8).ToList();
                for (int i = 0; i < shown.Count; i++)
                {
                    var c = shown[i];
                    rows.Add(DetailRow(M.ClientName(c.MAC),
                        new[] { c.Rssi is int r ? r.Inv() + " dBm" : null, c.TxRateMbps is int t ? t.Inv() + " Mbps" : null }.JoinNonEmpty(" · "),
                        tint: Palette.Orange, last: i == shown.Count - 1));
                }
                page.Children.Add(DetailCard("Status", Glyph.Info, rows));
                var log = a.MeaningfulLog;
                if (log.Count > 0)
                    page.Children.Add(CollapsibleCard("airport-log-" + station.Id, $"System log ({log.Count.Inv()} lines)", Glyph.Book, () => new UIElement[]
                    {
                        Margin(T(string.Join("\n", log.Skip(Math.Max(0, log.Count - 60))), 11, mono: true, wrap: true), 0, 8, 0, 8),
                    }));
            }
            else if (M.AirPortStatusErrors.TryGetValue(station.Id, out var error)) page.Children.Add(Warning("Couldn't read this AirPort's status: " + error));
            else if (S.AirPortPassword.Length == 0)
                page.Children.Add(Caption($"Add the AirPort's base station password in Settings to see its uptime, {(isMain ? "DHCP leases, " : "")}Wi-Fi clients and {(isMain ? "" : "confirmed ")}backhaul."));
        }

        /// Everything connected to a base station's Wi-Fi, from its own client list, shown like Devices on Network.
        static void AddWiFiClients(Panel page, BaseStation station)
        {
            var devices = M.WiFiDevices(station);
            if (devices.Count == 0) return;
            var rows = V(0);
            for (int i = 0; i < devices.Count; i++) rows.Children.Add(DeviceRow(devices[i], i == devices.Count - 1));
            page.Children.Add(V(8, SectionTitle($"Wi-Fi Clients ({devices.Count.Inv()})", Glyph.WiFi), Group(rows)));
        }

        // MARK: Gateway

        static FrameworkElement Gateway(Action onClose)
        {
            var b = M.Broadband;
            var page = V(22,
                DetailHeader(Glyph.Gateway, "Fiber Gateway", S.RouterHost ?? S.RouterURL, M.GatewayHealth,
                             M.RouterReachable == false ? "Unreachable" : null, () => NetworkReport.Gateway(M), onClose),
                Row(10, ManageGatewayButton(prominent: true), Flex(Caption("Open the gateway's web interface in your browser"))),
                StatTileGrid(
                    StatTile("Line", b?.LineState ?? "—", tint: b?.LineState?.ToLowerInvariant().Contains("up") == true ? Palette.Green : (Color?)null),
                    StatTile("Link speed", b?.SpeedMbps == null ? "—" : DashboardView.FormatSpeed(b.SpeedMbps)),
                    StatTile("Ping", M.RouterPing?.AvgMs is double p ? p.F(0) : "—", "ms", Palette.PingTint(M.RouterPing)),
                    StatTile("Web UI", M.RouterLatencyMs is double l ? l.F(0) : "—", "ms")));
            if (M.RouterError != null) page.Children.Add(Warning(M.RouterError));

            var rows = new List<UIElement>
            {
                DetailRow("WAN IPv4", b?.WanIPv4),
                DetailRow("ISP gateway", b?.GatewayIPv4),
                DetailRow("Primary DNS", b?.PrimaryDNS),
                DetailRow("Secondary DNS", b?.SecondaryDNS),
                DetailRow("Fiber (PON)", b?.PonFriendly, tint: b?.PonHealthy == null ? (Color?)null : b.PonHealthy == true ? Palette.Green : Palette.Red),
            };
            if (b?.PonExplanation is string explain) rows.Add(V(0, Margin(Caption(explain), 0, 8, 0, 8), Divider()));
            rows.Add(DetailRow("WAN MAC", b?.WanMAC));
            rows.Add(DetailRow("Receive errors", b?.ReceiveErrors, tint: (Ext.ParseInt(b?.ReceiveErrors) ?? 0) > 0 ? Palette.Orange : (Color?)null));
            rows.Add(DetailRow("Receive drops", b?.ReceiveDrops, last: true));
            var broadband = V(8, DetailCard("Broadband", Glyph.Network, rows, Spacer(8), RebootButton(compact: true, prominent: true)));
            if (S.RouterPassword.Length == 0 || M.RebootStatus != null)
                broadband.Children.Add(Caption(M.RebootStatus ?? "Add the Device Access Code in Settings to enable reboot."));
            page.Children.Add(broadband);

            if (M.GatewayInfo != null || M.NatTable != null || M.NatTableError != null)
            {
                var gi = M.GatewayInfo;
                var n = M.NatTable;
                var deviceRows = new List<UIElement>
                {
                    DetailRow("Model", new[] { gi?.Manufacturer, gi?.Model }.JoinNonEmpty(" ").NilIfEmpty(), mono: false),
                    DetailRow("Firmware", gi?.Firmware),
                    DetailRow("Up for", gi?.UptimeText, mono: false),
                    DetailRow("Last restart", gi?.LastRestart is DateTime lr ? Fmt.DateTimeAbbrev(lr) : null, mono: false),
                    DetailRow("NAT sessions", n?.Summary ?? (M.NatTableError != null ? "Unavailable" : null), mono: false, last: n == null || n.TopHosts.Count == 0),
                };
                if (n != null)
                    for (int i = 0; i < n.TopHosts.Count; i++)
                        deviceRows.Add(DetailRow(NetworkReport.NatHostName(n.TopHosts[i].IP, M), n.TopHosts[i].Count.Inv(), last: i == n.TopHosts.Count - 1));
                page.Children.Add(DetailCard("Device", Glyph.Info, deviceRows));
                if (n == null && M.NatTableError != null) page.Children.Add(Caption("Couldn't read the NAT table: " + M.NatTableError));
            }

            page.Children.Add(LatencyViews.Card());
            page.Children.Add(SpeedTestSection());

            bool running = M.DevicePings.Any(p => p.Running);
            var run = running ? Busy("Running…", Look.Prominent) : Button("Run", () => _ = M.RunDevicePings(), style: Look.Prominent);
            run.IsEnabled = !running && M.RouterReachable == true;
            var pings = V(0);
            if (M.DevicePings.Count == 0) pings.Children.Add(Margin(T("Waiting for broadband stats…", 13, color: Palette.Secondary), 0, 12, 0, 12));
            for (int i = 0; i < M.DevicePings.Count; i++)
            {
                var dp = M.DevicePings[i];
                pings.Children.Add(PingResultCard("gw:" + dp.Id, dp.Label, dp.Host, dp.Result, dp.Error, dp.Running, dp.RawOutput, i == M.DevicePings.Count - 1));
            }
            page.Children.Add(V(10, SectionTitle("Ping from Gateway", Glyph.Antenna, Spacer(), run), Group(pings),
                Caption("The gateway runs each ping itself, so you can tell a Wi-Fi problem from an ISP problem.")));

            if (M.Fiber != null) page.Children.Add(FiberOptics(M.Fiber));

            if (b != null && b.Sections.Count > 0)
            {
                var all = V(14, T("All Statistics", 15, FontWeights.SemiBold));
                foreach (var section in b.Sections)
                {
                    var sec = section;
                    all.Children.Add(CollapsibleCard("stats:" + sec.Title, sec.Title, Glyph.Table,
                        () => sec.Rows.Select((row, i) => (UIElement)DetailRow(row.Key, row.Value.NilIfEmpty(), last: i == sec.Rows.Count - 1))));
                }
                page.Children.Add(all);
            }
            return page;
        }

        /// Run the gateway's built-in speed test and show its history.
        static FrameworkElement SpeedTestSection()
        {
            if (M.SpeedHistory.Count == 0 && S.RouterPassword.Length > 0 && !_speedHistoryRequested)
            {
                _speedHistoryRequested = true;
                _ = M.LoadSpeedHistory();
            }
            var latest = M.LatestSpeedRun;
            Button run;
            if (M.SpeedTestRunning) run = Busy("Testing…", Look.Prominent);
            else
            {
                run = Button("Run Speed Test", ConfirmSpeedTest, style: Look.Prominent);
                run.IsEnabled = S.RouterPassword.Length > 0 && M.RouterReachable == true;
            }
            string mbps(double? v) => v is double d ? Math.Round(d).ToString("N0", CultureInfo.CurrentCulture) : "—";
            var section = V(10,
                SectionTitle("Speed Test", Glyph.Speed, Spacer(), run),
                StatTileGrid(
                    StatTile("Download", mbps(latest?.Download?.Mbps), "Mbps", latest?.Download?.Succeeded == false ? Palette.Red : (Color?)null),
                    StatTile("Upload", mbps(latest?.Upload?.Mbps), "Mbps", latest?.Upload?.Succeeded == false ? Palette.Red : (Color?)null),
                    StatTile("Latency", mbps(latest?.LatencyMs), "ms"),
                    StatTile("Last tested", latest?.Time is DateTime t ? Fmt.Relative(t) : "—")));
            if (M.SpeedTestRunning) section.Children.Add(Label("The gateway is testing upload, then download. This takes about 30 seconds.", Glyph.Clock, 12, color: Palette.Secondary, wrap: true));
            else if (M.SpeedTestError != null) section.Children.Add(Label(M.SpeedTestError, Glyph.Warning, 12, color: Palette.Orange, wrap: true));
            else if (S.RouterPassword.Length == 0) section.Children.Add(Caption("Add the Device Access Code in Settings to run speed tests."));

            var runs = M.SpeedRuns;
            if (runs.Count > 1)
            {
                section.Children.Add(CollapsibleCard("speedHistory", $"History ({runs.Count})", Glyph.History, () => runs.Select((r, i) =>
                {
                    var row = Row(10, Flex(T(r.Time is DateTime rt ? Fmt.MonthDayTime(rt) : r.TimeText, 13)),
                                  T(r.Summary, 13, color: r.Succeeded ? Palette.Text : Palette.Red, tabular: true),
                                  r.LatencyMs is double l ? (UIElement)new Border { MinWidth = 44, Child = new TextBlock { Text = Math.Round(l).ToString(CultureInfo.InvariantCulture) + " ms", FontSize = 12, Foreground = B(Palette.Secondary), HorizontalAlignment = HorizontalAlignment.Right } } : null);
                    row.Margin = new Thickness(0, 9, 0, 9);
                    CopyMenu(row, "Speed test", ("Time", r.TimeText),
                        ("Download", r.Download?.Mbps is double d ? d.ToString(CultureInfo.InvariantCulture) + " Mbps" : null),
                        ("Upload", r.Upload?.Mbps is double u ? u.ToString(CultureInfo.InvariantCulture) + " Mbps" : null),
                        ("Latency", r.LatencyMs is double lat ? lat.ToString(CultureInfo.InvariantCulture) + " ms" : null));
                    return i < runs.Count - 1 ? (UIElement)V(0, row, Divider()) : row;
                })));
            }
            return section;
        }

        static bool _speedHistoryRequested;

        static void ConfirmSpeedTest()
        {
            if (Dialogs.Confirm(null, "Run a speed test from the gateway?",
                "For about 30 seconds the test uses your full connection, so video calls and streaming may stutter. Results are also lower while other devices are busy.",
                "Run Speed Test"))
                _ = M.RunSpeedTest();
        }

        /// Optical module readings with a status for each (cgi-bin/fiberstat.ha).
        static FrameworkElement FiberOptics(FiberStatus fiber)
        {
            var metrics = V(0);
            for (int i = 0; i < fiber.Metrics.Count; i++)
            {
                var m = fiber.Metrics[i];
                var left = V(2, T(m.DisplayName, 13));
                if (m.RangeText != null) left.Children.Add(Caption(new[] { m.RangeText, m.MarginText }.JoinNonEmpty(" · ")));
                var row = Row(10, Flex(left), Copyable(T(m.ValueText, 13, FontWeights.SemiBold, tabular: true), m.ValueText, m.DisplayName),
                              HealthPill(m.Status.Health(), m.Status.Label()));
                row.Margin = new Thickness(0, 9, 0, 9);
                metrics.Children.Add(i < fiber.Metrics.Count - 1 ? (UIElement)V(0, row, Divider()) : row);
            }
            var module = DetailCard("Optical Module", Glyph.Cable, new UIElement[]
            {
                DetailRow("Link", fiber.Value("Link State"), mono: false, tint: fiber.LinkUp == false ? Palette.Red : (Color?)null),
                DetailRow("Optical WAN", fiber.Value("Optical WAN Operational Status"), mono: false),
                DetailRow("Wavelength", fiber.Wavelength),
                DetailRow("Module", fiber.Module, mono: false),
                DetailRow("Serial", fiber.Value("Vendor SN"), last: true),
            }, fiber.ModuleUp == null ? null : HealthPill(fiber.ModuleUp == true ? Health.Good : Health.Down, fiber.ModuleUp == true ? "Up" : "Down"));
            return V(10,
                SectionTitle("Fiber Optics", Glyph.Beacon, HealthPill(fiber.Status.Health(), fiber.Status.Label())),
                Group(metrics),
                module,
                Caption("Readings and limits come from the fiber module itself. Receive power is the most useful: a drop toward the low limit usually means a dirty or bent fiber."));
        }

        // MARK: Base station

        static FrameworkElement Station(BaseStation station, Action onClose)
        {
            bool isMain = M.MainRouter?.Id == station.Id;
            var page = V(22,
                DetailHeader(isMain ? Glyph.Router : Glyph.Extender, station.Name, station.IPAddress ?? "resolving…", station.Health,
                             summary: () => NetworkReport.Station(station, M), onClose: onClose),
                Row(10, ManageAirPortButton(prominent: true), Flex(Caption(AirPortUtilityPath() != null ? "Open AirPort Utility" : "Get AirPort Utility for Windows from Apple"))),
                StatTileGrid(
                    StatTile("Avg ping", station.Ping?.AvgMs is double a ? a.F(1) : "—", "ms", Palette.PingTint(station.Ping)),
                    StatTile("Loss", station.Ping == null ? "—" : station.Ping.LossPercent.F(0), "%", (station.Ping?.LossPercent ?? 0) > 0 ? Palette.Orange : (Color?)null),
                    StatTile("Jitter", station.Ping?.JitterMs is double j ? j.F(1) : "—", "ms"),
                    StatTile("Admin port", station.AdminPortLatencyMs is double ap ? ap.F(0) : "—", station.AdminPortLatencyMs == null ? null : "ms",
                             station.AdminPortError == null ? (Color?)null : Palette.Red)));
            if (station.Ping is PingResult p && p.RttsMs.Count > 0)
            {
                var row = Row(12, Sparkline(p.RttsMs, p.Sent - p.Received, Palette.HealthColor(p.Health)),
                    p.MinMs is double mn && p.MaxMs is double mx ? T($"min {mn.F(1)} · max {mx.F(1)} ms · {p.Received}/{p.Sent} replies", 12, color: Palette.Secondary, tabular: true) : null, Spacer());
                page.Children.Add(row);
            }
            if (station.AdminPortError != null) page.Children.Add(Warning("Admin port 5009: " + station.AdminPortError));

            if (M.IsConnected(station) && M.WiFi is WiFiStatus wifi)
            {
                var rows = new List<UIElement>
                {
                    DetailRow("Status", "Connected", mono: false, tint: Palette.Accent),
                    DetailRow("Signal", new[] { wifi.SignalText, wifi.SignalQuality }.JoinNonEmpty(" · ").NilIfEmpty()),
                };
                if (wifi.Noise is int noise) rows.Add(DetailRow("Noise", $"{noise} dBm"));
                if (wifi.SNR is int snr) rows.Add(DetailRow("Signal-to-noise", $"{snr} dB"));
                if (wifi.Band != null) rows.Add(DetailRow("Band", WiFiStatus.BandText(wifi.Band)));
                if (wifi.Channel is int ch) rows.Add(DetailRow("Channel", new[] { ch.Inv(), wifi.ChannelWidthMHz is int cw ? $"{cw} MHz wide" : null }.JoinNonEmpty(" · ")));
                if (wifi.TxRateMbps is double rate) rows.Add(DetailRow("Link rate", rate.F(0) + " Mbps"));
                if (wifi.SSID != null) rows.Add(DetailRow("Network", wifi.SSID, mono: false));
                if (wifi.BSSID != null) rows.Add(DetailRow("Access point (BSSID)", wifi.BSSID));
                rows.Add(DetailRow("Identified", M.ConnectionMatch?.Label(), mono: false, last: true));
                page.Children.Add(DetailCard("Your Connection", Glyph.WiFi, rows));
            }

            AddAirPortStatus(page, station, isMain);
            AddWiFiClients(page, station);

            UIElement roleAction;
            if (!isMain) roleAction = Button("Set as Main Router", () => M.SetMainRouter(station));
            else if (S.MainRouterMAC != null) roleAction = Button("Auto-detect", () => M.SetMainRouter(null));
            else roleAction = Caption(M.DefaultGateway == station.IPAddress ? "This PC's default gateway" : "Auto-detected", wrap: false);
            var roleRows = new List<UIElement> { Margin(Row(8, T(isMain ? "Main router" : "Extender", 13, FontWeights.Medium), Spacer(), roleAction), 0, 10, 0, 10) };
            if (!isMain && M.BackhaulOf(station) is BaseStation.Backhaul backhaul)
            {
                roleRows.Add(Divider());
                roleRows.Add(DetailRow("Backhaul", backhaul.Label, mono: false, tint: backhaul.IsEthernet ? (Color?)null : Palette.Orange, last: true));
                roleRows.Add(Margin(Caption(backhaul.Explanation), bottom: 10));
            }
            page.Children.Add(DetailCard("Role", Glyph.Extenders, roleRows));

            page.Children.Add(DetailCard("Wireless", Glyph.WiFi, new UIElement[]
            {
                DetailRow("Network", station.NetworkName, mono: false),
                DetailRow("5 GHz channel", station.Channel5),
                DetailRow("2.4 GHz channel", station.Channel24, last: true),
            }));
            page.Children.Add(DetailCard("Device", Glyph.Info, new UIElement[]
            {
                DetailRow("Model", station.ModelName, mono: false),
                DetailRow("Firmware", station.Firmware),
                DetailRow("Ethernet MAC", station.EthernetMAC),
                DetailRow("Wireless MAC", station.WirelessMAC, last: true),
            }));
            var keys = station.Txt.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            page.Children.Add(CollapsibleCard("txt", "Bonjour TXT Record", Glyph.Braces,
                () => keys.Select((k, i) => (UIElement)DetailRow(k, station.Txt[k], last: i == keys.Count - 1))));
            return page;
        }

        // MARK: Internet

        static FrameworkElement Internet(Action onClose)
        {
            var results = S.PingTargets.Where(M.InternetPings.ContainsKey).Select(t => M.InternetPings[t]).ToList();
            double? loss = results.Count == 0 ? (double?)null : results.Average(r => r.LossPercent);
            var jitter = results.Where(r => r.JitterMs != null).Select(r => r.JitterMs.Value).ToList();
            var page = V(22,
                DetailHeader(Glyph.Globe, "Internet", M.Broadband?.WanIPv4 is string wan ? "WAN " + wan : null, M.InternetHealth,
                             summary: () => NetworkReport.Internet(M), onClose: onClose),
                StatTileGrid(
                    StatTile("Avg latency", M.InternetLatencyMs is double l ? l.F(1) : "—", "ms"),
                    StatTile("Loss", loss is double ls ? ls.F(0) : "—", "%", (loss ?? 0) > 0 ? Palette.Orange : (Color?)null),
                    StatTile("Jitter", jitter.Count == 0 ? "—" : jitter.Average().F(1), "ms"),
                    StatTile("Targets", S.PingTargets.Count.Inv())));

            var pings = V(0);
            for (int i = 0; i < S.PingTargets.Count; i++)
            {
                var t = S.PingTargets[i];
                M.InternetPings.TryGetValue(t, out var r);
                var label = r?.ResolvedAddress != null && r.ResolvedAddress != t ? r.ResolvedAddress : "Ping target";
                pings.Children.Add(PingResultCard("net:" + t, label, t, r, r?.Received == 0 ? r.Error : null, last: i == S.PingTargets.Count - 1));
            }
            page.Children.Add(V(10,
                SectionTitle("Ping from this PC", Glyph.Antenna, Spacer(), Button("Run", () => _ = M.RefreshInternet(), style: Look.Prominent)),
                Group(pings),
                Caption("Change targets in Settings.")));

            page.Children.Add(DnsSection());

            if (M.Broadband is BroadbandSummary b)
                page.Children.Add(DetailCard("Connection", Glyph.Network, new UIElement[]
                {
                    DetailRow("WAN IPv4", b.WanIPv4),
                    DetailRow("ISP gateway", b.GatewayIPv4),
                    DetailRow("Primary DNS", b.PrimaryDNS),
                    DetailRow("Secondary DNS", b.SecondaryDNS, last: true),
                }));
            return page;
        }

        /// DNS health: each server resolving each configured hostname.
        static FrameworkElement DnsSection()
        {
            var run = M.DnsChecking ? Busy("Checking…", Look.Prominent) : Button("Run", () => _ = M.RefreshDNS(), style: Look.Prominent);
            var list = V(0);
            if (M.DnsResults.Count == 0) list.Children.Add(Margin(T(M.DnsChecking ? "Checking DNS…" : "Not checked yet.", 13, color: Palette.Secondary), 0, 12, 0, 12));
            for (int i = 0; i < M.DnsResults.Count; i++) list.Children.Add(DnsServerRow(M.DnsResults[i], i == M.DnsResults.Count - 1));
            return V(10,
                SectionTitle("DNS", Glyph.Book, HealthPill(M.DnsHealth), Spacer(), run),
                Group(list),
                Caption($"Each server is asked directly for {string.Join(", ", S.DnsHostnames)}, so a broken resolver shows up even while cached names still work. “This device” is the DNS server this PC is set to use; if only it fails, the router, ISP and public servers show where the problem is. Change the hostnames in Settings."));
        }

        static FrameworkElement DnsServerRow(DNSServerResult result, bool last)
        {
            var key = "dns:" + result.Server.IP;
            bool expanded = ViewState.Get(key);
            var header = Row(10,
                Flex(V(2, T(result.Server.Label, 13, FontWeights.Medium), T(result.Server.IP, 12, mono: true, color: Palette.Secondary))),
                T(result.Summary, 12, color: result.Health == Health.Good ? Palette.Secondary : Palette.HealthColor(result.Health), tabular: true),
                HealthPill(result.Health),
                Icon(expanded ? "" : Glyph.ChevronDown, 11, Palette.Secondary));
            var headerHost = Tappable(new Border { Child = header, Padding = new Thickness(0, 10, 0, 10) }, () => ViewState.Toggle(key));
            var stack = V(0, headerHost);
            if (expanded)
            {
                var lookups = V(6);
                foreach (var l in result.Lookups)
                {
                    var value = T(l.Ok ? l.Addresses.FirstOrDefault() ?? "" : l.Error ?? "failed", 12, mono: true, color: l.Ok ? Palette.Secondary : Palette.Red);
                    lookups.Children.Add(Row(8, Icon(l.Ok ? Glyph.CheckFill : Glyph.ErrorFill, 12, l.Ok ? Palette.Green : Palette.Red),
                        T(l.Host, 12, mono: true), Spacer(8), Copyable(value, l.Addresses.FirstOrDefault()),
                        l.Ok && l.Ms is double ms ? T(ms < 10 ? ms.F(1) + " ms" : ms.F(0) + " ms", 11, color: Palette.Secondary, tabular: true) : null));
                }
                stack.Children.Add(Margin(lookups, bottom: 10));
            }
            if (!last) stack.Children.Add(Divider());
            return stack;
        }

        // MARK: Devices

        public enum DeviceSort { Address, Name, Latency, Connection }
        static DeviceSort _sort = DeviceSort.Address;
        static TextBox _search;

        static FrameworkElement Devices(Action onClose)
        {
            if (_search == null)
            {
                _search = new TextBox { FontSize = 13 };
                _search.TextChanged += (s, e) => Renderer.Now();
                SetPlaceholder(_search, "Search name, IP, MAC, maker or type");
            }
            bool hadFocus = _search.IsKeyboardFocusWithin;
            int caret = _search.CaretIndex;
            Detach(_search);

            var query = _search.Text.Trim();
            IEnumerable<LANDevice> list = M.LanDevices;
            if (query.Length > 0)
                list = list.Where(d => new[] { M.DisplayName(d), d.IP, d.MAC ?? "", d.Manufacturer ?? "", string.Join(" ", d.Services), M.ConnectionOf(d)?.Label ?? "" }.Any(x => x.ContainsCI(query)));
            list = _sort switch
            {
                DeviceSort.Name => list.OrderBy(d => M.DisplayName(d), StringComparer.CurrentCultureIgnoreCase),
                DeviceSort.Latency => list.OrderBy(d => d.LatencyMs ?? double.PositiveInfinity),
                DeviceSort.Connection => list.OrderBy(d => M.ConnectionOf(d)?.SortKey ?? "2", StringComparer.Ordinal).ThenBy(d => d.SortKey),
                _ => list.OrderBy(d => d.SortKey),
            };
            var filtered = list.ToList();

            var scan = M.LanScanning ? Busy("Scanning", Look.Prominent) : Button("Scan", () => _ = M.ScanLAN(), style: Look.Prominent);
            var controls = V(10, _search,
                Row(10, T("Sort", 13, color: Palette.Secondary),
                    Segmented(new[] { (DeviceSort.Address, "Address"), (DeviceSort.Name, "Name"), (DeviceSort.Latency, "Latency"), (DeviceSort.Connection, "Connection") }, _sort, v => { _sort = v; Renderer.Now(); }),
                    Spacer(), scan));
            var page = V(22,
                DetailHeader(Glyph.Devices, "Devices on Network", M.LanInterface == null ? null : $"{M.LanInterface.Cidr} · {M.LanInterface.Name}",
                             M.LanDevices.Count == 0 ? Health.Unknown : Health.Good,
                             M.LanScanning ? "Scanning…" : $"{M.LanDevices.Count} found", () => NetworkReport.Devices(M), onClose),
                controls);
            if (M.LanScanning) page.Children.Add(Progress(M.LanProgress));
            var rows = V(0);
            if (filtered.Count == 0) rows.Children.Add(Margin(T(M.LanScanning ? "Scanning your network…" : "No devices found.", 13, color: Palette.Secondary), 0, 14, 0, 14));
            for (int i = 0; i < filtered.Count; i++) rows.Children.Add(DeviceRow(filtered[i], i == filtered.Count - 1));
            page.Children.Add(Group(rows));
            page.Children.Add(Caption("Found by pinging every address on your network, then reading names over Bonjour, reverse DNS and NetBIOS, and hardware addresses from the ARP table. Devices that are asleep may be missing until they wake."));

            if (hadFocus)
                page.Dispatcher.BeginInvoke(new Action(() => { _search.Focus(); _search.CaretIndex = Math.Min(caret, _search.Text.Length); }), System.Windows.Threading.DispatcherPriority.Input);
            return page;
        }

        static void SetPlaceholder(TextBox box, string text)
        {
            var hint = new VisualBrush
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                Transform = new TranslateTransform(7, 0),
                Visual = new TextBlock { Text = text, FontSize = 13, FontFamily = Palette.UIFont, Foreground = B(Palette.Tertiary) },
            };
            void update() => box.Background = box.Text.Length == 0 && !box.IsKeyboardFocused ? hint : B(Palette.InsetBg);
            box.TextChanged += (s, e) => update();
            box.GotKeyboardFocus += (s, e) => update();
            box.LostKeyboardFocus += (s, e) => update();
            update();
        }

        static string DeviceGlyph(LANDevice d, string name, DeviceRole role)
        {
            if (role?.Kind == DeviceRoleKind.ThisDevice) return Glyph.Person;
            if (role != null) return Glyph.Router;
            var s = d.Services;
            if (s.Contains("Printer")) return Glyph.Printer;
            if (s.Contains("Chromecast") || name.ContainsCI("tv")) return Glyph.TV;
            if (s.Contains("Apple device")) return name.ContainsCI("ipad") ? Glyph.Tablet : name.ContainsCI("mac") ? Glyph.Laptop : Glyph.TV;
            if (s.Contains("AirPlay audio") || s.Contains("Sonos") || s.Contains("Spotify Connect")) return Glyph.Speaker;
            if (s.Contains("HomeKit") || s.Contains("Matter")) return Glyph.Home;
            if (s.Contains("File sharing")) return Glyph.Drive;
            return Glyph.Question;
        }

        static FrameworkElement DeviceRow(LANDevice device, bool last)
        {
            var name = M.DisplayName(device);
            var role = M.Role(device);
            bool unknown = device.HostName == null && role == null && device.Manufacturer == null;
            string roleText = role?.Kind switch
            {
                DeviceRoleKind.ThisDevice => "This device",
                DeviceRoleKind.MainRouter => "Router",
                DeviceRoleKind.BaseStation => "Base station",
                _ => null,
            };
            var title = Row(6, T(name, 13, FontWeights.Medium, unknown ? Palette.Secondary : Palette.Text),
                roleText == null ? null : Box(T(roleText, 10.5, FontWeights.SemiBold, Palette.Accent), 999, new Thickness(6, 1, 6, 1), B(Palette.Accent, 0.12)),
                Spacer());
            var text = V(2, title, T(string.Join(" · ", new[] { device.IP }.Concat(device.Services)), 12, color: Palette.Secondary));
            var connection = M.ConnectionOf(device);
            if (connection != null)
                text.Children.Add(Label(connection.Label, connection.IsWired ? Glyph.Cable : Glyph.WiFi, 12,
                                        color: connection.IsWeak ? Palette.Orange : Palette.Secondary));
            if (device.MAC != null)
            {
                var macRow = Row(6, T(device.MAC, 11, mono: true, color: Palette.Secondary),
                    device.Manufacturer == null ? null : Flex(T(device.Manufacturer, 11, FontWeights.Medium, Palette.Secondary)),
                    device.IsPrivateMAC ? Tip(T("Private address", 11, color: Palette.Secondary), "A randomized Wi-Fi address, typical for phones, tablets and laptops.") : null,
                    device.Manufacturer == null ? Spacer() : null);
                text.Children.Add(macRow);
            }
            UIElement latency = device.LatencyMs is double ms
                ? (UIElement)T(ms < 10 ? ms.F(1) + " ms" : ms.F(0) + " ms", 12, color: ms > 100 ? Palette.Orange : Palette.Secondary, tabular: true)
                : T("no ping", 12, color: Palette.Tertiary);
            var row = Row(12, new Border { Width = 26, Child = Icon(DeviceGlyph(device, name, role), 16, unknown ? Palette.Secondary : Palette.Accent) }, Flex(text), latency);
            row.Margin = new Thickness(0, 8, 0, 8);
            CopyMenu(row, name, ("Name", device.HostName), ("IP Address", device.IP), ("MAC Address", device.MAC),
                ("Manufacturer", device.Manufacturer), ("Services", string.Join(", ", device.Services).NilIfEmpty()),
                ("Connection", connection?.Label));
            row.Background = Brushes.Transparent;
            return last ? (FrameworkElement)row : V(0, row, Divider());
        }
    }
}
