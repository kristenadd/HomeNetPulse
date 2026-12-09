import Foundation
import Observation

/// One part of the network changing health, e.g. the fiber gateway going from Healthy to Down.
struct HealthChange: Codable, Equatable, Sendable {
    var component: String
    var from: Int
    var to: Int

    var fromHealth: Health { Health(rawValue: from) ?? .unknown }
    var toHealth: Health { Health(rawValue: to) ?? .unknown }
    /// "Fiber Gateway Down"
    var title: String { "\(component) \(toHealth.label)" }
}

/// A moment when one or more cards changed health, with the full network report at that time.
struct NetworkEvent: Codable, Identifiable, Equatable, Sendable {
    var id = UUID()
    var date: Date
    var changes: [HealthChange]
    /// The whole-network report (same as Copy Details) captured when the change was seen.
    var report: String
    /// Set for things the app did rather than saw, like "Nightly gateway restart".
    var note: String?

    var title: String { note ?? changes.map(\.title).joined(separator: ", ") }
    /// Worst state any changed part moved to; good when everything recovered.
    var health: Health { changes.map(\.toHealth).max() ?? .unknown }
}

/// Watches each refresh for cards changing health and keeps a history of those moments on disk.
@MainActor @Observable
final class EventHistory {
    static let maxEvents = 200

    private(set) var events: [NetworkEvent] = []   // newest first
    /// Last known (not unknown) health of each part, keyed by a stable ID.
    @ObservationIgnored private var lastKnown: [String: Health] = [:]
    @ObservationIgnored private let fileURL: URL?

    init(fileURL: URL? = EventHistory.defaultFileURL) {
        self.fileURL = fileURL
        if let fileURL, let data = try? Data(contentsOf: fileURL),
           let saved = try? JSONDecoder.iso.decode([NetworkEvent].self, from: data) {
            events = saved
        }
    }

    static var defaultFileURL: URL? {
        guard let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first else { return nil }
        return dir.appending(path: Bundle.main.bundleIdentifier ?? "HomeNetPulse").appending(path: "event-history.json")
    }

    /// Forget the previous states, e.g. after joining a different network, so the next refresh
    /// becomes the new baseline instead of an event.
    func resetBaseline() { lastKnown = [:] }

    /// Compares the current health of each part with the last refresh. Returns the event recorded, if any.
    /// A part that is unknown (not checked yet, or gone from Bonjour) neither starts nor ends a state.
    @discardableResult
    func observe(_ parts: [(id: String, name: String, health: Health)], at date: Date = Date(),
                 report: ([HealthChange]) -> String) -> NetworkEvent? {
        var changes: [HealthChange] = []
        for p in parts where p.health != .unknown {
            if let old = lastKnown[p.id], old != p.health {
                changes.append(HealthChange(component: p.name, from: old.rawValue, to: p.health.rawValue))
            }
            lastKnown[p.id] = p.health
        }
        guard !changes.isEmpty else { return nil }
        let event = NetworkEvent(date: date, changes: changes, report: report(changes))
        events.insert(event, at: 0)
        if events.count > Self.maxEvents { events.removeLast(events.count - Self.maxEvents) }
        save()
        return event
    }

    /// Records something the app did (e.g. restarting the gateway), with the report at that moment.
    @discardableResult
    func note(_ text: String, at date: Date = Date(), report: String) -> NetworkEvent {
        let event = NetworkEvent(date: date, changes: [], report: report, note: text)
        events.insert(event, at: 0)
        if events.count > Self.maxEvents { events.removeLast(events.count - Self.maxEvents) }
        save()
        return event
    }

    func delete(_ event: NetworkEvent) {
        events.removeAll { $0.id == event.id }
        save()
    }

    func clear() {
        events = []
        save()
    }

    private func save() {
        guard let fileURL else { return }
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONEncoder.iso.encode(events).write(to: fileURL, options: .atomic)
        } catch {
            print("Couldn't save event history: \(error)")
        }
    }
}

private extension JSONEncoder {
    static var iso: JSONEncoder { let e = JSONEncoder(); e.dateEncodingStrategy = .iso8601; return e }
}

private extension JSONDecoder {
    static var iso: JSONDecoder { let d = JSONDecoder(); d.dateDecodingStrategy = .iso8601; return d }
}
