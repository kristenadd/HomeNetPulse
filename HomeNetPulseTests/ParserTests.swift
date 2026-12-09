import XCTest
@testable import HomeNetPulse

final class ParserTests: XCTestCase {
    let broadbandHTML = """
    <form method="post" action="/cgi-bin/broadbandstatistics.ha">
    <input type="hidden" name="nonce" value="abc123" />
    <div class="section-header"><h2>Primary Broadband</h2></div>
    <table><tr><th scope="row">Broadband Connection</th><td class="col2"><img src="x.png" /> Up</td></tr>
    <tr><th scope="row">Broadband IPv4 Address</th>
        <td class="col2">172.5.97.208</td></tr>
    <tr><th scope="row">Gateway IPv4 Address</th><td class="col2">172.5.96.1</td></tr>
    <tr><th scope="row">MAC Address</th><td class="col2">10:c4:ca:49:75:80</td></tr>
    <tr><th scope="row">Primary DNS</th><td class="col2">68.94.156.9</td></tr>
    <tr><th scope="row">Secondary DNS</th><td class="col2">68.94.157.9</td></tr></table>
    <div class="section-header"><h2>IPv6</h2></div>
    <table><tr><th scope="row">Primary DNS</th><td class="col2"></td></tr></table>
    <div class="section-header"><h2>IPv4 Statistics</h2></div>
    <table><tr><th>Receive Errors</th><td>0</td></tr><tr><th>Receive Drops</th><td>10</td></tr></table>
    </form>
    """

    func testBroadbandSummary() {
        let s = BroadbandSummary(sections: BroadbandParser.parse(broadbandHTML))
        XCTAssertEqual(s.sections.map(\.title), ["Primary Broadband", "IPv6", "IPv4 Statistics"])
        XCTAssertEqual(s.gatewayIPv4, "172.5.96.1")
        XCTAssertEqual(s.primaryDNS, "68.94.156.9")
        XCTAssertEqual(s.secondaryDNS, "68.94.157.9")
        XCTAssertEqual(s.wanMAC, "10:c4:ca:49:75:80")
        XCTAssertEqual(s.lineState, "Up")
        XCTAssertEqual(s.receiveDrops, "10")
        XCTAssertEqual(HTML.nonce(in: broadbandHTML), "abc123")
    }

    func testConnectionMatching() {
        let main = BaseStation(name: "Main", txt: AirPortBrowser.parseCSV("raMA=88-1F-A1-30-57-6F,raM2=88-1F-A1-30-57-6E,raCh=149,rCh2=6"))
        let tc = BaseStation(name: "TC", txt: AirPortBrowser.parseCSV("raMA=4C-32-75-C6-80-0D,raM2=4C-32-75-C6-80-0C,raCh=112,rCh2=1"))
        // Channel match (no BSSID without Location)
        var w = WiFiStatus(channel: 112, band: .ghz5, rssi: -37)
        XCTAssertEqual(ConnectionMatcher.match(w, in: [main, tc])?.0.name, "TC")
        XCTAssertEqual(ConnectionMatcher.match(w, in: [main, tc])?.1, .channel)
        XCTAssertEqual(w.frequencyMHz, 5560)
        XCTAssertEqual(w.frequencyText, "5 GHz · 5560 MHz")
        // 2.4 GHz channel 6
        w = WiFiStatus(channel: 6, band: .ghz24)
        XCTAssertEqual(ConnectionMatcher.match(w, in: [main, tc])?.0.name, "Main")
        XCTAssertEqual(w.frequencyMHz, 2437)
        // BSSID wins, including a nearby address on the same radio
        w = WiFiStatus(bssid: "88:1f:a1:30:57:70", channel: 112, band: .ghz5)
        XCTAssertEqual(ConnectionMatcher.match(w, in: [main, tc])?.0.name, "Main")
        XCTAssertEqual(ConnectionMatcher.match(w, in: [main, tc])?.1, .bssid)
        // Ambiguous channel → no match
        let other = BaseStation(name: "Other", txt: AirPortBrowser.parseCSV("raCh=112"))
        XCTAssertNil(ConnectionMatcher.match(WiFiStatus(channel: 112, band: .ghz5), in: [tc, other]))
    }

    func testSpeedTestParsing() {
        let html = """
        <form method="post" action="/cgi-bin/speed.ha"><input type="hidden" name="hidden" value="" />
        <table class="grid table100" summary="Table of Speed Test Result History"><thead><tr><th>Test Completion Time</th></tr></thead>
        <tbody>
        <tr class="b"><td scope="row" class="heading" width="47%">
            11/24/2026 20:16:28</td><td>downstream</td><td> 1295.540000</td><td> 28</td><td> 26.000000</td><td> Success</td></tr>
        <tr class="a"><td scope="row" class="heading" width="47%">
            11/24/2026 20:16:15</td><td>upstream</td><td> 1290.290000</td><td> 28</td><td> 16.000000</td><td> Success</td></tr>
        <tr class="b"><td scope="row" class="heading" width="47%">
            11/19/2026 10:46:43</td><td>upstream</td><td> 1271.690000</td><td> 28</td><td> 19.000000</td><td> Success</td></tr>
        <tr class="a"><td scope="row" class="heading" width="47%">
            11/19/2026 10:46:35</td><td>downstream</td><td> 1295.520000</td><td> 28</td><td> 26.000000</td><td> Success</td></tr>
        </tbody></table></form>
        """
        let entries = SpeedTestParser.parse(html)
        XCTAssertEqual(entries.count, 4)
        XCTAssertEqual(entries[0].mbps, 1295.54)
        XCTAssertTrue(entries[0].isDownload)
        XCTAssertEqual(entries[1].latencyMs, 16)
        let runs = SpeedTestParser.runs(from: entries)
        XCTAssertEqual(runs.count, 2)
        XCTAssertEqual(runs[0].download?.mbps, 1295.54)
        XCTAssertEqual(runs[0].upload?.mbps, 1290.29)
        XCTAssertEqual(runs[0].latencyMs, 21)
        XCTAssertEqual(DashboardView.speedSummary(runs[0]), "↓1296 ↑1290 Mbps")
    }

    func testArpParsing() {
        let text = """
        ? (192.168.1.1) at 88:1f:a1:28:58:6b on en0 ifscope [ethernet]
        ? (192.168.1.2) at (incomplete) on en0 ifscope [ethernet]
        ? (192.168.1.20) at 0:e:c6:8b:d8:40 on en0 ifscope [ethernet]
        ? (192.168.1.255) at ff:ff:ff:ff:ff:ff on en0 ifscope [ethernet]
        """
        let arp = LANScanner.parseArp(text)
        XCTAssertEqual(arp["192.168.1.1"], "88:1f:a1:28:58:6b")
        XCTAssertEqual(arp["192.168.1.20"], "00:0e:c6:8b:d8:40")
        XCTAssertNil(arp["192.168.1.2"])
        XCTAssertNil(arp["192.168.1.255"])
        XCTAssertTrue(LANDevice(ip: "1", mac: "da:a1:19:00:00:01").isPrivateMAC)
        XCTAssertFalse(LANDevice(ip: "1", mac: "88:1f:a1:28:58:6b").isPrivateMAC)
    }

    func testManufacturerLookup() {
        XCTAssertEqual(Manufacturers.name(for: "88:1f:a1:28:58:6b"), "Apple")
        XCTAssertEqual(Manufacturers.name(for: "e8:9f:80:37:78:90"), "Belkin International")
        XCTAssertEqual(Manufacturers.name(for: "00:1b:c5:00:00:05"), "Converging Systems")   // /36 block
        XCTAssertNil(Manufacturers.name(for: "da:a1:19:00:00:01"))                           // private address
        XCTAssertNil(Manufacturers.name(for: nil))
    }

    func testDNSPacket() {
        let q = DNSQuery.makeQuery(id: 0x1234, host: "apple.com")
        XCTAssertEqual(Array(q.prefix(4)), [0x12, 0x34, 0x01, 0x00])
        XCTAssertEqual(Array(q[12...]), [5] + Array("apple".utf8) + [3] + Array("com".utf8) + [0, 0, 1, 0, 1])
        // Response: header + question + one A answer using a name pointer to offset 12.
        var r: [UInt8] = [0x12, 0x34, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0]
        r += Array(q[12...])
        r += [0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 17, 253, 144, 10]
        let parsed = DNSQuery.parseResponse(r, id: 0x1234)
        XCTAssertEqual(parsed?.rcode, 0)
        XCTAssertEqual(parsed?.addresses, ["17.253.144.10"])
        XCTAssertNil(DNSQuery.parseResponse(r, id: 0x9999))
    }

    func testFiberStatus() {
        let html = """
        <table><tbody>
        <tr><th scope="row" width="47%">Optical WAN Operational Status</th>
                 <td class="col2">Up                 </td></tr>
        <tr><th scope="row">Link State</th>
                 <td class="col2">Up                 </td></tr>
        <tr><th scope="row">Wave Length</th><td class="col2">1270 nm</td></tr>
        <tr><th scope="row">Vendor Name</th><td class="col2">NOKIA</td></tr>
        </tbody></table>
        <div><h1>Temperature&nbsp;&nbsp;Currently 42</h1>
        <table class="grid table100" summary="Temperature table"><thead><tr><th>&nbsp;</th><th>Low</th><th>High</th></tr></thead>
        <tbody>
        <tr class="a"><td class="heading" scope="row">Alarm</td>
                 <td>0                 (Threshold -50)</td>
                 <td>0                 (Threshold 95)</td>
                 </tr>
        <tr class="b"><td class="heading" scope="row">Warning</td>
                 <td>0                 (Threshold -45)</td>
                 <td>0                 (Threshold 90)</td>
                 </tr>
        </tbody></table></div>
        <div><h1>Rx Power&nbsp;&nbsp;Currently -226</h1>
        <table><tbody>
        <tr class="a"><td class="heading" scope="row">Alarm</td><td>0 (Threshold -292)</td><td>0 (Threshold -90)</td></tr>
        <tr class="b"><td class="heading" scope="row">Warning</td><td>0 (Threshold -279)</td><td>0 (Threshold -100)</td></tr>
        </tbody></table></div>
        """
        let f = FiberStatusParser.parse(html)
        XCTAssertEqual(f.linkUp, true)
        XCTAssertEqual(f.wavelength, "1270 nm")
        XCTAssertEqual(f.metrics.map(\.name), ["Temperature", "Rx Power"])
        let rx = f.metric("Rx Power")!
        XCTAssertEqual(rx.value, -22.6, accuracy: 0.001)
        XCTAssertEqual(rx.warnLow!, -27.9, accuracy: 0.001)
        XCTAssertEqual(rx.status, .ok)
        XCTAssertEqual(rx.valueText, "−22.6 dBm")
        XCTAssertEqual(rx.marginText, "5.3 dB above the low limit")
        XCTAssertEqual(f.metric("Temperature")?.valueText, "42 °C")
        XCTAssertEqual(f.summary, "OK · Rx −22.6 dBm · 42 °C")
        // Past the warning threshold -> warning; module flag -> alarm
        var weak = rx; weak.value = -28.5
        XCTAssertEqual(weak.status, .warning)
        weak.alarmLowFlag = true
        XCTAssertEqual(weak.status, .alarm)
    }

    func testPONState() {
        var s = BroadbandSummary(sections: [StatSection(title: "GPON Status", rows: [StatRow(key: "PON Link Status", value: "OPERATION (O5)")])])
        XCTAssertEqual(s.ponFriendly, "Connected (O5)")
        XCTAssertEqual(s.ponHealthy, true)
        s.ponStatus = "INTERMITTENT LODS (O6)"
        XCTAssertEqual(s.ponFriendly, "Signal lost (O6)")
        XCTAssertEqual(s.ponHealthy, false)
    }

    func testDiagPing() {
        let out = """
        PING 1.1.1.1 (1.1.1.1): 56 data bytes
        64 bytes from 1.1.1.1: seq=0 ttl=55 time=13.683 ms
        64 bytes from 1.1.1.1: seq=1 ttl=55 time=12.809 ms

        --- 1.1.1.1 ping statistics ---
        5 packets transmitted, 4 packets received, 20% packet loss
        round-trip min/avg/max = 11.705/12.410/13.683 ms
        test done
        """
        let r = DiagPingParser.parse(out, host: "1.1.1.1")
        XCTAssertEqual(r.sent, 5)
        XCTAssertEqual(r.received, 4)
        XCTAssertEqual(r.rttsMs, [13.683, 12.809])
        XCTAssertEqual(r.resolvedAddress, "1.1.1.1")
    }

    func testAirPortTXT() {
        let txt = AirPortBrowser.parseCSV("waMA=88-1F-A1-28-58-6B,raNm=Home-5Ghz,syAP=120,syVs=7.9.1")
        let s = BaseStation(name: "Test", txt: txt)
        XCTAssertEqual(s.ethernetMAC, "88:1f:a1:28:58:6b")
        XCTAssertEqual(s.modelName, "AirPort Extreme (802.11ac)")
        XCTAssertEqual(s.firmware, "7.9.1")
    }

    func testRestartForm() {
        // Mirrors the BGW320 restart.ha form.
        let html = """
        <form method="post" action="/cgi-bin/restart.ha">
        <input type="hidden" name="nonce" value="abc123" />
        <input type="submit" name="Restart" class="cssbtn" value="Restart" />
        <input type="submit" name="Cancel" class="cssbtn" value="Cancel" />
        </form>
        """
        let form = RestartForm(html: html)
        XCTAssertEqual(form?.nonce, "abc123")
        XCTAssertEqual(form?.button, "Restart")
        XCTAssertEqual(form?.fields.map { "\($0.0)=\($0.1)" }, ["nonce=abc123", "Restart=Restart"])
        // A page with only a Cancel button must never produce a restart.
        XCTAssertNil(RestartForm(html: #"<input type="hidden" name="nonce" value="x" /><input type="submit" name="Cancel" value="Cancel Restart" />"#))
    }

    func testSubmitButtons() {
        let html = #"<input type="submit" name="Restart" class="x" value="Restart" /><input type="hidden" name="a" value="b">"#
        XCTAssertEqual(HTML.submitButtons(in: html).map(\.name), ["Restart"])
    }

    func testPingerLocalhost() async {
        let r = await Pinger.ping("127.0.0.1", count: 2, timeout: 1)
        XCTAssertEqual(r.received, 2, r.error ?? "")
    }

    func testBackhaulFromChannels() {
        func station(_ name: String, _ ch5: String?, _ ch24: String?) -> BaseStation {
            var txt: [String: String] = [:]
            txt["raCh"] = ch5; txt["rCh2"] = ch24
            return BaseStation(name: name, txt: txt)
        }
        let main = station("Main", "149", "6")
        XCTAssertNil(main.backhaul(to: main))
        XCTAssertEqual(station("TC", "112", "1").backhaul(to: main), .ethernet)
        XCTAssertEqual(station("TC", "149", "1").backhaul(to: main), .possiblyWireless(band: "5 GHz"))
        XCTAssertEqual(station("TC", "36", "6").backhaul(to: main), .possiblyWireless(band: "2.4 GHz"))
        XCTAssertNil(station("TC", nil, nil).backhaul(to: main))
    }

    @MainActor
    func testConfirmedBackhaul() {
        let main = BaseStation(name: "Main", txt: ["waMA": "88-1F-A1-28-58-6B", "raMA": "88-1F-A1-30-57-6F", "raCh": "149"],
                               ipAddress: "192.168.1.1")
        let tc = BaseStation(name: "TC", txt: ["waMA": "4C-32-75-C3-95-B6", "raMA": "4C-32-75-C6-80-0D",
                                               "raM2": "4C-32-75-C6-80-0C", "raCh": "149"], ipAddress: "192.168.1.191")
        XCTAssertTrue(tc.isClient("4C:32:75:C6:80:0D"))
        XCTAssertTrue(tc.isClient("4c:32:75:c6:80:0f"))      // another interface on the same radio
        XCTAssertFalse(tc.isClient("4c:32:75:c6:81:0d"))
        XCTAssertFalse(tc.isClient("88:1f:a1:30:57:6f"))

        let model = DashboardModel(settings: AppSettings())
        model.baseStations = [main, tc]
        guard model.mainRouter?.id == main.id else { return }   // a saved main-router choice on this Mac wins
        // Nothing read: inferred from channels.
        XCTAssertEqual(model.backhaul(of: tc), .possiblyWireless(band: "5 GHz"))
        XCTAssertNil(model.backhaul(of: main))
        // The main AirPort's client list doesn't include the Time Capsule: confirmed wired.
        var mainStatus = AirPortStatus()
        mainStatus.radios = [.init(name: "wlan0", clients: [.init(mac: "aa:bb:cc:dd:ee:ff", rssi: -50, txRateMbps: 866, phyMode: "802.11a/n/ac")])]
        model.airportStatuses[main.id] = mainStatus
        XCTAssertEqual(model.backhaul(of: tc), .confirmedEthernet(checked: ["Main"]))
        XCTAssertEqual(model.backhaul(of: tc)?.label, "Ethernet")
        // ...and when it does, confirmed wireless with the link's details.
        mainStatus.radios[0].clients.append(.init(mac: "4c:32:75:c6:80:0e", rssi: -78, txRateMbps: 351, phyMode: "802.11a/n/ac"))
        model.airportStatuses[main.id] = mainStatus
        XCTAssertEqual(model.backhaul(of: tc), .wireless(via: "Main", band: "5 GHz", rssi: -78, rateMbps: 351))
        XCTAssertEqual(model.backhaul(of: tc)?.label, "Wireless (5 GHz, -78 dBm, 351 Mbps)")
        XCTAssertTrue(model.backhaul(of: tc)?.explanation.contains("weak") == true)
    }

    @MainActor
    func testDeviceConnection() {
        let main = BaseStation(name: "Main", txt: ["waMA": "88-1F-A1-28-58-6B"], ipAddress: "192.168.1.1")
        let tc = BaseStation(name: "TC", txt: ["waMA": "4C-32-75-C3-95-B6"], ipAddress: "192.168.1.191")
        let model = DashboardModel(settings: AppSettings())
        model.baseStations = [main, tc]
        let phone = LANDevice(ip: "192.168.1.20", mac: "aa:bb:cc:00:00:01", latencyMs: 12)
        let tv = LANDevice(ip: "192.168.1.30", mac: "aa:bb:cc:00:00:02", latencyMs: 3)
        let asleep = LANDevice(ip: "192.168.1.40", mac: "aa:bb:cc:00:00:03")
        let ipad = LANDevice(ip: "192.168.1.50")   // no MAC (iPhone/iPad can't read them)
        XCTAssertNil(model.connection(of: phone))     // nothing read yet
        var mainStatus = AirPortStatus()
        mainStatus.radios = [.init(name: "wlan0", clients: [.init(mac: "aa:bb:cc:00:00:01", rssi: -80, txRateMbps: 72, phyMode: "802.11b/g/n")])]
        mainStatus.leases = [.init(ip: "192.168.1.50", mac: "aa:bb:cc:00:00:04", reserved: false)]
        var tcStatus = AirPortStatus()
        tcStatus.radios = [.init(name: "wlan0", clients: [.init(mac: "aa:bb:cc:00:00:04", rssi: -55, txRateMbps: 866, phyMode: "802.11a/n/ac")])]
        model.airportStatuses = [main.id: mainStatus]
        XCTAssertEqual(model.connection(of: phone), .wifi(station: "Main", band: "2.4 GHz", rssi: -80, rateMbps: 72))
        XCTAssertTrue(model.connection(of: phone)?.isWeak == true)
        XCTAssertNil(model.connection(of: tv))        // the Time Capsule's list isn't read yet
        model.airportStatuses[tc.id] = tcStatus
        XCTAssertEqual(model.connection(of: tv), .wired)
        XCTAssertEqual(model.connection(of: tv)?.label, "Ethernet")
        XCTAssertNil(model.connection(of: asleep))    // didn't answer the scan
        XCTAssertEqual(model.connection(of: ipad)?.label, "Wi-Fi · TC · 5 GHz · -55 dBm · 866 Mbps")   // MAC from the DHCP lease
        XCTAssertNil(model.connection(of: LANDevice(ip: "192.168.1.191", mac: "4c:32:75:c3:95:b6", latencyMs: 2)))
        // A base station's Wi-Fi clients come back as devices: from the scan, from a lease, or just the MAC.
        model.lanDevices = [phone, tv, ipad]
        XCTAssertEqual(model.wifiDevices(of: main).map(\.ip), ["192.168.1.20"])
        XCTAssertEqual(model.wifiDevices(of: tc).map(\.ip), ["192.168.1.50"])
        XCTAssertEqual(model.wifiDevices(of: tc).first?.mac, "aa:bb:cc:00:00:04")
    }
}
