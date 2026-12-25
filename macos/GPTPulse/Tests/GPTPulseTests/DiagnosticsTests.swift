import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
import XCTest
@testable import GPTPulse

private actor MockWireTransport: WireProbeTransport {
    private(set) var requests: [URLRequest] = []
    private var replies: [WireProbeHTTPResponse] = []

    func enqueue(status: Int = 200, contentType: String = "text/event-stream", body: String, ttfeMs: Double = 380) {
        replies.append(WireProbeHTTPResponse(statusCode: status, contentType: contentType,
                                             body: Data(body.utf8), ttfeMs: ttfeMs))
    }

    func post(_ request: URLRequest) async throws -> WireProbeHTTPResponse {
        requests.append(request)
        guard !replies.isEmpty else { throw URLError(.timedOut) }
        return replies.removeFirst()
    }
}

final class DiagnosticsTests: XCTestCase {
    private func sample(
        _ id: Int,
        turn: String = "turn-1",
        timeOffset: Double = 0,
        model: String = "gpt-6.3-astra",
        speed: Double = 40,
        input: Int = 36_000,
        cached: Int = 34_200,
        output: Int = 420,
        reasoning: Int = 160,
        encrypted: Int = 6400,
        customProvider: Bool = false
    ) -> PulseCall {
        var call = PulseCall(
            id: id,
            model: model,
            turn: turn,
            time: Date(timeIntervalSince1970: 10_000 + timeOffset),
            input: input,
            cached: cached,
            output: output,
            reasoning: reasoning,
            seconds: 7.4,
            firstSeconds: 4.95
        )
        call.requestedModel = model
        call.responseModel = model
        call.customProvider = customProvider
        call.threadId = "thread-1"
        call.responseId = "resp_\(id)"
        call.provider = customProvider ? "custom_proxy" : "openai"
        call.serviceTier = "priority"
        call.effort = "high"
        call.planType = "pro"
        call.primaryUsedPct = 18.5
        call.sawResponseItems = true
        call.encryptedReasoningBytes = encrypted
        call.firstResponseSeconds = 0.95
        call.localReasoningTokPerSec = speed
        call.localThinkingMs = 4000
        call.localStreamTokPerSec = 108.3
        call.localStreamTokens = 260
        call.localStreamSpanMs = 2400
        return call
    }

    func testUnifiedFiveBucketsHealthyAndComputeThrottlingP1P2() async throws {
        let diag = PulseDiagnostics()
        var c3 = sample(3, timeOffset: 20, speed: 17)
        c3.cached = 8500
        var view = PulseSnapshot()
        view.sessionId = "thread-1"
        view.provider = "openai"
        view.calls = [sample(1, timeOffset: 0), sample(2, timeOffset: 10, speed: 18), c3]

        let results = await diag.evaluate(view)
        XCTAssertEqual(results[1]?.health, "满血")
        XCTAssertEqual(results[1]?.label, "满血")
        XCTAssertEqual(results[1]?.reasoningRate, 40)
        XCTAssertEqual(results[1]?.textRate, 108.3)
        XCTAssertEqual(results[1]?.response, 0.95)
        XCTAssertEqual(results[1]?.text, 4.95)

        XCTAssertEqual(results[2]?.health, "单步异动")
        XCTAssertEqual(results[2]?.label, "Fast 思考掉速")

        XCTAssertEqual(results[3]?.health, "残血")
        XCTAssertEqual(results[3]?.subKind, "算力残血")
        XCTAssertEqual(results[3]?.label, "算力残血 2/3")
        let info = try XCTUnwrap(results[3]?.details.joined(separator: "\n"))
        XCTAssertTrue(info.contains("[统计推断]") && info.contains("18.5%") && info.contains("请求 Fast"))

        // Unscored short tool ping lacking timing, cache, and ciphertext stays 未判定.
        var engine = LocalDiagnostics()
        var short = sample(10, input: 1_200, cached: 0, reasoning: 40, encrypted: 0)
        short.localReasoningTokPerSec = nil
        short.localStreamTokPerSec = nil
        short.localStreamTokens = 0
        short.firstResponseSeconds = 0
        short.firstResponseFromTool = true
        short.firstSeconds = 0
        short.firstLabel = "工具"
        short.sawResponseItems = false
        let unscored = engine.evaluate(short, isFinalTurnStep: false)
        XCTAssertEqual(unscored.health, "未判定")

        // PARITY-2: resp_ tool-continuation step with >= 4k cached input & turn reasoning evaluates as 满血 (not 未判定).
        var contEngine = LocalDiagnostics()
        let step1 = sample(1, turn: "tool-turn", timeOffset: 0, reasoning: 180, encrypted: 4096)
        var step2 = sample(2, turn: "tool-turn", timeOffset: 5, reasoning: 0, encrypted: 0)
        step2.localReasoningTokPerSec = nil
        step2.localStreamTokPerSec = nil
        step2.localStreamTokens = 0
        step2.firstResponseSeconds = 0
        step2.firstResponseFromTool = true
        step2.firstSeconds = 0
        step2.firstLabel = "工具"
        step2.turnReasoningTokens = 180
        let contRows = contEngine.evaluateAll([step1, step2])
        XCTAssertEqual(contRows[2]?.health, "满血")

        // Adaptive P10 * 0.72 stream floor after 6 samples + 3 severe TTFE stalls (>= 9.5s cold start) -> P2 算力残血.
        var perfEngine = LocalDiagnostics()
        for id in 1...6 {
            _ = perfEngine.evaluate(sample(id, timeOffset: Double(id * 10)))
        }
        var dropStream = sample(7, timeOffset: 70)
        dropStream.localStreamTokPerSec = 70 // below 108.3 * 0.72 = 77.97
        dropStream.firstResponseSeconds = 5.0
        let dropSignal = perfEngine.evaluate(dropStream)
        XCTAssertEqual(dropSignal.health, "单步异动")
        XCTAssertEqual(dropSignal.label, "Fast 吐字掉速")

        var stallEngine = LocalDiagnostics()
        for id in 1...3 {
            var stalled = sample(id, timeOffset: Double(id * 10), input: 12_000, cached: 10_000)
            stalled.firstResponseSeconds = 10.2
            let sig = stallEngine.evaluate(stalled)
            if id < 3 {
                XCTAssertEqual(sig.health, "单步异动")
            } else {
                XCTAssertEqual(sig.health, "残血")
                XCTAssertEqual(sig.subKind, "算力残血")
                XCTAssertEqual(sig.label, "算力残血 3/3")
            }
        }
        // Untimed tool step after 3 severe TTFE steps must NOT ghost-trigger L2 算力残血 3/3.
        var untimedTool = sample(4, timeOffset: 40, input: 12_000, cached: 10_000)
        untimedTool.firstResponseFromTool = true
        untimedTool.firstResponseSeconds = 1.4
        XCTAssertEqual(stallEngine.evaluate(untimedTool).health, "满血")

        // Measured fast TTFE even on uncached >= 30k step resets severeTtfeStreak = 0.
        var fastLargeUncached = sample(5, timeOffset: 50, input: 40_000, cached: 4_000)
        fastLargeUncached.firstResponseSeconds = 1.2
        _ = stallEngine.evaluate(fastLargeUncached)
        var nextStall = sample(6, timeOffset: 60, input: 12_000, cached: 10_000)
        nextStall.firstResponseSeconds = 10.2
        XCTAssertEqual(stallEngine.evaluate(nextStall).health, "单步异动")
    }

    func testH1ModelMismatchAndCanonicalFamilyNormalization() {
        var engine = LocalDiagnostics()
        // Snapshot date suffix on identical family must NOT trigger H1.
        var sameFamily = sample(1)
        sameFamily.requestedModel = "gpt-5.4"
        sameFamily.responseModel = "gpt-5.4-2026-04-01"
        XCTAssertFalse(sameFamily.hasModelMismatch)
        XCTAssertEqual(engine.evaluate(sameFamily).health, "满血")

        // Silent downgrade to -mini or lower family triggers immediate L3 H1.
        var mismatch = sample(2)
        mismatch.requestedModel = "gpt-6.3-astra"
        mismatch.responseModel = "gpt-6-luna"
        XCTAssertTrue(mismatch.hasModelMismatch)
        let res = engine.evaluate(mismatch)
        XCTAssertEqual(res.health, "硬降智")
        XCTAssertEqual(res.level, 3)
        XCTAssertEqual(res.label, "硬降智 · 模型失配")
        XCTAssertEqual(res.evidenceTag, .logProof)

        // Unknown/empty requestedModel with valid responseModel must NOT false-positive H1 or fail turnRollups lookup.
        var unknownReq = sample(3, turn: "t-unknown")
        unknownReq.model = "未知"
        unknownReq.requestedModel = "未知"
        unknownReq.responseModel = "gpt-5.4"
        XCTAssertFalse(unknownReq.hasModelMismatch)
        let unknownRows = engine.evaluateAll([unknownReq])
        XCTAssertEqual(unknownRows[3]?.health, "满血")
    }

    func testH2TurnScopedZeroReasoningNoFalsePositiveOnToolSteps() {
        var engine = LocalDiagnostics()

        // Turn 1: Step 1 reasons and calls a tool; Step 2 finishes the turn with 0 reasoning tokens.
        // Because Turn 1 already reasoned on Step 1, Step 2 MUST NOT false-positive!
        var t1Step1 = sample(1, turn: "t1", timeOffset: 0, output: 260, reasoning: 220, encrypted: 8192)
        t1Step1.firstLabel = "工具"
        t1Step1.firstSeconds = 0
        var t1Step2 = sample(2, turn: "t1", timeOffset: 10, output: 180, reasoning: 0, encrypted: 0)
        t1Step2.localReasoningTokPerSec = nil
        t1Step2.turnReasoningTokens = 220
        t1Step2.turnEncryptedReasoningBytes = 8192

        // Turn 2: 1st genuine whole-turn zero reasoning -> L1 单步零思考.
        var t2 = sample(3, turn: "t2", timeOffset: 20, input: 2400, cached: 1200, output: 150, reasoning: 0, encrypted: 0)
        t2.localReasoningTokPerSec = nil

        // Turn 3: 2nd consecutive whole-turn zero reasoning -> L3 硬降智 · 零思考降级.
        var t3 = sample(4, turn: "t3", timeOffset: 30, input: 2800, cached: 1800, output: 170, reasoning: 0, encrypted: 0)
        t3.localReasoningTokPerSec = nil

        let rows = engine.evaluateAll([t1Step1, t1Step2, t2, t3])
        XCTAssertEqual(rows[1]?.health, "满血")
        XCTAssertEqual(rows[2]?.health, "满血")
        XCTAssertEqual(rows[3]?.health, "单步异动")
        XCTAssertEqual(rows[3]?.label, "单步零思考")
        XCTAssertEqual(rows[4]?.health, "硬降智")
        XCTAssertEqual(rows[4]?.label, "硬降智 · 零思考降级")
        XCTAssertEqual(rows[4]?.evidenceTag, .statistical)
    }

    func testH3FakeResponsesIdAndStrippedCiphertextEscalation() {
        // H3a: Non-resp_ ID on reasoning model with 0 ciphertext -> immediate 1-step L3.
        var fakeEngine = LocalDiagnostics()
        var translated = sample(1, reasoning: 0, encrypted: 0, customProvider: true)
        translated.responseId = "chatcmpl-998877"
        translated.output = 80 // even below H2 output floor, non-resp_ proves translated wire!
        let fakeRes = fakeEngine.evaluate(translated)
        XCTAssertEqual(fakeRes.health, "硬降智")
        XCTAssertEqual(fakeRes.label, "硬降智 · 伪造Responses")
        XCTAssertEqual(fakeRes.evidenceTag, .logProof)

        // H3b without prior ciphertext: Step 1 -> L1 未见加密推理块, Step 2 -> L3 硬降智 · 密文剥离.
        var stripEngine = LocalDiagnostics()
        let s1 = sample(1, turn: "t1", timeOffset: 0, reasoning: 128, encrypted: 0, customProvider: true)
        let s2 = sample(2, turn: "t2", timeOffset: 10, reasoning: 140, encrypted: 0, customProvider: true)
        XCTAssertEqual(stripEngine.evaluate(s1).label, "未见加密推理块")
        let s2Res = stripEngine.evaluate(s2)
        XCTAssertEqual(s2Res.health, "硬降智")
        XCTAssertEqual(s2Res.label, "硬降智 · 密文剥离")

        // H3b / M2 with prior healthy ciphertext: Step 2 immediately flags L2 记忆残血, Step 3 -> L3.
        var midLossEngine = LocalDiagnostics()
        let ok = sample(1, turn: "t1", timeOffset: 0, reasoning: 160, encrypted: 4096, customProvider: true)
        let lost1 = sample(2, turn: "t1", timeOffset: 10, input: 37_000, cached: 35_000, reasoning: 120, encrypted: 0, customProvider: true)
        let lost2 = sample(3, turn: "t1", timeOffset: 20, input: 38_000, cached: 36_000, reasoning: 120, encrypted: 0, customProvider: true)
        XCTAssertEqual(midLossEngine.evaluate(ok).health, "满血")
        let midRes = midLossEngine.evaluate(lost1)
        XCTAssertEqual(midRes.health, "残血")
        XCTAssertEqual(midRes.subKind, "记忆残血")
        XCTAssertEqual(midLossEngine.evaluate(lost2).label, "硬降智 · 密文剥离")
    }

    func testM1SameTurnDropSubAgentTailFoldGuardAndCrossTurnStrip() {
        var engine = LocalDiagnostics()
        let base = sample(1, turn: "t1", timeOffset: 0, input: 207_138, cached: 206_500)
        XCTAssertEqual(engine.evaluate(base).health, "满血")

        // Codex multi-agent tail fold: input drops by 10,241, but prefix cache stays 99.86% and sawSubAgentActivity == true -> 0 FP!
        var tailFold = sample(2, turn: "t1", timeOffset: 10, input: 196_897, cached: 196_612)
        tailFold.sawSubAgentActivity = true
        XCTAssertEqual(engine.evaluate(tailFold).health, "满血")

        // Genuine mid-turn proxy truncation without local compaction -> L2 记忆残血!
        let truncated = sample(3, turn: "t1", timeOffset: 20, input: 185_000, cached: 66_000)
        let truncRes = engine.evaluate(truncated)
        XCTAssertEqual(truncRes.health, "残血")
        XCTAssertEqual(truncRes.subKind, "记忆残血")
        XCTAssertEqual(truncRes.evidenceTag, .logProof)

        // Local /compact shrink -> L1 上下文已压缩 (NOT 记忆残血).
        var compacted = sample(4, turn: "t1", timeOffset: 30, input: 45_000, cached: 40_000)
        compacted.contextCompacted = true
        let compRes = engine.evaluate(compacted)
        XCTAssertEqual(compRes.health, "单步异动")
        XCTAssertEqual(compRes.label, "上下文已压缩")

        // Cross-turn minor edit drop with intact prefix cache -> 满血.
        let nextTurnMinor = sample(5, turn: "t2", timeOffset: 40, input: 43_800, cached: 41_000)
        XCTAssertEqual(engine.evaluate(nextTurnMinor).health, "满血")

        // Cross-turn uncompacted strip paired with prefix cache collapse (< 25%) within active TTL -> L2 记忆残血!
        let crossStrip = sample(6, turn: "t3", timeOffset: 50, input: 39_000, cached: 6_016)
        let stripRes = engine.evaluate(crossStrip)
        XCTAssertEqual(stripRes.health, "残血")
        XCTAssertEqual(stripRes.subKind, "记忆残血")

        // Cross-turn input drop after > 6 min KV cache TTL expiry or with subagent activity must NOT false-positive M1!
        var ttlEngine = LocalDiagnostics()
        _ = ttlEngine.evaluate(sample(1, turn: "t1", timeOffset: 0, input: 42_000, cached: 39_000))
        let afterIdle = sample(2, turn: "t2", timeOffset: 480, input: 40_500, cached: 4_000)
        XCTAssertNotEqual(ttlEngine.evaluate(afterIdle).health, "残血")

        var subAgentCrossEngine = LocalDiagnostics()
        _ = subAgentCrossEngine.evaluate(sample(1, turn: "t1", timeOffset: 0, input: 42_000, cached: 39_000))
        var subAgentCross = sample(2, turn: "t2", timeOffset: 30, input: 40_500, cached: 4_000)
        subAgentCross.sawSubAgentActivity = true
        XCTAssertNotEqual(subAgentCrossEngine.evaluate(subAgentCross).health, "残血")
    }

    func testC1PrefixCacheUnlockAndSixMinuteIdleTTLGuard() {
        var engine = LocalDiagnostics()
        let s1 = sample(1, turn: "t1", timeOffset: 0, input: 24_000, cached: 22_800) // 95%
        XCTAssertEqual(engine.evaluate(s1).health, "满血")

        // Step 2 arrives 8 minutes later (> 360s TTL) with low cache -> natural expiry, at most L1 单步缓存骤降!
        let s2AfterIdle = sample(2, turn: "t2", timeOffset: 480, input: 25_000, cached: 2_500) // 10%
        let s2Res = engine.evaluate(s2AfterIdle)
        XCTAssertEqual(s2Res.health, "单步异动")
        XCTAssertEqual(s2Res.label, "单步缓存骤降")
        XCTAssertTrue(s2Res.summary.contains("6 分钟"))

        // Step 3 arrives 45s later (active interval <= 6m) and STILL misses (< 20%) -> triggers L2 缓存失锁!
        let s3ActiveMiss = sample(3, turn: "t2", timeOffset: 525, input: 26_000, cached: 2_600) // 10%
        let s3Res = engine.evaluate(s3ActiveMiss)
        XCTAssertEqual(s3Res.health, "残血")
        XCTAssertEqual(s3Res.subKind, "缓存失锁")
        XCTAssertEqual(s3Res.label, "缓存失锁")

        // Same-turn 2 consecutive cached == 0 on input >= 4096 within <= 6m -> L2 缓存失锁.
        var zeroEngine = LocalDiagnostics()
        let z0 = sample(1, turn: "t1", timeOffset: 0, input: 5_000, cached: 4_500)
        let z1 = sample(2, turn: "t1", timeOffset: 15, input: 6_000, cached: 0)
        let z2 = sample(3, turn: "t1", timeOffset: 30, input: 7_000, cached: 0)
        _ = zeroEngine.evaluate(z0)
        XCTAssertEqual(zeroEngine.evaluate(z1).health, "单步异动")
        XCTAssertEqual(zeroEngine.evaluate(z2).label, "缓存失锁")
    }

    func testCapabilityCheckV2AutoMatchToolCheatGuardAndDiagnosticsLink() async throws {
        let issued = Date(timeIntervalSince1970: 10_000)
        let check = CapabilityCheck(seed: 20261225, issuedAt: issued)
        let correctLine = check.code + " " + check.expected.map(String.init).joined(separator: " ")

        // 1. Clean tool-free pass with reasoning >= 192 & ciphertext > 0.
        var cleanCall = sample(1, turn: "probe-ok", timeOffset: 5, reasoning: 640, encrypted: 24_000)
        cleanCall.detectedProbeReply = correctLine
        let passVerdict = try XCTUnwrap(check.matchAndEvaluate(in: [cleanCall], now: issued.addingTimeInterval(6)))
        XCTAssertEqual(passVerdict.outcome, .passed)
        XCTAssertEqual(passVerdict.label, "满血 · 已验真")

        let diag = PulseDiagnostics()
        await diag.recordBlindProbe(passVerdict)
        var view = PulseSnapshot(sessionId: "thread-1", calls: [cleanCall])
        let passRows = await diag.evaluate(view)
        XCTAssertEqual(passRows[1]?.health, "满血")
        XCTAssertEqual(passRows[1]?.label, "满血 · 已验真")
        XCTAssertEqual(passRows[1]?.recentProbeVerified, true)

        // 2. Tool-cheating turn (> 1 call in same turn) -> rejected as .toolCheated!
        var toolStep = sample(1, turn: "probe-cheat", timeOffset: 2)
        toolStep.firstLabel = "工具"
        var cheatReply = sample(2, turn: "probe-cheat", timeOffset: 6, reasoning: 400, encrypted: 12_000)
        cheatReply.detectedProbeReply = correctLine
        let cheatVerdict = try XCTUnwrap(check.matchAndEvaluate(in: [toolStep, cheatReply], now: issued.addingTimeInterval(7)))
        XCTAssertEqual(cheatVerdict.outcome, .toolCheated)
        XCTAssertEqual(cheatVerdict.label, "工具代算 · 盲测无效")

        // 2b. Single-call commentary+tool step (firstSeconds > 0, firstLabel == "", sawToolCall == true) -> also rejected as .toolCheated!
        var singleCommentaryTool = sample(5, turn: "probe-commentary-tool", timeOffset: 8, reasoning: 400, encrypted: 12_000)
        singleCommentaryTool.firstLabel = ""
        singleCommentaryTool.sawToolCall = true
        singleCommentaryTool.detectedProbeReply = correctLine
        let singleCheat = try XCTUnwrap(check.matchAndEvaluate(in: [singleCommentaryTool], now: issued.addingTimeInterval(9)))
        XCTAssertEqual(singleCheat.outcome, .toolCheated)

        // 3. Tool-free failure (0/6 on reasoning model) -> H4 L3 硬降智 · 验真未通过.
        var failCall = sample(3, turn: "probe-fail", timeOffset: 10, reasoning: 160, encrypted: 4096)
        failCall.detectedProbeReply = "\(check.code) 0 0 0 0 0 0"
        let failVerdict = try XCTUnwrap(check.matchAndEvaluate(in: [failCall], now: issued.addingTimeInterval(11)))
        XCTAssertEqual(failVerdict.outcome, .failed)
        await diag.recordBlindProbe(failVerdict)
        view.calls = [failCall]
        let failRows = await diag.evaluate(view)
        XCTAssertEqual(failRows[3]?.health, "硬降智")
        XCTAssertEqual(failRows[3]?.label, "硬降智 · 验真未通过")
        XCTAssertEqual(failRows[3]?.evidenceTag, .probeProof)
    }

    func testProxyWireProbeTOMLResolutionAndTwoTurnMockVerification() async throws {
        let toml = """
        [model_providers.oauth_only]
        base_url = "https://proxy.example.org/v1"
        requires_openai_auth = true
        http_headers = { Authorization = "Bearer ignored" }

        [model_providers.env_proxy]
        base_url = "https://wire.example.org/v1"
        env_key = "TEST_WIRE_TOKEN"

        [model_providers.header_proxy]
        base_url = "https://wire2.example.org/v1"
        [model_providers.header_proxy.http_headers]
        x-api-key = "direct-header-token"
        """
        let env = ["TEST_WIRE_TOKEN": "secret-token-123"]
        XCTAssertNil(CustomProviderEndpoint.resolve("openai", config: toml, environment: env))
        XCTAssertNil(CustomProviderEndpoint.resolve("oauth_only", config: toml, environment: env))
        XCTAssertNotNil(CustomProviderEndpoint.resolve("env_proxy", config: toml, environment: env))
        XCTAssertNotNil(CustomProviderEndpoint.resolve("header_proxy", config: toml, environment: env))

        // Verify responsesURL normalization across root host, /v1, and /v1/responses base_url forms.
        for candidateBase in ["https://wire.example.org", "https://wire.example.org/",
                              "https://wire.example.org/v1", "https://wire.example.org/v1/",
                              "https://wire.example.org/v1/responses", "https://wire.example.org/v1/responses/"] {
            let variant = toml.replacingOccurrences(of: "https://wire.example.org/v1", with: candidateBase)
            let ep = try XCTUnwrap(CustomProviderEndpoint.resolve("env_proxy", config: variant, environment: env))
            XCTAssertEqual(ep.responsesURL.absoluteString, "https://wire.example.org/v1/responses")
        }

        // Verify wire_api = "chat" fails immediately without sending /v1/responses POSTs.
        let chatToml = toml + "\n[model_providers.chat_proxy]\nbase_url = \"https://chat.example.org/v1\"\nwire_api = \"chat\"\nenv_key = \"TEST_WIRE_TOKEN\"\n"
        let chatTransport = MockWireTransport()
        let chatVerdict = try await ProxyWireProbe.runWithConfig(
            provider: "chat_proxy",
            requestedModel: "gpt-6.3-astra",
            requestedServiceTier: "default",
            config: chatToml,
            environment: env,
            transport: chatTransport,
            settleDelayNanoseconds: 0
        )
        XCTAssertEqual(chatVerdict.outcome, .failed)
        XCTAssertEqual(chatVerdict.failureKind, "伪造Responses")
        XCTAssertEqual(chatVerdict.label, "硬降智 · 伪造Responses")
        let chatSent = await chatTransport.requests
        XCTAssertTrue(chatSent.isEmpty)

        for badURL in ["http://wire.example.org/v1", "https://user@wire.example.org/v1",
                       "https://wire.example.org/v1?x=1", "https://wire.example.org/v1#frag"] {
            let bad = toml.replacingOccurrences(of: "https://wire.example.org/v1", with: badURL)
            XCTAssertNil(CustomProviderEndpoint.resolve("env_proxy", config: bad, environment: env))
        }

        // Calibration prefix exceeds 1,150 token-equivalent segments for >= 1,024 prompt cache floor.
        let approxTokens = ProxyWireProbe.calibrationPrefix.split(whereSeparator: {
            $0.isWhitespace || $0 == "," || $0 == "=" || $0 == "[" || $0 == "]" || $0 == "_"
        }).count
        XCTAssertGreaterThanOrEqual(approxTokens, 1150)

        // Healthy SSE 2-turn round-trip with Fast -> default service_tier filtering reported.
        let mock = MockWireTransport()
        let sseTurn1 = """
        event: response.output_item.done
        data: {"type":"response.output_item.done","item":{"id":"rs_1","type":"reasoning","encrypted_content":"\(String(repeating: "Z", count: 512))","summary":[]}}

        event: response.completed
        data: {"type":"response.completed","response":{"id":"resp_wire_1","model":"gpt-6.3-astra","service_tier":"default","status":"completed","output":[{"id":"rs_1","type":"reasoning","encrypted_content":"\(String(repeating: "Z", count: 512))","summary":[]},{"id":"msg_1","type":"message","role":"assistant","content":[{"type":"output_text","text":"346"}]}],"usage":{"input_tokens":1320,"input_tokens_details":{"cached_tokens":0},"output_tokens":96,"output_tokens_details":{"reasoning_tokens":80}}}}

        data: [DONE]
        """
        let sseTurn2 = """
        event: response.completed
        data: {"type":"response.completed","response":{"id":"resp_wire_2","model":"gpt-6.3-astra","service_tier":"default","status":"completed","output":[{"id":"msg_2","type":"message","role":"assistant","content":[{"type":"output_text","text":"357"}]}],"usage":{"input_tokens":1420,"input_tokens_details":{"cached_tokens":1280},"output_tokens":32,"output_tokens_details":{"reasoning_tokens":16}}}}
        """
        await mock.enqueue(body: sseTurn1, ttfeMs: 410)
        await mock.enqueue(body: sseTurn2, ttfeMs: 290)

        let verdict = try await ProxyWireProbe.runWithConfig(
            provider: "env_proxy",
            requestedModel: "gpt-6.3-astra",
            requestedServiceTier: "priority",
            config: toml,
            environment: env,
            transport: mock,
            settleDelayNanoseconds: 0
        )
        XCTAssertEqual(verdict.outcome, .passed)
        XCTAssertEqual(verdict.effectiveServiceTier, "default")
        XCTAssertEqual(verdict.encryptedBytes, 512)
        XCTAssertEqual(verdict.turn2CachedTokens, 1280)
        XCTAssertEqual(verdict.label, "Fast 档位被过滤")

        let sent = await mock.requests
        XCTAssertEqual(sent.count, 2)
        XCTAssertEqual(sent[0].url?.absoluteString, "https://wire.example.org/v1/responses")
        XCTAssertEqual(sent[0].value(forHTTPHeaderField: "Authorization"), "Bearer secret-token-123")
        let turn2Body = String(decoding: try XCTUnwrap(sent[1].httpBody), as: UTF8.self)
        XCTAssertTrue(turn2Body.contains("encrypted_content"))

        // Feeding verified tier into PulseDiagnostics adjusts billing cost from Fast (2x) back to Standard (1x)!
        let diag = PulseDiagnostics()
        await diag.recordWireProbe(verdict)
        var proxyCall = sample(1, customProvider: true)
        proxyCall.provider = "env_proxy"
        proxyCall.serviceTier = "priority"
        let snap = PulseSnapshot(sessionId: "thread-1", calls: [proxyCall], provider: "env_proxy", customProvider: true)
        let evalRows = await diag.evaluate(snap)
        XCTAssertEqual(evalRows[1]?.tier, "default")
        XCTAssertEqual(evalRows[1]?.label, "Fast 档位被过滤")
        let standardCost = try XCTUnwrap(Pricing.cost(proxyCall, tier: "default"))
        XCTAssertEqual(try XCTUnwrap(Totals([proxyCall], signals: evalRows).cost), standardCost, accuracy: 1e-9)

        // Degraded proxy returning chatcmpl- and mismatched model triggers L3 probe failure.
        let badMock = MockWireTransport()
        await badMock.enqueue(contentType: "application/json", body: """
        {"id":"chatcmpl-fake","object":"chat.completion","model":"gpt-4o-mini","usage":{"prompt_tokens":1200,"completion_tokens":10}}
        """)
        await badMock.enqueue(status: 400, contentType: "application/json", body: "{\"error\":\"unknown field encrypted_content\"}")
        let badVerdict = try await ProxyWireProbe.runWithConfig(
            provider: "env_proxy",
            requestedModel: "gpt-6.3-astra",
            requestedServiceTier: "default",
            config: toml,
            environment: env,
            transport: badMock,
            settleDelayNanoseconds: 0
        )
        XCTAssertEqual(badVerdict.outcome, .failed)
        await diag.recordWireProbe(badVerdict)
        let badRows = await diag.evaluate(snap)
        XCTAssertEqual(badRows[1]?.health, "硬降智")
        XCTAssertEqual(badRows[1]?.evidenceTag, .probeProof)

        // Quoted section headers, "unknown" provider exclusion, ultrafast tier filtering, and Turn-2 HTTP-200 SSE error detection.
        XCTAssertFalse(CustomProviderEndpoint.isCustomProvider(""))
        XCTAssertFalse(CustomProviderEndpoint.isCustomProvider("openai"))
        XCTAssertFalse(CustomProviderEndpoint.isCustomProvider("unknown"))
        XCTAssertNil(CustomProviderEndpoint.resolve("unknown", config: toml, environment: env))

        let quotedToml = """
        [model_providers."my-quoted-proxy"]
        base_url = 'https://quoted.example.org/v1'
        [model_providers."my-quoted-proxy".http_headers]
        Authorization = 'Bearer quoted-token'
        """
        let quotedEP = try XCTUnwrap(CustomProviderEndpoint.resolve("my-quoted-proxy", config: quotedToml, environment: [:]))
        XCTAssertEqual(quotedEP.responsesURL.absoluteString, "https://quoted.example.org/v1/responses")

        let sseErrorMock = MockWireTransport()
        await sseErrorMock.enqueue(body: sseTurn1, ttfeMs: 320)
        await sseErrorMock.enqueue(status: 200, contentType: "text/event-stream", body: """
        event: error
        data: {"type":"error","error":{"code":"invalid_encrypted_content","message":"https://upstream-node.example.org rejected encrypted_content"}}
        """, ttfeMs: 120)
        let sseErrVerdict = try await ProxyWireProbe.runWithConfig(
            provider: "my-quoted-proxy",
            requestedModel: "gpt-6.3-astra",
            requestedServiceTier: "ultrafast",
            config: quotedToml,
            environment: [:],
            transport: sseErrorMock,
            settleDelayNanoseconds: 0
        )
        XCTAssertFalse(sseErrVerdict.roundTripAccepted)
        XCTAssertEqual(sseErrVerdict.outcome, .failed)
        XCTAssertEqual(sseErrVerdict.label, "硬降智 · 验真未通过")
        XCTAssertFalse(sseErrVerdict.summary.contains("upstream-node.example.org"))

        let ultraMock = MockWireTransport()
        await ultraMock.enqueue(body: sseTurn1, ttfeMs: 300)
        await ultraMock.enqueue(body: sseTurn2, ttfeMs: 250)
        let ultraVerdict = try await ProxyWireProbe.runWithConfig(
            provider: "my-quoted-proxy",
            requestedModel: "gpt-6.3-astra",
            requestedServiceTier: "ultrafast",
            config: quotedToml,
            environment: [:],
            transport: ultraMock,
            settleDelayNanoseconds: 0
        )
        XCTAssertTrue(ultraVerdict.roundTripAccepted)
        XCTAssertEqual(ultraVerdict.outcome, .passed)
        XCTAssertEqual(ultraVerdict.label, "Fast 档位被过滤")

        // provider|* wire probe fallback in PulseDiagnostics applies verified tier across model switches on same proxy.
        await diag.clearWireProbes()
        await diag.recordWireProbe(ultraVerdict)
        let fallbackWire = await diag.wireVerdict(provider: "my-quoted-proxy", model: "gpt-5.4")
        XCTAssertEqual(fallbackWire?.effectiveServiceTier, "default")
    }

    func testH4ProviderIsolationWarningPropagationC1ColdStartH3bCompactionAndP10Guard() async {
        // 1. H4 blind probe on custom_proxy must NOT bleed onto mid-session openai switch,
        //    and .warning propagates across matching (thread, provider, family) steps after evaluatedAt.
        let diag = PulseDiagnostics()
        let baseTime = Date(timeIntervalSince1970: 10_000)
        let proxyFail = BlindProbeVerdict(
            code: "111111",
            threadId: "thread-1",
            matchedCallId: 1,
            provider: "custom_proxy",
            canonicalModel: "gpt-6.3-astra",
            score: 1,
            total: 6,
            reasoningTokens: 40,
            encryptedBytes: 0,
            outcome: .failed,
            label: "硬降智 · 验真未通过",
            summary: "反代盲测未通过",
            evaluatedAt: baseTime.addingTimeInterval(2)
        )
        await diag.recordBlindProbe(proxyFail)

        let c1Proxy = sample(1, turn: "t1", timeOffset: 0, customProvider: true)
        let c2OpenAI = sample(2, turn: "t2", timeOffset: 10, customProvider: false)
        let c3ProxyAgain = sample(3, turn: "t3", timeOffset: 20, customProvider: true)
        let rows = await diag.evaluate(PulseSnapshot(sessionId: "thread-1", calls: [c1Proxy, c2OpenAI, c3ProxyAgain]))
        XCTAssertEqual(rows[1]?.health, "硬降智")
        XCTAssertEqual(rows[2]?.health, "满血")
        XCTAssertEqual(rows[3]?.health, "硬降智")

        let openaiWarn = BlindProbeVerdict(
            code: "222222",
            threadId: "thread-1",
            matchedCallId: 2,
            provider: "openai",
            canonicalModel: "gpt-6.3-astra",
            score: 4,
            total: 6,
            reasoningTokens: 90,
            encryptedBytes: 2048,
            outcome: .warning,
            label: "思考缩水 · 盲测存疑",
            summary: "思考预算偏低",
            evaluatedAt: baseTime.addingTimeInterval(11)
        )
        await diag.recordBlindProbe(openaiWarn)
        let c4OpenAILater = sample(4, turn: "t4", timeOffset: 25, customProvider: false)
        let rows2 = await diag.evaluate(PulseSnapshot(sessionId: "thread-1", calls: [c1Proxy, c2OpenAI, c3ProxyAgain, c4OpenAILater]))
        XCTAssertEqual(rows2[1]?.health, "硬降智")
        XCTAssertEqual(rows2[2]?.health, "残血")
        XCTAssertEqual(rows2[4]?.health, "残血")

        // 2. C1 cold-start Step 1 (prev == nil) does not pre-increment lowCache12kStreak.
        var c1Engine = LocalDiagnostics()
        let cold1 = sample(1, turn: "t1", timeOffset: 0, input: 13_000, cached: 0)
        let miss2 = sample(2, turn: "t2", timeOffset: 20, input: 13_500, cached: 500)
        let miss3 = sample(3, turn: "t3", timeOffset: 40, input: 14_000, cached: 500)
        let miss4 = sample(4, turn: "t4", timeOffset: 60, input: 14_500, cached: 500)
        XCTAssertEqual(c1Engine.evaluate(cold1).health, "满血")
        XCTAssertEqual(c1Engine.evaluate(miss2).health, "满血")
        XCTAssertEqual(c1Engine.evaluate(miss3).health, "满血")
        XCTAssertEqual(c1Engine.evaluate(miss4).label, "缓存失锁")

        // 3. H3b post-/compact missing ciphertext stays L1 instead of escalating to L2 记忆残血.
        var h3Engine = LocalDiagnostics()
        _ = h3Engine.evaluate(sample(1, turn: "t1", timeOffset: 0, reasoning: 160, encrypted: 4096))
        var compactedNoEnc = sample(2, turn: "t2", timeOffset: 15, reasoning: 120, encrypted: 0)
        compactedNoEnc.contextCompacted = true
        XCTAssertEqual(h3Engine.evaluate(compactedNoEnc).health, "单步异动")

        // 4. P10 poisoning guard: sustained slow steps after 12 baseline samples cannot drag P10 floor down.
        var p10Engine = LocalDiagnostics()
        for idx in 1...12 {
            var fast = sample(idx, turn: "b\(idx)", timeOffset: Double(idx * 5))
            fast.localStreamTokPerSec = 100.0
            _ = p10Engine.evaluate(fast)
        }
        for idx in 13...30 {
            var throttled = sample(idx, turn: "s\(idx)", timeOffset: Double(idx * 5))
            throttled.localStreamTokPerSec = 20.0
            _ = p10Engine.evaluate(throttled)
        }
        var probe65 = sample(31, turn: "p31", timeOffset: 200)
        probe65.localStreamTokPerSec = 65.0 // still below preserved 100 * 0.72 = 72 tok/s floor!
        XCTAssertTrue(p10Engine.evaluate(probe65).slow)
    }

    @MainActor
    func testPulseStateBlindProbeLifecycleHistoryRootAndErrorSanitization() async throws {
        let fm = FileManager.default
        let tempBase = fm.temporaryDirectory.appendingPathComponent("pulse-state-" + UUID().uuidString, isDirectory: true)
        let sessionsDir = tempBase.appendingPathComponent("sessions", isDirectory: true)
        try fm.createDirectory(at: sessionsDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tempBase) }

        let suiteName = "com.gptpulse.tests.state." + UUID().uuidString
        let suite = UserDefaults(suiteName: suiteName)!
        defer { suite.removePersistentDomain(forName: suiteName) }

        let sidA = UUID().uuidString.lowercased()
        let sidB = UUID().uuidString.lowercased()
        let iso = ISO8601DateFormatter()
        let t0 = Date()
        func line(_ offset: TimeInterval, _ type: String, _ payload: [String: Any]) throws -> String {
            let stamp = iso.string(from: t0.addingTimeInterval(offset))
            let body = try JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys])
            return "{\"timestamp\":\"\(stamp)\",\"type\":\"\(type)\",\"payload\":\(String(decoding: body, as: UTF8.self))}\n"
        }

        let reader = PulseLogReader(root: sessionsDir)
        let diag = PulseDiagnostics(configURL: tempBase.appendingPathComponent("config.toml"))
        let state = PulseState(reader: reader, diagnostics: diag, defaults: suite)
        let probe = state.issueBlindProbe(fresh: true)
        let rightReply = probe.code + " " + probe.expected.map(String.init).joined(separator: " ")

        var logA = try line(0, "session_meta", ["id": sidA, "model_provider": "openai"])
        logA += try line(1, "event_msg", ["type": "task_started", "turn_id": "t1"])
        logA += try line(1, "turn_context", ["turn_id": "t1", "model": "gpt-6.3-astra", "effort": "high"])
        logA += try line(2, "response_item", ["type": "reasoning", "encrypted_content": String(repeating: "E", count: 2048)])
        logA += try line(2, "response_item", ["type": "message", "role": "assistant", "content": [["type": "output_text", "text": rightReply]]])
        logA += try line(2, "token_usage_record", [
            "thread_id": sidA, "turn_id": "t1", "response_id": "resp_a1", "model": "gpt-6.3-astra",
            "usage": ["input_tokens": 6000, "cached_input_tokens": 5000, "output_tokens": 300, "reasoning_output_tokens": 240]
        ])
        try Data(logA.utf8).write(to: sessionsDir.appendingPathComponent("rollout-test-\(sidA).jsonl"))

        var logB = try line(0, "session_meta", ["id": sidB, "model_provider": "openai"])
        logB += try line(1, "event_msg", ["type": "task_started", "turn_id": "tb"])
        logB += try line(2, "token_usage_record", [
            "thread_id": sidB, "turn_id": "tb", "response_id": "resp_b1", "model": "gpt-6.3-astra",
            "usage": ["input_tokens": 5000, "cached_input_tokens": 4000, "output_tokens": 120, "reasoning_output_tokens": 80]
        ])
        try Data(logB.utf8).write(to: sessionsDir.appendingPathComponent("rollout-test-\(sidB).jsonl"))

        state.selectSession(sidA)
        for _ in 0..<200 where state.currentSessionId != sidA || state.latestBlindVerdict == nil {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        let originalEvaluatedAt = try XCTUnwrap(state.latestBlindVerdict?.evaluatedAt)
        XCTAssertEqual(state.latestBlindVerdict?.outcome, .passed)
        // Auto-matched .jsonl probe score is persisted to history immediately.
        XCTAssertTrue(state.blindScoreHistory.contains("\(probe.code)  6/6"))
        XCTAssertEqual(suite.string(forKey: "check.scores.v2"), state.blindScoreHistory)

        // Manual external paste with different answers must NOT overwrite watched session verdict.
        let externalWrong = "\(probe.code) 0 0 0 0 0 0"
        XCTAssertNil(state.evaluateProbeAnswer(externalWrong, points: 0))
        XCTAssertEqual(state.latestBlindVerdict?.outcome, .passed)

        // Switching to Session B and back to Session A must NOT clobber original evaluatedAt!
        try await Task.sleep(nanoseconds: 50_000_000)
        state.selectSession(sidB)
        for _ in 0..<200 where state.currentSessionId != sidB {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertNil(state.latestBlindVerdict)

        state.selectSession(sidA)
        for _ in 0..<200 where state.currentSessionId != sidA || state.latestBlindVerdict == nil {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(state.latestBlindVerdict?.evaluatedAt, originalEvaluatedAt)

        // loadHistory() honors injected reader root instead of real ~/.codex/sessions.
        state.loadHistory()
        for _ in 0..<200 where state.history == nil {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(Set(state.history?.sessions.map(\.id) ?? []), Set([sidA, sidB]))

        // sanitizeWireProbeError never leaks URLError hostnames/URLs.
        let leakyError = URLError(.cannotFindHost, userInfo: [
            NSLocalizedDescriptionKey: "Could not resolve proxy-host.example.org",
            NSURLErrorFailingURLStringErrorKey: "https://proxy-host.example.org/v1/responses"
        ])
        let cleanMsg = PulseState.sanitizeWireProbeError(leakyError)
        XCTAssertFalse(cleanMsg.contains("proxy-host.example.org"))
        XCTAssertEqual(PulseState.sanitizeWireProbeError(UpdateIssue("当前会话尚无有效的模型名称")), "当前会话尚无有效的模型名称")
    }
}
