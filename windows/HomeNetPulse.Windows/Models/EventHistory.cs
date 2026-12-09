using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace HomeNetPulse
{
    /// One part of the network changing health, e.g. the fiber gateway going from Healthy to Down.
    [DataContract]
    public sealed class HealthChange
    {
        [DataMember(Name = "component")] public string Component;
        [DataMember(Name = "from")] public int From;
        [DataMember(Name = "to")] public int To;

        public Health FromHealth => Enum.IsDefined(typeof(Health), From) ? (Health)From : Health.Unknown;
        public Health ToHealth => Enum.IsDefined(typeof(Health), To) ? (Health)To : Health.Unknown;
        /// "Fiber Gateway Down"
        public string Title => $"{Component} {ToHealth.Label()}";

        public override bool Equals(object o) => o is HealthChange c && c.Component == Component && c.From == From && c.To == To;
        public override int GetHashCode() => (Component, From, To).GetHashCode();
    }

    /// A moment when one or more cards changed health, with the full network report at that time.
    [DataContract]
    public sealed class NetworkEvent
    {
        [DataMember(Name = "id", Order = 0)] public string Id = Guid.NewGuid().ToString().ToUpperInvariant();
        [DataMember(Name = "date", Order = 1)] public string DateText;
        [DataMember(Name = "changes", Order = 2)] public List<HealthChange> Changes = new List<HealthChange>();
        /// The whole-network report (same as Copy Details) captured when the change was seen.
        [DataMember(Name = "report", Order = 3)] public string Report;
        /// Set for things the app did rather than saw, like "Nightly gateway restart".
        [DataMember(Name = "note", Order = 4, EmitDefaultValue = false)] public string Note;

        public DateTime Date
        {
            get => DateTime.TryParse(DateText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : DateTime.MinValue;
            set => DateText = value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        public string Title => Note ?? string.Join(", ", (Changes ?? new List<HealthChange>()).Select(c => c.Title));
        /// Worst state any changed part moved to; good when everything recovered.
        public Health Health => Changes.Select(c => c.ToHealth).MaxOf();
    }

    /// Watches each refresh for cards changing health and keeps a history of those moments on disk.
    public sealed class EventHistory
    {
        public const int MaxEvents = 200;

        public List<NetworkEvent> Events { get; private set; } = new List<NetworkEvent>();   // newest first
        /// Last known (not unknown) health of each part, keyed by a stable ID.
        readonly Dictionary<string, Health> _lastKnown = new Dictionary<string, Health>();
        readonly string _filePath;
        public event Action Changed;

        public EventHistory(string filePath = null)
        {
            _filePath = filePath ?? DefaultFilePath;
            var saved = Json.Read<List<NetworkEvent>>(_filePath);
            if (saved != null) Events = saved;
        }

        public static string DefaultFilePath => Path.Combine(Paths.Local, "event-history.json");

        /// Forget the previous states, e.g. after joining a different network, so the next refresh
        /// becomes the new baseline instead of an event.
        public void ResetBaseline() => _lastKnown.Clear();

        /// Compares the current health of each part with the last refresh. Returns the event recorded, if any.
        /// A part that is unknown (not checked yet, or gone from Bonjour) neither starts nor ends a state.
        public NetworkEvent Observe(IEnumerable<(string Id, string Name, Health Health)> parts, Func<List<HealthChange>, string> report, DateTime? at = null)
        {
            var changes = new List<HealthChange>();
            foreach (var p in parts.Where(p => p.Health != Health.Unknown))
            {
                if (_lastKnown.TryGetValue(p.Id, out var old) && old != p.Health)
                    changes.Add(new HealthChange { Component = p.Name, From = (int)old, To = (int)p.Health });
                _lastKnown[p.Id] = p.Health;
            }
            if (changes.Count == 0) return null;
            var ev = new NetworkEvent { Date = at ?? DateTime.Now, Changes = changes, Report = report(changes) };
            Events.Insert(0, ev);
            if (Events.Count > MaxEvents) Events.RemoveRange(MaxEvents, Events.Count - MaxEvents);
            Save();
            return ev;
        }

        /// Records something the app did (e.g. restarting the gateway), with the report at that moment.
        public NetworkEvent AddNote(string text, string report, DateTime? at = null)
        {
            var ev = new NetworkEvent { Date = at ?? DateTime.Now, Report = report, Note = text };
            Events.Insert(0, ev);
            if (Events.Count > MaxEvents) Events.RemoveRange(MaxEvents, Events.Count - MaxEvents);
            Save();
            return ev;
        }

        public void Delete(NetworkEvent ev)
        {
            Events.RemoveAll(e => e.Id == ev.Id);
            Save();
        }

        public void Clear()
        {
            Events = new List<NetworkEvent>();
            Save();
        }

        void Save()
        {
            try { Json.Write(_filePath, Events); }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("Couldn't save event history: " + e); }
            Changed?.Invoke();
        }
    }
}
