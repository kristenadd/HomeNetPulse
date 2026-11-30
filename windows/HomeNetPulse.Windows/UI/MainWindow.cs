using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static HomeNetPulse.UI.Ui;

namespace HomeNetPulse.UI
{
    /// The dashboard window, with item details in a side panel on the right (the Mac app's inspector).
    public sealed class MainWindow : Window
    {
        readonly ContentControl _toolbar = new ContentControl();
        readonly ScrollViewer _dashboard = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        readonly ScrollViewer _inspector = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        readonly Grid _body = new Grid();
        readonly GridSplitter _splitter;
        readonly Border _inspectorHost;
        double _inspectorWidth = 400;

        public Route Inspected { get; private set; }
        /// Narrow window: buttons drop their titles (SwiftUI's ViewThatFits).
        public bool Compact => _dashboard.ActualWidth > 0 && _dashboard.ActualWidth < 640;

        public MainWindow()
        {
            Title = AppInfo.DisplayName;
            Width = 1100; Height = 900; MinWidth = 560; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = Palette.UIFont;
            Icon = App.WindowIcon;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            SourceInitialized += (s, e) => Palette.ApplyTitleBar(this);

            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
            _splitter = new GridSplitter { Width = 1, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Columns, Visibility = Visibility.Collapsed, Cursor = Cursors.SizeWE };
            _splitter.DragCompleted += (s, e) => _inspectorWidth = Math.Max(340, Math.Min(520, _body.ColumnDefinitions[2].ActualWidth));
            _inspectorHost = new Border { Child = _inspector };
            Grid.SetColumn(_dashboard, 0);
            Grid.SetColumn(_splitter, 1);
            Grid.SetColumn(_inspectorHost, 2);
            _body.Children.Add(_dashboard);
            _body.Children.Add(_splitter);
            _body.Children.Add(_inspectorHost);

            var root = new DockPanel();
            DockPanel.SetDock(_toolbar, Dock.Top);
            root.Children.Add(_toolbar);
            root.Children.Add(_body);
            Content = root;

            InputBindings.Add(new KeyBinding(new Command(() => _ = App.Model.Refresh()), Key.R, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => _ = App.Model.Refresh()), Key.F5, ModifierKeys.None));
            InputBindings.Add(new KeyBinding(new Command(() => SettingsWindow.ShowShared(this)), Key.OemComma, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => HomeNetPulse.UI.Clip.Copy(NetworkReport.Network(App.Model))), Key.C, ModifierKeys.Control | ModifierKeys.Shift));
            InputBindings.Add(new KeyBinding(new Command(() => { if (Inspected != null) Close(null); }), Key.Escape, ModifierKeys.None));

            SizeChanged += (s, e) => { if (e.WidthChanged && (e.PreviousSize.Width < 640 + _inspectorWidth) != (e.NewSize.Width < 640 + _inspectorWidth)) Renderer.Invalidate(); };
            Renderer.Register(Rebuild);
            Activated += (s, e) => ShowRequestedRoute();
            Rebuild();
        }

        /// Opening a card again closes its details.
        public void Open(Route route)
        {
            Inspected = route.Equals(Inspected) ? null : route;
            _inspector.ScrollToTop();
            Renderer.Now();
        }

        /// Show details requested from the tray popup (never toggles closed).
        public void ShowRequestedRoute()
        {
            var route = App.Model.RequestedRoute;
            if (route == null) return;
            App.Model.RequestedRoute = null;
            if (!route.Equals(Inspected)) { Inspected = route; _inspector.ScrollToTop(); }
            Renderer.Now();
        }

        void Close(object _)
        {
            Inspected = null;
            Renderer.Now();
        }

        void Rebuild()
        {
            Background = B(Palette.WindowBg);
            _toolbar.Content = Toolbar();
            var offset = _dashboard.VerticalOffset;
            _dashboard.Content = DashboardView.Build(this);
            _dashboard.ScrollToVerticalOffset(offset);

            bool show = Inspected != null;
            _splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _splitter.Background = B(Palette.Separator);
            var col = _body.ColumnDefinitions[2];
            col.MinWidth = show ? 340 : 0;
            col.MaxWidth = show ? 520 : 0;
            col.Width = new GridLength(show ? _inspectorWidth : 0);
            _inspectorHost.Background = B(Palette.WindowBg);
            if (show)
            {
                var inspOffset = _inspector.VerticalOffset;
                _inspector.Content = DetailViews.Build(Inspected, () => Close(null));
                _inspector.ScrollToVerticalOffset(inspOffset);
            }
            else _inspector.Content = null;
        }

        FrameworkElement Toolbar()
        {
            var m = App.Model;
            var refresh = m.IsRefreshing ? Busy("Refreshing") : Button("Refresh (Ctrl+R)", () => _ = m.Refresh(), Glyph.Refresh, iconOnly: true);
            var copy = C.CopyReportButton("Copy Details", () => NetworkReport.Network(m), iconOnly: true);
            var settings = Button("Settings (Ctrl+,)", () => SettingsWindow.ShowShared(this), Glyph.Settings, iconOnly: true);
            var title = H(10, Icon(Glyph.Router, 16, Palette.HealthColor(m.OverallHealth)), T(AppInfo.DisplayName, 15, FontWeights.SemiBold));
            var row = Row(8, title, Spacer(), Tip(T(m.OverallSummary, 12, color: Palette.Secondary), "Overall status"), Margin(refresh, left: 12), copy, settings);
            row.Margin = new Thickness(16, 10, 12, 10);
            return new Border
            {
                Child = row,
                Background = B(Palette.CardBg),
                BorderBrush = B(Palette.Separator),
                BorderThickness = new Thickness(0, 0, 0, 1),
            };
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // With the tray icon on, closing the window keeps monitoring in the background.
            if (App.Settings.ShowTrayIcon && !App.Quitting)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            Renderer.Unregister(Rebuild);
            base.OnClosed(e);
            if (!App.Quitting) App.Quit();
        }

        public void Present()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false;   // come to the front even when another app is active
            Focus();
            ShowRequestedRoute();
        }
    }

    /// Minimal ICommand for key bindings.
    public sealed class Command : ICommand
    {
        readonly Action _run;
        public Command(Action run) { _run = run; }
        public event EventHandler CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object p) => true;
        public void Execute(object p) => _run();
    }
}
