using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static HomeNetPulse.UI.Ui;
using static HomeNetPulse.UI.C;

namespace HomeNetPulse.UI
{
    /// Dashboard card listing the moments when part of the network changed health.
    public static class HistoryViews
    {
        const int CollapsedCount = 5;
        static DashboardModel M => App.Model;

        public static FrameworkElement Card(Window owner)
        {
            var events = M.History.Events;
            bool showAll = ViewState.Get("history:all");
            var visible = showAll ? events : events.Take(CollapsedCount).ToList();
            Button clear = null;
            if (events.Count > 0)
                clear = Button("Clear", () =>
                {
                    if (Dialogs.Confirm(owner, "Clear the history?", $"All {events.Count} events and their saved reports are deleted.", "Clear History", destructive: true))
                        M.History.Clear();
                }, tint: Palette.Red);
            var header = Row(12, NodeIcon(Glyph.History, Health.Unknown, Topology.IconSize),
                Flex(V(2, T("History", 15, FontWeights.SemiBold),
                          T(events.Count == 0 ? "No changes yet" : $"{events.Count} change{(events.Count == 1 ? "" : "s")}", 13, color: Palette.Secondary))),
                clear);
            var body = V(12, header);
            if (events.Count == 0)
            {
                body.Children.Add(Margin(Caption("When a card changes between Healthy, Degraded and Down, the time and a full network report are saved here."), left: Topology.ContentInset));
            }
            else
            {
                var list = V(6);
                foreach (var e in visible) list.Children.Add(EventRow(owner, e));
                body.Children.Add(list);
                if (events.Count > CollapsedCount)
                    body.Children.Add(Row(0, Spacer(), Button(showAll ? "Show Less" : $"Show All {events.Count}", () => ViewState.Toggle("history:all"))));
            }
            return Box(body, 16, new Thickness(Topology.CardPadding), B(Palette.CardBg), B(Palette.Secondary, 0.2));
        }

        static FrameworkElement EventRow(Window owner, NetworkEvent e)
        {
            var row = Row(10,
                new Border { Width = 28, Child = Icon(e.Note != null ? Glyph.Restart : Glyph.ForHealth(e.Health), 18, e.Note != null ? Palette.Accent : Palette.HealthColor(e.Health)) },
                Flex(V(2, T(e.Title, 13, FontWeights.SemiBold, wrap: true), T(Fmt.DateTimeAbbrev(e.Date), 12, color: Palette.Secondary, tabular: true))),
                Icon(Glyph.ChevronRight, 11, Palette.Tertiary));
            var box = Box(row, 10, new Thickness(10), B(Palette.InsetBg));
            Tappable(box, () => EventWindow.Show(owner, e));
            var menu = new ContextMenu();
            menu.Items.Add(MenuItem("Copy Summary", () => Clip.Copy(e.Report), Glyph.Clipboard));
            menu.Items.Add(MenuItem("Delete", () => M.History.Delete(e), Glyph.Trash, destructive: true));
            box.ContextMenu = menu;
            return box;
        }
    }

    /// The network report saved with an event, with a Copy button.
    public sealed class EventWindow : Window
    {
        public static void Show(Window owner, NetworkEvent e)
        {
            var w = new EventWindow(e) { Owner = owner?.IsVisible == true ? owner : null };
            w.Show();
        }

        EventWindow(NetworkEvent e)
        {
            Title = "Network Change";
            Width = 640; Height = 720; MinWidth = 480; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = B(Palette.WindowBg);
            FontFamily = Palette.UIFont;
            Icon = App.WindowIcon;
            SourceInitialized += (s, a) => Palette.ApplyTitleBar(this);
            KeyDown += (s, a) => { if (a.Key == Key.Escape) Close(); };

            var changes = V(4);
            foreach (var c in e.Changes)
                changes.Children.Add(Row(6, Flex(T(c.Component, 13, FontWeights.Medium)), HealthPill(c.FromHealth), T("→", 12, color: Palette.Secondary), HealthPill(c.ToHealth)));
            var report = new TextBox
            {
                Text = e.Report,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = Palette.MonoFont,
                FontSize = 11.5,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
            };
            var content = V(16,
                Row(12, Icon(e.Note != null ? Glyph.Restart : Glyph.ForHealth(e.Health), 34, e.Note != null ? Palette.Accent : Palette.HealthColor(e.Health)),
                    Flex(V(2, T(e.Title, 18, FontWeights.Bold, wrap: true), T(Fmt.DateTimeFull(e.Date), 13, color: Palette.Secondary)))),
                e.Changes.Count > 0 ? Box(changes, 12, new Thickness(12), B(Palette.CardBg), B(Palette.CardBorder, 0.7)) : null,
                Box(report, 12, new Thickness(12), B(Palette.CardBg), B(Palette.CardBorder, 0.7)));
            content.Margin = new Thickness(18);

            var toolbar = Row(8, Spacer(), C.CopyReportButton("Copy Summary", () => e.Report), Button("Done", Close, style: Look.Prominent));
            toolbar.Margin = new Thickness(18, 12, 18, 12);
            var bar = new Border { Child = toolbar, Background = B(Palette.CardBg), BorderBrush = B(Palette.Separator), BorderThickness = new Thickness(0, 1, 0, 0) };
            var dock = new DockPanel();
            DockPanel.SetDock(bar, Dock.Bottom);
            dock.Children.Add(bar);
            dock.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = dock;
        }
    }

    /// Small themed dialogs (the Mac app's confirmation dialogs and alerts).
    public static class Dialogs
    {
        public static bool Confirm(Window owner, string title, string message, string confirm, bool destructive = false) =>
            Run(owner, title, message, confirm, "Cancel", destructive);

        public static void Message(Window owner, string title, string message) => Run(owner, title, message, "OK", null, false);

        static bool Run(Window owner, string title, string message, string confirm, string cancel, bool destructive)
        {
            owner = owner ?? Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? App.MainWin;
            var w = new Window
            {
                Title = AppInfo.DisplayName,
                SizeToContent = SizeToContent.Height,
                Width = 420,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner?.IsVisible == true ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner?.IsVisible == true ? owner : null,
                ShowInTaskbar = owner?.IsVisible != true,
                Background = B(Palette.WindowBg),
                FontFamily = Palette.UIFont,
                Icon = App.WindowIcon,
                Topmost = owner == null || !owner.IsVisible,
            };
            w.SourceInitialized += (s, a) => Palette.ApplyTitleBar(w);
            bool result = false;
            var ok = Button(confirm, () => { result = true; w.Close(); }, style: Look.Prominent, tint: destructive ? Palette.Red : (Color?)null);
            ok.IsDefault = true;
            ok.MinWidth = 90;
            Button no = null;
            if (cancel != null)
            {
                no = Button(cancel, () => w.Close());
                no.IsCancel = true;
                no.MinWidth = 90;
            }
            var body = V(16,
                Row(14, Top(Icon(destructive ? Glyph.Warning : Glyph.Info, 28, destructive ? Palette.Orange : Palette.Accent)),
                    Flex(V(6, T(title, 15, FontWeights.SemiBold, wrap: true), T(message, 13, color: Palette.Secondary, wrap: true)))),
                Row(8, Spacer(), no, ok));
            body.Margin = new Thickness(20);
            w.Content = body;
            w.KeyDown += (s, a) => { if (a.Key == Key.Escape) w.Close(); };
            w.Loaded += (s, a) => ok.Focus();
            w.ShowDialog();
            return result;
        }
    }
}
