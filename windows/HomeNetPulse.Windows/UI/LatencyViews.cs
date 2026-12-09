using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using static HomeNetPulse.UI.Ui;
using static HomeNetPulse.UI.C;

namespace HomeNetPulse.UI
{
    /// How much delay the fiber gateway adds, over time, with its restarts marked. A gateway whose delay
    /// creeps up after each restart (as BGW320s on firmware 6.40.4 do) shows a rising line between restarts.
    public static class LatencyViews
    {
        static DashboardModel M => App.Model;
        static int _days = 3;

        public sealed class Point
        {
            public DateTime Date;
            public double Ms;
            public int Spikes;
        }

        /// Bucket size so the chart has a few hundred points at most.
        static double BucketSeconds(int days) => days switch { 1 => 300, 3 => 900, 7 => 1800, _ => 3600 };

        public static FrameworkElement Card()
        {
            var samples = M.Latency.Samples;
            var trend = M.Latency.Trend;
            var now = DateTime.Now;
            var start = now.AddDays(-_days);
            var points = Points(samples.Where(s => s.Date >= start), BucketSeconds(_days));
            var restarts = trend.Restarts.Where(r => r >= start).ToList();

            var rows = new List<UIElement>();
            if (points.Count == 0)
                rows.Add(Margin(T(samples.Count == 0
                    ? "Collecting… A point is added every refresh while HomeNet Pulse is running."
                    : "No measurements in this period.", 13, color: Palette.Secondary, wrap: true), 0, 12, 0, 12));
            else
                rows.Add(new LatencyChart(points, restarts, start, now) { Height = 170, Margin = new Thickness(0, 12, 0, 6) });
            rows.Add(DetailRow("Last hour", trend.RecentMs is double r ? LatencyTrend.Ms(r) : null, mono: false,
                tint: trend.BuildingUp ? Palette.Orange : (Color?)null));
            rows.Add(DetailRow("After last restart", trend.BaselineMs is double b ? LatencyTrend.Ms(b) : null, mono: false));
            rows.Add(DetailRow("Trend", trend.RecentMs == null ? null : trend.BuildingUp ? "Building up since the last restart" : "Steady",
                mono: false, tint: trend.BuildingUp ? Palette.Orange : Palette.Green));
            rows.Add(DetailRow("Missed or slow pings (24 h)", samples.Count == 0 ? null : trend.Spikes24h.Inv(), mono: false,
                tint: trend.Spikes24h > 0 ? Palette.Red : (Color?)null, last: true));

            var picker = Segmented(new[] { (1, "24 h"), (3, "3 d"), (7, "7 d"), (14, "14 d") }, _days, v => { _days = v; Renderer.Now(); });
            return V(8,
                DetailCard("Gateway Delay", Glyph.Clock, rows, Spacer(8), picker),
                Caption($"Ping time to the gateway minus ping time to the main AirPort, so Wi-Fi delay cancels out. A healthy gateway adds well under 1 ms. Red dots: the gateway missed pings or took over {(int)LatencyTrend.SpikeMs} ms."));
        }

        /// Median delay per time bucket, with the number of missed or slow pings in each.
        public static List<Point> Points(IEnumerable<LatencySample> samples, double bucketSeconds)
        {
            return samples
                .GroupBy(s => Math.Floor(s.DateSeconds / bucketSeconds))
                .Select(g =>
                {
                    int spikes = g.Count(s => s.IsSpike);
                    var median = LatencyTrend.Median(g.Select(s => s.ExtraMs)) ?? (spikes > 0 ? LatencyTrend.SpikeMs : (double?)null);
                    if (median == null) return null;
                    return new Point
                    {
                        Date = DateTimeOffset.FromUnixTimeMilliseconds((long)((g.Key * bucketSeconds + bucketSeconds / 2) * 1000)).LocalDateTime,
                        Ms = median.Value,
                        Spikes = spikes,
                    };
                })
                .Where(p => p != null)
                .OrderBy(p => p.Date)
                .ToList();
        }

        /// Top of the scale: room above typical values without one huge spike flattening everything.
        public static double YTop(IReadOnlyList<Point> points)
        {
            var v = points.Select(p => p.Ms).OrderBy(x => x).ToList();
            if (v.Count == 0) return 5;
            var p95 = v[Math.Min(v.Count - 1, (int)(v.Count * 0.95))];
            return Math.Max(3, Math.Ceiling(p95 * 1.4));
        }
    }

    /// Line chart drawn directly (no chart library): delay over time, restarts as dashed lines.
    public sealed class LatencyChart : FrameworkElement
    {
        readonly List<LatencyViews.Point> _points;
        readonly List<DateTime> _restarts;
        readonly DateTime _start, _end;
        readonly double _top;

        public LatencyChart(List<LatencyViews.Point> points, List<DateTime> restarts, DateTime start, DateTime end)
        {
            _points = points; _restarts = restarts; _start = start; _end = end;
            _top = LatencyViews.YTop(points);
        }

        protected override void OnRender(DrawingContext dc)
        {
            const double left = 42, bottom = 18, topPad = 14;
            double w = ActualWidth - left, h = ActualHeight - bottom - topPad;
            if (w <= 10 || h <= 10) return;
            double span = Math.Max(1, (_end - _start).TotalSeconds);
            double X(DateTime d) => left + (d - _start).TotalSeconds / span * w;
            double Y(double ms) => topPad + h - Math.Min(ms, _top) / _top * h;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            FormattedText Text(string s, Color c) => new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10.5, Palette.B(c), dpi);

            // Grid and Y labels.
            var grid = new Pen(Palette.B(Palette.Separator), 1);
            for (int i = 0; i <= 3; i++)
            {
                double v = _top * i / 3, y = Y(v);
                dc.DrawLine(grid, new System.Windows.Point(left, y), new System.Windows.Point(left + w, y));
                var label = Text($"{v:0} ms", Palette.Secondary);
                dc.DrawText(label, new System.Windows.Point(left - label.Width - 6, y - label.Height / 2));
            }
            // X labels: start, middle, end.
            foreach (var d in new[] { _start, _start.AddSeconds(span / 2), _end })
            {
                var label = Text((_end - _start).TotalHours <= 26 ? d.ToString("t") : d.ToString("MMM d"), Palette.Secondary);
                double x = Math.Max(left, Math.Min(X(d) - label.Width / 2, left + w - label.Width));
                dc.DrawText(label, new System.Windows.Point(x, topPad + h + 3));
            }
            // Restarts.
            var restartPen = new Pen(Palette.B(Palette.Accent, 0.7), 1) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
            foreach (var r in _restarts)
            {
                double x = X(r);
                dc.DrawLine(restartPen, new System.Windows.Point(x, topPad), new System.Windows.Point(x, topPad + h));
                dc.DrawText(Text("Restart", Palette.Accent), new System.Windows.Point(x + 3, 0));
            }
            // Line.
            if (_points.Count > 1)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    // One line per restart cycle, so the drop at a restart isn't drawn as a slope.
                    ctx.BeginFigure(new System.Windows.Point(X(_points[0].Date), Y(_points[0].Ms)), false, false);
                    for (int i = 1; i < _points.Count; i++)
                    {
                        var p = _points[i];
                        var pt = new System.Windows.Point(X(p.Date), Y(p.Ms));
                        if (_restarts.Any(r => r > _points[i - 1].Date && r <= p.Date)) ctx.BeginFigure(pt, false, false);
                        else ctx.LineTo(pt, true, true);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, new Pen(Palette.B(Color.FromRgb(0x30, 0xB0, 0xC7)), 1.6) { LineJoin = PenLineJoin.Round }, geo);
            }
            // Spikes.
            foreach (var p in _points.Where(p => p.Spikes > 0))
                dc.DrawEllipse(Palette.B(Palette.Red), null, new System.Windows.Point(X(p.Date), Y(p.Ms)), 3, 3);
        }
    }
}
