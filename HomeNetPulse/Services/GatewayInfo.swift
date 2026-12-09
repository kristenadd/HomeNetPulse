import Foundation

/// The gateway's System Information page (cgi-bin/sysinfo.ha; no login needed).
struct GatewaySystemInfo: Equatable, Sendable {
    var manufacturer: String?
    var model: String?
    var firmware: String?
    var hardwareVersion: String?
    /// Seconds since the gateway last restarted, as of `readAt`.
    var uptime: TimeInterval?
    var readAt = Date()

    /// When the gateway last restarted.
    var lastRestart: Date? { uptime.map { readAt.addingTimeInterval(-$0) } }

    /// "2 days, 4 hours" / "4 hours, 19 minutes" / "3 minutes"
    var uptimeText: String? {
        guard let uptime else { return nil }
        let f = DateComponentsFormatter()
        f.unitsStyle = .full
        f.maximumUnitCount = 2
        f.allowedUnits = uptime >= 60 ? [.day, .hour, .minute] : [.second]
        return f.string(from: uptime)
    }
}

enum GatewaySystemInfoParser {
    static func parse(_ html: String, readAt: Date = Date()) -> GatewaySystemInfo {
        var info = GatewaySystemInfo(readAt: readAt)
        for row in BroadbandParser.pairs(in: html) {
            let v = row.value.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !v.isEmpty else { continue }
            switch row.key.lowercased() {
            case "manufacturer": info.manufacturer = v
            case "model number": info.model = v
            case "software version": info.firmware = v
            case "hardware version": info.hardwareVersion = v
            case "time since last reboot": info.uptime = uptime(v)
            default: break
            }
        }
        return info
    }

    /// "Days:Hours:Minutes:Seconds", e.g. "00:04:19:00".
    static func uptime(_ s: String) -> TimeInterval? {
        let parts = s.split(separator: ":").map { Double($0.trimmingCharacters(in: .whitespaces)) }
        guard parts.count == 4, parts.allSatisfy({ $0 != nil }) else { return nil }
        let p = parts.map { $0! }
        return ((p[0] * 24 + p[1]) * 60 + p[2]) * 60 + p[3]
    }
}

/// Connections the gateway is tracking for its NAT (Diagnostics ▸ NAT Table, needs the access code).
/// When the table fills up, the gateway stops passing new traffic.
struct NATTableSummary: Equatable, Sendable {
    /// Sessions listed on the page.
    var sessions: Int
    /// The gateway's limit, when the page states it.
    var limit: Int?
    /// Busiest inside (LAN-side) addresses, most sessions first.
    var topHosts: [(ip: String, count: Int)]
    var readAt = Date()

    static func == (a: Self, b: Self) -> Bool {
        a.sessions == b.sessions && a.limit == b.limit && a.readAt == b.readAt
            && a.topHosts.map(\.ip) == b.topHosts.map(\.ip) && a.topHosts.map(\.count) == b.topHosts.map(\.count)
    }

    var summary: String {
        limit.map { "\(sessions) of \($0) sessions" } ?? "\(sessions) sessions"
    }
}

enum NATTableParser {
    /// cgi-bin/nattable.ha on the BGW320: a summary table ("Total sessions available" / "Total sessions in
    /// use"), then one row per session with "Source Address", "Destination Address", "NAT Source Address"...
    static func parse(_ html: String, readAt: Date = Date()) -> NATTableSummary? {
        var inUse: Int?, available: Int?
        for row in BroadbandParser.pairs(in: html) {
            let n = Int(row.value.filter(\.isNumber))
            switch row.key.lowercased() {
            case "total sessions in use": inUse = n
            case "total sessions available": available = n
            default: break
            }
        }
        var counts: [String: Int] = [:]
        var listed = 0
        for table in HTML.matches(#"<table[^>]*>(.*?)</table>"#, in: html) {
            let headers = HTML.matches(#"<th[^>]*scope="col"[^>]*>(.*?)</th>"#, in: table[1]).map { HTML.stripTags($0[1]).lowercased() }
            guard let source = headers.firstIndex(of: "source address")
                    ?? headers.firstIndex(where: { ($0.contains("address") || $0.contains(" ip")) && !$0.contains("nat") && !$0.contains("dest") })
            else { continue }
            for row in HTML.matches(#"<tr[^>]*>(.*?)</tr>"#, in: table[1]) {
                let cells = HTML.matches(#"<td[^>]*>(.*?)</td>"#, in: row[1]).map { HTML.stripTags($0[1]) }
                guard cells.count > source, !cells[source].isEmpty else { continue }
                listed += 1
                counts[cells[source], default: 0] += 1
            }
            break
        }
        guard let sessions = inUse ?? (listed > 0 ? listed : nil) else { return nil }
        let top = counts.sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }
            .prefix(5).map { (ip: $0.key, count: $0.value) }
        return NATTableSummary(sessions: sessions, limit: available, topHosts: Array(top), readAt: readAt)
    }
}
