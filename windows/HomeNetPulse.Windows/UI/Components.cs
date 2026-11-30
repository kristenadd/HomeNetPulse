using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using static HomeNetPulse.UI.Ui;

namespace HomeNetPulse.UI
{
    public static class Topology
    {
        public const double CardPadding = 16, IconSize = 44;
        /// x-position of the icon's centre inside a card; connectors line up with it.
        public const double SpineX = CardPadding + IconSize / 2;
        public const double ContentInset = IconSize + 12;
    }

    public static class C
    {
        static DashboardModel M => App.Model;

        /// Rounded status capsule, e.g. "● Healthy".
        public static FrameworkElement HealthPill(Health health, string text = null)
        {
            var color = Palette.HealthColor(health);
            var fg = health == Health.Unknown ? Palette.Secondary : color;
            var pill = Box(H(5, new Ellipse { Width = 7, Height = 7, Fill = B(color), VerticalAlignment = VerticalAlignment.Center },
                             T(text ?? health.Label(), 11.5, FontWeights.SemiBold, fg)),
                           999, new Thickness(9, 3, 9, 3), B(color, 0.14));
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            pill.VerticalAlignment = VerticalAlignment.Center;
            return pill;
        }

        /// Icon in a tinted circle that anchors the connector line.
        public static FrameworkElement NodeIcon(string glyph, Health health, double size = 44)
        {
            var color = Palette.HealthColor(health);
            var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(new Ellipse { Fill = B(color, 0.15), Stroke = B(color, 0.45), StrokeThickness = 1.5 });
            g.Children.Add(Icon(glyph, size * 0.42, health == Health.Unknown ? Palette.Secondary : color));
            return g;
        }

        /// A card in the topology chain.
        public static Border TopologyNode(string title, string subtitle, string glyph, Health health, FrameworkElement content,
                                          string statusText = null, WiFiStatus connected = null, FrameworkElement accessory = null, bool selected = false)
        {
            var titleBlock = T(title, 15, FontWeights.SemiBold);
            var text = V(2, titleBlock);
            if (subtitle != null) text.Children.Add(Copyable(T(subtitle, 12.5, mono: true, color: Palette.Secondary), subtitle));
            if (connected != null) text.Children.Add(Margin(ConnectedBadge(connected), top: 2));
            var header = Row(12, NodeIcon(glyph, health, Topology.IconSize), Flex(text), HealthPill(health, statusText), accessory);
            var body = V(12, header, content);
            var border = health == Health.Unknown ? B(Palette.Secondary, 0.2) : B(Palette.HealthColor(health), 0.35);
            var card = Box(body, 16, new Thickness(Topology.CardPadding), B(Palette.CardBg), selected ? B(Palette.Accent) : border, selected ? 2 : 1);
            if (selected) card.Padding = new Thickness(Topology.CardPadding - 1);
            return card;
        }

        /// The vertical link between two nodes, coloured by the health of the downstream hop.
        public static FrameworkElement Connector(Health health, string label)
        {
            var color = health == Health.Unknown ? Palette.Secondary : Palette.HealthColor(health);
            var line = new Grid { Width = 16, Height = 34 };
            line.Children.Add(new Rectangle { Width = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = B(color, health == Health.Unknown ? 0.35 : 0.8) });
            if (health == Health.Down)
            {
                var x = new Grid { Width = 16, Height = 16 };
                x.Children.Add(new Ellipse { Fill = B(Palette.Red) });
                x.Children.Add(Icon(Glyph.Close, 8, Colors.White));
                line.Children.Add(x);
            }
            var row = Row(10, line, label == null ? null : T(label, 12, color: Palette.Secondary, tabular: true), Spacer());
            row.Margin = new Thickness(Topology.SpineX - 8, 0, 0, 0);
            return row;
        }

        public sealed class Metric
        {
            public string Label, Value;
            public Color? Tint;
            public Metric(string label, string value, Color? tint = null) { Label = label; Value = value; Tint = tint; }
        }

        /// Compact grid of label/value metrics inside a node.
        public static FrameworkElement MetricGrid(IEnumerable<Metric> items, bool inset = true)
        {
            var grid = new EqualColumns { MinColumnWidth = 130, HSpacing = 8, VSpacing = 10 };
            foreach (var item in items)
            {
                var value = T(item.Value ?? "—", 13, color: item.Tint ?? Palette.Text, tabular: true);
                grid.Children.Add(Copyable(V(2, T(item.Label, 10.5, FontWeights.Medium, Palette.Secondary, upper: true), value), item.Value, item.Label));
            }
            if (inset) grid.Margin = new Thickness(Topology.ContentInset, 0, 0, 0);
            return grid;
        }

        /// "Connected · 5 GHz · −37 dBm" shown on the base station this PC uses.
        public static FrameworkElement ConnectedBadge(WiFiStatus wifi, bool compact = false)
        {
            var text = compact || string.IsNullOrEmpty(wifi.BadgeText) ? "Connected" : "Connected · " + wifi.BadgeText;
            var badge = Box(H(5, WiFiBars(wifi.Bars, Palette.Accent), T(text, 11.5, FontWeights.SemiBold, Palette.Accent, tabular: true)),
                            999, new Thickness(8, 2, 8, 2), B(Palette.Accent, 0.12));
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            Tip(badge, new[] { wifi.ChannelText, wifi.SignalQuality == null ? null : wifi.SignalQuality + " signal" }.JoinNonEmpty(" · "));
            AutomationName(badge, "Connected, " + wifi.BadgeText);
            return badge;
        }

        /// Four rising bars, filled up to the signal level.
        public static FrameworkElement WiFiBars(int bars, Color color)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 1; i <= 4; i++)
                panel.Children.Add(new Rectangle
                {
                    Width = 2.5, Height = 2 + i * 2, RadiusX = 0.8, RadiusY = 0.8, Margin = new Thickness(0.6, 0, 0.6, 0),
                    VerticalAlignment = VerticalAlignment.Bottom, Fill = B(color, i <= bars ? 1 : 0.3),
                });
            return panel;
        }

        /// The one "Details" button used on every card and in the tray popup.
        public static Button DetailsButton(Action action, bool iconOnly = false) =>
            Button("Details", action, Glyph.Sidebar, iconOnly: iconOnly);

        /// AirPort Utility for Windows (5.6) if it's installed, else Apple's download page for it.
        public static Button ManageAirPortButton(bool compact = false, bool prominent = false)
        {
            var app = AirPortUtilityPath();
            var b = Button(compact ? "Manage in AirPort Utility" : "Manage", OpenAirPortUtility, Glyph.Sliders,
                           prominent ? Look.Prominent : Look.Bordered, iconOnly: compact);
            b.ToolTip = app != null ? "Open AirPort Utility" : "Get AirPort Utility for Windows from Apple";
            return b;
        }

        public const string AirPortUtilityDownload = "https://support.apple.com/kb/DL1547";

        public static string AirPortUtilityPath()
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var p = System.IO.Path.Combine(root, "AirPort", "APUtil.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public static void OpenAirPortUtility()
        {
            var app = AirPortUtilityPath();
            Ui.Open(app ?? AirPortUtilityDownload);
        }

        /// Opens the gateway's own web interface in the default browser.
        public static Button ManageGatewayButton(bool compact = false, bool prominent = false)
        {
            var url = App.Settings.RouterBaseURL;
            var b = Button("Manage", () => { if (url != null) Ui.Open(url.AbsoluteUri); }, Glyph.OpenExternal,
                           prominent ? Look.Prominent : Look.Bordered, iconOnly: compact);
            b.IsEnabled = url != null;
            b.ToolTip = $"Open {url?.AbsoluteUri ?? "the gateway"} in your browser";
            return b;
        }

        public static Button RebootButton(bool compact = false, bool prominent = false)
        {
            if (M.Rebooting) return Busy("Rebooting…", prominent ? Look.Prominent : Look.Bordered);
            Color? tint = M.InternetDown ? Palette.Red : prominent ? (Color?)null : Palette.Red;
            var b = Button(compact ? "Reboot" : "Reboot Fiber Gateway", ConfirmReboot, Glyph.Restart, prominent ? Look.Prominent : Look.Bordered, tint: tint);
            b.IsEnabled = App.Settings.RouterPassword.Length > 0;
            b.ToolTip = App.Settings.RouterPassword.Length == 0 ? "Add the Device Access Code in Settings to enable reboot." : "Restart the gateway";
            ToolTipService.SetShowOnDisabled(b, true);
            return b;
        }

        static void ConfirmReboot()
        {
            var msg = M.InternetDown
                ? "The internet is unreachable. Rebooting takes the whole network offline for a few minutes."
                : "The internet currently looks reachable. Rebooting takes the whole network offline for a few minutes.";
            if (Dialogs.Confirm(null, "Reboot the fiber gateway?", msg, "Reboot Gateway", destructive: true))
                _ = M.RebootRouter();
        }

        static readonly Dictionary<string, DateTime> CopiedAt = new Dictionary<string, DateTime>();

        /// Copies a plain-text report (for pasting into an AI chat or a support ticket) and briefly says "Copied".
        public static Button CopyReportButton(string title, Func<string> report, bool iconOnly = false, Look style = Look.Bordered)
        {
            bool copied = CopiedAt.TryGetValue(title, out var at) && (DateTime.Now - at).TotalSeconds < 1.5;
            var b = Button(copied ? "Copied" : title, () =>
            {
                Clip.Copy(report());
                CopiedAt[title] = DateTime.Now;
                Renderer.Now();
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
                timer.Tick += (s, e) => { timer.Stop(); Renderer.Invalidate(); };
                timer.Start();
            }, copied ? Glyph.Check : Glyph.Clipboard, style, iconOnly);
            b.ToolTip = "Copy a text summary to paste into an AI assistant or a support request";
            return b;
        }

        public static FrameworkElement VerificationBanner()
        {
            var v = M.Verification;
            string glyph, title, detail = v.Detail; Color color; bool showTrust = false;
            switch (v.Kind)
            {
                case VerificationKind.Checking: glyph = Glyph.Clock; color = Palette.Secondary; title = "Checking network identity…"; detail = null; break;
                case VerificationKind.NotConfigured:
                    glyph = Glyph.Question; color = Palette.Orange; title = "Network not yet trusted";
                    detail = "Trust it to verify by your base stations' and gateway's MAC addresses."; showTrust = true; break;
                case VerificationKind.Verified: glyph = Glyph.Shield; color = Palette.Green; title = "Verified: your network"; break;
                default: glyph = Glyph.ShieldAlert; color = Palette.Red; title = "Not your network"; break;
            }
            var text = V(2, T(title, 13, FontWeights.SemiBold));
            if (detail != null) text.Children.Add(Caption(detail));
            Button trust = null;
            if (showTrust)
            {
                trust = Button("Trust", M.TrustCurrentNetwork, style: Look.Prominent);
                trust.IsEnabled = !(M.BaseStations.Count == 0 && M.Broadband == null);
            }
            return Box(Row(12, Icon(glyph, 22, color), Flex(text), trust), 12, new Thickness(12), B(color, 0.1));
        }

        // MARK: Detail pages

        /// Big header at the top of a detail page.
        public static FrameworkElement DetailHeader(string glyph, string title, string subtitle, Health health, string statusText = null,
                                                    Func<string> summary = null, Action onClose = null)
        {
            var status = new WrapPanel();
            status.Children.Add(Margin(HealthPill(health, statusText), 0, 0, 8, 4));
            if (summary != null) status.Children.Add(Margin(CopyReportButton("Copy Summary", summary), 0, 0, 0, 4));
            var text = V(4, Copyable(T(title, 22, FontWeights.Bold, wrap: true), title, "Name"));
            if (subtitle != null) text.Children.Add(Copyable(T(subtitle, 13, mono: true, color: Palette.Secondary), subtitle));
            text.Children.Add(Margin(status, top: 2));
            Button close = null;
            if (onClose != null)
            {
                close = Button("Close details", onClose, Glyph.Close, Look.Plain, iconOnly: true);
                close.Width = 28; close.Height = 28;
                close.Background = B(Palette.Text, 0.07);
                close.VerticalAlignment = VerticalAlignment.Top;
            }
            var row = Row(14, Top(NodeIcon(glyph, health, 56)), Flex(text), close);
            return row;
        }

        /// A big-number stat, e.g. "12 ms / AVG PING".
        public static FrameworkElement StatTile(string label, string value, string unit = null, Color? tint = null)
        {
            var number = H(3, T(value, 19, FontWeights.SemiBold, tint ?? Palette.Text, tabular: true));
            if (unit != null) number.Children.Add(Margin(T(unit, 12, color: Palette.Secondary), top: 5));
            var tile = Box(V(4, number, T(label, 10.5, FontWeights.Medium, Palette.Secondary, upper: true)), 12, new Thickness(12),
                           B(Palette.CardBg), B(Palette.CardBorder, 0.7));
            var copyValue = value == "—" ? null : new[] { value, unit }.JoinNonEmpty(" ");
            return Copyable(tile, copyValue, System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(label.ToLowerInvariant()));
        }

        public static FrameworkElement StatTileGrid(params FrameworkElement[] tiles)
        {
            var grid = new EqualColumns { MinColumnWidth = 140, HSpacing = 10, VSpacing = 10 };
            foreach (var t in tiles) grid.Children.Add(t);
            return grid;
        }

        public static FrameworkElement SectionTitle(string title, string glyph, params UIElement[] trailing)
        {
            var items = new List<UIElement> { Label(title, glyph, 13, FontWeights.SemiBold, Palette.Secondary) };
            items.AddRange(trailing);
            return Row(8, items.ToArray());
        }

        /// A titled, rounded group of rows.
        public static FrameworkElement DetailCard(string title, string glyph, IEnumerable<UIElement> rows, params UIElement[] accessory) =>
            V(10, SectionTitle(title, glyph, accessory), Group(V(0, rows.ToArray())));

        /// Key/value line inside a DetailCard, with a hairline separator below.
        public static FrameworkElement DetailRow(string key, string value, bool mono = true, Color? tint = null, bool last = false)
        {
            var v = T(value ?? "—", 13, color: tint ?? Palette.Text, mono: mono, tabular: true);
            v.TextAlignment = TextAlignment.Right;
            v.HorizontalAlignment = HorizontalAlignment.Right;
            var row = Row(12, T(key, 13, color: Palette.Secondary), Flex(Copyable(v, value, key)));
            row.Margin = new Thickness(0, 9, 0, 9);
            return last ? (FrameworkElement)row : V(0, row, Divider());
        }

        public static FrameworkElement Note(string text, Color? color = null) => Margin(Caption(text, color), top: 0);

        /// Bar sparkline of individual round-trip times.
        public static FrameworkElement Sparkline(List<double> rtts, int lost, Color tint)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 22, VerticalAlignment = VerticalAlignment.Center };
            double max = Math.Max(rtts.Count == 0 ? 1 : rtts.Max(), 1);
            foreach (var v in rtts)
                panel.Children.Add(new Rectangle { Width = 6, Height = Math.Max(4, 22 * v / max), RadiusX = 3, RadiusY = 3, Fill = B(tint), Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Bottom });
            for (int i = 0; i < Math.Max(lost, 0); i++)
                panel.Children.Add(new Rectangle { Width = 6, Height = 4, RadiusX = 2, RadiusY = 2, Fill = B(Palette.Red, 0.6), Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Bottom });
            return panel;
        }

        /// Ping result row: label, host, sparkline and stats, with expandable raw output.
        public static FrameworkElement PingResultCard(string key, string label, string host, PingResult result, string error = null,
                                                      bool running = false, string rawOutput = null, bool last = false)
        {
            bool expanded = ViewState.Get("ping:" + key);
            var items = new List<UIElement> { Flex(V(2, T(label, 12, color: Palette.Secondary), Copyable(T(host, 13, mono: true), host))) };
            if (running) items.Add(Spinner());
            else if (result != null)
            {
                items.Add(Sparkline(result.RttsMs, result.Sent - result.Received, Palette.HealthColor(result.Health)));
                var stats = V(2, T(result.AvgMs is double a ? a.F(1) + " ms" : "—", 13, FontWeights.SemiBold, tabular: true),
                                 T(result.LossPercent.F(0) + "% loss", 11, color: result.LossPercent > 0 ? Palette.Orange : Palette.Secondary, tabular: true));
                foreach (TextBlock t in stats.Children) t.HorizontalAlignment = HorizontalAlignment.Right;
                stats.MinWidth = 64;
                items.Add(stats);
            }
            else items.Add(T(error == null ? "Not run" : "Failed", 12, color: error == null ? Palette.Secondary : Palette.Red));
            if (rawOutput != null)
            {
                var chevron = Button(expanded ? "Hide output" : "Show output", () => ViewState.Toggle("ping:" + key), expanded ? "" : Glyph.ChevronDown, Look.Plain, iconOnly: true);
                items.Add(chevron);
            }
            var stack = V(0, Margin(Row(12, items.ToArray()), 0, 10, 0, 10));
            if (error != null) stack.Children.Add(Margin(T(error, 12, color: Palette.Red, wrap: true), bottom: 8));
            if (expanded && rawOutput != null)
            {
                var raw = Box(Copyable(T(rawOutput, 11, mono: true, wrap: true), rawOutput, "Output"), 8, new Thickness(10), B(Palette.InsetBg));
                stack.Children.Add(Margin(raw, bottom: 10));
            }
            if (!last) stack.Children.Add(Divider());
            return stack;
        }

        /// Collapsible card (used for the long broadband statistics tables).
        public static FrameworkElement CollapsibleCard(string key, string title, string glyph, Func<IEnumerable<UIElement>> rows, bool initiallyExpanded = false)
        {
            bool open = ViewState.Get("collapse:" + key, initiallyExpanded);
            var header = Row(8, Label(title, glyph, 13, FontWeights.SemiBold, Palette.Secondary), Spacer(),
                             Icon(open ? "" : Glyph.ChevronDown, 11, Palette.Secondary));
            var headerHost = Tappable(new Border { Child = header, Background = Brushes.Transparent, Padding = new Thickness(0, 2, 0, 2) },
                                      () => ViewState.Set("collapse:" + key, !open));
            var stack = V(10, headerHost);
            if (open) stack.Children.Add(Group(V(0, rows().ToArray())));
            return stack;
        }
    }
}
