using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static HomeNetPulse.UI.Ui;

namespace HomeNetPulse.UI
{
    public sealed class SettingsWindow : Window
    {
        static SettingsWindow _shared;

        public static void ShowShared(Window owner)
        {
            if (_shared == null) _shared = new SettingsWindow();
            if (!_shared.IsVisible)
            {
                _shared.Owner = owner?.IsVisible == true ? owner : null;
                _shared.WindowStartupLocation = _shared.Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
                _shared.Show();
            }
            _shared.Activate();
        }

        static DashboardModel M => App.Model;
        static AppSettings S => App.Settings;

        readonly ScrollViewer _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        readonly TextBox _url = new TextBox { FontSize = 13 };
        readonly PasswordBox _password = new PasswordBox { FontSize = 13 };
        readonly PasswordBox _airportPassword = new PasswordBox { FontSize = 13 };
        (bool Ok, string Text)? _airportMessage;
        readonly TextBox _newTarget = new TextBox { FontSize = 13 };
        readonly TextBox _newHost = new TextBox { FontSize = 13 };
        (bool Ok, string Text)? _saveMessage;
        string _loginError;
        bool _checkingUpdates;

        SettingsWindow()
        {
            Title = "Settings";
            Width = 560; Height = 760; MinWidth = 460; MinHeight = 420;
            FontFamily = Palette.UIFont;
            Icon = App.WindowIcon;
            UseLayoutRounding = true;
            Content = _scroll;
            SourceInitialized += (s, e) => Palette.ApplyTitleBar(this);
            _url.Text = S.RouterURL;
            _password.Password = S.RouterPassword;
            _password.KeyDown += (s, e) => { if (e.Key == Key.Enter) Save(); };
            _password.PasswordChanged += (s, e) => { _saveMessage = null; Renderer.Invalidate(); };
            _airportPassword.Password = S.AirPortPassword;
            _airportPassword.KeyDown += (s, e) => { if (e.Key == Key.Enter) SaveAirPort(); };
            _airportPassword.PasswordChanged += (s, e) => { _airportMessage = null; Renderer.Invalidate(); };
            _url.KeyDown += (s, e) => { if (e.Key == Key.Enter) Save(); };
            _newTarget.KeyDown += (s, e) => { if (e.Key == Key.Enter) AddTarget(); };
            _newHost.KeyDown += (s, e) => { if (e.Key == Key.Enter) AddHostname(); };
            _newTarget.TextChanged += (s, e) => Renderer.Invalidate();
            _newHost.TextChanged += (s, e) => Renderer.Invalidate();
            InputBindings.Add(new KeyBinding(new Command(Save), Key.S, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(Close), Key.Escape, ModifierKeys.None));
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible)
                {
                    _url.Text = S.RouterURL; _password.Password = S.RouterPassword; _saveMessage = null;
                    _airportPassword.Password = S.AirPortPassword; _airportMessage = null;
                    Rebuild();
                }
            };
            Renderer.Register(() => { if (IsVisible) Rebuild(); });
            Rebuild();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Never lose a typed access code: save when the window closes.
            if (_url.Text != S.RouterURL || _password.Password != S.RouterPassword) PerformSave();
            if (_airportPassword.Password != S.AirPortPassword) _ = PerformAirPortSave();
            e.Cancel = true;
            Hide();
            Owner?.Activate();
        }

        void Rebuild()
        {
            var focused = Keyboard.FocusedElement as Control;
            Background = B(Palette.WindowBg);
            foreach (var c in new Control[] { _url, _password, _airportPassword, _newTarget, _newHost }) DetachControl(c);
            var offset = _scroll.VerticalOffset;
            var page = V(22, Gateway(), Nightly(), AirPort(), PingTargets(), DnsHostnames(), WindowsSection(), WiFi(), Refresh(), Trusted(), About());
            page.Margin = new Thickness(20, 18, 20, 24);
            _scroll.Content = page;
            _scroll.ScrollToVerticalOffset(offset);
            if (focused != null && new Control[] { _url, _password, _airportPassword, _newTarget, _newHost }.Contains(focused))
                Dispatcher.BeginInvoke(new Action(() => focused.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }

        static void DetachControl(Control c)
        {
            switch (c.Parent)
            {
                case Panel p: p.Children.Remove(c); break;
                case Decorator d: d.Child = null; break;
            }
        }

        /// A titled group of rows with an optional explanation underneath (a grouped Form section).
        static FrameworkElement Section(string header, string footer, params UIElement[] rows)
        {
            var list = V(0);
            var items = rows.Where(r => r != null).ToList();
            for (int i = 0; i < items.Count; i++)
            {
                var host = new Border { Child = items[i], Padding = new Thickness(0, 10, 0, 10) };
                list.Children.Add(host);
                if (i < items.Count - 1) list.Children.Add(Divider());
            }
            var stack = V(8);
            if (header != null) stack.Children.Add(Margin(T(header, 13, FontWeights.SemiBold, Palette.Secondary), left: 4));
            stack.Children.Add(Group(list));
            if (footer != null) stack.Children.Add(Margin(Caption(footer), left: 4, right: 4));
            return stack;
        }

        static FrameworkElement Field(string label, Control input)
        {
            input.MinWidth = 200;
            return Row(12, new Border { Width = 150, Child = T(label, 13.5) }, Flex(input));
        }

        // MARK: Sections

        FrameworkElement Gateway()
        {
            FrameworkElement status = null;
            if (_saveMessage is (bool ok, string text))
                status = Label(text, ok ? Glyph.CheckFill : Glyph.ErrorFill, 12, color: ok ? Palette.Green : Palette.Red, wrap: true);
            else if (S.RouterPassword.Length > 0 && _password.Password == S.RouterPassword)
                status = Label("Access code saved in Credential Manager", Glyph.Key, 12, color: Palette.Secondary);
            var save = Button("Save", Save, style: Look.Prominent);
            save.IsEnabled = _url.Text.Trim().Length > 0;
            save.ToolTip = "Save (Ctrl+S)";
            return Section("Fiber Gateway",
                "The Device Access Code is printed on the gateway's label. It is stored only on this PC, in Windows Credential Manager.",
                Field("Router URL", _url),
                Field("Device Access Code", _password),
                Row(8, status == null ? null : Flex(status), Spacer(), save));
        }

        FrameworkElement AirPort()
        {
            FrameworkElement status = null;
            if (_airportMessage is (bool ok, string text))
                status = Label(text, ok ? Glyph.CheckFill : Glyph.ErrorFill, 12, color: ok ? Palette.Green : Palette.Red, wrap: true);
            else if (S.AirPortPassword.Length > 0 && _airportPassword.Password == S.AirPortPassword)
                status = Label("Password saved in Credential Manager", Glyph.Key, 12, color: Palette.Secondary);
            var save = Button("Save", SaveAirPort);
            save.IsEnabled = _airportPassword.Password != S.AirPortPassword;
            return Section("AirPort Base Station",
                $"Optional. The password you use in AirPort Utility for {M.MainRouter?.Name ?? "your main AirPort"}. With it, HomeNet Pulse reads the AirPort's uptime, DHCP leases, problems, Wi-Fi clients and log (read-only; it never changes settings). Stored only on this PC, in Windows Credential Manager.",
                Field("Base Station Password", _airportPassword),
                Row(8, status == null ? null : Flex(status), Spacer(), save));
        }

        FrameworkElement EditableList(List<string> items, Action<string> remove)
        {
            var rows = new List<UIElement>();
            foreach (var item in items)
            {
                var value = item;
                rows.Add(Row(8, Flex(T(item, 13.5, mono: true)), Button("Remove " + item, () => remove(value), Glyph.Trash, Look.Plain, iconOnly: true)));
            }
            return V(0, rows.Select((r, i) => i < rows.Count - 1 ? (UIElement)V(10, r, Margin(Divider(), bottom: 10)) : r).ToArray());
        }

        FrameworkElement PingTargets()
        {
            var add = Button("Add", AddTarget);
            add.IsEnabled = _newTarget.Text.Trim().Length > 0;
            return Section("Internet Ping Targets", null,
                S.PingTargets.Count == 0 ? (UIElement)T("No targets. Add one below.", 13, color: Palette.Secondary)
                    : EditableList(S.PingTargets, t => { S.PingTargets.Remove(t); S.Save(); }),
                Row(8, Flex(Placeholder(_newTarget, "Add IP or hostname")), add),
                Row(0, Button("Reset to 1.1.1.1 and 8.8.8.8", () => { S.PingTargets = new List<string>(AppSettings.DefaultTargets); S.Save(); _ = M.RefreshInternet(); }), Spacer()));
        }

        FrameworkElement DnsHostnames()
        {
            var add = Button("Add", AddHostname);
            add.IsEnabled = _newHost.Text.Trim().Length > 0;
            return Section("DNS Check",
                "These names are resolved against your router, your ISP's DNS servers and public DNS on every refresh.",
                S.DnsHostnames.Count == 0 ? (UIElement)T("No hostnames. Add one below.", 13, color: Palette.Secondary)
                    : EditableList(S.DnsHostnames, h => { S.DnsHostnames.Remove(h); S.Save(); }),
                Row(8, Flex(Placeholder(_newHost, "Add hostname")), add),
                Row(0, Button("Reset to apple.com, google.com, amazon.com", () => { S.DnsHostnames = new List<string>(AppSettings.DefaultDNSHostnames); S.Save(); _ = M.RefreshDNS(); }), Spacer()));
        }

        FrameworkElement WindowsSection()
        {
            var launch = V(6, Switch("Launch at sign-in", LaunchAtLogin.IsEnabled, on =>
            {
                _loginError = LaunchAtLogin.Set(on);
                Renderer.Now();
            }));
            if (_loginError != null) launch.Children.Add(T(_loginError, 12, color: Palette.Red, wrap: true));
            else if (LaunchAtLogin.IsEnabled && LaunchAtLogin.PointsElsewhere)
                launch.Children.Add(Row(8, Flex(Label("Sign-in launches another copy of HomeNet Pulse.", Glyph.Warning, 12, color: Palette.Orange, wrap: true)),
                    Button("Use This Copy", () => { _loginError = LaunchAtLogin.Set(true); Renderer.Now(); })));
            return Section("Windows",
                "The icon stays monochrome while everything is healthy and turns orange or red when something needs attention. Monitoring keeps running while the main window is closed. Started at sign-in, HomeNet Pulse opens in the notification area.",
                launch,
                Switch("Show status in the notification area", S.ShowTrayIcon, on => { S.ShowTrayIcon = on; S.Save(); App.TrayChanged(); }),
                Switch("Show internet latency in the icon", S.ShowLatencyInTray, on => { S.ShowLatencyInTray = on; S.Save(); }, enabled: S.ShowTrayIcon));
        }

        FrameworkElement WiFi()
        {
            var rows = new List<UIElement>
            {
                Switch("Exact match using the access point address", S.UseLocationForWiFi, on =>
                {
                    S.UseLocationForWiFi = on; S.Save();
                    _ = M.RefreshWiFi();
                }),
            };
            if (S.UseLocationForWiFi)
            {
                if (WiFiReader.AccessDenied)
                    rows.Add(V(8,
                        Label("Windows hides Wi-Fi details from desktop apps while Location access is off. Turn on Location services and “Let desktop apps access your location”.", Glyph.Location, 12, color: Palette.Orange, wrap: true),
                        Row(0, Button("Open Location Settings", () => Ui.Open("ms-settings:privacy-location")), Spacer())));
                else if (M.WiFi?.BSSID != null)
                    rows.Add(Label("Access point address available", Glyph.Location, 12, color: Palette.Green));
                else if (!WiFiReader.HasWiFiAdapter)
                    rows.Add(Label("This PC has no Wi-Fi adapter, so it can't be matched to a base station.", Glyph.Info, 12, color: Palette.Secondary, wrap: true));
                else if (M.WiFi == null)
                    rows.Add(Label("Not connected to Wi-Fi right now.", Glyph.Info, 12, color: Palette.Secondary));
            }
            return Section("Wi-Fi Connection",
                "HomeNet Pulse shows a Connected badge on the base station this PC uses by matching its Wi-Fi channel. The exact match also compares the access point address (BSSID), which Windows only reveals to apps when Location access is on. Your location is never read, stored or sent.",
                rows.ToArray());
        }

        FrameworkElement Nightly()
        {
            bool hasCode = S.RouterPassword.Length > 0;
            var time = new ComboBox { MinWidth = 120, IsEnabled = hasCode && S.NightlyRestartEnabled };
            for (int m = 0; m < 24 * 60; m += 30)
                time.Items.Add(new ComboBoxItem { Content = NightlyRestart.TimeText(m), Tag = m });
            if (S.NightlyRestartMinutes % 30 != 0)
                time.Items.Add(new ComboBoxItem { Content = NightlyRestart.TimeText(S.NightlyRestartMinutes), Tag = S.NightlyRestartMinutes });
            time.SelectedItem = time.Items.Cast<ComboBoxItem>().First(i => (int)i.Tag == S.NightlyRestartMinutes);
            time.SelectionChanged += (_, __) =>
            {
                if (time.SelectedItem is ComboBoxItem i) { S.NightlyRestartMinutes = (int)i.Tag; S.Save(); Renderer.Now(); }
            };
            var rows = new List<UIElement>
            {
                Switch("Restart the gateway every night", S.NightlyRestartEnabled, on => { S.NightlyRestartEnabled = on; S.Save(); Renderer.Now(); }, enabled: hasCode),
                Row(12, Flex(T("Time", 13.5)), time),
            };
            if (M.NextNightlyRestart is DateTime next)
                rows.Add(Caption($"Next restart: {Fmt.DateTimeAbbrev(next)}" + (S.LastNightlyRestart is DateTime last ? $". Last: {Fmt.DateTimeAbbrev(last)}" : "")));
            return Section("Nightly Gateway Restart", hasCode
                ? "A workaround for gateways that slow down a day or so after each restart. Runs only while HomeNet Pulse is open and this PC is awake, and within an hour of the set time. It's skipped if the gateway restarted in the last 2 hours. The network is offline for about 3–5 minutes. Each restart is saved in History."
                : "Add the Device Access Code above to turn this on.", rows.ToArray());
        }

        FrameworkElement Refresh() => Section("Refresh", null,
            Row(12, Flex(T("Auto-refresh every", 13.5)),
                Segmented(new[] { (30.0, "30 seconds"), (60.0, "1 minute"), (300.0, "5 minutes"), (900.0, "15 minutes") }, S.RefreshInterval,
                          v => { S.RefreshInterval = v; S.Save(); })));

        FrameworkElement Trusted()
        {
            var rows = new List<UIElement>();
            if (S.TrustedBaseStationMACs.Count == 0 && S.TrustedRouterMAC == null) rows.Add(T("No trusted network yet.", 13.5, color: Palette.Secondary));
            foreach (var mac in S.TrustedBaseStationMACs.OrderBy(x => x)) rows.Add(KeyValue("Base station", mac));
            if (S.TrustedRouterMAC != null) rows.Add(KeyValue("Gateway WAN MAC", S.TrustedRouterMAC));
            rows.Add(Row(8, Button("Trust Current Network", M.TrustCurrentNetwork), Button("Forget Trusted Network", () =>
            {
                if (Dialogs.Confirm(this, "Forget the trusted network?", "HomeNet Pulse stops verifying that it's on your network until you trust it again.", "Forget", destructive: true))
                    M.ForgetTrustedNetwork();
            }, tint: Palette.Red), Spacer()));
            return Section("Trusted Network", "HomeNet Pulse verifies it's on your network by matching these MAC addresses.", rows.ToArray());
        }

        static FrameworkElement KeyValue(string key, string value) =>
            Row(12, T(key, 13.5), Spacer(), Copyable(T(value, 13, mono: true, tabular: true), value, key));

        FrameworkElement About()
        {
            var rows = new List<UIElement> { KeyValue("Version", AppInfo.VersionString) };
            if (Updater.IsAvailable)
            {
                rows.Add(Switch("Automatically check for updates", S.AutoCheckUpdates, on => { S.AutoCheckUpdates = on; S.Save(); }));
                var check = _checkingUpdates ? Busy("Checking…") : Button("Check for Updates…", async () =>
                {
                    _checkingUpdates = true; Renderer.Now();
                    await App.CheckForUpdatesAsync(true);
                    _checkingUpdates = false; Renderer.Now();
                });
                var text = V(2, T("Updates", 13.5));
                if (S.LastUpdateCheck is DateTime last) text.Children.Add(Caption("Last checked " + Fmt.Relative(last), wrap: false));
                rows.Add(Row(12, Flex(text), check));
            }
            else rows.Add(KeyValue("Updates", "Off in the Debug app"));
            var footer = T($"{AppInfo.DisplayName} for Windows · {AppInfo.AppID}", 12, color: Palette.Secondary);
            footer.HorizontalAlignment = HorizontalAlignment.Center;
            return V(8, Section(null, null, rows.ToArray()), footer);
        }

        readonly Dictionary<TextBox, TextBlock> _hints = new Dictionary<TextBox, TextBlock>();

        /// The text box with a grey hint shown while it's empty.
        FrameworkElement Placeholder(TextBox box, string text)
        {
            if (!_hints.TryGetValue(box, out var hint))
            {
                hint = new TextBlock { FontSize = 13, IsHitTestVisible = false, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                box.TextChanged += (s, e) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _hints[box] = hint;
            }
            if (hint.Parent is Panel old) old.Children.Remove(hint);
            hint.Text = text;
            hint.FontFamily = Palette.UIFont;
            hint.Foreground = B(Palette.Tertiary);
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var g = new Grid();
            g.Children.Add(box);
            g.Children.Add(hint);
            return g;
        }

        // MARK: Actions

        void Save()
        {
            if (_url.Text.Trim().Length == 0) return;
            PerformSave();
            Renderer.Now();
        }

        void PerformSave()
        {
            if (_url.Text.Trim().Length == 0) return;
            var password = _password.Password.Trim();
            _password.Password = password;
            var err = S.SaveRouterCredentials(_url.Text, password);
            _url.Text = S.RouterURL;
            _saveMessage = err == null ? (true, "Saved to Credential Manager") : (false, err);
            _ = M.RefreshRouter();
        }

        void SaveAirPort()
        {
            _ = PerformAirPortSave();
            Renderer.Now();
        }

        async System.Threading.Tasks.Task PerformAirPortSave()
        {
            var password = _airportPassword.Password.Trim('\r', '\n');
            var err = S.SaveAirPortPassword(password);
            if (err != null) { _airportMessage = (false, err); Renderer.Invalidate(); return; }
            _airportMessage = (true, password.Length == 0 ? "Removed" : "Saved. Checking…");
            Renderer.Invalidate();
            await M.RefreshAirPortStatus(force: true);
            if (password.Length == 0) return;
            if (M.AirPortStatusError != null) _airportMessage = (false, M.AirPortStatusError);
            else if (M.AirPortStatus != null) _airportMessage = (true, "Saved. The AirPort accepted it.");
            Renderer.Invalidate();
        }

        void AddTarget()
        {
            var t = _newTarget.Text.Trim();
            if (t.Length == 0 || S.PingTargets.Contains(t)) return;
            S.PingTargets.Add(t);
            S.Save();
            _newTarget.Text = "";
            _ = M.RefreshInternet();
        }

        void AddHostname()
        {
            var h = _newHost.Text.Trim().ToLowerInvariant();
            if (h.Length == 0 || S.DnsHostnames.Contains(h)) return;
            S.DnsHostnames.Add(h);
            S.Save();
            _newHost.Text = "";
            _ = M.RefreshDNS();
        }
    }
}
