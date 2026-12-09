import XCTest
@testable import HomeNetPulse

final class AirPortAdminTests: XCTestCase {
    func testHeader() throws {
        let body = AirPortAdmin.getPropBody(["syUT"])
        XCTAssertEqual(body, Array("syUT".utf8) + [0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0])
        let h = AirPortAdmin.header(command: 0x14, flags: 4, body: body, password: "")
        XCTAssertEqual(h.count, 128)
        XCTAssertEqual(Array(h[0..<4]), Array("acpp".utf8))
        XCTAssertEqual(AirPortAdmin.readBE(h, 4), 0x0003_0001)
        XCTAssertEqual(AirPortAdmin.readBE(h, 12), AirPortAdmin.adler32(body))
        XCTAssertEqual(AirPortAdmin.readBE(h, 16), 16)
        XCTAssertEqual(AirPortAdmin.readBE(h, 28), 0x14)
        // Header checksum covers the header with its own field zeroed.
        var zeroed = h; zeroed.replaceSubrange(8..<12, with: [0, 0, 0, 0])
        XCTAssertEqual(AirPortAdmin.readBE(h, 8), AirPortAdmin.adler32(zeroed))
        // The empty-password key is the bare keystream.
        XCTAssertEqual(Array(h[48..<52]), [0x0e, 0x39, 0xf8, 0x05])
        XCTAssertEqual(AirPortAdmin.adler32(Array("Wikipedia".utf8)), 0x11E6_0398)
        XCTAssertEqual(try AirPortAdmin.replyError(h), 0)
    }

    func testParseStatus() throws {
        func cfbString(_ s: String) -> [UInt8] { [0x70] + Array(s.utf8) + [0] }
        func lease(_ ip: String, _ pool: String, ends: UInt32) -> [UInt8] {
            [0xD0] + cfbString("ipAddress") + cfbString(ip) + cfbString("pool") + cfbString(pool)
                + cfbString("macAddress") + cfbString("AA:BB:CC:DD:EE:FF")
                + cfbString("leaseEndsTime") + [0x12] + AirPortAdmin.be(ends) + [0x00]
        }
        let now = Date(timeIntervalSince1970: 1_796_900_000)
        let future: UInt32 = 1_796_950_000, past: UInt32 = 1_796_800_000
        let dhSL = Array("CFB0".utf8) + [0xD0] + cfbString("leases") + [0xA0]
            + lease("192.168.1.20", "active", ends: future) + lease("192.168.1.21", "active", ends: past)
            + lease("192.168.1.210", "fixed", ends: future) + [0x00, 0x00] + Array("END!".utf8)
        func elem(_ n: String, _ d: [UInt8]) -> [UInt8] { Array(n.utf8) + AirPortAdmin.be(0) + AirPortAdmin.be(UInt32(d.count)) + d }
        let reply = elem("syVs", Array("7.9.1".utf8)) + elem("syUT", AirPortAdmin.be(850_657))
            + elem("dhSL", dhSL) + elem("dhBg", AirPortAdmin.be(0xC0A8_010A)) + elem("dhEn", AirPortAdmin.be(0xC0A8_01C7))
            + elem("dhLe", AirPortAdmin.be(86400))
            + Array("DRes".utf8) + AirPortAdmin.be(1) + AirPortAdmin.be(4) + AirPortAdmin.be(0xFFFF_FFF6)   // errored
            + [UInt8](repeating: 0, count: 12) + [0, 0, 0, 0]
        let props = try AirPortAdmin.parseElements(reply)
        XCTAssertNil(props["DRes"])
        let a = AirPortStatus(properties: props, readAt: now)
        XCTAssertEqual(a.firmware, "7.9.1")
        XCTAssertEqual(a.uptime, 850_657)
        XCTAssertEqual(a.rangeStart, "192.168.1.10")
        XCTAssertEqual(a.rangeEnd, "192.168.1.199")
        XCTAssertEqual(a.poolSize, 190)
        XCTAssertEqual(a.leases.count, 3)
        XCTAssertEqual(a.poolLeases, 1)          // the expired lease and the reservation don't count
        XCTAssertEqual(a.poolSummary, "1 of 190 addresses in use")
        XCTAssertFalse(a.poolNearlyFull)
        XCTAssertEqual(a.leaseTime, 86400)
        XCTAssertThrowsError(try AirPortAdmin.parseElements(Array(reply.dropLast(16))))
    }

    func testProblemsRadiosAndLog() {
        func str(_ s: String) -> [UInt8] { [0x70] + Array(s.utf8) + [0] }
        func u64(_ v: Int64) -> [UInt8] { [0x13] + (0..<8).map { UInt8(truncatingIfNeeded: UInt64(bitPattern: v) >> (8 * (7 - $0))) } }
        func client(_ mac: String, rssi: Int64, mode: String) -> [UInt8] {
            [0xD0] + str("macAddress") + str(mac) + str("rssi") + u64(rssi) + str("txrate") + u64(72)
                + str("phy_mode") + str(mode) + [0x00]
        }
        let cfb0 = Array("CFB0".utf8), end = Array("END!".utf8)
        let raSL = cfb0 + [0xD0] + str("wlan0") + [0xA0] + client("AA:AA:AA:AA:AA:01", rssi: -52, mode: "802.11a/n/ac") + [0x00]
            + str("wlan1") + [0xA0] + client("AA:AA:AA:AA:AA:02", rssi: -81, mode: "802.11b/g/n")
            + client("AA:AA:AA:AA:AA:03", rssi: -60, mode: "802.11b/g/n") + [0x00] + [0x00] + end
        let sySt = cfb0 + [0xD0] + str("problems") + [0xA0] + [0xD0] + str("problem") + str("Double NAT") + [0x00] + [0x00] + [0x00] + end
        let logm = Array("<133>Dec  9 14:26:01 ap 80211: Deauthenticating\0<133>Dec  9 14:26:24 ap update-network: environment[] = : PWD=/\0<133>Dec  9 14:26:24 ap dhcpc: Internet configuration leased\0".utf8)
        let a = AirPortStatus(properties: ["raSL": raSL, "sySt": sySt, "logm": logm])
        XCTAssertEqual(a.problems, ["Double NAT"])
        XCTAssertEqual(a.radios.map(\.band), ["5 GHz", "2.4 GHz"])
        XCTAssertEqual(a.wirelessClientCount, 3)
        XCTAssertEqual(a.wirelessSummary, "5 GHz: 1 · 2.4 GHz: 2")
        XCTAssertEqual(a.weakClients.map(\.mac), ["aa:aa:aa:aa:aa:02"])
        XCTAssertEqual(a.weakClients.first?.rssi, -81)
        XCTAssertEqual(a.log.count, 3)
        XCTAssertEqual(a.meaningfulLog.count, 2)
    }
}
