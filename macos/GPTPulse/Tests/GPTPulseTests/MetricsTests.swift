import XCTest
import Foundation
@testable import GPTPulse

final class MetricsTests: XCTestCase {
    private func sample(_ id: Int, seconds: Double = 7.4) -> PulseCall {
        PulseCall(id: id, model: "gpt-6.3-astra", turn: "t", time: Date(timeIntervalSince1970: Double(id)),
                  input: 36_000, cached: 34_200, output: 420, reasoning: 160, seconds: seconds, firstSeconds: 4.95)
    }

    func testStepAverageAndLatencyAreSeparate() throws {
        var c = sample(1)
        c.firstResponseSeconds = 0.95
        c.localStreamTokPerSec = 108.3
        c.localReasoningTokPerSec = 40
        var signal = StepSignal()
        signal.fillMeasurements(c)
        let row = try XCTUnwrap(ReportRow.group([c], mode: 1, signals: [1: signal], rates: [:]).first)
        XCTAssertEqual(try XCTUnwrap(row.totals.speed), 420 / 7.4, accuracy: 1e-8)
        XCTAssertEqual(row.value(4), 0.95)
        XCTAssertEqual(row.value(10), 40)
        XCTAssertEqual(row.value(11), 108.3)
        XCTAssertEqual(row.value(12), 4.95)
        XCTAssertEqual(row.fields.count, ReportRow.headers.count)
    }

    func testTurnWeightsOnlyTimedOutput() throws {
        var b = sample(2, seconds: 2.6)
        b.firstSeconds = 0
        b.output = 180
        var c = sample(3, seconds: 0)
        c.firstSeconds = 0
        let result = Totals([sample(1), b, c])
        XCTAssertEqual(result.timedOutput, 600)
        XCTAssertEqual(result.speed, 60)
        XCTAssertEqual(result.first, 4.95)
        XCTAssertEqual(result.tokens, 109_020)
        XCTAssertEqual(result.hit, 0.95)
        let rows = ReportRow.group([sample(1), b, c], mode: 1, signals: [:], rates: [:])
        XCTAssertEqual(ReportRow.sort(rows, column: 3, descending: true).map(\.id), [2, 1, 3])
        XCTAssertEqual(ReportRow.sort(rows, column: 3, descending: false).map(\.id), [1, 2, 3])
    }

    func testBuiltInRatesEffectiveTierAndCustomOverride() throws {
        var c = sample(1)
        let standard: Double = 0.04488  // (14400 + 13680 + 16800) / 1M
        XCTAssertEqual(try XCTUnwrap(Pricing.cost(c)), standard, accuracy: 1e-9)
        c.serviceTier = "priority"
        XCTAssertEqual(try XCTUnwrap(Pricing.cost(c)), standard * 2, accuracy: 1e-9)
        XCTAssertEqual(try XCTUnwrap(Pricing.cost(c, tier: "default")), standard, accuracy: 1e-9)
        c.input = 272_001
        c.cached = 0
        XCTAssertEqual(try XCTUnwrap(Pricing.cost(c)), 8.754432, accuracy: 1e-9)
        c.model = "gpt-4o"
        XCTAssertEqual(try XCTUnwrap(Pricing.cost(c)), 1.16314425, accuracy: 1e-9)

        // Full YYYY-MM-DD date-suffixed snapshots resolve to their base model pricing plans.
        for (dated, base) in [
            ("gpt-5-2025-08-07", "gpt-5"),
            ("o3-2025-04-16", "o3"),
            ("o4-mini-2025-04-16", "o4-mini"),
            ("o3-mini-2025-01-31", "o3-mini"),
            ("codex-mini-latest-2026-04-01", "codex-mini-latest")
        ] {
            var datedCall = sample(10)
            datedCall.model = dated
            var baseCall = sample(11)
            baseCall.model = base
            let datedCost = try XCTUnwrap(Pricing.cost(datedCall), "Expected non-nil cost for \(dated)")
            let baseCost = try XCTUnwrap(Pricing.cost(baseCall), "Expected non-nil cost for \(base)")
            XCTAssertEqual(datedCost, baseCost, accuracy: 1e-12)
            XCTAssertNotNil(Totals([datedCall]).cost)
        }

        c.model = "unknown"
        XCTAssertNil(Totals([sample(1), c]).cost)
        let custom = ModelRates(input: 1, cached: 0.1, output: 3)
        XCTAssertEqual(try XCTUnwrap(Pricing.cost(c, overrides: [c.model: custom])), 0.273261, accuracy: 1e-9)
    }

    func testSafeExportsAndIndependentEvaluationV2() {
        let headers = ["项目", "数量"]
        let rows = [["=SUM(1,1)", "123"], ["a|b&c", "456"]]
        XCTAssertTrue(ReportExport.csv(headers: headers, rows: rows).contains("'=SUM(1,1)"))
        XCTAssertTrue(ReportExport.markdown(headers: headers, rows: rows).contains("a\\|b"))
        let sheet = ReportExport.worksheet(headers: headers, rows: rows)
        XCTAssertTrue(sheet.contains("<v>123</v>"))
        XCTAssertTrue(sheet.contains("&amp;"))
        XCTAssertFalse(sheet.contains("<f>"))

        let check = CapabilityCheck(seed: 42)
        XCTAssertEqual(check.expected.count, 6)
        XCTAssertEqual(check.expected, CapabilityCheck(seed: 42).expected)
        XCTAssertNil(check.score("000000 1 2 3 4 5 6"))
        XCTAssertNil(check.score(check.code + " 1 2 3 4 5"))
        let fullAnswer = check.code + " " + check.expected.map(String.init).joined(separator: " ")
        XCTAssertEqual(check.score(fullAnswer), 6)
    }
}
