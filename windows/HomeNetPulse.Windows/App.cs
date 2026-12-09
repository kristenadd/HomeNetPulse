using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HomeNetPulse.UI;
using Microsoft.Win32;

namespace HomeNetPulse
{
    /// Entry point. Runs as one instance; a second launch brings the first one's window forward.
    /// With the tray icon on, closing the window keeps monitoring in the background (like the Mac
    /// app's menu bar extra), and `--background` (used at sign-in) starts without a window.
    public static class App
    {
        public static AppSettings Settings { get; private set; }
        public static DashboardModel Model { get; private set; }
        public static MainWindow MainWin { get; private set; }
        public static ImageSource WindowIcon { get; private set; }
        public static bool Quitting { get; private set; }
        static TrayIcon _tray;
        static Application _app;
        static Mutex _instance;
        static bool? _forcedDark;

        [STAThread]
        public static int Main(string[] args)
        {
            string snapshotDir = ArgValue(args, "--snapshot");
            var theme = ArgValue(args, "--theme");
            if (theme != null) _forcedDark = theme == "dark";

            if (snapshotDir == null)
            {
                _instance = new Mutex(true, $"Local\\{AppInfo.AppID}.Instance", out bool first);
                if (!first)
                {
                    try { EventWaitHandle.OpenExisting($"Local\\{AppInfo.AppID}.Show").Set(); } catch { }
                    return 0;
                }
            }

            _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            _app.Resources.MergedDictionaries.Add(Palette.Styles());
            Palette.Apply(_forcedDark ?? Theme.AppsUseDarkMode);
            WindowIcon = LoadIcon();
            Renderer.Init();
            _app.DispatcherUnhandledException += (s, e) => { System.Diagnostics.Debug.WriteLine(e.Exception); e.Handled = true; };

            Settings = new AppSettings();
            Model = new DashboardModel(Settings);
            Model.Changed += Renderer.Invalidate;

            if (snapshotDir != null) return Snapshot.Run(_app, snapshotDir, ArgValue(args, "--wait"));

            MainWin = new MainWindow();
            _tray = new TrayIcon();
            _tray.Visible = Settings.ShowTrayIcon;
            bool background = args.Contains("--background");
            if (!background || !Settings.ShowTrayIcon) MainWin.Present();
            Model.Start();
            ListenForSecondLaunch();
            SelfUpdate.ListenForQuit(() => _app.Dispatcher.BeginInvoke(new Action(Quit)));
            _ = SelfUpdate.FinishPendingUpdate();
            SystemEvents.UserPreferenceChanged += (s, e) => _app.Dispatcher.BeginInvoke(new Action(ThemeChanged));
            _ = AutoUpdateLoop();
            _app.Run();
            return 0;
        }

        static string ArgValue(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static ImageSource LoadIcon()
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppIcon.ico"))
                {
                    var decoder = new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    return decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
                }
            }
            catch { return null; }
        }

        static void ListenForSecondLaunch()
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\{AppInfo.AppID}.Show");
            var thread = new Thread(() =>
            {
                while (true)
                {
                    signal.WaitOne();
                    _app.Dispatcher.BeginInvoke(new Action(ShowMainWindow));
                }
            }) { IsBackground = true, Name = "SecondLaunch" };
            thread.Start();
        }

        static void ThemeChanged()
        {
            bool dark = _forcedDark ?? Theme.AppsUseDarkMode;
            if (dark != Palette.Dark)
            {
                Palette.Apply(dark);
                foreach (Window w in _app.Windows) Palette.ApplyTitleBar(w);
            }
            Renderer.Now();
            _tray?.Update();
        }

        public static void ShowMainWindow()
        {
            if (MainWin == null) return;
            MainWin.Present();
        }

        /// The tray icon was turned on or off in Settings.
        public static void TrayChanged()
        {
            _tray.Visible = Settings.ShowTrayIcon;
            // Without the icon there'd be no way back to a hidden window.
            if (!Settings.ShowTrayIcon && !MainWin.IsVisible) MainWin.Present();
        }

        public static void Quit()
        {
            if (Quitting) return;
            Quitting = true;
            Model.Stop();
            _tray?.Dispose();
            _app.Shutdown();
        }

        // MARK: Updates

        static async Task AutoUpdateLoop()
        {
            if (!Updater.IsAvailable) return;
            await Task.Delay(TimeSpan.FromSeconds(20));
            while (!Quitting)
            {
                if (Settings.AutoCheckUpdates && (Settings.LastUpdateCheck == null || (DateTime.Now - Settings.LastUpdateCheck.Value).TotalHours >= 24))
                    await CheckForUpdatesAsync(false);
                await Task.Delay(TimeSpan.FromHours(1));
            }
        }

        public static void CheckForUpdates(bool userInitiated) => _ = CheckForUpdatesAsync(userInitiated);

        public static async Task CheckForUpdatesAsync(bool userInitiated)
        {
            if (!Updater.IsAvailable) return;
            var result = await Updater.Check();
            Settings.LastUpdateCheck = DateTime.Now;
            Settings.Save();
            if (result.Error != null)
            {
                if (userInitiated) Dialogs.Message(null, "Couldn't check for updates", result.Error);
                return;
            }
            if (result.Newer && result.HasSignedWindowsBuild && SelfUpdate.CanInstall)
            {
                if (Dialogs.Confirm(null, $"{AppInfo.DisplayName} {result.Version} is available",
                        $"You have version {AppInfo.Version}. Install the new version now? {AppInfo.DisplayName} closes while it updates, then opens again.",
                        "Install Update")
                    && !SelfUpdate.Start(result.Version))
                    Dialogs.Message(null, "Couldn't start the updater", $"{HomeNetPulse.Update.UpdatePackage.UpdaterExe} is missing or couldn't be opened. Download the new version from the release page instead.");
            }
            else if (result.Newer && result.DownloadUrl != null)
            {
                if (Dialogs.Confirm(null, $"{AppInfo.DisplayName} {result.Version} is available",
                        $"You have version {AppInfo.Version}. Download the new version now? Replace HomeNetPulse.exe with the one in the download, then start it again.",
                        "Download"))
                    Ui.Open(result.DownloadUrl);
            }
            else if (userInitiated)
            {
                if (result.Newer)
                {
                    if (Dialogs.Confirm(null, $"Version {result.Version} has no Windows build yet",
                            "The newest release only includes the Mac and iPhone apps. Open the release page anyway?", "Open Release Page"))
                        Ui.Open(result.PageUrl);
                }
                else Dialogs.Message(null, "You're up to date", $"{AppInfo.DisplayName} {AppInfo.Version} is the newest version.");
            }
        }
    }

    /// `--snapshot <folder> [--wait seconds] [--theme light|dark]`: lets the app check the network for a
    /// while, then saves PNGs of the dashboard, each details page, the tray popup and Settings, and quits.
    /// Used to review the UI and to make screenshots for the README.
    static class Snapshot
    {
        public static int Run(Application app, string dir, string wait)
        {
            Directory.CreateDirectory(dir);
            double seconds = double.TryParse(wait, out var w) ? w : 30;
            var main = new MainWindow { Left = 40, Top = 40, Width = 1180, Height = 1000, ShowInTaskbar = false };
            int result = 0;
            app.Startup += (s, e) => { };
            main.Show();
            App.Model.Start();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += async (s, e) =>
            {
                timer.Stop();
                try
                {
                    while (App.Model.IsRefreshing || App.Model.LanScanning) await Task.Delay(500);
                    Renderer.Now();
                    await Task.Delay(400);
                    Save(main, Path.Combine(dir, "dashboard.png"));
                    var routes = new[] { ("internet", Route.Internet), ("gateway", Route.Gateway), ("devices", Route.Devices) }.ToList();
                    foreach (var st in App.Model.BaseStations) routes.Add(("station-" + new string(st.Name.Where(char.IsLetterOrDigit).ToArray()), Route.Station(st.Id)));
                    foreach (var (name, route) in routes)
                    {
                        main.Open(route);
                        await Task.Delay(500);
                        Save(main, Path.Combine(dir, $"detail-{name}.png"));
                        main.Open(route);
                    }
                    var popup = new TrayPopup();
                    popup.Content = TrayPopup.Build(popup);
                    popup.Background = Palette.B(Palette.WindowBg);
                    popup.Show();
                    await Task.Delay(400);
                    Save(popup, Path.Combine(dir, "tray-popup.png"));
                    popup.Close();
                    SettingsWindow.ShowShared(null);
                    await Task.Delay(500);
                    foreach (Window win in app.Windows) if (win is SettingsWindow sw) SaveScroll(sw, Path.Combine(dir, "settings.png"));
                    File.WriteAllText(Path.Combine(dir, "report.txt"), NetworkReport.Network(App.Model));
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(dir, "error.txt"), ex.ToString()); result = 1; }
                App.Model.Stop();
                app.Shutdown(result);
            };
            timer.Start();
            return app.Run();
        }

        static void Save(Window w, string path)
        {
            var root = (FrameworkElement)w.Content;
            root.UpdateLayout();
            // Render the window's client area (the content plus its margins).
            var client = (FrameworkElement)VisualTreeHelper.GetParent(root) ?? root;
            Render(client, client.ActualWidth, client.ActualHeight, path, w.Background);
        }

        /// The whole settings page, not just the visible part of its scroll view.
        static void SaveScroll(Window w, string path)
        {
            var scroll = (System.Windows.Controls.ScrollViewer)w.Content;
            var page = (FrameworkElement)scroll.Content;
            scroll.Content = null;
            var host = new System.Windows.Controls.Border { Child = page, Background = w.Background };
            host.Measure(new Size(scroll.ActualWidth, double.PositiveInfinity));
            host.Arrange(new Rect(new Size(scroll.ActualWidth, host.DesiredSize.Height)));
            host.UpdateLayout();
            Render(host, scroll.ActualWidth, host.DesiredSize.Height, path, w.Background);
        }

        static void Render(FrameworkElement el, double width, double height, string path, Brush bg)
        {
            var dpi = VisualTreeHelper.GetDpi(el);
            var bmp = new RenderTargetBitmap((int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(bg ?? Brushes.White, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
            }
            bmp.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
        }
    }
}

