import Foundation

/// An Apple AirPort base station discovered via Bonjour (`_airport._tcp`).
struct BaseStation: Identifiable, Sendable, Equatable {
    var id: String { name }
    var name: String
    var hostName: String?
    var txt: [String: String]
    var ipAddress: String?
    var adminPortLatencyMs: Double?
    var adminPortError: String?
    var ping: PingResult?
    var lastSeen = Date()

    /// Ethernet MAC address, normalized to `aa:bb:cc:dd:ee:ff`.
    var ethernetMAC: String? { txt["waMA"].map(Self.normalizeMAC) }
    var wirelessMAC: String? { txt["raMA"].map(Self.normalizeMAC) }
    var firmware: String? { txt["syVs"] }
    var networkName: String? { txt["raNm"] }
    var channel5: String? { txt["raCh"] }
    var channel24: String? { txt["rCh2"] }
    var modelCode: String? { txt["syAP"] }
    var statusFlags: String? { txt["syFl"] }

    var modelName: String {
        switch modelCode {
        case "102": "AirPort Express (802.11g)"
        case "104": "AirPort Extreme (802.11g)"
        case "108": "AirPort Extreme (802.11n)"
        case "109": "Time Capsule (802.11n)"
        case "113": "Time Capsule (802.11n)"
        case "114": "AirPort Extreme (802.11n)"
        case "115": "AirPort Express (802.11n)"
        case "116": "Time Capsule (802.11n)"
        case "117": "AirPort Extreme (802.11n)"
        case "119": "AirPort Time Capsule (802.11ac)"
        case "120": "AirPort Extreme (802.11ac)"
        case let code?: "AirPort (model \(code))"
        case nil: "AirPort"
        }
    }

    var health: Health {
        if let ping, ping.received > 0 { return ping.health }
        if adminPortLatencyMs != nil { return .degraded }   // admin port reachable but ICMP failing
        if ping != nil || adminPortError != nil { return .down }
        return .unknown
    }

    /// How an extender reaches the main router. Confirmed when the AirPorts' own Wi-Fi client lists
    /// could be read (a wireless extender is a Wi-Fi client of the AirPort it extends); otherwise
    /// inferred from the radio channels in Bonjour.
    enum Backhaul: Equatable, Sendable {
        /// Inferred: no radio shares a channel with the main router.
        case ethernet
        /// Inferred: a radio shares the main router's channel.
        case possiblyWireless(band: String)
        /// Confirmed: it isn't a Wi-Fi client of any other AirPort.
        case confirmedEthernet(checked: [String])
        /// Confirmed: it's a Wi-Fi client of `via`.
        case wireless(via: String, band: String?, rssi: Int?, rateMbps: Int?)

        var label: String {
            switch self {
            case .ethernet, .confirmedEthernet: "Ethernet"
            case .possiblyWireless: "Possibly wireless"
            case .wireless(_, let band, let rssi, let rate):
                "Wireless" + ([band, rssi.map { "\($0) dBm" }, rate.map { "\($0) Mbps" }].compactMap { $0 }.joined(separator: ", ")
                    .nilIfEmpty.map { " (\($0))" } ?? "")
            }
        }

        var isWired: Bool {
            switch self { case .ethernet, .confirmedEthernet: true; default: false }
        }

        var isConfirmed: Bool {
            switch self { case .confirmedEthernet, .wireless: true; default: false }
        }

        var explanation: String {
            switch self {
            case .ethernet:
                "Neither radio shares a channel with the main router, so it can't be extending wirelessly."
            case .possiblyWireless(let band):
                "Its \(band) radio is on the main router's channel. That's needed to extend wirelessly, but a wired station can match by chance. Add the AirPort password in Settings to confirm."
            case .confirmedEthernet(let checked):
                "Confirmed: it isn't connected to the Wi-Fi of \(Self.list(checked)), so its link is wired."
            case .wireless(let via, _, let rssi, _):
                "Confirmed: it's connected to \(via)'s Wi-Fi." + ((rssi ?? 0) <= AirPortStatus.weakSignal && rssi != nil
                    ? " The signal is weak, which slows everything connected through it." : "")
            }
        }

        private static func list(_ names: [String]) -> String {
            switch names.count {
            case 0: "the other AirPorts"
            case 1: names[0]
            case 2: "\(names[0]) or \(names[1])"
            default: names.dropLast().joined(separator: ", ") + ", or " + names.last!
            }
        }
    }

    /// Inferred from channels: a wireless extender joins the main router's network on one radio, so that
    /// radio must share the router's channel. No shared channel on either band means the link is Ethernet.
    func backhaul(to main: BaseStation) -> Backhaul? {
        guard main.id != id else { return nil }
        let pairs = [("5 GHz", channel5, main.channel5), ("2.4 GHz", channel24, main.channel24)]
        guard pairs.contains(where: { $0.1 != nil && $0.2 != nil }) else { return nil }
        if let match = pairs.first(where: { $0.1 != nil && $0.1 == $0.2 }) { return .possiblyWireless(band: match.0) }
        return .ethernet
    }

    /// Its radio MACs (raMA, raM2), for spotting it in another AirPort's Wi-Fi client list.
    var radioMACs: [String] { [txt["raMA"], txt["raM2"]].compactMap { $0.map(Self.normalizeMAC) } }

    /// Whether a Wi-Fi client MAC is this base station: one of its own addresses, or the same
    /// first five bytes as one of its radios (each radio's interfaces differ only in the last byte).
    func isClient(_ mac: String) -> Bool {
        let m = Self.normalizeMAC(mac)
        if ([ethernetMAC] + radioMACs.map(Optional.some)).contains(m) { return true }
        let prefix = m.split(separator: ":").prefix(5)
        return prefix.count == 5 && radioMACs.contains { $0.split(separator: ":").prefix(5) == prefix }
    }

    static func normalizeMAC(_ raw: String) -> String {
        raw.replacingOccurrences(of: "-", with: ":").lowercased()
    }
}
