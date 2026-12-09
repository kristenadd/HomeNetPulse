import Foundation
import Network

/// Reads settings from an AirPort base station over its admin protocol (TCP 5009, the one AirPort
/// Utility uses). Read-only: only "getprop" requests are ever sent. The protocol was worked out by
/// the airpyrt-tools project; firmware 7.9.1 accepts the password in the request header.
enum AirPortAdmin {
    enum AdminError: LocalizedError, Equatable {
        case wrongPassword
        case refused(Int32)
        case badReply(String)
        case timedOut
        case connection(String)

        var errorDescription: String? {
            switch self {
            case .wrongPassword: "The AirPort rejected the password."
            case .refused(let code): "The AirPort refused the request (error \(code))."
            case .badReply(let why): "Unexpected reply from the AirPort: \(why)."
            case .timedOut: "The AirPort didn't answer."
            case .connection(let why): "Couldn't connect to the AirPort: \(why)."
            }
        }
    }

    /// Firmware, uptime and the DHCP server's leases and settings.
    static func status(host: String, password: String, timeout: TimeInterval = 15) async throws -> AirPortStatus {
        let props = try await getProperties(["syVs", "syUT", "dhSL", "DRes", "dhBg", "dhEn", "dhLe", "sySt", "raSL", "logm"],
                                            host: host, password: password, timeout: timeout)
        return AirPortStatus(properties: props)
    }

    // MARK: Messages

    static let headerSize = 128
    private static let staticKey: [UInt8] = [0x5b, 0x6f, 0xaf, 0x5d, 0x9d, 0x5b, 0x0e, 0x13,
                                             0x51, 0xf2, 0xda, 0x1d, 0xe7, 0xe8, 0xd6, 0x73]
    static let getPropCommand: UInt32 = 0x14

    /// The 32-byte header key: the password XORed with a fixed keystream.
    static func headerKey(password: String) -> [UInt8] {
        let pw = Array(password.utf8.prefix(32)) + [UInt8](repeating: 0, count: max(0, 32 - password.utf8.count))
        return (0..<32).map { i in UInt8((i + 0x55) & 0xFF) ^ staticKey[i % 16] ^ pw[i] }
    }

    static func adler32(_ data: some Sequence<UInt8>) -> UInt32 {
        var a: UInt32 = 1, b: UInt32 = 0
        for byte in data {
            a = (a + UInt32(byte)) % 65521
            b = (b + a) % 65521
        }
        return (b << 16) | a
    }

    /// "acpp" header: magic, version, header checksum, body checksum, body size, flags, unused, command,
    /// error code, 12 zero bytes, 32-byte key, 48 zero bytes. Integers are big-endian.
    static func header(command: UInt32, flags: UInt32, body: [UInt8], password: String) -> [UInt8] {
        var h = [UInt8]()
        h += Array("acpp".utf8)
        h += be(0x0003_0001)
        h += be(0)                                            // header checksum, filled in below
        h += be(body.isEmpty ? 1 : adler32(body))
        h += be(UInt32(body.count))
        h += be(flags)
        h += be(0)
        h += be(command)
        h += be(0)
        h += [UInt8](repeating: 0, count: 12)
        h += headerKey(password: password)
        h += [UInt8](repeating: 0, count: 48)
        let checksum = be(adler32(h))
        h.replaceSubrange(8..<12, with: checksum)
        return h
    }

    /// getprop body: for each name, the name, flags 0, size 4 and four zero bytes.
    static func getPropBody(_ names: [String]) -> [UInt8] {
        names.flatMap { Array($0.utf8.prefix(4)) + be(0) + be(4) + be(0) }
    }

    /// The error code in a reply header (0 = OK).
    static func replyError(_ header: [UInt8]) throws -> Int32 {
        guard header.count == headerSize, Array(header[0..<4]) == Array("acpp".utf8) else {
            throw AdminError.badReply("no ACP header")
        }
        return Int32(bitPattern: readBE(header, 32))
    }

    /// Reply elements (name, flags, size, data) until the empty terminator. Errored properties are left out.
    static func parseElements(_ body: [UInt8]) throws -> [String: [UInt8]] {
        var out: [String: [UInt8]] = [:]
        var i = 0
        while i + 12 <= body.count {
            let nameBytes = Array(body[i..<i + 4])
            let flags = readBE(body, i + 4), size = Int(readBE(body, i + 8))
            i += 12
            guard i + size <= body.count else { throw AdminError.badReply("truncated property") }
            let data = Array(body[i..<i + size])
            i += size
            if nameBytes == [0, 0, 0, 0] { return out }
            if flags & 1 == 0, let name = String(bytes: nameBytes, encoding: .ascii) { out[name] = data }
        }
        throw AdminError.badReply("missing end of reply")
    }

    // MARK: Connection

    static func getProperties(_ names: [String], host: String, password: String,
                              timeout: TimeInterval) async throws -> [String: [UInt8]] {
        let body = getPropBody(names)
        let request = header(command: getPropCommand, flags: 4, body: body, password: password) + body
        let connection = NWConnection(host: NWEndpoint.Host(host), port: 5009, using: .tcp)
        defer { connection.cancel() }
        return try await withThrowingTaskGroup(of: [String: [UInt8]].self) { group in
            group.addTask {
                try await connect(connection)
                try await send(connection, request)
                let reply = try await receive(connection, exactly: headerSize)
                switch try replyError(reply) {
                case 0: break
                case -16: throw AdminError.wrongPassword
                case let code: throw AdminError.refused(code)
                }
                // Read until the terminator element (12 zero-name bytes + its 4-byte value).
                var buffer = [UInt8]()
                while true {
                    buffer += try await receive(connection, atMost: 65536)
                    if let props = try? parseElements(buffer) { return props }
                    if buffer.count > 4_000_000 { throw AdminError.badReply("reply too large") }
                }
            }
            group.addTask {
                try await Task.sleep(for: .seconds(timeout))
                throw AdminError.timedOut
            }
            let result = try await group.next()!
            group.cancelAll()
            return result
        }
    }

    private static func connect(_ c: NWConnection) async throws {
        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, Error>) in
            let once = Once()
            c.stateUpdateHandler = { state in
                switch state {
                case .ready: once.run { cont.resume() }
                case .failed(let e): once.run { cont.resume(throwing: AdminError.connection(e.localizedDescription)) }
                case .waiting(let e): once.run { cont.resume(throwing: AdminError.connection(e.localizedDescription)) }
                case .cancelled: once.run { cont.resume(throwing: AdminError.connection("cancelled")) }
                default: break
                }
            }
            c.start(queue: .global(qos: .utility))
        }
    }

    private static func send(_ c: NWConnection, _ bytes: [UInt8]) async throws {
        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, Error>) in
            c.send(content: Data(bytes), completion: .contentProcessed { error in
                if let error { cont.resume(throwing: AdminError.connection(error.localizedDescription)) }
                else { cont.resume() }
            })
        }
    }

    private static func receive(_ c: NWConnection, exactly n: Int) async throws -> [UInt8] {
        var out = [UInt8]()
        while out.count < n { out += try await receive(c, atMost: n - out.count) }
        return out
    }

    private static func receive(_ c: NWConnection, atMost n: Int) async throws -> [UInt8] {
        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<[UInt8], Error>) in
            c.receive(minimumIncompleteLength: 1, maximumLength: n) { data, _, isComplete, error in
                if let error { cont.resume(throwing: AdminError.connection(error.localizedDescription)) }
                else if let data, !data.isEmpty { cont.resume(returning: Array(data)) }
                else if isComplete { cont.resume(throwing: AdminError.badReply("connection closed early")) }
                else { cont.resume(returning: []) }
            }
        }
    }

    private final class Once: @unchecked Sendable {
        private let lock = NSLock()
        private var done = false
        func run(_ body: () -> Void) {
            lock.lock(); defer { lock.unlock() }
            guard !done else { return }
            done = true
            body()
        }
    }

    // MARK: Helpers

    static func be(_ v: UInt32) -> [UInt8] {
        [UInt8(v >> 24 & 0xFF), UInt8(v >> 16 & 0xFF), UInt8(v >> 8 & 0xFF), UInt8(v & 0xFF)]
    }

    static func readBE(_ b: [UInt8], _ at: Int) -> UInt32 {
        guard at + 4 <= b.count else { return 0 }
        return UInt32(b[at]) << 24 | UInt32(b[at + 1]) << 16 | UInt32(b[at + 2]) << 8 | UInt32(b[at + 3])
    }
}

/// The AirPort's own binary format for structured settings ("CFB0" … "END!"): a type nibble and an
/// info nibble per object. Not Apple's bplist.
enum AirPortCFB {
    static func decode(_ bytes: [UInt8]) -> Any? {
        guard bytes.count >= 4, Array(bytes[0..<4]) == Array("CFB0".utf8) else { return nil }
        var i = 4
        return object(bytes, &i)
    }

    private static func object(_ b: [UInt8], _ i: inout Int) -> Any? {
        guard i < b.count else { return nil }
        let marker = b[i]; i += 1
        let type = marker >> 4, info = Int(marker & 0xF)
        switch (type, marker) {
        case (_, 0x00): return NSNull()
        case (_, 0x08): return false
        case (_, 0x09): return true
        case (0x1, _):
            let n = 1 << info
            guard i + n <= b.count else { return nil }
            var v: UInt64 = 0
            for k in 0..<n { v = v << 8 | UInt64(b[i + k]) }
            i += n
            return v
        case (0x2, _):
            let n = info == 2 ? 4 : 8
            guard i + n <= b.count else { return nil }
            var bits: UInt64 = 0
            for k in 0..<n { bits = bits << 8 | UInt64(b[i + k]) }
            i += n
            return n == 4 ? Double(Float(bitPattern: UInt32(bits))) : Double(bitPattern: bits)
        case (0x4, _):
            var n = info
            if info == 0xF { n = Int((object(b, &i) as? UInt64) ?? 0) }
            guard i + n <= b.count else { return nil }
            defer { i += n }
            return Array(b[i..<i + n])
        case (0x7, _):
            guard let end = b[i...].firstIndex(of: 0) else { return nil }
            defer { i = end + 1 }
            return String(decoding: b[i..<end], as: UTF8.self)
        case (0xA, _):
            var out: [Any] = []
            while i < b.count, b[i] != 0 { if let v = object(b, &i) { out.append(v) } else { return nil } }
            i += 1
            return out
        case (0xD, _):
            var out: [String: Any] = [:]
            while i < b.count, b[i] != 0 {
                guard let k = object(b, &i), let v = object(b, &i) else { return nil }
                out["\(k)"] = v
            }
            i += 1
            return out
        default:
            return nil
        }
    }
}

/// What the main AirPort says about itself and its DHCP server.
struct AirPortStatus: Equatable, Sendable {
    struct Lease: Equatable, Sendable {
        var ip: String
        var mac: String
        var hostname: String?
        var ends: Date?
        /// "fixed" = a DHCP reservation; "active" = from the pool.
        var reserved: Bool
    }

    var firmware: String?
    var uptime: TimeInterval?
    var leases: [Lease] = []
    var rangeStart: String?
    var rangeEnd: String?
    var leaseTime: TimeInterval?
    var reservations = 0
    /// The AirPort's own problem list (what turns its light amber in AirPort Utility).
    var problems: [String] = []
    /// Connected Wi-Fi devices, per radio.
    var radios: [Radio] = []
    /// The AirPort's system log, oldest first. It only holds about 256 lines (roughly half an hour).
    var log: [String] = []
    var readAt = Date()

    struct WirelessClient: Equatable, Sendable {
        var mac: String
        var rssi: Int?
        var txRateMbps: Int?
        var phyMode: String?
        var connectedFor: TimeInterval?
    }

    struct Radio: Equatable, Sendable {
        var name: String
        var clients: [WirelessClient]
        /// "2.4 GHz" when its clients use 802.11b/g, else "5 GHz"; nil with no clients.
        var band: String? {
            let modes = clients.compactMap(\.phyMode)
            guard !modes.isEmpty else { return nil }
            return modes.contains { $0.contains("b/g") || $0.contains("802.11g") || $0.contains("802.11b") } ? "2.4 GHz" : "5 GHz"
        }
    }

    /// Signal at or below this is weak enough to cause slow or dropped Wi-Fi.
    static let weakSignal = -75

    var wirelessClientCount: Int { radios.reduce(0) { $0 + $1.clients.count } }
    var weakClients: [WirelessClient] {
        radios.flatMap(\.clients).filter { ($0.rssi ?? 0) <= Self.weakSignal }.sorted { ($0.rssi ?? 0) < ($1.rssi ?? 0) }
    }

    /// "2.4 GHz: 18 · 5 GHz: 24"
    var wirelessSummary: String? {
        guard !radios.isEmpty else { return nil }
        return radios.map { "\($0.band ?? $0.name): \($0.clients.count)" }.joined(separator: " · ")
    }

    /// The log without the AirPort's DHCP-renewal environment dumps (about 40 lines every five minutes)
    /// and the "connection accepted" line each admin read (including this app's) adds.
    var meaningfulLog: [String] {
        log.filter { !$0.contains("update-network: environment[]") && !$0.contains("admin: Connection accepted") }
    }

    /// Hostname from the DHCP leases for a MAC address.
    func hostname(forMAC mac: String) -> String? {
        let m = mac.lowercased()
        return leases.first { $0.mac == m }?.hostname
    }

    var lastRestart: Date? { uptime.map { readAt.addingTimeInterval(-$0) } }
    var uptimeText: String? { GatewaySystemInfo(uptime: uptime, readAt: readAt).uptimeText }

    /// Addresses the DHCP pool can hand out.
    var poolSize: Int? {
        guard let a = rangeStart.flatMap(Self.ipValue), let b = rangeEnd.flatMap(Self.ipValue), b >= a else { return nil }
        return Int(b - a + 1)
    }

    /// Unexpired leases from the pool (reservations don't use pool addresses).
    var poolLeases: Int {
        let lo = rangeStart.flatMap(Self.ipValue), hi = rangeEnd.flatMap(Self.ipValue)
        return leases.filter { l in
            guard !l.reserved, (l.ends ?? .distantFuture) > readAt, let v = Self.ipValue(l.ip) else { return false }
            if let lo, let hi { return v >= lo && v <= hi }
            return true
        }.count
    }

    /// "64 of 190 addresses in use"
    var poolSummary: String? {
        poolSize.map { "\(poolLeases) of \($0) addresses in use" }
    }

    /// The pool is (nearly) out of addresses: new devices can't join.
    var poolNearlyFull: Bool {
        guard let size = poolSize, size > 0 else { return false }
        return Double(poolLeases) / Double(size) >= 0.9
    }

    /// A problem entry is usually a dictionary; show its most readable parts.
    static func problemText(_ v: Any) -> String {
        if let s = v as? String { return s }
        if let d = v as? [String: Any] {
            let preferred = ["problem", "description", "message", "text", "name", "code"].compactMap { d[$0].map { "\($0)" } }
            if !preferred.isEmpty { return preferred.joined(separator: " · ") }
            return d.keys.sorted().map { "\($0)=\(d[$0]!)" }.joined(separator: ", ")
        }
        return "\(v)"
    }

    static func ipValue(_ s: String) -> UInt32? {
        let p = s.split(separator: ".").compactMap { UInt32($0) }
        guard p.count == 4, p.allSatisfy({ $0 < 256 }) else { return nil }
        return p[0] << 24 | p[1] << 16 | p[2] << 8 | p[3]
    }

    static func ipString(_ v: UInt32) -> String {
        "\(v >> 24 & 0xFF).\(v >> 16 & 0xFF).\(v >> 8 & 0xFF).\(v & 0xFF)"
    }
}

extension AirPortStatus {
    init(properties p: [String: [UInt8]], readAt: Date = Date()) {
        self.readAt = readAt
        func number(_ k: String) -> UInt32? { p[k].flatMap { $0.count == 4 ? AirPortAdmin.readBE($0, 0) : nil } }
        firmware = p["syVs"].map { String(decoding: $0.filter { $0 != 0 }, as: UTF8.self) }
        uptime = number("syUT").map(TimeInterval.init)
        rangeStart = number("dhBg").map(Self.ipString)
        rangeEnd = number("dhEn").map(Self.ipString)
        leaseTime = number("dhLe").map(TimeInterval.init)
        if let raw = p["dhSL"], let dict = AirPortCFB.decode(raw) as? [String: Any],
           let list = dict["leases"] as? [[String: Any]] {
            leases = list.compactMap { d in
                guard let ip = d["ipAddress"] as? String else { return nil }
                let ends = (d["leaseEndsTime"] as? UInt64).map { Date(timeIntervalSince1970: TimeInterval($0)) }
                return Lease(ip: ip, mac: (d["macAddress"] as? String ?? "").lowercased(),
                             hostname: d["hostname"] as? String, ends: ends,
                             reserved: (d["pool"] as? String) == "fixed")
            }
        }
        if let raw = p["DRes"], let dict = AirPortCFB.decode(raw) as? [String: Any],
           let list = dict["dhcpReservations"] as? [Any] {
            reservations = list.count
        }
        if let raw = p["sySt"], let dict = AirPortCFB.decode(raw) as? [String: Any],
           let list = dict["problems"] as? [Any] {
            problems = list.map(Self.problemText)
        }
        if let raw = p["raSL"], let dict = AirPortCFB.decode(raw) as? [String: Any] {
            func signed(_ v: Any?) -> Int? { (v as? UInt64).map { Int(Int64(bitPattern: $0)) } }
            radios = dict.keys.sorted().map { name in
                let list = dict[name] as? [[String: Any]] ?? []
                return Radio(name: name, clients: list.map { c in
                    WirelessClient(mac: (c["macAddress"] as? String ?? "").lowercased(),
                                   rssi: signed(c["rssi"]),
                                   txRateMbps: signed(c["txrate"]),
                                   phyMode: c["phy_mode"] as? String,
                                   connectedFor: (c["timeAssoc"] as? UInt64).map(TimeInterval.init))
                })
            }
        }
        if let raw = p["logm"] {
            log = raw.split(separator: 0).map { String(decoding: $0, as: UTF8.self) }
                .flatMap { $0.split(separator: "\n").map(String.init) }
                .filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        }
    }
}
