using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace HomeNetPulse
{
    /// One refresh's ping times to the fiber gateway and the main AirPort, with the gateway's uptime then.
    /// The gateway's own delay is the difference: what it adds on top of the hop to the AirPort.
    [DataContract]
    public sealed class LatencySample
    {
        /// Seconds since 1970 (same as the Mac's file).
        [DataMember(Name = "date", Order = 0)] public double DateSeconds;
        /// Fastest reply from the gateway; null when it didn't answer any ping.
        [DataMember(Name = "gatewayMs", Order = 1, EmitDefaultValue = false)] public double? GatewayMs;
        /// Fastest reply from the main AirPort; null when unknown or it didn't answer.
        [DataMember(Name = "airportMs", Order = 2, EmitDefaultValue = false)] public double? AirPortMs;
        /// Seconds since the gateway last restarted, at Date.
        [DataMember(Name = "uptime", Order = 3, EmitDefaultValue = false)] public double? Uptime;
        [DataMember(Name = "firmware", Order = 4, EmitDefaultValue = false)] public string Firmware;

        public DateTime Date
        {
            get => DateTimeOffset.FromUnixTimeMilliseconds((long)(DateSeconds * 1000)).LocalDateTime;
            set => DateSeconds = new DateTimeOffset(value).ToUnixTimeMilliseconds() / 1000.0;
        }

        /// What the gateway adds beyond the AirPort (never negative). null if either didn't answer.
        public double? ExtraMs => GatewayMs is double g && AirPortMs is double a ? Math.Max(0, g - a) : (double?)null;

        /// When the gateway last restarted, according to this sample.
        public DateTime? Restart => Uptime is double u ? Date.AddSeconds(-u) : (DateTime?)null;

        /// The gateway missed every ping (or was very slow) while the AirPort answered: a spike.
        public bool IsSpike => AirPortMs != null && (GatewayMs == null || GatewayMs >= LatencyTrend.SpikeMs);
    }

    /// How the gateway's own delay has changed since its last restart.
    public sealed class LatencyTrend
    {
        public const double SpikeMs = 100;
        /// Growth over the after-restart baseline that counts as building up.
        public const double BuildUpMs = 0.75;

        public DateTime? LastRestart;
        /// Median extra delay in the first two hours after the last restart.
        public double? BaselineMs;
        /// Median extra delay over the last hour.
        public double? RecentMs;
        /// Samples in the last 24 hours where the gateway missed pings or answered very slowly.
        public int Spikes24h;
        /// Gateway restarts seen in the samples, oldest first.
        public List<DateTime> Restarts = new List<DateTime>();

        public bool BuildingUp => BaselineMs is double b && RecentMs is double r && r - b >= BuildUpMs && r >= b * 2;

        /// "Gateway adds 3.4 ms (0.6 ms after its last restart)"
        public string Summary => RecentMs is double r
            ? $"Gateway adds {Ms(r)}" + (BaselineMs is double b ? $" ({Ms(b)} after its last restart)" : "")
            : null;

        public static string Ms(double v) => v < 10 ? v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms" : v.ToString("0") + " ms";

        public LatencyTrend(IReadOnlyList<LatencySample> samples, DateTime? now = null)
        {
            var n = now ?? DateTime.Now;
            foreach (var s in samples)
            {
                if (!(s.Restart is DateTime r)) continue;
                if (Restarts.Count > 0 && Math.Abs((r - Restarts[Restarts.Count - 1]).TotalMinutes) < 5) continue;
                Restarts.Add(r);
            }
            LastRestart = samples.LastOrDefault(s => s.Restart != null)?.Restart;
            if (LastRestart is DateTime start)
                BaselineMs = Median(samples.Where(s => s.Date >= start && s.Date < start.AddHours(2)).Select(s => s.ExtraMs), 5);
            RecentMs = Median(samples.Where(s => (n - s.Date).TotalHours <= 1).Select(s => s.ExtraMs), 5);
            Spikes24h = samples.Count(s => (n - s.Date).TotalHours <= 24 && s.IsSpike);
        }

        public static double? Median(IEnumerable<double?> values, int minCount = 1)
        {
            var v = values.Where(x => x != null).Select(x => x.Value).OrderBy(x => x).ToList();
            if (v.Count == 0 || v.Count < minCount) return null;
            return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }
    }

    /// Keeps two weeks of gateway latency samples on disk.
    public sealed class GatewayLatencyLog
    {
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

        public List<LatencySample> Samples { get; private set; } = new List<LatencySample>();   // oldest first
        readonly string _filePath;
        DateTime? _lastSave;

        public GatewayLatencyLog(string filePath = "")
        {
            _filePath = filePath == "" ? DefaultFilePath : filePath;
            if (_filePath != null && Json.Read<List<LatencySample>>(_filePath) is List<LatencySample> saved) Samples = saved;
        }

        public static string DefaultFilePath => Path.Combine(Paths.Local, "gateway-latency.json");

        public LatencyTrend Trend => new LatencyTrend(Samples);

        public void Record(LatencySample sample)
        {
            Samples.Add(sample);
            var cutoff = sample.Date - MaxAge;
            var first = Samples.FindIndex(s => s.Date >= cutoff);
            if (first > 0) Samples.RemoveRange(0, first);
            // A sample a minute; writing the file every few minutes is plenty.
            if (_lastSave == null || (sample.Date - _lastSave.Value).TotalMinutes >= 5) Save();
        }

        public void Save()
        {
            if (_filePath == null) return;
            _lastSave = DateTime.Now;
            try { Json.Write(_filePath, Samples); }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("Couldn't save gateway latency: " + e); }
        }
    }

    /// When the scheduled nightly gateway restart should run.
    public static class NightlyRestart
    {
        /// The restart runs if the app notices within this long after the set time (e.g. the PC was asleep).
        public static readonly TimeSpan Window = TimeSpan.FromHours(1);
        /// Skip when the gateway restarted this recently (by hand, or another copy of the app already did it).
        public static readonly TimeSpan MinUptime = TimeSpan.FromHours(2);

        /// The scheduled time on now's day if now falls inside its window and it hasn't run yet that day.
        public static DateTime? Due(DateTime now, int minutesAfterMidnight, DateTime? lastRun, double? gatewayUptime)
        {
            var scheduled = now.Date.AddMinutes(minutesAfterMidnight);
            if (now < scheduled || now - scheduled >= Window) return null;
            if (lastRun is DateTime l && l >= scheduled - Window) return null;
            if (gatewayUptime is double up && up < MinUptime.TotalSeconds) return null;
            return scheduled;
        }

        /// When it will next run, given the last run.
        public static DateTime Next(DateTime now, int minutesAfterMidnight, DateTime? lastRun)
        {
            var today = now.Date.AddMinutes(minutesAfterMidnight);
            bool ranToday = lastRun is DateTime l && l >= today - Window;
            return now < today + Window && !ranToday ? today : today.AddDays(1);
        }

        /// "4:00 AM"
        public static string TimeText(int minutesAfterMidnight) => DateTime.Today.AddMinutes(minutesAfterMidnight).ToString("t");
    }
}
