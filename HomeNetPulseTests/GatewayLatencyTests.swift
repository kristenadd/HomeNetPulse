import XCTest
@testable import HomeNetPulse

final class GatewayLatencyTests: XCTestCase {
    private let restart = Date(timeIntervalSince1970: 1_800_000_000)

    /// A sample every minute from `from` to `to` hours after `restart`, adding `extra(hours)` ms.
    private func samples(from: Double, to: Double, restart: Date? = nil, extra: (Double) -> Double?) -> [LatencySample] {
        let r = restart ?? self.restart
        return stride(from: from * 60, to: to * 60, by: 1).map { minute -> LatencySample in
            let date = r.addingTimeInterval(minute * 60)
            let e = extra(minute / 60)
            return LatencySample(date: date, gatewayMs: e.map { 4 + $0 }, airportMs: 4, uptime: minute * 60, firmware: "6.40.4")
        }
    }

    func testExtraAndSpike() {
        let s = LatencySample(date: restart, gatewayMs: 5.2, airportMs: 4.0, uptime: 60)
        XCTAssertEqual(s.extraMs!, 1.2, accuracy: 0.001)
        XCTAssertFalse(s.isSpike)
        XCTAssertEqual(LatencySample(date: restart, gatewayMs: 3, airportMs: 4).extraMs, 0)
        XCTAssertTrue(LatencySample(date: restart, gatewayMs: nil, airportMs: 4).isSpike)
        XCTAssertTrue(LatencySample(date: restart, gatewayMs: 250, airportMs: 4).isSpike)
        // This device offline (no AirPort reply either): not the gateway's fault.
        XCTAssertFalse(LatencySample(date: restart, gatewayMs: nil, airportMs: nil).isSpike)
    }

    func testBuildingUpAfterRestart() {
        // 0.3 ms after the restart, rising to about 2.3 ms after 40 hours.
        let all = samples(from: 0, to: 40) { 0.3 + $0 * 0.05 }
        let t = LatencyTrend(samples: all, now: all.last!.date)
        XCTAssertEqual(t.lastRestart, restart)
        XCTAssertEqual(t.baselineMs!, 0.35, accuracy: 0.05)
        XCTAssertEqual(t.recentMs!, 2.27, accuracy: 0.05)
        XCTAssertTrue(t.buildingUp)
        XCTAssertEqual(t.spikes24h, 0)
        XCTAssertEqual(t.summary, "Gateway adds 2.3 ms (0.3 ms after its last restart)")
    }

    func testSteadyAndSpikes() {
        var all = samples(from: 0, to: 10) { _ in 0.5 }
        all[300].gatewayMs = nil
        all[400].gatewayMs = 900
        let t = LatencyTrend(samples: all, now: all.last!.date)
        XCTAssertFalse(t.buildingUp)
        XCTAssertEqual(t.spikes24h, 2)
    }

    func testRestartsAreGrouped() {
        let second = restart.addingTimeInterval(30 * 3600)
        var all = samples(from: 0, to: 30) { _ in 0.5 }
        // Implied restart times jitter by a second or so between samples.
        all[10].uptime! += 1.4
        all += samples(from: 0, to: 3, restart: second) { _ in 0.4 }
        let t = LatencyTrend(samples: all, now: all.last!.date)
        XCTAssertEqual(t.restarts, [restart, second])
        XCTAssertEqual(t.lastRestart, second)
        XCTAssertEqual(t.baselineMs!, 0.4, accuracy: 0.001)
    }

    func testChartBuckets() {
        var all = samples(from: 0, to: 1) { _ in 1 }
        all[5].gatewayMs = nil
        let points = GatewayLatencyCard.points(all, bucket: 900)
        XCTAssertEqual(points.count, 4)
        XCTAssertEqual(points.map(\.spikes).reduce(0, +), 1)
        XCTAssertEqual(points[0].ms, 1)
    }

    @MainActor
    func testLogKeepsTwoWeeks() {
        let log = GatewayLatencyLog(fileURL: nil)
        log.record(LatencySample(date: restart, gatewayMs: 1, airportMs: 1))
        log.record(LatencySample(date: restart.addingTimeInterval(GatewayLatencyLog.maxAge + 60), gatewayMs: 1, airportMs: 1))
        XCTAssertEqual(log.samples.count, 1)
    }

    func testNightlyRestartDue() {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(identifier: "America/Chicago")!
        let day = cal.date(from: DateComponents(year: 2026, month: 12, day: 10))!
        let at = { (h: Int, m: Int) in cal.date(byAdding: .minute, value: h * 60 + m, to: day)! }
        let four = 4 * 60
        let long: TimeInterval = 30 * 3600

        XCTAssertNil(NightlyRestart.due(now: at(3, 59), minutesAfterMidnight: four, lastRun: nil, gatewayUptime: long, calendar: cal))
        XCTAssertEqual(NightlyRestart.due(now: at(4, 0), minutesAfterMidnight: four, lastRun: nil, gatewayUptime: long, calendar: cal), at(4, 0))
        // Mac woke at 4:40: still inside the hour.
        XCTAssertEqual(NightlyRestart.due(now: at(4, 40), minutesAfterMidnight: four, lastRun: nil, gatewayUptime: long, calendar: cal), at(4, 0))
        // Too late: skip tonight rather than restart mid-morning.
        XCTAssertNil(NightlyRestart.due(now: at(5, 1), minutesAfterMidnight: four, lastRun: nil, gatewayUptime: long, calendar: cal))
        // Already ran tonight.
        XCTAssertNil(NightlyRestart.due(now: at(4, 10), minutesAfterMidnight: four, lastRun: at(4, 0), gatewayUptime: long, calendar: cal))
        // Ran last night: due again tonight.
        XCTAssertNotNil(NightlyRestart.due(now: at(4, 10), minutesAfterMidnight: four, lastRun: at(4, 0).addingTimeInterval(-86400), gatewayUptime: long, calendar: cal))
        // The gateway restarted recently (by hand, or another Mac already did it).
        XCTAssertNil(NightlyRestart.due(now: at(4, 10), minutesAfterMidnight: four, lastRun: nil, gatewayUptime: 600, calendar: cal))
    }
}
