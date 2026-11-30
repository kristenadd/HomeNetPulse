using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HomeNetPulse.UI
{
    /// Stack with even spacing; collapsed children take no space.
    public sealed class Stack : Panel
    {
        public Orientation Orientation = Orientation.Vertical;
        public double Spacing;

        protected override Size MeasureOverride(Size available)
        {
            double main = 0, cross = 0; int n = 0;
            foreach (UIElement c in InternalChildren)
            {
                if (c.Visibility == Visibility.Collapsed) continue;
                c.Measure(Orientation == Orientation.Vertical ? new Size(available.Width, double.PositiveInfinity) : new Size(double.PositiveInfinity, available.Height));
                var d = c.DesiredSize;
                if (Orientation == Orientation.Vertical) { main += d.Height; cross = Math.Max(cross, d.Width); }
                else { main += d.Width; cross = Math.Max(cross, d.Height); }
                n++;
            }
            main += Spacing * Math.Max(0, n - 1);
            return Orientation == Orientation.Vertical ? new Size(cross, main) : new Size(main, cross);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double pos = 0;
            foreach (UIElement c in InternalChildren)
            {
                if (c.Visibility == Visibility.Collapsed) continue;
                var d = c.DesiredSize;
                if (Orientation == Orientation.Vertical) { c.Arrange(new Rect(0, pos, final.Width, d.Height)); pos += d.Height + Spacing; }
                else { c.Arrange(new Rect(pos, 0, d.Width, final.Height)); pos += d.Width + Spacing; }
            }
            return final;
        }
    }

    /// A non-lazy grid: as many equal-width columns as fit (each at least MinColumnWidth),
    /// rows as tall as their tallest item.
    public sealed class EqualColumns : Panel
    {
        public double MinColumnWidth = 130, HSpacing = 12, VSpacing = 10;

        int Columns(double width) => Math.Max(1, (int)((width + HSpacing) / (MinColumnWidth + HSpacing)));

        List<UIElement> Visible => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();

        protected override Size MeasureOverride(Size available)
        {
            var kids = Visible;
            if (kids.Count == 0) return new Size(0, 0);
            double width = double.IsInfinity(available.Width) ? MinColumnWidth * kids.Count + HSpacing * (kids.Count - 1) : available.Width;
            int cols = Math.Min(Columns(width), kids.Count) > 0 ? Columns(width) : 1;
            double colWidth = Math.Max(0, (width - HSpacing * (cols - 1)) / cols);
            double height = 0; int rows = 0;
            for (int i = 0; i < kids.Count; i += cols)
            {
                double rowH = 0;
                for (int j = i; j < Math.Min(i + cols, kids.Count); j++) { kids[j].Measure(new Size(colWidth, double.PositiveInfinity)); rowH = Math.Max(rowH, kids[j].DesiredSize.Height); }
                height += rowH; rows++;
            }
            height += VSpacing * Math.Max(0, rows - 1);
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var kids = Visible;
            int cols = Columns(final.Width);
            double colWidth = Math.Max(0, (final.Width - HSpacing * (cols - 1)) / cols);
            double y = 0;
            for (int i = 0; i < kids.Count; i += cols)
            {
                double rowH = 0;
                for (int j = i; j < Math.Min(i + cols, kids.Count); j++) rowH = Math.Max(rowH, kids[j].DesiredSize.Height);
                for (int j = i; j < Math.Min(i + cols, kids.Count); j++) kids[j].Arrange(new Rect((j - i) * (colWidth + HSpacing), y, colWidth, rowH));
                y += rowH + VSpacing;
            }
            return final;
        }
    }

    /// Fills the remaining width in a Row (SwiftUI's Spacer).
    public sealed class SpacerElement : FrameworkElement { public double MinLength; }

    /// Small DSL for building views in code, mirroring the SwiftUI originals.
    public static class Ui
    {
        public static readonly DependencyProperty FlexProperty = DependencyProperty.RegisterAttached("Flex", typeof(bool), typeof(Ui), new PropertyMetadata(false));

        /// Marks a Row child that takes the leftover width (and trims its text) instead of its natural width.
        public static T Flex<T>(T el) where T : UIElement { el.SetValue(FlexProperty, true); return el; }

        public static Brush B(Color c) => Palette.B(c);
        public static Brush B(Color c, double opacity) => Palette.B(c, opacity);

        public static TextBlock T(string text, double size = 13, FontWeight? weight = null, Color? color = null,
                                  bool mono = false, bool tabular = false, bool wrap = false, bool upper = false)
        {
            var tb = new TextBlock
            {
                Text = upper ? (text ?? "").ToUpperInvariant() : text ?? "",
                FontSize = size,
                FontFamily = mono ? Palette.MonoFont : Palette.UIFont,
                FontWeight = weight ?? FontWeights.Normal,
                Foreground = B(color ?? Palette.Text),
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (tabular || mono) Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            if (mono) tb.FontSize = size - 0.5;
            return tb;
        }

        public static TextBlock Caption(string text, Color? color = null, bool wrap = true) => T(text, 12, color: color ?? Palette.Secondary, wrap: wrap);

        public static TextBlock Icon(string glyph, double size, Color? color = null) => new TextBlock
        {
            Text = glyph,
            FontFamily = Palette.IconFont,
            FontSize = size,
            Foreground = B(color ?? Palette.Text),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        /// "icon + text" label, like SwiftUI's Label.
        public static FrameworkElement Label(string text, string glyph, double size = 13, FontWeight? weight = null, Color? color = null, bool wrap = false)
        {
            var row = Row(6, Icon(glyph, size * 0.95, color), wrap ? Flex(T(text, size, weight, color, wrap: true)) : T(text, size, weight, color));
            return row;
        }

        public static Stack V(double spacing, params UIElement[] children) => Fill(new Stack { Orientation = Orientation.Vertical, Spacing = spacing }, children);
        public static Stack H(double spacing, params UIElement[] children) => Fill(new Stack { Orientation = Orientation.Horizontal, Spacing = spacing }, children);

        static Stack Fill(Stack s, UIElement[] children)
        {
            foreach (var c in children) if (c != null) s.Children.Add(c);
            return s;
        }

        public static SpacerElement Spacer(double min = 0) => new SpacerElement { MinLength = min };

        /// A horizontal row: children at natural width, a Spacer or Flex child takes the remaining width.
        public static Grid Row(double spacing, params UIElement[] children)
        {
            var g = new Grid();
            int col = 0;
            var kids = children.Where(c => c != null).ToList();
            foreach (var c in kids)
            {
                bool star = c is SpacerElement || (bool)c.GetValue(FlexProperty);
                var cd = new ColumnDefinition { Width = star ? new GridLength(1, GridUnitType.Star) : GridLength.Auto };
                if (c is SpacerElement sp) cd.MinWidth = sp.MinLength;
                g.ColumnDefinitions.Add(cd);
                Grid.SetColumn(c, col);
                if (c is FrameworkElement fe && col > 0 && !(c is SpacerElement) && fe.Margin.Left == 0)
                    fe.Margin = new Thickness(spacing, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
                if (c is FrameworkElement fe2 && fe2.VerticalAlignment == VerticalAlignment.Stretch) fe2.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(c);
                col++;
            }
            return g;
        }

        public static T Margin<T>(T el, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
        {
            el.Margin = new Thickness(left, top, right, bottom);
            return el;
        }

        public static T Pad<T>(T el, double all) where T : FrameworkElement { el.Margin = new Thickness(all); return el; }

        public static T Tip<T>(T el, string tip) where T : FrameworkElement
        {
            if (!string.IsNullOrEmpty(tip)) el.ToolTip = tip;
            return el;
        }

        public static T Top<T>(T el) where T : FrameworkElement { el.VerticalAlignment = VerticalAlignment.Top; return el; }

        public static Border Box(UIElement child, double radius, Thickness padding, Brush bg, Brush border = null, double borderWidth = 1) => new Border
        {
            Child = child,
            CornerRadius = new CornerRadius(radius),
            Padding = padding,
            Background = bg,
            BorderBrush = border,
            BorderThickness = border == null ? new Thickness(0) : new Thickness(borderWidth),
            SnapsToDevicePixels = true,
        };

        /// The rounded group behind rows (DetailCard / ping lists).
        public static Border Group(UIElement child) => Box(child, 14, new Thickness(14, 4, 14, 4), B(Palette.CardBg), B(Palette.CardBorder, 0.7));

        public static Border Divider(double top = 0, double bottom = 0) => new Border
        {
            Height = 1,
            Background = B(Palette.Separator),
            Margin = new Thickness(0, top, 0, bottom),
            SnapsToDevicePixels = true,
        };

        public static ProgressBar Progress(double value) => new ProgressBar { Minimum = 0, Maximum = 1, Value = value, Height = 5 };

        /// Small indeterminate spinner (a rotating arc).
        public static FrameworkElement Spinner(double size = 14, Color? color = null)
        {
            var arc = new Path
            {
                Data = Geometry.Parse($"M {size / 2},1 A {size / 2 - 1},{size / 2 - 1} 0 1 1 1,{size / 2}"),
                Stroke = B(color ?? Palette.Secondary),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = size, Height = size,
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            var rotate = new RotateTransform();
            arc.RenderTransform = rotate;
            var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
            rotate.BeginAnimation(RotateTransform.AngleProperty, anim);
            return arc;
        }

        // MARK: Buttons

        public enum Look { Bordered, Prominent, Plain }

        public static Button Button(string text, Action onClick, string glyph = null, Look style = Look.Bordered, bool iconOnly = false, Color? tint = null)
        {
            var b = new Button
            {
                Style = (System.Windows.Style)Application.Current.Resources[style.ToString()],
                Focusable = true,
            };
            if (tint is Color t && style != Look.Prominent) b.Foreground = B(t);
            if (tint is Color tp && style == Look.Prominent) b.Background = B(tp);
            var fg = style == Look.Prominent ? Colors.White : tint ?? Palette.Text;
            if (iconOnly && glyph != null)
            {
                b.Content = Icon(glyph, 13, fg);
                AutomationName(b, text);
                if (b.ToolTip == null) b.ToolTip = text;
            }
            else if (glyph != null) b.Content = H(6, Icon(glyph, 12, fg), T(text, 12.5, color: fg));
            else b.Content = T(text, 12.5, color: fg);
            if (style == Look.Plain) b.Padding = new Thickness(4);
            b.Click += (s, e) => { e.Handled = true; onClick?.Invoke(); };
            return b;
        }

        /// A button whose label is a spinner and text (e.g. "Pinging…") while work runs.
        public static Button Busy(string text, Look style = Look.Bordered)
        {
            var fg = style == Look.Prominent ? Colors.White : Palette.Text;
            var b = new Button { Style = (System.Windows.Style)Application.Current.Resources[style.ToString()], IsEnabled = false };
            b.Content = H(6, Spinner(12, fg), T(text, 12.5, color: fg));
            return b;
        }

        public static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

        /// SwiftUI segmented Picker.
        public static FrameworkElement Segmented<T>(IEnumerable<(T Value, string Label)> options, T selected, Action<T> onChange)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var group = "seg" + Guid.NewGuid().ToString("N");
            foreach (var (value, label) in options)
            {
                var rb = new RadioButton
                {
                    Style = (System.Windows.Style)Application.Current.Resources["Segment"],
                    GroupName = group,
                    IsChecked = EqualityComparer<T>.Default.Equals(value, selected),
                    Content = Ui.T(label, 12.5),
                };
                var v = value;
                rb.Checked += (s, e) => onChange(v);
                row.Children.Add(rb);
            }
            return Box(row, 7, new Thickness(1), B(Palette.Dark ? Palette.InsetBg : Palette.Hex("#E6E6EA")));
        }

        public static CheckBox Switch(string text, bool on, Action<bool> onChange, bool enabled = true)
        {
            var cb = new CheckBox
            {
                Style = (System.Windows.Style)Application.Current.Resources["Switch"],
                IsChecked = on,
                IsEnabled = enabled,
                Content = T(text, 13.5, wrap: true),
            };
            cb.Checked += (s, e) => onChange(true);
            cb.Unchecked += (s, e) => onChange(false);
            return cb;
        }

        // MARK: Clicks, copying and context menus

        /// Makes a card open on click; its own buttons still work on their own.
        public static T Tappable<T>(T el, Action action) where T : FrameworkElement
        {
            el.Cursor = Cursors.Hand;
            if (el is Panel p && p.Background == null) p.Background = Brushes.Transparent;
            if (el is Border b && b.Background == null) b.Background = Brushes.Transparent;
            el.MouseLeftButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                if (e.OriginalSource is DependencyObject src && FindAncestor<ButtonBase>(src, el) != null) return;
                e.Handled = true;
                action();
            };
            return el;
        }

        static TA FindAncestor<TA>(DependencyObject d, DependencyObject stop) where TA : DependencyObject
        {
            while (d != null && d != stop)
            {
                if (d is TA t) return t;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        public static MenuItem MenuItem(string header, Action onClick, string glyph = null, bool destructive = false)
        {
            var mi = new MenuItem { Header = header };
            if (glyph != null) mi.Icon = new TextBlock { Text = glyph, FontFamily = Palette.IconFont, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            if (destructive) mi.Foreground = B(Palette.Red);
            mi.Click += (s, e) => onClick();
            return mi;
        }

        /// Right-click "Copy" menu for one value.
        public static T Copyable<T>(T el, string value, string label = null) where T : FrameworkElement
        {
            if (string.IsNullOrEmpty(value) || value == "—") return el;
            var menu = new ContextMenu();
            menu.Items.Add(MenuItem(label != null ? $"Copy {label}" : "Copy", () => Clip.Copy(value), Glyph.Copy));
            el.ContextMenu = menu;
            if (el is TextBlock tb && tb.Background == null) tb.Background = Brushes.Transparent;
            return el;
        }

        /// Card-level "Copy" menu with several values plus a "Copy All" summary.
        public static T CopyMenu<T>(T el, string title, params (string Label, string Value)[] items) where T : FrameworkElement
        {
            var present = items.Where(i => !string.IsNullOrEmpty(i.Value) && i.Value != "—").ToList();
            if (present.Count == 0) return el;
            var menu = new ContextMenu();
            foreach (var (label, value) in present) menu.Items.Add(MenuItem($"Copy {label}", () => Clip.Copy(value), Glyph.Copy));
            if (present.Count > 1)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuItem("Copy All", () => Clip.Copy(string.Join("\n", new[] { title }.Concat(present.Select(p => $"{p.Label}: {p.Value}")))), Glyph.Clipboard));
            }
            el.ContextMenu = menu;
            return el;
        }

        public static void Open(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e) { Dialogs.Message(null, "Couldn't open " + url, e.Message); }
        }

        /// Removes an element from whatever panel or decorator holds it, so it can be placed again.
        public static T Detach<T>(T el) where T : FrameworkElement
        {
            switch (el.Parent)
            {
                case Panel p: p.Children.Remove(el); break;
                case Decorator d: d.Child = null; break;
                case ContentControl c: c.Content = null; break;
            }
            return el;
        }
    }

    public static class Clip
    {
        /// The clipboard is sometimes briefly held by another app; retry a few times.
        public static void Copy(string text)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetText(text ?? ""); return; }
                catch { Thread.Sleep(30); }
            }
        }
    }

    /// Coalesces model changes into at most a few rebuilds a second, and holds off while a menu
    /// is open or a control has the mouse captured (dragging a scroll bar, pressing a button).
    public static class Renderer
    {
        static readonly List<Action> Views = new List<Action>();
        static DispatcherTimer _timer;
        static int _menusOpen;

        public static void Init()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
            _timer.Tick += (s, e) =>
            {
                if (_menusOpen > 0 || Mouse.Captured != null || Mouse.LeftButton == MouseButtonState.Pressed) return;
                _timer.Stop();
                foreach (var v in Views.ToList()) { try { v(); } catch (Exception ex) { Debug.WriteLine(ex); } }
            };
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, e) => _menusOpen++));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler((s, e) => { _menusOpen = Math.Max(0, _menusOpen - 1); Invalidate(); }));
        }

        public static void Register(Action rebuild) { if (!Views.Contains(rebuild)) Views.Add(rebuild); }
        public static void Unregister(Action rebuild) => Views.Remove(rebuild);

        public static void Invalidate()
        {
            if (_timer != null && !_timer.IsEnabled) _timer.Start();
        }

        /// Rebuild right away (theme changes, explicit navigation).
        public static void Now() { foreach (var v in Views.ToList()) v(); }
    }

    /// Per-view state that must survive rebuilds (expanded sections, search text…).
    public static class ViewState
    {
        static readonly Dictionary<string, bool> Flags = new Dictionary<string, bool>();
        public static bool Get(string key, bool fallback = false) => Flags.TryGetValue(key, out var v) ? v : fallback;
        public static void Set(string key, bool value) { Flags[key] = value; Renderer.Now(); }
        public static void Toggle(string key, bool fallback = false) => Set(key, !Get(key, fallback));
    }
}
