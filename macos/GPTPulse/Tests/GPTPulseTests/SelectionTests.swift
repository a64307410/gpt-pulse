import Foundation
import XCTest
@testable import GPTPulse

final class SelectionTests: XCTestCase {
    private func fixture(_ root: URL, id: String, output: Int, active: Bool) throws {
        let timestamp = ISO8601DateFormatter().string(from: Date())
        func row(_ kind: String, _ payload: [String: Any]) throws -> String {
            let obj: [String: Any] = ["timestamp": timestamp, "type": kind, "payload": payload]
            return String(decoding: try JSONSerialization.data(withJSONObject: obj, options: .sortedKeys), as: UTF8.self) + "\n"
        }
        var data = try row("session_meta", ["id": id, "model_provider": "openai"])
        data += try row("event_msg", ["type": "task_started", "turn_id": "t"])
        data += try row("token_usage_record", ["thread_id": id, "response_id": "r", "turn_id": "t",
                                              "model": "test", "usage": ["input_tokens": 100, "output_tokens": output]])
        if !active { data += try row("event_msg", ["type": "task_completed", "turn_id": "t"]) }
        try Data(data.utf8).write(to: root.appendingPathComponent("rollout-test-\(id).jsonl"))
    }

    @MainActor
    private func waitFor(_ condition: () -> Bool) async throws {
        for _ in 0..<300 {
            if condition() { return }
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTFail("Session selection did not settle")
    }

    @MainActor
    func testWindowSwitchCancelsStaleReadAndClearsPin() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let idle = UUID().uuidString.lowercased(), busy = UUID().uuidString.lowercased()
        try fixture(root, id: idle, output: 40, active: false)
        try fixture(root, id: busy, output: 90, active: true)
        let app = PulseState(reader: PulseLogReader(root: root), diagnostics: PulseDiagnostics(configURL: root.appendingPathComponent("no-config")))
        app.followWindow(key: "one", sessionId: busy)
        app.followWindow(key: "one", sessionId: idle)
        try await waitFor { app.currentSessionId == idle }
        XCTAssertEqual(app.last?.output, 40)
        XCTAssertFalse(app.active)
        XCTAssertEqual(app.running.map(\.id), [busy])

        app.selectSession(busy)
        try await waitFor { app.currentSessionId == busy }
        XCTAssertEqual(app.last?.output, 90)
        XCTAssertTrue(app.active)
        app.followWindow(key: "two", sessionId: nil)
        XCTAssertNil(app.preferredSessionId)
        XCTAssertTrue(app.calls.isEmpty)
        XCTAssertTrue(app.signals.isEmpty)
        try await waitFor { app.error != nil }
        XCTAssertNil(app.currentSessionId)
        app.followWindow(key: "two", sessionId: idle)
        try await waitFor { app.currentSessionId == idle }
        XCTAssertEqual(app.last?.output, 40)
    }
}
