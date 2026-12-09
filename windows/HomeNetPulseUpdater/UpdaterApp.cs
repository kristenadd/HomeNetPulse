using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using HomeNetPulse.Update;
using Microsoft.Win32;

namespace HomeNetPulse.Updater
{
    /// HomeNetPulseUpdater.exe, installed beside HomeNetPulse.exe. The app starts it with
    /// `--version X.Y.Z --pid N` when the user accepts an update. It:
    ///   1. downloads HomeNetPulse-X.Y.Z-windows.zip and its .sig from the GitHub release (github.com and
    ///      GitHub's download hosts only, the URL built here from the version), showing progress;
    ///   2. checks the signature against the release key and the version stamped in the new exe;
    ///   3. asks the app to quit (or ends it after 15 s), swaps in the new HomeNetPulse.exe, keeping the old
    ///      one until the new one is in place;
    ///   4. leaves the zip and signature beside the app, starts it and exits. The app then verifies the zip
    ///      again, installs the new updater from it and deletes it (an exe can't replace itself while running).
    /// Nothing is touched until the download has verified. It only ever updates the HomeNetPulse.exe in its
    /// own folder, and only to a newer version.
    public static class UpdaterApp
    {
#if DEBUG
        const string DisplayName = "HomeNet Pulse (Debug)";
#else
        const string DisplayName = "HomeNet Pulse";
#endif

        [STAThread]
        public static int Main(string[] args)
        {
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

            // `--verify <zip> <sig>`: exit code 0 when the release key signed the zip. The release
            // workflow runs this on each build it signs, so a wrong WINDOWS_UPDATE_KEY fails the release.
            if (args.Length == 3 && args[0] == "--verify")
            {
                try { return UpdatePackage.Verify(System.IO.File.ReadAllBytes(args[1]), System.IO.File.ReadAllBytes(args[2])) ? 0 : 2; }
                catch { return 3; }
            }

            var version = Arg("--version");
            int.TryParse(Arg("--pid"), out int pid);
            string feed = null;
#if DEBUG
            feed = Arg("--feed");   // a local folder in place of GitHub, for testing the Debug build only
#endif
            using (var single = new Mutex(true, $"Local\\{UpdatePackage.AppID}.Updater", out bool first))
            {
                if (!first) return 0;
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var window = new UpdateWindow(version, pid, feed);
                app.MainWindow = window;
                window.Show();
                return app.Run() == 0 && window.Succeeded ? 0 : 1;
            }
        }

        public static string DisplayNameText => DisplayName;
    }

    sealed class UpdateError : Exception
    {
        public UpdateError(string message) : base(message) { }
    }

    sealed class UpdateWindow : Window
    {
        const long MaxDownload = 64L * 1024 * 1024;
        static readonly string AppName = UpdaterApp.DisplayNameText;

        readonly string _version;
        readonly int _pid;
        readonly string _feed;
        readonly string _dir;
        readonly string _appPath;
        readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        bool _appClosed;
        bool _busy = true;
        public bool Succeeded { get; private set; }

        readonly TextBlock _title, _status, _detail;
        readonly ProgressBar _progress;
        readonly Button _cancelButton, _closeButton, _pageButton;
        readonly bool _dark = AppsUseDarkMode();

        public UpdateWindow(string version, int pid, string feed)
        {
            _version = version;
            _pid = pid;
            _feed = feed;
            _dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            _appPath = Path.Combine(_dir, UpdatePackage.AppExe);

            Color bg = _dark ? C("#202020") : C("#F3F3F3"), fg = _dark ? Colors.White : C("#1C1C1E"),
                secondary = _dark ? C("#A1A1A6") : C("#6E6E73"), accent = _dark ? C("#0A84FF") : C("#007AFF"),
                track = _dark ? C("#3A3A3C") : C("#E0E0E5");
            Resources.MergedDictionaries.Add(Styles(fg, accent, track, _dark ? C("#2C2C2E") : Colors.White, _dark ? C("#48484A") : C("#D1D1D6")));

            Title = $"{AppName} Update";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(bg);
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Foreground = new SolidColorBrush(fg);
            Icon = LoadIcon();
            SourceInitialized += (s, e) => ApplyTitleBar();

            _title = new TextBlock { Text = $"Updating {AppName}", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            _status = new TextBlock { Text = "Starting…", FontSize = 13, Foreground = new SolidColorBrush(secondary), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            _progress = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, IsIndeterminate = true, Margin = new Thickness(0, 14, 0, 0) };
            _detail = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(secondary), Margin = new Thickness(0, 6, 0, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };

            var image = new Image { Source = Icon, Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0) };
            var text = new StackPanel();
            foreach (var t in new UIElement[] { _title, _status, _progress, _detail }) text.Children.Add(t);
            var top = new DockPanel();
            DockPanel.SetDock(image, Dock.Left);
            top.Children.Add(image);
            top.Children.Add(text);

            _cancelButton = Btn("Cancel", () => { _cancel.Cancel(); _cancelButton.IsEnabled = false; });
            _cancelButton.IsCancel = true;
            _pageButton = Btn("Open Release Page", OpenReleasePage);
            _closeButton = Btn("Close", Close, prominent: true);
            _pageButton.Visibility = _closeButton.Visibility = Visibility.Collapsed;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(_pageButton);
            buttons.Children.Add(_cancelButton);
            buttons.Children.Add(_closeButton);

            var root = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };
            root.Children.Add(top);
            root.Children.Add(buttons);
            Content = root;

            Closing += (s, e) => { if (_busy && !_cancelButton.IsEnabled) e.Cancel = true; else if (_busy) _cancel.Cancel(); };
            Loaded += async (s, e) => await Run();
        }

        // MARK: The update

        async Task Run()
        {
            string staged = _appPath + ".new";
            try
            {
                if (!UpdatePackage.IsValidVersion(_version)) throw new UpdateError("The updater was started without a valid version to install.");
                _title.Text = $"Updating {AppName} to {_version}";
                if (!File.Exists(_appPath)) throw new UpdateError($"{UpdatePackage.AppExe} isn't in {_dir}.");
                var installed = FileVersionInfo.GetVersionInfo(_appPath).ProductVersion ?? "0";
                if (!UpdatePackage.IsNewer(_version, installed))
                    throw new UpdateError($"{AppName} {installed.Split(' ')[0]} is already installed, which is as new as {_version}.");

                Status($"Downloading {UpdatePackage.ZipName(_version)}…");
                var signature = await Fetch(UpdatePackage.SignatureUrl(_version), 4096, false);
                var zip = await Fetch(UpdatePackage.ZipUrl(_version), MaxDownload, true);

                Status("Checking the signature…");
                _progress.IsIndeterminate = true;
                if (!UpdatePackage.Verify(zip, signature))
                    throw new UpdateError("The download isn't signed with HomeNet Pulse's release key, so it wasn't installed. Nothing was changed.");

                byte[] exe;
                using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                {
                    var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals(UpdatePackage.AppExe, StringComparison.OrdinalIgnoreCase))
                        ?? throw new UpdateError($"The download doesn't contain {UpdatePackage.AppExe}. Nothing was changed.");
                    using (var s = entry.Open()) using (var m = new MemoryStream()) { s.CopyTo(m); exe = m.ToArray(); }
                }
                try { File.WriteAllBytes(staged, exe); }
                catch (UnauthorizedAccessException) { throw new UpdateError($"{_dir} can't be written to, so {AppName} can't update itself there. Install it with scripts\\install-windows.ps1 instead."); }
                var stamped = FileVersionInfo.GetVersionInfo(staged).ProductVersion ?? "";
                if (stamped.Split(' ')[0] != _version)
                    throw new UpdateError($"The download contains version {stamped}, not {_version}. Nothing was changed.");
                _cancel.Token.ThrowIfCancellationRequested();

                // From here on the update runs to the end.
                _cancelButton.IsEnabled = false;
                Status($"Closing {AppName}…");
                await CloseApp();

                Status("Installing…");
                await Replace(staged);
                try
                {
                    File.WriteAllBytes(Path.Combine(_dir, UpdatePackage.LeftoverZip), zip);
                    File.WriteAllBytes(Path.Combine(_dir, UpdatePackage.LeftoverSig), signature);
                }
                catch { }   // the app just keeps the old updater

                Status($"Opening {AppName} {_version}…");
                _progress.IsIndeterminate = false;
                _progress.Value = 1;
                Launch();
                Succeeded = true;
                _busy = false;
                await Task.Delay(600);
                Close();
            }
            catch (Exception e)
            {
                _busy = false;
                TryDelete(staged);
                bool cancelled = e is OperationCanceledException;
                if (_appClosed) Launch();   // whatever happened, don't leave the user without the app
                if (cancelled) { Close(); return; }
                ShowError(e is UpdateError ? e.Message : $"The update didn't finish: {e.InnerException?.Message ?? e.Message}");
            }
        }

        /// Downloads from the release, following redirects only to GitHub's hosts.
        async Task<byte[]> Fetch(Uri url, long maxBytes, bool showProgress)
        {
            var ct = _cancel.Token;
#if DEBUG
            if (_feed != null)
            {
                var local = Path.Combine(_feed, Path.GetFileName(url.LocalPath));
                if (!File.Exists(local)) throw new UpdateError($"Version {_version} has no Windows build ({local}).");
                var bytes = File.ReadAllBytes(local);
                if (showProgress)
                    for (int i = 1; i <= 20; i++) { ct.ThrowIfCancellationRequested(); Progress(bytes.Length * i / 20, bytes.Length); await Task.Delay(60, ct); }
                return bytes;
            }
#endif
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("HomeNetPulseUpdater");
                for (int hop = 0; ; hop++)
                {
                    if (!UpdatePackage.IsAllowedHost(url)) throw new UpdateError($"The download was redirected to {url.Host}, which isn't GitHub, so it was stopped. Nothing was changed.");
                    using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        int code = (int)resp.StatusCode;
                        if (code >= 300 && code < 400 && resp.Headers.Location != null)
                        {
                            if (hop >= 5) throw new UpdateError("GitHub redirected the download too many times.");
                            url = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(url, resp.Headers.Location);
                            continue;
                        }
                        if (code == 404) throw new UpdateError($"Release {_version} has no signed Windows build on GitHub, so it can't be installed automatically.");
                        if (!resp.IsSuccessStatusCode) throw new UpdateError($"GitHub returned HTTP {code} for {Path.GetFileName(url.LocalPath)}.");
                        long? total = resp.Content.Headers.ContentLength;
                        if (total > maxBytes) throw new UpdateError("The download is larger than expected, so it was stopped.");
                        using (var stream = await resp.Content.ReadAsStreamAsync())
                        using (var buffer = new MemoryStream())
                        {
                            var chunk = new byte[81920];
                            int n;
                            while ((n = await stream.ReadAsync(chunk, 0, chunk.Length, ct)) > 0)
                            {
                                buffer.Write(chunk, 0, n);
                                if (buffer.Length > maxBytes) throw new UpdateError("The download is larger than expected, so it was stopped.");
                                if (showProgress) Progress(buffer.Length, total);
                            }
                            return buffer.ToArray();
                        }
                    }
                }
            }
        }

        /// Asks the running app to quit (it listens for the quit event), then ends it if it hasn't after 15 s.
        async Task CloseApp()
        {
            var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(UpdatePackage.AppExe))
                .Where(p => p.Id == _pid || SamePath(p, _appPath)).ToList();
            if (running.Count == 0) return;
            _appClosed = true;
            try { using (var quit = EventWaitHandle.OpenExisting(UpdatePackage.QuitEventName)) quit.Set(); } catch { }
            foreach (var p in running)
            {
                if (!await Task.Run(() => p.WaitForExit(15000)))
                {
                    try { p.Kill(); } catch { }
                    await Task.Run(() => p.WaitForExit(5000));
                }
            }
        }

        /// Swaps in the new exe, keeping the old one until the new one is in place.
        async Task Replace(string staged)
        {
            string old = _appPath + ".old";
            TryDelete(old);
            for (int i = 0; ; i++)
            {
                try { File.Move(_appPath, old); break; }
                catch (IOException) when (i < 20) { await Task.Delay(500); }
            }
            try { File.Move(staged, _appPath); }
            catch
            {
                try { File.Move(old, _appPath); } catch { }
                throw;
            }
            TryDelete(old);   // if Windows still holds it, the app deletes it on its next start
        }

        void Launch()
        {
            try { Process.Start(new ProcessStartInfo(_appPath) { UseShellExecute = true, WorkingDirectory = _dir }); } catch { }
        }

        static bool SamePath(Process p, string path)
        {
            try { return string.Equals(Path.GetFullPath(p.MainModule.FileName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

        // MARK: UI

        void Status(string text) => _status.Text = text;

        void Progress(long done, long? total)
        {
            if (total > 0)
            {
                _progress.IsIndeterminate = false;
                _progress.Value = Math.Min(1, (double)done / total.Value);
                _detail.Text = $"{Mb(done)} of {Mb(total.Value)} MB";
            }
            else _detail.Text = $"{Mb(done)} MB";
        }

        static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        void ShowError(string message)
        {
            _title.Text = $"{AppName} wasn't updated";
            _status.Text = message;
            _progress.Visibility = Visibility.Collapsed;
            _detail.Visibility = Visibility.Collapsed;
            _cancelButton.Visibility = Visibility.Collapsed;
            _closeButton.Visibility = Visibility.Visible;
            if (UpdatePackage.IsValidVersion(_version)) _pageButton.Visibility = Visibility.Visible;
            _closeButton.Focus();
        }

        void OpenReleasePage()
        {
            try { Process.Start(new ProcessStartInfo($"https://github.com/{UpdatePackage.Repository}/releases/tag/v{_version}") { UseShellExecute = true }); } catch { }
        }

        Button Btn(string text, Action click, bool prominent = false)
        {
            var b = new Button { Content = text, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0), Style = (Style)Resources[prominent ? "Prominent" : "Bordered"] };
            b.Click += (s, e) => click();
            return b;
        }

        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        static ResourceDictionary Styles(Color fg, Color accent, Color track, Color buttonBg, Color border)
        {
            string H(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
            var xaml = $@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='Bordered' TargetType='Button'>
    <Setter Property='Foreground' Value='{H(fg)}'/>
    <Setter Property='Background' Value='{H(buttonBg)}'/>
    <Setter Property='BorderBrush' Value='{H(border)}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Padding' Value='14,5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='{{TemplateBinding Background}}' BorderBrush='{{TemplateBinding BorderBrush}}' BorderThickness='1' CornerRadius='6' Padding='{{TemplateBinding Padding}}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.7'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='Prominent' TargetType='Button' BasedOn='{{StaticResource Bordered}}'>
    <Setter Property='Foreground' Value='White'/>
    <Setter Property='Background' Value='{H(accent)}'/>
    <Setter Property='BorderBrush' Value='{H(accent)}'/>
  </Style>
  <Style TargetType='ProgressBar'>
    <Setter Property='Foreground' Value='{H(accent)}'/>
    <Setter Property='Background' Value='{H(track)}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ProgressBar'>
          <Grid x:Name='TemplateRoot' ClipToBounds='True'>
            <Border Background='{{TemplateBinding Background}}' CornerRadius='3'/>
            <Rectangle x:Name='PART_Track'/>
            <Border x:Name='PART_Indicator' HorizontalAlignment='Left' Background='{{TemplateBinding Foreground}}' CornerRadius='3'/>
            <Border x:Name='Glow' Width='90' HorizontalAlignment='Left' Background='{{TemplateBinding Foreground}}' CornerRadius='3' Visibility='Collapsed'>
              <Border.RenderTransform><TranslateTransform x:Name='Slide' X='-90'/></Border.RenderTransform>
            </Border>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsIndeterminate' Value='True'>
              <Setter TargetName='PART_Indicator' Property='Visibility' Value='Collapsed'/>
              <Setter TargetName='Glow' Property='Visibility' Value='Visible'/>
              <Trigger.EnterActions>
                <BeginStoryboard x:Name='Spin'>
                  <Storyboard RepeatBehavior='Forever'>
                    <DoubleAnimation Storyboard.TargetName='Slide' Storyboard.TargetProperty='X' From='-90' To='420' Duration='0:0:1.4'/>
                  </Storyboard>
                </BeginStoryboard>
              </Trigger.EnterActions>
              <Trigger.ExitActions><StopStoryboard BeginStoryboardName='Spin'/></Trigger.ExitActions>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
            return (ResourceDictionary)XamlReader.Parse(xaml);
        }

        static ImageSource LoadIcon()
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppIcon.ico"))
                    return new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            }
            catch { return null; }
        }

        static bool AppsUseDarkMode()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void ApplyTitleBar()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = _dark ? 1 : 0, round = 2;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));    // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));   // DWMWA_WINDOW_CORNER_PREFERENCE: round
        }
    }
}
