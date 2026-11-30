using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace System.Runtime.CompilerServices
{
    /// Lets records and init-only setters compile against .NET Framework.
    internal static class IsExternalInit { }
}

namespace HomeNetPulse
{
    /// The app's own name and version.
    public static class AppInfo
    {
#if DEBUG
        public const string DisplayName = "HomeNet Pulse (Debug)";
        public const string AppID = "HomeNetPulse.Debug";
        public const bool IsDebugBuild = true;
#else
        public const string DisplayName = "HomeNet Pulse";
        public const string AppID = "HomeNetPulse";
        public const bool IsDebugBuild = false;
#endif
        public const string Repository = "kristenadd/HomeNetPulse";

        /// "1.0.3 (42)", stamped by build.ps1.
        public static string VersionString => $"{Version} ({Build})";

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        public static string Build => Assembly.GetExecutingAssembly().GetName().Version.Revision.ToString(CultureInfo.InvariantCulture);
    }

    public static class Ext
    {
        public static string NilIfEmpty(this string s) => string.IsNullOrEmpty(s) ? null : s;

        public static string JoinNonEmpty(this IEnumerable<string> parts, string sep) =>
            string.Join(sep, parts.Where(p => !string.IsNullOrEmpty(p)));

        public static bool ContainsCI(this string s, string sub) =>
            s != null && sub != null && s.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0;

        public static bool EqualsCI(this string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// "%.1f" / "%.0f" style formatting that never depends on the user's locale.
        public static string F(this double v, int digits) =>
            v.ToString("F" + digits, CultureInfo.InvariantCulture);

        public static string Inv(this int v) => v.ToString(CultureInfo.InvariantCulture);

        public static double? ParseDouble(string s) =>
            double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null;

        public static int? ParseInt(string s) =>
            int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : (int?)null;

        /// Waits for a task but gives up after `timeout`, returning `fallback`.
        public static async Task<T> WithTimeout<T>(this Task<T> task, TimeSpan timeout, T fallback)
        {
            var done = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
            if (done == task) { try { return await task.ConfigureAwait(false); } catch { return fallback; } }
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            return fallback;
        }
    }

    public static class Fmt
    {
        /// "Nov 30, 2026 at 6:30:12 AM UTC-08:00", like Swift's .abbreviated / .complete.
        public static string Timestamp(DateTime d)
        {
            var local = d.ToLocalTime();
            var off = TimeZoneInfo.Local.GetUtcOffset(local);
            var sign = off < TimeSpan.Zero ? "-" : "+";
            return local.ToString("MMM d, yyyy", CultureInfo.CurrentCulture) + " at " +
                   local.ToString("T", CultureInfo.CurrentCulture) + $" UTC{sign}{off:hh\\:mm}";
        }

        /// Time only, with seconds.
        public static string TimeStandard(DateTime d) => d.ToLocalTime().ToString("T", CultureInfo.CurrentCulture);
        /// Time only, no seconds.
        public static string TimeShort(DateTime d) => d.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
        /// "Nov 30, 2026, 6:30:12 AM"
        public static string DateTimeAbbrev(DateTime d) =>
            d.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture) + ", " + TimeStandard(d);
        /// "Sunday, November 30, 2026 at 6:30:12 AM"
        public static string DateTimeFull(DateTime d) =>
            d.ToLocalTime().ToString("D", CultureInfo.CurrentCulture) + " at " + TimeStandard(d);
        /// "Nov 30, 6:30 AM"
        public static string MonthDayTime(DateTime d) =>
            d.ToLocalTime().ToString("MMM d", CultureInfo.CurrentCulture) + ", " + TimeShort(d);

        /// "5 minutes ago", "yesterday", "in 2 hours".
        public static string Relative(DateTime d)
        {
            var span = DateTime.Now - d.ToLocalTime();
            bool future = span < TimeSpan.Zero;
            if (future) span = -span;
            string unit(double n, string u) { var k = (int)Math.Floor(n); return $"{k} {u}{(k == 1 ? "" : "s")}"; }
            string text;
            if (span.TotalSeconds < 60) return "now";
            if (span.TotalMinutes < 60) text = unit(span.TotalMinutes, "minute");
            else if (span.TotalHours < 24) text = unit(span.TotalHours, "hour");
            else if (span.TotalDays < 2) return future ? "tomorrow" : "yesterday";
            else if (span.TotalDays < 7) text = unit(span.TotalDays, "day");
            else if (span.TotalDays < 31) text = unit(span.TotalDays / 7, "week");
            else if (span.TotalDays < 365) text = unit(span.TotalDays / 30.4, "month");
            else text = unit(span.TotalDays / 365, "year");
            return future ? "in " + text : text + " ago";
        }
    }

    /// Runs an action once (used for "first of timeout or result" races).
    public sealed class OnceFlag
    {
        private int _done;
        public bool Claim() => Interlocked.Exchange(ref _done, 1) == 0;
    }
}
