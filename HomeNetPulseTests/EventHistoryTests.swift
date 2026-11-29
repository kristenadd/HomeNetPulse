import XCTest
@testable import HomeNetPulse

@MainActor
final class EventHistoryTests: XCTestCase {
    func testRecordsChangesNotBaselineOrUnknown() throws {
        let url = FileManager.default.temporaryDirectory.appending(path: "history-\(UUID().uuidString).json")
        defer { try? FileManager.default.removeItem(at: url) }
        let h = EventHistory(fileURL: url)
        let report: ([HealthChange]) -> String = { "report: " + $0.map(\.title).joined(separator: ", ") }

        // First refresh is the baseline.
        XCTAssertNil(h.observe([("gw", "Fiber Gateway", .good), ("net", "Internet", .good)], report: report))
        // Unknown neither starts nor ends a state.
        XCTAssertNil(h.observe([("gw", "Fiber Gateway", .unknown), ("net", "Internet", .good)], report: report))
        let down = try XCTUnwrap(h.observe([("gw", "Fiber Gateway", .down), ("net", "Internet", .down)], report: report))
        XCTAssertEqual(down.title, "Fiber Gateway Down, Internet Down")
        XCTAssertEqual(down.health, .down)
        XCTAssertEqual(down.report, "report: Fiber Gateway Down, Internet Down")
        XCTAssertNil(h.observe([("gw", "Fiber Gateway", .down), ("net", "Internet", .down)], report: report))
        let up = try XCTUnwrap(h.observe([("gw", "Fiber Gateway", .good), ("net", "Internet", .down)], report: report))
        XCTAssertEqual(up.title, "Fiber Gateway Healthy")
        XCTAssertEqual(up.health, .good)
        XCTAssertEqual(h.events.map(\.title), ["Fiber Gateway Healthy", "Fiber Gateway Down, Internet Down"])

        // Saved to disk and read back.
        let reloaded = EventHistory(fileURL: url)
        XCTAssertEqual(reloaded.events.map(\.title), h.events.map(\.title))
        XCTAssertEqual(reloaded.events.first?.changes, up.changes)

        h.resetBaseline()
        XCTAssertNil(h.observe([("gw", "Fiber Gateway", .degraded)], report: report))
    }
}
