import XCTest
@testable import HomeNetPulse

final class GatewayInfoTests: XCTestCase {
    func testSystemInfo() {
        let html = """
        <table class="table60">
          <tr><th scope="row">Manufacturer</th>
              <td width="50%">HUMAX</td></tr>
          <tr><th scope="row">Model Number</th><td class="col2">BGW320-500</td></tr>
          <tr><th scope="row">Software Version</th><td class="col2">6.40.4</td></tr>
          <tr><th scope="row">Time Since Last Reboot</th><td class="col2">01:04:19:05</td></tr>
          <tr><th scope="row">Hardware Version</th><td class="col2">02001F00460050</td></tr>
        </table>
        """
        let read = Date(timeIntervalSince1970: 1_000_000)
        let i = GatewaySystemInfoParser.parse(html, readAt: read)
        XCTAssertEqual(i.manufacturer, "HUMAX")
        XCTAssertEqual(i.model, "BGW320-500")
        XCTAssertEqual(i.firmware, "6.40.4")
        let expected: TimeInterval = 101_945   // 1 day, 4 hours, 19 minutes, 5 seconds
        XCTAssertEqual(i.uptime, expected)
        XCTAssertEqual(i.lastRestart, read.addingTimeInterval(-expected))
        XCTAssertNil(GatewaySystemInfoParser.uptime("4 hours"))
    }

    func testNATTable() throws {
        // Trimmed from a BGW320-500's cgi-bin/nattable.ha.
        let html = """
        <table class="table60" summary="This table displays a summary of session information.">
        <tr><th scope="row" nowrap="nowrap">Total sessions available</th>
        <td class="col2">32767</td></tr>
        <tr><th scope="row">Total sessions in use</th><td class="col2">583</td></tr>
        </table>
        <table class="grid table100" summary="Summary of nattable connections">
        <thead><tr><th scope="col">IP Family</th><th scope="col">Protocol</th><th scope="col">Source Address</th>
        <th scope="col">Source Port</th><th scope="col">Destination Address</th><th scope="col">NAT Source Address</th></tr></thead>
        <tr><td>ipv4</td><td>tcp</td><td>172.5.97.208</td><td>37248</td><td>52.112.87.21</td><td>172.5.97.208</td></tr>
        <tr><td>ipv4</td><td>udp</td><td>172.5.97.208</td><td>1627</td><td>1.1.1.1</td><td>172.5.97.208</td></tr>
        <tr><td>ipv4</td><td>udp</td><td>192.168.254.254</td><td>50506</td><td>68.94.157.2</td><td>172.5.97.208</td></tr>
        </table>
        """
        let n = try XCTUnwrap(NATTableParser.parse(html))
        XCTAssertEqual(n.sessions, 583)
        XCTAssertEqual(n.limit, 32767)
        XCTAssertEqual(n.topHosts.map(\.ip), ["172.5.97.208", "192.168.254.254"])
        XCTAssertEqual(n.topHosts.map(\.count), [2, 1])
        XCTAssertEqual(n.summary, "583 of 32767 sessions")
        XCTAssertNil(NATTableParser.parse("<html>no table</html>"))
    }
}
