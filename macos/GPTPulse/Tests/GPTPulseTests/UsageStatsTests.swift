import Foundation
import XCTest
@testable import GPTPulse

final class UsageStatsTests: XCTestCase {
    private func fixture(_ day: Date) -> PulseSnapshot {
        var result = PulseSnapshot()
        for (n, name) in ["a", "b"].enumerated() {
            var session = PulseSession(id: name, label: name, path: URL(fileURLWithPath: "/tmp/example"), lastUpdated: day)
            session.project = "widgets"
            session.projectKey = "/\(name)/widgets"
            result.sessions.append(session)
            var call = PulseCall(id: 1, model: "model-\(name)", turn: "t", time: day.addingTimeInterval(Double(n * 600)),
                                 input: 1500, cached: 1200, output: n == 0 ? 40 : 90, reasoning: 5,
                                 seconds: n == 0 ? 2 : 3, firstSeconds: 1)
            call.threadId = name
            result.calls.append(call)
        }
        return result
    }

    func testHistoryDoesNotReuseLiveMeasurementsAndProjectNamesDoNotMerge() {
        let snapshot = fixture(Date())
        var signal = StepSignal()
        signal.text = 8
        let stats = UsageStats(snapshot: snapshot, history: true, filter: UsageFilter(), scope: "项目排行",
                               sort: "均速", signals: [1: signal], rates: [:])
        XCTAssertEqual(stats.ranking.map(\.id), ["/b/widgets", "/a/widgets"])
        XCTAssertEqual(Set(stats.ranking.map(\.title)).count, 2)
        XCTAssertEqual(stats.totals.first, 1)
        XCTAssertEqual(stats.totals.speed, 26)
        XCTAssertEqual(stats.totals.tokens, 3130)
        XCTAssertEqual(stats.totals.cached, 2400)
        XCTAssertEqual(stats.ranking[0].cells.count, 11)
        var filter = UsageFilter()
        filter.project = "/a/widgets"
        let filtered = UsageStats(snapshot: snapshot, history: true, filter: filter, scope: "会话排行",
                                  sort: "Token", signals: [:], rates: [:])
        XCTAssertEqual(filtered.calls.map(\.threadId), ["a"])
        XCTAssertEqual(filtered.totals.tokens, 1540)
    }

    func testCustomDateAndFiveMinuteGap() {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = TimeZone(secondsFromGMT: 0)!
        let day = Date(timeIntervalSince1970: 86_400)
        let sample = fixture(day.addingTimeInterval(-300))
        var filter = UsageFilter()
        filter.period = "自定义"
        filter.begin = day
        filter.end = day
        let today = UsageStats(snapshot: sample, history: true, filter: filter, scope: "模型排行",
                               sort: "Token", signals: [:], rates: [:], now: day, calendar: cal)
        XCTAssertEqual(today.calls.map(\.threadId), ["b"])
        let all = UsageStats(snapshot: sample, history: true, filter: UsageFilter(), scope: "会话排行",
                             sort: "Token", signals: [:], rates: [:], now: day, calendar: cal)
        XCTAssertEqual(all.trend().1.map(\.tokens), [1540, 0, 1590])
    }

    func testCalendarHeatmapAcrossDaylightSaving() throws {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = try XCTUnwrap(TimeZone(identifier: "America/Los_Angeles"))
        let start = try XCTUnwrap(cal.date(from: DateComponents(year: 2025, month: 3, day: 8)))
        let end = try XCTUnwrap(cal.date(byAdding: .day, value: 90, to: start))
        var sample = fixture(start)
        sample.calls[1].time = end
        let stats = UsageStats(snapshot: sample, history: true, filter: UsageFilter(), scope: "模型排行",
                               sort: "Token", signals: [:], rates: [:], calendar: cal)
        XCTAssertTrue(stats.longRange)
        let days = stats.buckets(from: start, through: end, unit: .day)
        XCTAssertEqual(days.count, 91)
        XCTAssertEqual(days.last?.tokens, 1590)
        XCTAssertEqual(days.map(\.tokens).reduce(0, +), stats.totals.tokens)
    }
}
