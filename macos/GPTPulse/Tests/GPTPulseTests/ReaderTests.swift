import Foundation
import XCTest
@testable import GPTPulse

final class ReaderTests: XCTestCase {
    private let base = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    private var root: URL { base.appendingPathComponent("sessions") }
    private var archive: URL { base.appendingPathComponent("archived_sessions") }
    private let a = UUID().uuidString.lowercased()
    private let b = UUID().uuidString.lowercased()
    private let epoch = Int(Date().timeIntervalSince1970) - 120
    private let iso = ISO8601DateFormatter()
    private var reader: PulseLogReader!

    override func setUpWithError() throws {
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: archive, withIntermediateDirectories: true)
        reader = PulseLogReader(root: root)
    }

    override func tearDownWithError() throws {
        try FileManager.default.removeItem(at: base)
    }

    private func log(_ id: String, archived: Bool = false) -> URL {
        (archived ? archive : root).appendingPathComponent("rollout-fixture-\(id).jsonl")
    }

    private func write(_ text: String, to id: String, archived: Bool = false) throws {
        try Data(text.utf8).write(to: log(id, archived: archived), options: .atomic)
    }

    private func append(_ text: String, to id: String) throws {
        let f = try FileHandle(forWritingTo: log(id))
        defer { try? f.close() }
        try f.seekToEnd()
        try f.write(contentsOf: Data(text.utf8))
    }

    private func row(_ seconds: Int, _ type: String, _ payload: [String: Any]) -> String {
        let stamp = iso.string(from: Date(timeIntervalSince1970: Double(epoch + seconds)))
        let json = try! JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys])
        return "{\"timestamp\":\"\(stamp)\",\"type\":\"\(type)\",\"payload\":" + String(decoding: json, as: UTF8.self) + "}\n"
    }

    private func meta(_ id: String, _ extra: [String: Any] = [:]) -> String {
        let defaults: [String: Any] = ["id": id, "model_provider": "openai"]
        return row(0, "session_meta", defaults.merging(extra) { _, new in new })
    }

    private func start(_ sec: Int = 1, turn: String = "t") -> String {
        row(sec, "event_msg", ["type": "task_started", "turn_id": turn, "model_context_window": 200000])
    }

    private func usage(_ sec: Int, _ thread: String, _ response: String, turn: String = "t",
                       provider: String = "", model: String = "test", output: Int = 40, reasoning: Int = 5,
                       turnReasoning: Int? = nil) -> String {
        var payload: [String: Any] = [
            "thread_id": thread, "turn_id": turn, "response_id": response, "model_provider": provider,
            "model": model, "thread_token_usage": ["total_tokens": sec * 1540],
            "usage": ["input_tokens": 1500, "cached_input_tokens": 1000, "output_tokens": output,
                      "reasoning_output_tokens": reasoning, "cache_write_input_tokens": 100]
        ]
        if let turnReasoning {
            payload["turn_token_usage"] = ["reasoning_output_tokens": turnReasoning]
        }
        return row(sec, "token_usage_record", payload)
    }

    private func checkpoint(_ sec: Int, used: Double = 0, total: Int? = nil, turn: String = "t") -> String {
        row(sec, "event_msg", ["type": "token_count", "turn_id": turn,
            "rate_limits": ["plan_type": "pro", "primary": ["used_percent": used]],
            "info": ["total_token_usage": ["total_tokens": total ?? sec * 1540],
                     "last_token_usage": ["input_tokens": 1500, "output_tokens": 40]]])
    }

    private func item(_ kind: String, _ from: Int, _ to: Int, tokens: Int = 0, turn: String = "t") -> String {
        row(to, "event_msg", ["type": "item_completed", "thread_id": a, "turn_id": turn,
            "item": ["type": kind], "content_token_count": tokens,
            "started_at_ms": (epoch + from) * 1000, "completed_at_ms": (epoch + to) * 1000])
    }

    func testIsolationAndBidirectionalDeduplication() throws {
        let first = meta(a) + start() + item("AgentMessage", 2, 3, tokens: 12)
        try write(first + checkpoint(3) + usage(3, a, "r") + usage(3, a, "r") + checkpoint(3), to: a)
        let snap = reader.read(preferredId: a)
        XCTAssertEqual(snap.calls.count, 1)
        let call = try XCTUnwrap(snap.calls.first)
        XCTAssertEqual(call.input + call.output, 1540)
        XCTAssertEqual(call.responseId, "r")
        XCTAssertEqual(call.primaryUsedPct, 0)
        XCTAssertEqual(call.cacheWrite, 100)
        XCTAssertEqual(call.firstSeconds, 1, accuracy: 0.001)
        XCTAssertEqual(call.seconds, 2, accuracy: 0.001)
        XCTAssertEqual(snap.contextLimit, 200000)
        try append(usage(4, b, "foreign", provider: "custom_proxy") + checkpoint(4), to: a)
        XCTAssertEqual(reader.read(preferredId: a).calls, snap.calls)
        try append(start(5, turn: "next") + checkpoint(6, turn: "next") + checkpoint(6, turn: "next"), to: a)
        let next = reader.read(preferredId: a)
        XCTAssertEqual(next.calls.count, 2)
        XCTAssertEqual(next.calls.last?.turn, "next")
        XCTAssertFalse(next.customProvider)
    }

    func testSubscriptionStreamingToolDispatchAndQuota() throws {
        let settings = row(1, "turn_context", ["turn_id": "t", "model": "test", "effort": "ultra"])
            + row(1, "event_msg", ["type": "thread_settings_applied", "thread_settings": ["service_tier": "priority"]])
        let first = item("UserMessage", 1, 1) + item("Reasoning", 2, 6)
            + row(6, "response_item", ["type": "reasoning", "encrypted_content": String(repeating: "E", count: 2048)])
            + item("AgentMessage", 6, 8, tokens: 200) + usage(8, a, "r1", output: 360, reasoning: 160)
        let second = row(14, "compacted", [:]) + row(15, "response_item", ["type": "custom_tool_call_output"])
            + item("Reasoning", 16, 20) + row(21, "response_item", ["type": "custom_tool_call"])
            + usage(21, a, "r2", output: 190, reasoning: 120)
        try write(meta(a) + start() + settings + first + checkpoint(8, used: 14.5) + second, to: a)
        let snap = reader.read(preferredId: a)
        XCTAssertEqual(snap.calls.count, 2)
        let one = try XCTUnwrap(snap.calls.first)
        XCTAssertEqual(one.firstResponseSeconds, 1)
        XCTAssertEqual(one.firstSeconds, 5)
        XCTAssertEqual(one.localThinkingMs, 4000)
        XCTAssertEqual(one.localReasoningTokPerSec, 40)
        XCTAssertEqual(one.localStreamSpanMs, 2000)
        XCTAssertEqual(one.localStreamTokPerSec, 100)
        XCTAssertEqual(one.encryptedReasoningBytes, 2048)
        XCTAssertTrue(one.sawResponseItems)
        XCTAssertEqual(one.reasoningItemCount, 1)
        XCTAssertEqual(one.serviceTier, "priority")
        XCTAssertEqual(one.effort, "ultra")
        XCTAssertEqual(one.planType, "pro")
        XCTAssertEqual(one.primaryUsedPct, 14.5)
        let two = try XCTUnwrap(snap.calls.last)
        XCTAssertTrue(two.contextCompacted)
        XCTAssertEqual(two.firstResponseSeconds, 1)
        XCTAssertFalse(two.firstResponseFromTool)
        XCTAssertEqual(two.firstSeconds, 0)
        XCTAssertEqual(two.firstLabel, "工具")
        XCTAssertEqual(two.seconds, 13)
        XCTAssertEqual(two.turnReasoningTokens, 280)
        XCTAssertNil(two.primaryUsedPct)
        let total = 21 * 1540
        try append(checkpoint(22, used: 18.2, total: total) + checkpoint(22, used: 27, total: total, turn: "other")
                   + checkpoint(22, used: 33, total: 8 * 1540) + checkpoint(27, used: 88, total: total), to: a)
        XCTAssertEqual(reader.read(preferredId: a).calls.last?.primaryUsedPct, 18.2)
        XCTAssertNil(snap.calls.last?.primaryUsedPct)
        let cleared = row(28, "event_msg", ["type": "thread_settings_applied", "thread_settings": ["service_tier": NSNull()]])
        try append(cleared + usage(29, a, "r3"), to: a)
        XCTAssertEqual(reader.read(preferredId: a).calls.last?.serviceTier, "")
        try append(usage(30, a, "r4", provider: "custom_proxy") + usage(31, a, "r1", turn: "old", provider: "openai"), to: a)
        let switched = reader.read(preferredId: a)
        XCTAssertTrue(switched.customProvider)
        XCTAssertEqual(switched.activeTurn, "t")
        XCTAssertEqual(switched.calls.last?.planType, "")
        XCTAssertEqual(switched.calls.last?.effort, "")
        XCTAssertEqual(switched.calls.last?.provider, "custom_proxy")
        XCTAssertEqual(switched.calls.last?.customProvider, true)
        XCTAssertNil(switched.calls.last?.primaryUsedPct)
        XCTAssertEqual(switched.activeStartMs, Int64(epoch + 30) * 1000)
    }

    func testMidSessionThreadSettingsProviderSwitchAndLocalAuthConfig() throws {
        let cfg = """
        [model_providers.oauth_mirror]
        base_url = "https://api.openai.com/v1"
        requires_openai_auth = true

        [model_providers."quoted-oauth"]
        base_url = 'https://api.openai.com/v1'
        requires_openai_auth = true

        [model_providers.third_party]
        base_url = "https://proxy.example.org/v1"
        env_key = "PROXY_KEY"
        """
        try cfg.write(to: base.appendingPathComponent("config.toml"), atomically: true, encoding: .utf8)
        XCTAssertFalse(PulseLogReader.isCustomProvider("", config: cfg))
        XCTAssertFalse(PulseLogReader.isCustomProvider("openai", config: cfg))
        XCTAssertFalse(PulseLogReader.isCustomProvider("unknown", config: cfg))
        XCTAssertFalse(PulseLogReader.isCustomProvider("UNKNOWN", config: cfg))
        XCTAssertFalse(PulseLogReader.isCustomProvider("oauth_mirror", config: cfg))
        XCTAssertFalse(PulseLogReader.isCustomProvider("quoted-oauth", config: cfg))
        XCTAssertTrue(PulseLogReader.isCustomProvider("third_party", config: cfg))

        let switchToOAuth = row(2, "event_msg", [
            "type": "thread_settings_applied",
            "thread_settings": ["model_provider_id": "oauth_mirror", "model": "gpt-6.3-astra", "reasoning_effort": "high"]
        ])
        let switchToProxy = row(5, "event_msg", [
            "type": "thread_settings_applied",
            "thread_settings": ["model_provider_id": "third_party", "model": "gpt-6.3-astra", "reasoning_effort": "high"]
        ])
        try write(meta(a) + start() + switchToOAuth + usage(3, a, "resp_1", model: "gpt-6.3-astra")
                  + switchToProxy + usage(6, a, "resp_2", model: "gpt-5.4-mini"), to: a)

        let snap = reader.read(preferredId: a)
        XCTAssertEqual(snap.provider, "third_party")
        XCTAssertTrue(snap.customProvider)
        XCTAssertEqual(snap.calls.count, 2)
        XCTAssertEqual(snap.calls[0].provider, "oauth_mirror")
        XCTAssertFalse(snap.calls[0].customProvider)
        XCTAssertEqual(snap.calls[1].provider, "third_party")
        XCTAssertTrue(snap.calls[1].customProvider)
        // Verify RequestedModel vs ResponseModel separation (no overwrite!)
        XCTAssertEqual(snap.calls[1].requestedModel, "gpt-6.3-astra")
        XCTAssertEqual(snap.calls[1].responseModel, "gpt-5.4-mini")
        XCTAssertTrue(snap.calls[1].hasModelMismatch)
        XCTAssertEqual(snap.calls[1].displayModel, "gpt-6.3-astra → gpt-5.4-mini")
    }

    func testCommentaryStreamRateOnToolStepSubAgentDispatchAndSanitizedProbeReply() throws {
        // 1. Subagent inbound agent_message advances dispatch when idle, sets sawSubAgentActivity,
        //    and MUST NEVER be treated as assistant output or scanned for probe replies!
        // 2. Commentary AgentMessage on a tool step (sawTool == true) still computes localStreamTokPerSec.
        let step1 = row(1, "turn_context", ["turn_id": "t1", "model": "gpt-6.3-astra", "effort": "high"])
            + row(4, "response_item", [
                "type": "agent_message",
                "content": [["type": "input_text", "text": "999999 1 2 3 4 5 6"]]
            ])
            + item("AgentMessage", 5, 7, tokens: 120, turn: "t1")
            + row(7, "response_item", ["type": "custom_tool_call"])
            + usage(8, a, "resp_tool", turn: "t1", model: "gpt-6.3-astra", output: 260, reasoning: 80, turnReasoning: 80)

        // Step 2: Assistant probe reply with surrounding prose that MUST be stripped to pure digits.
        let step2 = start(10, turn: "t2")
            + row(10, "turn_context", ["turn_id": "t2", "model": "gpt-6.3-astra", "effort": "high"])
            + row(12, "response_item", ["type": "reasoning", "encrypted_content": String(repeating: "X", count: 1024)])
            + row(13, "response_item", [
                "type": "message",
                "role": "assistant",
                "content": [["type": "output_text", "text": "Private user context never retained\n654321 10 -20 304 55 66 77\nTrailing secret note"]]
            ])
            + usage(14, a, "resp_ans", turn: "t2", model: "gpt-6.3-astra", output: 240, reasoning: 210)
            + row(14, "event_msg", ["type": "task_complete", "turn_id": "t2", "last_agent_message": "654321 10 -20 304 55 66 77"])

        // Step 3: Probe reply present ONLY in event_msg:task_complete.last_agent_message.
        let step3 = start(16, turn: "t3")
            + usage(18, a, "resp_tc", turn: "t3", model: "gpt-6.3-astra", output: 200, reasoning: 180)
            + row(18, "event_msg", ["type": "task_complete", "turn_id": "t3", "last_agent_message": "`112233 1 2 3 4 5 6`"])

        try write(meta(a) + start(1, turn: "t1") + step1 + step2 + step3, to: a)
        let snap = reader.read(preferredId: a)
        XCTAssertEqual(snap.calls.count, 3)

        let c1 = snap.calls[0]
        XCTAssertTrue(c1.sawSubAgentActivity)
        XCTAssertTrue(c1.sawToolCall)
        XCTAssertEqual(c1.firstLabel, "") // Commentary had firstSeconds > 0, so sawToolCall preserves tool identity!
        XCTAssertEqual(c1.detectedProbeReply, "") // Inbound agent_message ignored for probe!
        XCTAssertEqual(c1.firstResponseSeconds, 1, accuracy: 0.001) // 5s - 4s subagent dispatch!
        XCTAssertEqual(c1.localStreamSpanMs, 2000)
        XCTAssertEqual(c1.localStreamTokens, 120)
        XCTAssertEqual(c1.localStreamTokPerSec, 60.0)

        let c2 = snap.calls[1]
        XCTAssertEqual(c2.detectedProbeReply, "654321 10 -20 304 55 66 77")
        XCTAssertFalse(c2.detectedProbeReply.contains("Private"))

        let c3 = snap.calls[2]
        XCTAssertEqual(c3.detectedProbeReply, "112233 1 2 3 4 5 6")
    }

    func testForeignAndUnmeasurableTimings() throws {
        let events = item("AgentMessage", 2, 3, tokens: 10, turn: "another") + usage(4, a, "r1")
            + row(5, "response_item", ["type": "function_call"]) + usage(6, a, "r2")
            + usage(7, a, "r3", output: 9, reasoning: 9)
        try write(meta(a) + start() + events + item("AgentMessage", 5, 8, tokens: 10) + usage(9, a, "r4"), to: a)
        let calls = reader.read(preferredId: a).calls
        XCTAssertEqual(calls.map(\.firstLabel), ["—", "工具", "思考", "缺计时"])
        XCTAssertTrue(calls.allSatisfy { $0.firstSeconds == 0 })
        XCTAssertEqual(calls.first(where: { $0.responseId == "r2" })?.firstResponseFromTool, true)
        try append(item("AgentMessage", 10, 11, tokens: 25) + usage(12, a, "r5", turn: "next"), to: a)
        XCTAssertEqual(reader.read(preferredId: a).calls.last?.firstSeconds, 0)
    }

    func testMatchingLifecycleAndIncrementalReads() throws {
        try write(meta(a) + start() + usage(4, a, "r1"), to: a)
        let large = row(5, "response_item", ["type": "function_call_output", "output": String(repeating: "测试", count: 42000)])
        try write(meta(b, ["model_provider": "custom_proxy"]) + start() + large, to: b)
        let first = reader.read(preferredId: a)
        XCTAssertEqual(first.sessionId, a)
        XCTAssertEqual(first.sessions.first(where: { $0.id == b })?.active, true)
        XCTAssertFalse(first.customProvider)
        try append(String(usage(6, a, "r2").dropLast()), to: a)
        XCTAssertEqual(reader.read(preferredId: a).calls.count, 1)
        let other = reader.read(preferredId: b)
        XCTAssertTrue(other.customProvider)
        XCTAssertTrue(other.calls.isEmpty)
        XCTAssertEqual(other.activeModel, "")
        try append("\n" + row(7, "event_msg", ["type": "turn_cancelled", "turn_id": "t"]), to: a)
        let read = reader.read(preferredId: a)
        XCTAssertEqual(read.calls.map(\.responseId), ["r1", "r2"])
        XCTAssertFalse(read.active)
        try write(meta(a) + start() + checkpoint(3), to: a)
        XCTAssertEqual(reader.read(preferredId: a).calls.map(\.responseId), [""])
        try FileManager.default.removeItem(at: log(a))
        let missing = reader.read(preferredId: a)
        XCTAssertNil(missing.sessionId)
        XCTAssertTrue(missing.calls.isEmpty)
        XCTAssertFalse(missing.customProvider)
        XCTAssertNotNil(missing.error)
    }

    func testFullIndexTitlesAndExclusions() throws {
        try write(meta(a) + start(), to: a)
        try write(meta(b) + start(turn: "external-import-turn-sync"), to: b)
        for marker: [String: Any] in [["thread_source": "guardian_review"], ["source": ["subagent": "task"]],
                                     ["agent_nickname": "child"], ["originator": "external-agent-import"]] {
            let id = UUID().uuidString.lowercased()
            try write(meta(id, marker), to: id)
        }
        for _ in 0..<130 {
            let id = UUID().uuidString.lowercased()
            try write(meta(id), to: id)
        }
        let titles = base.appendingPathComponent("session_index.jsonl")
        try Data("{\"id\":\"\(a)\",\"thread_name\":\"我的  项目\"}\n".utf8).write(to: titles)
        let sessions = reader.sessionList()
        XCTAssertEqual(sessions.count, 131)
        XCTAssertEqual(sessions.first(where: { $0.id == a })?.title, "我的 项目")
        XCTAssertNil(reader.read(preferredId: b).sessionId)
        try Data("{\"id\":\"\(a)\",\"thread_name\":\"已重命名的会话\"}\n".utf8).write(to: titles)
        XCTAssertEqual(reader.sessionList().first(where: { $0.id == a })?.title, "已重命名的会话")
    }

    func testArchiveAndForkPrefixesUseIndependentCursors() throws {
        let third = UUID().uuidString.lowercased()
        try write(meta(a, ["cwd": "/a/project", "model_provider": "custom_proxy"]) + start() + usage(4, a, "first"), to: a)
        let fork = meta(b, ["cwd": "/b/project", "forked_from_id": a, "parent_thread_id": a]) + start()
            + usage(4, a, "first") + checkpoint(4) + usage(4, b, "first") + usage(8, b, "fork")
        try write(fork, to: b)
        try write(meta(third) + start() + usage(6, third, "archived"), to: third, archived: true)
        let live = reader.read(preferredId: a)
        XCTAssertTrue(live.customProvider)
        let history = reader.readAllHistory()
        XCTAssertNil(history.error)
        XCTAssertEqual(history.calls.map(\.responseId), ["first", "archived", "fork"])
        XCTAssertEqual(Set(history.calls.map(\.turn)).count, 3)
        XCTAssertTrue(history.calls.allSatisfy { !$0.customProvider && $0.turn.hasPrefix($0.threadId + "/") })
        XCTAssertEqual(Set(history.sessions.filter { $0.project == "project" }.map(\.projectKey)).count, 2)
        XCTAssertEqual(history.sessions.first(where: { $0.archived })?.active, false)
        XCTAssertEqual(reader.read(preferredId: a).calls, live.calls)
        try append("{\"type\":\"token_usage_record\",\"payload\":", to: b)
        let partial = reader.readAllHistory()
        XCTAssertNotNil(partial.error)
        XCTAssertEqual(partial.calls.count, 3)
    }

    func testSyntheticTurnAndDamagedRecordsDoNotEnableLiveObservation() throws {
        let synthetic = row(1, "event_msg", ["type": "task_started"]) + row(2, "turn_context", ["model": "m", "turn_id": "t"])
        try write(meta(a) + synthetic, to: a)
        XCTAssertEqual(reader.read(preferredId: a).activeStartMs, 0)
        try append(start(3) + row(4, "turn_context", ["model": "m", "turn_id": "t"]), to: a)
        XCTAssertEqual(reader.read(preferredId: a).activeModel, "m")
        try append("{\"type\":\"token_usage_record\",\"payload\":\n", to: a)
        let damaged = reader.read(preferredId: a)
        XCTAssertNotNil(damaged.error)
        XCTAssertEqual(damaged.activeStartMs, 0)
        XCTAssertTrue(damaged.calls.isEmpty)
    }

    func testTokenOverflowClampSpacedEncryptedJSONAndLineageScopedForkHistory() throws {
        // 1. Extreme > 1,000,000,000 per-step tokens are rejected without overflow, while spaced JSON encrypted_content parses cleanly.
        let stamp1 = iso.string(from: Date(timeIntervalSince1970: Double(epoch + 2)))
        let spacedReasoning = "{\"timestamp\":\"\(stamp1)\",\"type\":\"response_item\",\"payload\":{ \"type\" : \"reasoning\" , \"encrypted_content\" : \"\(String(repeating: "Q", count: 512))\" }}\n"
        let hugeOverflow = "{\"timestamp\":\"\(stamp1)\",\"type\":\"token_usage_record\",\"payload\":{\"thread_id\":\"\(a)\",\"turn_id\":\"t\",\"response_id\":\"r_huge\",\"model\":\"gpt-5.4\",\"usage\":{\"input_tokens\":5000000000,\"output_tokens\":200}}}\n"
        try write(meta(a) + start(1, turn: "t") + hugeOverflow + spacedReasoning + usage(3, a, "r_ok", turn: "t"), to: a)

        let snap = reader.read(preferredId: a)
        XCTAssertEqual(snap.calls.count, 1)
        XCTAssertEqual(snap.calls.first?.responseId, "r_ok")
        XCTAssertEqual(snap.calls.first?.encryptedReasoningBytes, 512)
        XCTAssertNotNil(snap.error)
        XCTAssertEqual(Totals(snap.calls).tokens, 1540)

        // 2. Lineage-scoped legacy turn deduplication in readAllHistory():
        //    Unrelated session X having turn "shared_turn" MUST NOT drop post-fork legacy call in fork B!
        let unrelated = UUID().uuidString.lowercased()
        let parentId = UUID().uuidString.lowercased()
        let fork1Id = UUID().uuidString.lowercased()
        let fork2Id = UUID().uuidString.lowercased()

        try FileManager.default.removeItem(at: log(a))
        try write(
            row(1, "session_meta", ["id": unrelated, "model_provider": "openai"]) +
            start(2, turn: "shared_turn") +
            checkpoint(3, turn: "shared_turn"),
            to: unrelated
        )
        try write(
            row(4, "session_meta", ["id": parentId, "model_provider": "openai"]) +
            start(5, turn: "ancestor_turn") +
            checkpoint(6, turn: "ancestor_turn"),
            to: parentId
        )
        try write(
            row(10, "session_meta", ["id": fork1Id, "model_provider": "openai", "forked_from_id": parentId, "parent_thread_id": parentId]) +
            // Inherited pre-fork turn (must be deduplicated):
            checkpoint(11, total: 6 * 1540, turn: "ancestor_turn") +
            // Post-fork legacy checkpoint whose turn_id collides with unrelated session (must be KEPT!):
            start(12, turn: "shared_turn") +
            checkpoint(13, total: 13 * 1540, turn: "shared_turn"),
            to: fork1Id
        )
        try write(
            row(20, "session_meta", ["id": fork2Id, "model_provider": "openai", "forked_from_id": fork1Id, "parent_thread_id": fork1Id]) +
            // 2nd-generation inherited turns from both parent and grandparent (must be deduplicated):
            checkpoint(21, total: 6 * 1540, turn: "ancestor_turn") +
            checkpoint(22, total: 13 * 1540, turn: "shared_turn") +
            // Genuine 2nd-generation post-fork turn (must be KEPT!):
            start(23, turn: "fork2_turn") +
            checkpoint(24, total: 24 * 1540, turn: "fork2_turn"),
            to: fork2Id
        )

        let history = reader.readAllHistory()
        let turns = Set(history.calls.map(\.turn))
        XCTAssertTrue(turns.contains("\(unrelated)/shared_turn"))
        XCTAssertTrue(turns.contains("\(parentId)/ancestor_turn"))
        XCTAssertTrue(turns.contains("\(fork1Id)/shared_turn"))
        XCTAssertFalse(turns.contains("\(fork1Id)/ancestor_turn"))
        XCTAssertTrue(turns.contains("\(fork2Id)/fork2_turn"))
        XCTAssertFalse(turns.contains("\(fork2Id)/ancestor_turn"))
        XCTAssertFalse(turns.contains("\(fork2Id)/shared_turn"))
    }
}
