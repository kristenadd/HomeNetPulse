import Foundation
import Observation

/// One refresh's ping times to the fiber gateway and the main AirPort, with the gateway's uptime then.
/// The gateway's own delay is the difference: what it adds on top of the hop to the AirPort.
struct LatencySample: Codable, Equatable, Sendable {
    var date: Date
    /// Fastest reply from the gateway; nil when it didn't answer any ping.
    var gatewayMs: Double?
    /// Fastest reply from the main AirPort; nil when unknown or it didn't answer.
    var airportMs: Double?
    /// Seconds since the gateway last restarted, at `date`.
    var uptime: TimeInterval?
    var firmware: String?

    /// What the gateway adds beyond the AirPort (never negative). nil if either didn't answer.
    var extraMs: Double? {
        guard let g = gatewayMs, let a = airportMs else { return nil }
        return max(0, g - a)
    }

    /// When the gateway last restarted, according to this sample.
    var restart: Date? { uptime.map { date.addingTimeInterval(-$0) } }

    /// The gateway missed every ping (or was very slow) while the AirPort answered: a spike.
    var isSpike: Bool {
        guard airportMs != nil else { return false }
        guard let g = gatewayMs else { return true }
        return g >= LatencyTrend.spikeMs
    }
}

/// How the gateway's own delay has changed since its last restart.
struct LatencyTrend: Equatable, Sendable {
    static let spikeMs = 100.0
    /// Growth over the after-restart baseline that counts as building up.
    static let buildUpMs = 0.75

    var lastRestart: Date?
    /// Median extra delay in the first two hours after the last restart.
    var baselineMs: Double?
    /// Median extra delay over the last hour.
    var recentMs: Double?
    /// Samples in the last 24 hours where the gateway missed pings or answered very slowly.
    var spikes24h: Int
    /// Gateway restarts seen in the samples, oldest first.
    var restarts: [Date]

    var buildingUp: Bool {
        guard let b = baselineMs, let r = recentMs else { return false }
        return r - b >= Self.buildUpMs && r >= b * 2
    }

    /// "Gateway adds 3.4 ms (0.6 ms after its last restart)"
    var summary: String? {
        guard let r = recentMs else { return nil }
        var s = "Gateway adds \(Self.ms(r))"
        if let b = baselineMs { s += " (\(Self.ms(b)) after its last restart)" }
        return s
    }

    static func ms(_ v: Double) -> String { String(format: v < 10 ? "%.1f ms" : "%.0f ms", v) }

    init(samples: [LatencySample], now: Date = Date()) {
        // Restarts: group each sample's implied restart time (they jitter by a second or two).
        var restarts: [Date] = []
        for s in samples {
            guard let r = s.restart else { continue }
            if let last = restarts.last, abs(r.timeIntervalSince(last)) < 5 * 60 { continue }
            restarts.append(r)
        }
        self.restarts = restarts
        lastRestart = samples.last(where: { $0.restart != nil })?.restart

        if let start = lastRestart {
            let early = samples.filter { $0.date >= start && $0.date < start.addingTimeInterval(2 * 3600) }
            baselineMs = Self.median(early.compactMap(\.extraMs), minCount: 5)
        }
        let recent = samples.filter { now.timeIntervalSince($0.date) <= 3600 }
        recentMs = Self.median(recent.compactMap(\.extraMs), minCount: 5)
        spikes24h = samples.filter { now.timeIntervalSince($0.date) <= 24 * 3600 && $0.isSpike }.count
    }

    static func median(_ values: [Double], minCount: Int = 1) -> Double? {
        guard values.count >= minCount, !values.isEmpty else { return nil }
        let v = values.sorted()
        return v.count % 2 == 1 ? v[v.count / 2] : (v[v.count / 2 - 1] + v[v.count / 2]) / 2
    }
}

/// Keeps two weeks of gateway latency samples on disk.
@MainActor @Observable
final class GatewayLatencyLog {
    static let maxAge: TimeInterval = 14 * 24 * 3600

    private(set) var samples: [LatencySample] = []   // oldest first
    @ObservationIgnored private let fileURL: URL?
    @ObservationIgnored private var lastSave: Date?

    init(fileURL: URL? = GatewayLatencyLog.defaultFileURL) {
        self.fileURL = fileURL
        if let fileURL, let data = try? Data(contentsOf: fileURL),
           let saved = try? Self.decoder.decode([LatencySample].self, from: data) {
            samples = saved
        }
    }

    static var defaultFileURL: URL? {
        guard let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first else { return nil }
        return dir.appending(path: Bundle.main.bundleIdentifier ?? "HomeNetPulse").appending(path: "gateway-latency.json")
    }

    var trend: LatencyTrend { LatencyTrend(samples: samples) }

    func record(_ sample: LatencySample) {
        samples.append(sample)
        let cutoff = sample.date.addingTimeInterval(-Self.maxAge)
        if let first = samples.firstIndex(where: { $0.date >= cutoff }), first > 0 { samples.removeFirst(first) }
        // A sample a minute; writing the file every few minutes is plenty.
        if lastSave.map({ sample.date.timeIntervalSince($0) >= 5 * 60 }) ?? true { save() }
    }

    func clear() {
        samples = []
        save()
    }

    func save() {
        guard let fileURL else { return }
        lastSave = Date()
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Self.encoder.encode(samples).write(to: fileURL, options: .atomic)
        } catch {
            print("Couldn't save gateway latency: \(error)")
        }
    }

    private static var encoder: JSONEncoder { let e = JSONEncoder(); e.dateEncodingStrategy = .secondsSince1970; return e }
    private static var decoder: JSONDecoder { let d = JSONDecoder(); d.dateDecodingStrategy = .secondsSince1970; return d }
}

/// When the scheduled nightly gateway restart should run.
enum NightlyRestart {
    /// The restart runs if the app notices within this long after the set time (e.g. the Mac was asleep).
    static let window: TimeInterval = 60 * 60
    /// Skip when the gateway restarted this recently (by hand, or another copy of the app already did it).
    static let minUptime: TimeInterval = 2 * 3600

    /// The scheduled time on `now`'s day if `now` falls inside its window and it hasn't run yet that day.
    static func due(now: Date, minutesAfterMidnight: Int, lastRun: Date?, gatewayUptime: TimeInterval?,
                    calendar: Calendar = .current) -> Date? {
        let day = calendar.startOfDay(for: now)
        guard let scheduled = calendar.date(byAdding: .minute, value: minutesAfterMidnight, to: day) else { return nil }
        guard now >= scheduled, now.timeIntervalSince(scheduled) < window else { return nil }
        if let lastRun, lastRun >= scheduled.addingTimeInterval(-window) { return nil }
        if let up = gatewayUptime, up < minUptime { return nil }
        return scheduled
    }

    /// "4:00 AM"
    static func timeText(_ minutesAfterMidnight: Int) -> String {
        var c = DateComponents()
        c.hour = minutesAfterMidnight / 60
        c.minute = minutesAfterMidnight % 60
        let date = Calendar.current.date(from: c) ?? Date()
        return date.formatted(date: .omitted, time: .shortened)
    }
}
