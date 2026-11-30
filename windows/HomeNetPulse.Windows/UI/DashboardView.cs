using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static HomeNetPulse.UI.Ui;
using static HomeNetPulse.UI.C;

namespace HomeNetPulse.UI
{
    /// The topology chain: Internet → fiber gateway → main AirPort → other base stations, then devices and history.
    public static class DashboardView
    {
        static DashboardModel M => App.Model;
        static AppSettings S => App.Settings;

        public static FrameworkElement Build(MainWindow w)
        {
            if (M.OnLocalNetwork == false) return ConnectToWiFi();
            var stack = V(0,
                Margin(VerificationBanner(), bottom: 18),
                InternetNode(w),
                Connector(M.GatewayHealth == Health.Down ? Health.Down : M.InternetHealth, IspHopLabel),
                GatewayNode(w),
                Connector(M.MainRouter?.Health ?? Health.Unknown, M.RouterPing == null ? null : $"{S.RouterHost ?? "gateway"} · {M.RouterPing.ShortSummary}"),
                RouterNode(w));
            if (M.Extenders.Count > 0)
            {
                stack.Children.Add(Connector(M.ExtendersHealth, null));
                stack.Children.Add(ExtendersNode(w));
            }
            stack.Children.Add(Margin(DevicesNode(w), top: 28));
            stack.Children.Add(Margin(HistoryViews.Card(w), top: 16));
            stack.Children.Add(Margin(Footer(), top: 20));
            stack.Margin = new Thickness(16);
            stack.MaxWidth = 760;
            stack.HorizontalAlignment = HorizontalAlignment.Stretch;
            var host = new Grid();
            host.Children.Add(stack);
            return host;
        }

        static string IspHopLabel
        {
            get
            {
                var gw = M.Broadband?.GatewayIPv4;
                if (gw == null) return null;
                var r = M.DevicePings.FirstOrDefault(p => p.Host == gw)?.Result;
                return r != null ? $"ISP {gw} · {r.ShortSummary}" : $"ISP gateway {gw}";
            }
        }

        // MARK: Internet

        static FrameworkElement InternetNode(MainWindow w)
        {
            var metrics = S.PingTargets.Select(t =>
            {
                M.InternetPings.TryGetValue(t, out var r);
                return new Metric(t, r?.ShortSummary ?? "testing…", Palette.PingTint(r));
            }).ToList();
            metrics.Add(DnsMetric(M.PrimaryDNSResult, M.DnsChecking));
            var node = TopologyNode("Internet", M.Broadband?.WanIPv4 is string wan ? "WAN " + wan : null, Glyph.Globe, M.InternetHealth,
                                    V(12, MetricGrid(metrics), DetailsFooter(w, Route.Internet)), selected: w.Inspected?.Equals(Route.Internet) == true);
            Tappable(node, () => w.Open(Route.Internet));
            var copy = new List<(string, string)> { ("WAN IP", M.Broadband?.WanIPv4) };
            copy.AddRange(S.PingTargets.Select(t => (t, M.InternetPings.TryGetValue(t, out var p) ? p.ShortSummary : null)));
            return CopyMenu(node, "Internet", copy.ToArray());
        }

        public static Metric DnsMetric(DNSServerResult r, bool checking)
        {
            if (r == null) return new Metric("DNS", checking ? "testing…" : null);
            var text = r.Health switch
            {
                Health.Good => "OK · " + r.Summary,
                Health.Degraded => "Partial · " + r.Summary,
                Health.Down => "Failing",
                _ => "—",
            };
            return new Metric("DNS", text, r.Health == Health.Good ? (Color?)null : Palette.HealthColor(r.Health));
        }

        // MARK: Gateway

        static FrameworkElement GatewayNode(MainWindow w)
        {
            var b = M.Broadband;
            var metrics = new[]
            {
                new Metric("Line", b?.LineState, b?.LineState?.ToLowerInvariant().Contains("up") == true ? Palette.Green : (Color?)null),
                new Metric("Link", b?.SpeedMbps == null ? null : FormatSpeed(b.SpeedMbps)),
                new Metric("Speed Test", M.SpeedTestRunning ? "Testing…" : M.LatestSpeedRun?.Summary),
                new Metric("Fiber (PON)", b?.PonFriendly, b?.PonHealthy == null ? (Color?)null : b.PonHealthy == true ? Palette.Green : Palette.Red),
                new Metric("ISP Gateway", b?.GatewayIPv4),
                new Metric("ISP DNS", b?.PrimaryDNS),
                new Metric("Web UI", M.RouterLatencyMs is double l ? l.F(0) + " ms" : null),
                new Metric("Optics", M.Fiber?.Summary, M.Fiber == null ? null : Palette.OpticsTint(M.Fiber.Status)),
            };
            var content = V(12, MetricGrid(metrics));
            if (M.RouterError != null)
                content.Children.Add(Margin(Label(M.RouterError, Glyph.Warning, 12, color: Palette.Orange, wrap: true), left: Topology.ContentInset));
            content.Children.Add(Margin(GatewayActions(w), left: Topology.ContentInset));
            var node = TopologyNode("Fiber Gateway", S.RouterHost ?? S.RouterURL, Glyph.Gateway, M.GatewayHealth, content,
                                    statusText: M.RouterReachable == false ? "Unreachable" : null, selected: w.Inspected?.Equals(Route.Gateway) == true);
            Tappable(node, () => w.Open(Route.Gateway));
            return CopyMenu(node, "Fiber Gateway",
                ("Gateway Address", S.RouterHost), ("WAN IP", b?.WanIPv4), ("ISP Gateway", b?.GatewayIPv4),
                ("Primary DNS", b?.PrimaryDNS), ("Secondary DNS", b?.SecondaryDNS), ("WAN MAC", b?.WanMAC), ("Fiber (PON)", b?.PonStatus));
        }

        static FrameworkElement GatewayActions(MainWindow w)
        {
            bool pinging = M.DevicePings.Any(p => p.Running);
            FrameworkElement ping;
            if (pinging) ping = Busy("Pinging…");
            else
            {
                var pb = Button(w.Compact ? "Ping" : "Ping from Gateway", () => _ = M.RunDevicePings(), Glyph.Antenna);
                pb.IsEnabled = M.RouterReachable == true;
                ping = pb;
            }
            var left = H(8, ping, RebootButton(compact: true));
            var right = H(8, ManageGatewayButton(compact: w.Compact), DetailsButton(() => w.Open(Route.Gateway), iconOnly: w.Compact));
            return Row(8, left, Spacer(), right);
        }

        public static string FormatSpeed(string mbps)
        {
            if (!(Ext.ParseDouble(mbps) is double v)) return mbps + " Mbps";
            return v >= 1000 ? (v / 1000).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " Gbps" : mbps + " Mbps";
        }

        public static (string, string)[] CopyItems(BaseStation s) => new[]
        {
            ("Name", s.Name), ("IP Address", s.IPAddress), ("Ethernet MAC", s.EthernetMAC), ("Wireless MAC", s.WirelessMAC),
            ("Wi-Fi Network", s.NetworkName), ("Firmware", s.Firmware), ("Model", s.ModelName),
        };

        // MARK: Router

        static FrameworkElement RouterNode(MainWindow w)
        {
            var r = M.MainRouter;
            if (r == null)
                return TopologyNode("Router", M.DiscoveryError ?? "Searching for AirPort base stations…", Glyph.Router, Health.Unknown, null);
            var route = Route.Station(r.Id);
            var node = TopologyNode(r.Name, r.IPAddress ?? "resolving…", Glyph.Router, r.Health,
                                    V(12, StationMetrics(r), DetailsFooter(w, route, manageAirPort: true)),
                                    connected: M.IsConnected(r) ? M.WiFi : null, selected: w.Inspected?.Equals(route) == true);
            Tappable(node, () => w.Open(route));
            return CopyMenu(node, r.Name, CopyItems(r));
        }

        static FrameworkElement StationMetrics(BaseStation s) => MetricGrid(new[]
        {
            new Metric("Ping", s.Ping?.ShortSummary, Palette.PingTint(s.Ping)),
            new Metric("Model", s.ModelName),
            new Metric("Firmware", s.Firmware),
            new Metric("Wi-Fi", s.NetworkName),
            new Metric("5 GHz", s.Channel5 == null ? null : "Channel " + s.Channel5),
            new Metric("2.4 GHz", s.Channel24 == null ? null : "Channel " + s.Channel24),
        });

        // MARK: Extenders

        static FrameworkElement ExtendersNode(MainWindow w)
        {
            var list = V(8);
            foreach (var s in M.Extenders)
            {
                var route = Route.Station(s.Id);
                var text = V(2, T(s.Name, 13, FontWeights.SemiBold),
                    T(new[] { s.IPAddress ?? "resolving…", s.Ping?.ShortSummary }.JoinNonEmpty(" · "), 12, color: Palette.PingTint(s.Ping) ?? Palette.Secondary, tabular: true),
                    T(new[] { s.ModelName, M.MainRouter != null && s.BackhaulTo(M.MainRouter) is BaseStation.Backhaul bh ? bh.Label + " backhaul" : null }.JoinNonEmpty(" · "), 11, color: Palette.Secondary));
                if (M.IsConnected(s) && M.WiFi != null) text.Children.Add(Margin(ConnectedBadge(M.WiFi, compact: w.Compact), top: 2));
                var row = Row(12, NodeIcon(Glyph.Extender, s.Health, 32), Flex(text), HealthPill(s.Health),
                              ManageAirPortButton(compact: true), DetailsButton(() => w.Open(route), iconOnly: w.Compact));
                bool selected = w.Inspected?.Equals(route) == true;
                var box = Box(row, 10, new Thickness(selected ? 9 : 10), B(Palette.InsetBg), selected ? B(Palette.Accent) : null, selected ? 2 : 0);
                Tappable(box, () => w.Open(route));
                list.Children.Add(CopyMenu(box, s.Name, CopyItems(s)));
            }
            var n = M.Extenders.Count;
            return TopologyNode("Other Base Stations", $"{n} extender{(n == 1 ? "" : "s")}", Glyph.Extenders, M.ExtendersHealth, list);
        }

        // MARK: Devices

        static FrameworkElement DevicesNode(MainWindow w)
        {
            var devices = M.LanDevices;
            int named = devices.Count(d => d.HostName != null);
            int slow = devices.Count(d => (d.LatencyMs ?? 0) > 100);
            FrameworkElement body;
            if (M.LanScanning && devices.Count == 0) body = Margin(Progress(M.LanProgress), left: Topology.ContentInset, top: 4, bottom: 4);
            else body = MetricGrid(new[]
            {
                new Metric("Devices", devices.Count == 0 ? null : devices.Count.Inv()),
                new Metric("Named", devices.Count == 0 ? null : named.Inv()),
                new Metric("Private MACs", devices.Any(d => d.MAC != null) ? devices.Count(d => d.IsPrivateMAC).Inv() : null),
                new Metric("Slow (>100 ms)", devices.Count == 0 ? null : slow.Inv(), slow > 0 ? Palette.Orange : (Color?)null),
                new Metric("Last scan", M.LastLANScan is DateTime t ? Fmt.TimeShort(t) : null),
            });
            var node = TopologyNode("Devices on Network", M.LanInterface?.Cidr, Glyph.Devices, devices.Count == 0 ? Health.Unknown : Health.Good,
                                    V(12, body, DetailsFooter(w, Route.Devices)),
                                    statusText: M.LanScanning ? "Scanning…" : devices.Count == 0 ? null : $"{devices.Count} found",
                                    selected: w.Inspected?.Equals(Route.Devices) == true);
            return Tappable(node, () => w.Open(Route.Devices));
        }

        /// Bottom-right Details button, aligned with the gateway card's action row.
        static FrameworkElement DetailsFooter(MainWindow w, Route route, bool manageAirPort = false)
        {
            var row = Row(8, Spacer(), manageAirPort ? ManageAirPortButton() : null, DetailsButton(() => w.Open(route)));
            row.Margin = new Thickness(Topology.ContentInset, 0, 0, 0);
            return row;
        }

        static FrameworkElement Footer()
        {
            var text = M.LastRefresh is DateTime last
                ? $"Updated {Fmt.TimeStandard(last)} · auto-refresh every {(int)S.RefreshInterval}s"
                : "Checking your network…";
            return Caption(text);
        }

        /// Shown instead of the dashboard when the PC isn't on Wi-Fi or Ethernet.
        public static FrameworkElement ConnectToWiFi()
        {
            var stack = V(12,
                Icon(Glyph.WiFiOff, 44, Palette.Secondary),
                Center(T("Connect to Wi-Fi", 20, FontWeights.SemiBold)),
                Center(T("HomeNet Pulse checks your home network: the fiber gateway, AirPort base stations and devices. Connect this PC to your Wi-Fi or Ethernet network to see their status.",
                         13, color: Palette.Secondary, wrap: true)),
                Button("Open Network Settings", () => Ui.Open("ms-settings:network-wifi")));
            ((Button)stack.Children[3]).HorizontalAlignment = HorizontalAlignment.Center;
            stack.MaxWidth = 420;
            stack.VerticalAlignment = VerticalAlignment.Center;
            stack.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Margin = new Thickness(24, 80, 24, 24);
            return stack;
        }

        static TextBlock Center(TextBlock t) { t.TextAlignment = TextAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center; return t; }
    }
}
