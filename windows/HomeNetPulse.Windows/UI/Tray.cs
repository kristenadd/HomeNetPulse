using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using static HomeNetPulse.UI.Ui;
using static HomeNetPulse.UI.C;
using Forms = System.Windows.Forms;

namespace HomeNetPulse.UI
{
    /// The notification-area icon: monochrome while healthy, orange or red when something needs attention,
    /// optionally showing the internet latency. Click for the status popup, right-click for a menu.
    public sealed class TrayIcon : IDisposable
    {
        readonly Forms.NotifyIcon _icon = new Forms.NotifyIcon();
        readonly TrayPopup _popup = new TrayPopup();
        IntPtr _hIcon;
        string _lastKey;
        Window _menuHost;

        public TrayIcon()
        {
            _icon.MouseUp += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) _popup.Toggle();
                else if (e.Button == Forms.MouseButtons.Right) ShowMenu();
            };
            _icon.DoubleClick += (s, e) => App.ShowMainWindow();
            Renderer.Register(Update);
        }

        public bool Visible
        {
            get => _icon.Visible;
            set { _icon.Visible = value; if (value) Update(); else _popup.Hide(); }
        }

        public void Update()
        {
            var m = App.Model;
            var health = m.OverallHealth;
            double? latency = App.Settings.ShowLatencyInTray && health != Health.Down ? m.InternetLatencyMs : null;
            var tip = $"{AppInfo.DisplayName}: {m.OverallSummary}" + (m.InternetLatencyMs is double l && health != Health.Down ? $" · {l.F(0)} ms" : "");
            _icon.Text = tip.Length > 127 ? tip.Substring(0, 124) + "…" : tip;
            bool dark = Theme.TaskbarUsesDarkMode;
            int size = Forms.SystemInformation.SmallIconSize.Width;
            var key = $"{health}|{(latency is double ms ? Math.Round(ms).ToString() : "-")}|{dark}|{size}";
            if (key == _lastKey) return;
            _lastKey = key;
            var bmp = Render(health, latency, dark, size);
            var hIcon = bmp.GetHicon();
            _icon.Icon = System.Drawing.Icon.FromHandle(hIcon);
            if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
            _hIcon = hIcon;
            bmp.Dispose();
        }

        /// Draws the icon with WPF (crisp Segoe glyphs and text) and hands it to GDI+.
        static System.Drawing.Bitmap Render(Health health, double? latency, bool darkTaskbar, int size)
        {
            Color mono = darkTaskbar ? Colors.White : Color.FromRgb(0x1C, 0x1C, 0x1E);
            Color color = health == Health.Down ? Palette.Hex("#FF453A") : health == Health.Degraded ? Palette.Hex("#FF9F0A") : mono;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (latency is double ms && ms < 1000)
                {
                    var text = Math.Round(ms).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    double fontSize = size * (text.Length >= 3 ? 0.62 : 0.86);
                    var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed), fontSize, new SolidColorBrush(color), 1.0);
                    dc.DrawText(ft, new Point((size - ft.Width) / 2, (size - ft.Height) / 2));
                    // A small bar under the number keeps it recognisable as HomeNet Pulse.
                    dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(size * 0.2, size - size * 0.1, size * 0.6, size * 0.08), 1, 1);
                }
                else
                {
                    var glyph = health == Health.Down ? Glyph.WiFiOff : health == Health.Degraded ? Glyph.Warning : Glyph.Router;
                    var ft = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(Palette.IconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size * 0.9, new SolidColorBrush(color), 1.0);
                    dc.DrawText(ft, new Point((size - ft.Width) / 2, (size - ft.Height) / 2));
                }
            }
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var pixels = new byte[size * size * 4];
            rtb.CopyPixels(pixels, size * 4, 0);
            var bmp = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, size, size), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            bmp.UnlockBits(data);
            return bmp;
        }

        void ShowMenu()
        {
            if (_menuHost == null)
            {
                _menuHost = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, Width = 1, Height = 1, Left = -100, Top = -100, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true };
                _menuHost.Show();
            }
            _menuHost.Activate();
            var menu = new ContextMenu { PlacementTarget = _menuHost, Placement = PlacementMode.AbsolutePoint };
            var m = App.Model;
            menu.Items.Add(MenuItem("Open " + AppInfo.DisplayName, App.ShowMainWindow, Glyph.Router));
            menu.Items.Add(MenuItem("Refresh Now", () => _ = m.Refresh(), Glyph.Refresh));
            menu.Items.Add(MenuItem("Copy Details", () => Clip.Copy(NetworkReport.Network(m)), Glyph.Clipboard));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Settings…", () => SettingsWindow.ShowShared(null), Glyph.Settings));
            if (Updater.IsAvailable) menu.Items.Add(MenuItem("Check for Updates…", () => App.CheckForUpdates(true), ""));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Quit " + AppInfo.DisplayName, App.Quit, Glyph.Power));
            GetCursorPos(out var pt);
            var dpi = VisualTreeHelper.GetDpi(_menuHost);
            menu.HorizontalOffset = pt.X / dpi.DpiScaleX;
            menu.VerticalOffset = pt.Y / dpi.DpiScaleY;
            menu.Closed += (s, e) => _menuHost.Hide();
            _menuHost.Show();
            menu.IsOpen = true;
        }

        public void Dispose()
        {
            Renderer.Unregister(Update);
            _icon.Visible = false;
            _icon.Dispose();
            if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
            _popup.Close();
            _menuHost?.Close();
        }

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    }

    /// The popup shown when the tray icon is clicked (the Mac app's menu bar window).
    public sealed class TrayPopup : Window
    {
        DateTime _hiddenAt;

        public TrayPopup()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 400;
            SizeToContent = SizeToContent.Height;
            FontFamily = Palette.UIFont;
            UseLayoutRounding = true;
            SourceInitialized += (s, e) => Palette.ApplyTitleBar(this);
            Deactivated += (s, e) => { _hiddenAt = DateTime.Now; Hide(); };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Hide(); };
            Renderer.Register(() => { if (IsVisible) Rebuild(); });
        }

        public void Toggle()
        {
            if (IsVisible) { Hide(); return; }
            // The click that deactivated (and hid) the popup shouldn't immediately reopen it.
            if ((DateTime.Now - _hiddenAt).TotalMilliseconds < 300) return;
            Rebuild();
            Show();
            Position();
            Activate();
        }

        void Position()
        {
            UpdateLayout();
            var work = SystemParameters.WorkArea;
            var screen = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            const double gap = 12;
            Left = work.Right - ActualWidth - gap;
            Top = work.Bottom - ActualHeight - gap;
            if (work.Top > screen.Top) Top = work.Top + gap;           // taskbar at the top
            if (work.Left > screen.Left) Left = work.Left + gap;        // taskbar on the left
        }

        void Rebuild()
        {
            Background = B(Palette.WindowBg);
            BorderBrush = B(Palette.CardBorder);
            BorderThickness = new Thickness(1);
            Content = Build(this);
            if (IsVisible) Dispatcher.BeginInvoke(new Action(Position), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        public static FrameworkElement Build(TrayPopup popup)
        {
            var m = App.Model;
            var s = App.Settings;
            var stack = V(14, Header(m));
            if (m.OnLocalNetwork == false)
                stack.Children.Add(Label("Not on Wi-Fi or Ethernet, so the home network checks are paused.", Glyph.WiFiOff, 13, color: Palette.Secondary, wrap: true));
            else stack.Children.Add(Chain(m, s, popup));
            if (m.InternetDown)
            {
                var down = V(8, Label("Internet is unreachable from this PC.", Glyph.WiFiOff, 13, FontWeights.Medium, Palette.Red),
                             Margin(RebootButton(), right: 0));
                ((FrameworkElement)down.Children[1]).HorizontalAlignment = HorizontalAlignment.Left;
                stack.Children.Add(Box(down, 10, new Thickness(10), B(Palette.Red, 0.08)));
            }
            stack.Children.Add(Footer(m, popup));
            stack.Margin = new Thickness(16);
            return stack;
        }

        static FrameworkElement Header(DashboardModel m)
        {
            FrameworkElement badge = null;
            switch (m.Verification.Kind)
            {
                case VerificationKind.Verified: badge = Tip(Icon(Glyph.Shield, 16, Palette.Green), "Verified: your network"); break;
                case VerificationKind.Mismatch: badge = Tip(Icon(Glyph.ShieldAlert, 16, Palette.Red), "Not your network"); break;
                case VerificationKind.NotConfigured: badge = Tip(Icon(Glyph.Question, 16, Palette.Orange), "Network not yet trusted"); break;
            }
            return Row(10, NodeIcon(m.OverallHealth == Health.Down ? Glyph.WiFiOff : Glyph.Router, m.OverallHealth, 36),
                Flex(V(2, T(AppInfo.DisplayName, 15, FontWeights.SemiBold), T(m.OverallSummary, 12, color: Palette.Secondary))), badge);
        }

        static FrameworkElement Chain(DashboardModel m, AppSettings s, TrayPopup popup)
        {
            var b = m.Broadband;
            var chain = V(0,
                ChainRow(Glyph.Globe, "Internet", m.InternetHealth, m.InternetLatencyMs is double l ? l.F(0) + " ms avg" : null,
                    m.DnsHealth == Health.Down ? "DNS isn't resolving names" : m.DnsHealth == Health.Degraded ? "DNS partly failing"
                        : string.Join(", ", s.PingTargets) + (m.DnsHealth == Health.Good ? " · DNS OK" : ""),
                    onDetails: () => ShowDetails(popup, Route.Internet)),
                ChainConnector(m.GatewayHealth == Health.Down ? Health.Down : m.InternetHealth),
                ChainRow(Glyph.Gateway, "Fiber Gateway", m.GatewayHealth, m.RouterReachable == false ? "Unreachable" : m.RouterPing?.ShortSummary,
                    new[] { b?.LineState == null ? null : "Line " + b.LineState, b?.PonFriendly }.JoinNonEmpty(" · ").NilIfEmpty(),
                    onDetails: () => ShowDetails(popup, Route.Gateway)),
                ChainConnector(m.MainRouter?.Health ?? Health.Unknown));
            if (m.MainRouter is BaseStation r)
                chain.Children.Add(ChainRow(Glyph.Router, r.Name, r.Health, r.Ping?.ShortSummary, r.IPAddress,
                    m.IsConnected(r) ? m.WiFi : null, () => ShowDetails(popup, Route.Station(r.Id))));
            else chain.Children.Add(ChainRow(Glyph.Router, "Router", Health.Unknown, null, "Searching…"));
            foreach (var e in m.Extenders)
            {
                chain.Children.Add(ChainConnector(e.Health));
                var id = e.Id;
                chain.Children.Add(ChainRow(Glyph.Extender, e.Name, e.Health, e.Ping?.ShortSummary, e.IPAddress,
                    m.IsConnected(e) ? m.WiFi : null, () => ShowDetails(popup, Route.Station(id))));
            }
            return chain;
        }

        /// Open the main window with this item's details showing.
        static void ShowDetails(TrayPopup popup, Route route)
        {
            App.Model.RequestedRoute = route;
            popup.Hide();
            App.ShowMainWindow();
        }

        static FrameworkElement Footer(DashboardModel m, TrayPopup popup)
        {
            var refresh = m.IsRefreshing ? (FrameworkElement)Spinner() : Button("Refresh now", () => _ = m.Refresh(), Glyph.Refresh, Look.Plain, iconOnly: true);
            var open = Button("Open " + AppInfo.DisplayName, () => { popup.Hide(); App.ShowMainWindow(); }, style: Look.Prominent);
            var settings = Button("Settings…", () => { popup.Hide(); SettingsWindow.ShowShared(null); });
            return V(10,
                Divider(),
                ChainRow(Glyph.Devices, "Devices on Network", m.LanDevices.Count == 0 ? Health.Unknown : Health.Good,
                    m.LanScanning ? "Scanning…" : m.LanDevices.Count == 0 ? null : m.LanDevices.Count.Inv(), m.LanInterface?.Cidr,
                    onDetails: () => ShowDetails(popup, Route.Devices)),
                Divider(),
                Row(8, m.LastRefresh is DateTime last ? Caption("Updated " + Fmt.TimeShort(last), wrap: false) : null, Spacer(),
                    CopyReportButton("Copy Details", () => NetworkReport.Network(m)), refresh),
                Row(8, open, settings, Spacer(), Button("Quit", App.Quit)));
        }

        static FrameworkElement ChainRow(string glyph, string title, Health health, string detail, string secondary,
                                         WiFiStatus connected = null, Action onDetails = null)
        {
            var text = V(1, T(title, 13, FontWeights.SemiBold));
            if (secondary != null) text.Children.Add(Copyable(T(secondary, 12, color: Palette.Secondary), secondary));
            if (connected != null) text.Children.Add(Margin(ConnectedBadge(connected), top: 2));
            var detailText = detail == null ? null : T(detail, 12, color: health == Health.Good || health == Health.Unknown ? Palette.Secondary : Palette.HealthColor(health), tabular: true);
            Button details = null;
            if (onDetails != null) { details = DetailsButton(onDetails); details.Visibility = Visibility.Collapsed; }
            var dot = Tip(new Ellipse { Width = 8, Height = 8, Fill = B(Palette.HealthColor(health)) }, health.Label());
            var row = Row(10, NodeIcon(glyph, health, 28), Flex(text), detailText, details, dot);
            var host = new Border { Child = row, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(-6, 0, -6, 0), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent };
            if (onDetails != null)
            {
                // Hovering swaps the detail text for a Details button; the whole row is clickable.
                host.MouseEnter += (s, e) => { host.Background = B(Palette.Hover); details.Visibility = Visibility.Visible; if (detailText != null) detailText.Visibility = Visibility.Collapsed; };
                host.MouseLeave += (s, e) => { host.Background = Brushes.Transparent; details.Visibility = Visibility.Collapsed; if (detailText != null) detailText.Visibility = Visibility.Visible; };
                Tappable(host, onDetails);
            }
            return host;
        }

        static FrameworkElement ChainConnector(Health health)
        {
            var color = health == Health.Unknown ? Palette.Secondary : Palette.HealthColor(health);
            return new Rectangle { Width = 2, Height = 12, RadiusX = 1, RadiusY = 1, Fill = B(color, health == Health.Unknown ? 0.35 : 0.8), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(13, 2, 0, 2) };
        }
    }
}
