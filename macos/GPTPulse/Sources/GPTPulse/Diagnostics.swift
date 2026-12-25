import Foundation

enum EvidenceTag: String, Sendable, Equatable, Codable {
    case logProof = "日志实证"
    case probeProof = "探针实证"
    case statistical = "统计推断"

    var bracketed: String { "[\(rawValue)]" }
}

struct DiagnosticFinding: Sendable, Equatable {
    let tag: EvidenceTag
    let code: String
    let title: String
    let detail: String

    var formatted: String { "\(tag.bracketed) \(title)  ·  \(detail)" }
}

enum ProbeOutcome: String, Sendable, Equatable, Codable {
    case passed
    case warning
    case failed
    case toolCheated
}

struct BlindProbeVerdict: Sendable, Equatable {
    let code: String
    let threadId: String
    let matchedCallId: Int?
    let provider: String
    let canonicalModel: String
    let score: Int
    let total: Int
    let reasoningTokens: Int
    let encryptedBytes: Int
    let outcome: ProbeOutcome
    let label: String
    let summary: String
    let evaluatedAt: Date
}

struct WireProbeVerdict: Sendable, Equatable {
    let provider: String
    let requestedModel: String
    let canonicalModel: String
    let responseModel: String
    let responseId: String
    let requestedServiceTier: String
    let effectiveServiceTier: String
    let turn1InputTokens: Int
    let turn1OutputTokens: Int
    let turn1ReasoningTokens: Int
    let encryptedBytes: Int
    let turn2InputTokens: Int
    let turn2CachedTokens: Int
    let roundTripAccepted: Bool
    let ttfeMs: Double
    let outcome: ProbeOutcome
    let failureKind: String
    let label: String
    let summary: String
    let checks: [String]
    let testedAt: Date
}

enum ModelCapabilities {
    /// Normalizes provider prefix, underscores, and trailing snapshot dates while
    /// keeping capability tiers (-mini, -nano, -pro, -astra, -sol, -terra, -luna, -codex) distinct.
    static func canonicalFamily(_ raw: String) -> String {
        var model = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !model.isEmpty, model != "未知", model != "—" else { return "" }
        guard let last = model.split(separator: "/").last else { return "" }
        model = String(last).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !model.isEmpty, model != "未知", model != "—" else { return "" }
        model = model.replacingOccurrences(of: "_", with: "-")
        model = model.replacingOccurrences(
            of: #"-(?:20\d{6}|20\d{2}-\d{2}-\d{2}|20\d{2}-\d{2})$"#,
            with: "",
            options: .regularExpression
        )
        return model
    }

    static func isReasoningCapable(_ raw: String) -> Bool {
        let family = canonicalFamily(raw)
        guard !family.isEmpty else { return false }
        if family.hasPrefix("gpt-4o") || family.hasPrefix("gpt-4.1") ||
           family.hasPrefix("gpt-4-") || family == "gpt-4" || family.hasPrefix("chatgpt-4o") {
            return false
        }
        return family.hasPrefix("gpt-6") || family.hasPrefix("gpt-5") ||
               family.hasPrefix("codex") || family.hasPrefix("o1") ||
               family.hasPrefix("o3") || family.hasPrefix("o4")
    }

    static func expectsReasoning(for effort: String) -> Bool {
        ["medium", "high", "xhigh", "ultra"].contains(
            effort.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        )
    }
}

/// The table, popover and capsule share the same evidence. The step average
/// always comes from PulseCall.output / seconds, never from either segment.
struct StepSignal: Sendable, Equatable {
    var source = "本机"
    var health = "未判定"
    var level = 0
    var subKind = ""
    var evidenceTag: EvidenceTag = .logProof
    var recentProbeVerified = false
    var label = "本机记录"
    var summary = ""
    var honestyNote = ""
    /// Set only when log metadata or an active wire probe verifies effective billing tier.
    var tier = ""
    var findings: [DiagnosticFinding] = []
    var details: [String] = []
    var slow = false
    var response: Double?
    var text: Double?
    var reasoningRate: Double?
    var textRate: Double?
    var responseSource = "本机"
    var textSource = "本机"
    var reasoningSource = "本机"
    var streamSource = "本机"

    static func tierName(_ tier: String) -> String {
        switch tier.lowercased() {
        case "priority", "fast": return "Fast"
        case "default", "standard": return "Std"
        case "ultrafast": return "Ultrafast"
        default: return tier
        }
    }

    private func subscription(plan: String, percent: Double?) -> String? {
        var fields: [String] = []
        if !plan.isEmpty { fields.append(plan.uppercased()) }
        if let percent, (0...100).contains(percent) {
            fields.append("窗口额度已用 " + String(format: "%.1f%%", percent))
        }
        return fields.isEmpty ? nil : "本机记录  " + fields.joined(separator: " · ")
    }

    /// Always pair a measured speed with the matching token count and span.
    private func segment(_ name: String, _ rate: Double, _ origin: String, _ tokens: Int?, _ ms: Double?) -> String {
        let title = name + "（" + origin + "）  " + String(format: "%.1f tok/s", rate)
        guard let tokens, tokens > 0, let ms, ms > 0 else { return title }
        return title + "  ·  \(tokens) tok / " + String(format: "%.2f 秒", ms / 1000)
    }

    mutating func fillMeasurements(_ call: PulseCall, verifiedTier: String = "") {
        let hasText = call.firstLabel != "工具" && call.firstLabel != "思考"
        if !call.firstResponseFromTool, call.firstResponseSeconds > 0 {
            response = call.firstResponseSeconds
        }
        if hasText, call.firstSeconds > 0 {
            text = call.firstSeconds
        }

        var measurementLines: [String] = []
        if let s = subscription(plan: call.planType, percent: call.primaryUsedPct) {
            measurementLines.append(s)
        }
        if call.hasModelMismatch {
            measurementLines.append("模型标识  请求 \(call.requestedModel) → 返回 \(call.responseModel)")
        }
        let requested = call.serviceTier
        let actual = !call.reportedServiceTier.isEmpty ? call.reportedServiceTier : verifiedTier
        tier = actual.lowercased()
        var settings: [String] = []
        if !requested.isEmpty { settings.append("请求 " + Self.tierName(requested)) }
        if !actual.isEmpty {
            let origin = !call.reportedServiceTier.isEmpty ? "日志上报 " : "探针核实 "
            settings.append(origin + Self.tierName(actual))
        }
        if !call.effort.isEmpty { settings.append("思考强度 " + call.effort) }
        if !settings.isEmpty { measurementLines.append(settings.joined(separator: " · ")) }
        if !requested.isEmpty && tier.isEmpty {
            measurementLines.append("实际服务档位未核实（按客户端请求值估算）")
        }
        if call.encryptedReasoningBytes > 0 {
            let density = call.reasoning > 0
                ? String(format: "（%.1f B/tok）", Double(call.encryptedReasoningBytes) / Double(call.reasoning))
                : ""
            measurementLines.append("推理密文  \(PulseFmt.number(call.encryptedReasoningBytes)) B" + density)
        }

        if let rate = call.localReasoningTokPerSec, rate > 0 {
            reasoningRate = rate
            measurementLines.append(segment("思考速率", rate, reasoningSource, call.reasoning, call.localThinkingMs.map { Double($0) }))
        }
        if let rate = call.localStreamTokPerSec, rate > 0 {
            textRate = rate
            measurementLines.append(segment("正文流速", rate, streamSource, call.localStreamTokens, call.localStreamSpanMs.map { Double($0) }))
        }

        let taggedFindings = findings.map(\.formatted)
        details = taggedFindings + measurementLines
    }
}

/// Pure client-side forensic health engine (100% parity with Windows HealthEngine).
/// Evaluates H1–H4 (硬降智), M1–M2 (记忆残血), C1 (缓存失锁), P1–P2 (算力残血), L1 (单步异动), and L0 (满血).
struct LocalDiagnostics {
    private struct ModelScope: Hashable {
        let thread: String
        let provider: String
        let family: String
    }

    private struct PerfScope: Hashable {
        let thread: String
        let provider: String
        let family: String
        let tier: String
    }

    private struct ModelState {
        var prevCall: PulseCall?
        var prevCachePct: Double?
        var peakCachePct: Double = 0
        var priorEncryptedSteps = 0
        var strippedCiphertextStreak = 0
        var zeroReasoningTurnStreak = 0
        var sameTurnZeroCacheStreak = 0
        var postPeakCollapseStreak = 0
        var lowCache12kStreak = 0

        var currentTurn = ""
        var turnMaxInput = 0
        var turnOutput = 0
        var turnReasoning = 0
        var turnEncrypted = 0
    }

    private struct PerfState {
        var streamSamples: [Double] = []
        var firstSamples: [Double] = []
        var recentSlow: [Bool] = []
        var severeTtfeStreak = 0

        static func insert(_ sample: Double, into values: inout [Double]) {
            var lower = 0, upper = values.count
            while lower < upper {
                let middle = lower + (upper - lower) / 2
                if values[middle] < sample { lower = middle + 1 } else { upper = middle }
            }
            values.insert(sample, at: lower)
        }
    }

    struct TurnRollup: Sendable, Equatable {
        var maxInput = 0
        var totalOutput = 0
        var totalReasoning = 0
        var totalEncrypted = 0
        var lastCallIndex = -1
    }

    private static let tokenCap = 1_000_000_000

    private static func cappedAdd(_ lhs: Int, _ rhs: Int) -> Int {
        let a = max(0, lhs)
        let b = max(0, rhs)
        if a >= Int.max - b { return Int.max / 2 }
        return a + b
    }

    private static func resolveFamilies(for call: PulseCall) -> (effModel: String, reqFamily: String, respFamily: String, primaryFamily: String, scopeFamily: String) {
        let effModel = call.requestedModel.isEmpty ? call.model : call.requestedModel
        let reqFamily = ModelCapabilities.canonicalFamily(effModel)
        let respFamily = ModelCapabilities.canonicalFamily(call.responseModel)
        let primaryFamily = !reqFamily.isEmpty ? reqFamily : respFamily
        let scopeFamily = !primaryFamily.isEmpty ? primaryFamily : call.model.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return (effModel, reqFamily, respFamily, primaryFamily, scopeFamily)
    }

    private var modelHistory: [ModelScope: ModelState] = [:]
    private var perfHistory: [PerfScope: PerfState] = [:]
    var blindProbes: [String: BlindProbeVerdict] = [:]          // keyed by threadId
    var scopedBlindProbes: [String: BlindProbeVerdict] = [:]    // keyed by "threadId|provider|family"
    var wireProbes: [String: WireProbeVerdict] = [:]            // keyed by "provider|family" (with "provider|*" fallback)

    static func blindScopeKey(threadId: String, provider: String, family: String) -> String {
        threadId + "|" + provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() + "|" + family
    }

    static func wireKey(provider: String, family: String) -> String {
        provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() + "|" + family
    }

    static func lookupWireProbe(in table: [String: WireProbeVerdict], provider: String, family: String) -> WireProbeVerdict? {
        let p = provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !p.isEmpty else { return nil }
        if !family.isEmpty, let exact = table[wireKey(provider: p, family: family)] {
            return exact
        }
        return table[wireKey(provider: p, family: "*")]
    }

    mutating func evaluateAll(_ calls: [PulseCall]) -> [Int: StepSignal] {
        var turnRollups: [String: TurnRollup] = [:]
        for i in calls.indices {
            let call = calls[i]
            let fam = Self.resolveFamilies(for: call)
            let providerKey = call.provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let turnKey = call.turn.isEmpty
                ? "single|\(i)"
                : "\(call.threadId)|\(providerKey)|\(fam.scopeFamily)|turn|\(call.turn)"
            var tr = turnRollups[turnKey, default: TurnRollup()]
            tr.maxInput = max(tr.maxInput, min(Self.tokenCap, max(0, call.input)))
            tr.totalOutput = Self.cappedAdd(tr.totalOutput, min(Self.tokenCap, max(0, call.output)))
            tr.totalReasoning = max(
                Self.cappedAdd(tr.totalReasoning, min(Self.tokenCap, max(0, call.reasoning))),
                min(Self.tokenCap, max(0, call.turnReasoningTokens))
            )
            tr.totalEncrypted = max(
                Self.cappedAdd(tr.totalEncrypted, max(0, call.encryptedReasoningBytes)),
                max(0, call.turnEncryptedReasoningBytes)
            )
            tr.lastCallIndex = i
            turnRollups[turnKey] = tr
        }

        var results: [Int: StepSignal] = [:]
        results.reserveCapacity(calls.count)
        for i in calls.indices {
            let call = calls[i]
            let fam = Self.resolveFamilies(for: call)
            let providerKey = call.provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let turnKey = call.turn.isEmpty
                ? "single|\(i)"
                : "\(call.threadId)|\(providerKey)|\(fam.scopeFamily)|turn|\(call.turn)"
            let rollup = turnRollups[turnKey]
            let isToolStep = call.sawToolCall || call.firstLabel == "工具" || call.firstResponseFromTool
            var hasLaterStepInTurn = (rollup?.lastCallIndex ?? i) > i
            if !hasLaterStepInTurn && !call.turn.isEmpty && i + 1 < calls.count {
                for j in (i + 1)..<calls.count {
                    if calls[j].threadId == call.threadId && calls[j].turn == call.turn {
                        hasLaterStepInTurn = true
                        break
                    }
                }
            }
            let isFinalTurnStep = !hasLaterStepInTurn && !isToolStep
            var signal = evaluate(call, isFinalTurnStep: isFinalTurnStep, turnRollup: rollup)
            let verifiedTier = Self.lookupWireProbe(in: wireProbes, provider: providerKey, family: fam.primaryFamily)?.effectiveServiceTier ?? ""
            signal.fillMeasurements(call, verifiedTier: verifiedTier)
            results[call.id] = signal
        }
        return results
    }

    mutating func evaluate(_ call: PulseCall, isFinalTurnStep: Bool? = nil, turnRollup: TurnRollup? = nil) -> StepSignal {
        let fam = Self.resolveFamilies(for: call)
        let effModel = fam.effModel
        let primaryFamily = fam.primaryFamily
        let family = fam.scopeFamily
        let providerKey = call.provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()

        let wire = Self.lookupWireProbe(in: wireProbes, provider: providerKey, family: primaryFamily)
        let verifiedTier = !call.reportedServiceTier.isEmpty
            ? call.reportedServiceTier.lowercased()
            : (wire?.effectiveServiceTier.lowercased() ?? "")
        let reqTier = call.serviceTier.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let reqFast = reqTier == "fast" || reqTier == "priority" || reqTier == "ultrafast"
        let tierFiltered = reqFast && (verifiedTier == "default" || verifiedTier == "standard")
        let effFast = reqFast && !tierFiltered
        let tierKey = effFast ? "priority" : (verifiedTier.isEmpty ? reqTier : verifiedTier)

        let mKey = ModelScope(thread: call.threadId, provider: providerKey, family: family)
        let pKey = PerfScope(thread: call.threadId, provider: providerKey, family: family, tier: tierKey)
        var mState = modelHistory[mKey, default: ModelState()]
        var pState = perfHistory[pKey, default: PerfState()]

        var signal = StepSignal()
        if !verifiedTier.isEmpty { signal.tier = verifiedTier }

        // Handle explicitly incomplete or failed calls up front without poisoning baselines.
        if !call.incompleteReason.isEmpty {
            let failed = call.incompleteReason == "failed" || call.incompleteReason == "error"
            signal.health = "未判定"
            signal.level = 0
            signal.label = failed ? "调用失败" : "未完整返回"
            signal.summary = "本次请求未完整结束（\(call.incompleteReason)），不纳入残血或降智累计。"
            return signal
        }

        let isToolStep = call.sawToolCall || call.firstLabel == "工具" || call.firstResponseFromTool
        let finalTurnStep = isFinalTurnStep ?? !isToolStep
        let reasoningCapable = ModelCapabilities.isReasoningCapable(effModel) ||
            (fam.reqFamily.isEmpty && ModelCapabilities.isReasoningCapable(call.responseModel))
        let expectsReasoning = ModelCapabilities.expectsReasoning(for: call.effort)

        // Update turn accumulators for turn-scoped H2 zero-reasoning check.
        let safeIn = min(Self.tokenCap, max(0, call.input))
        let safeOut = min(Self.tokenCap, max(0, call.output))
        let safeRsn = min(Self.tokenCap, max(0, call.reasoning))
        let safeTurnRsn = min(Self.tokenCap, max(0, call.turnReasoningTokens))
        let safeEnc = max(0, call.encryptedReasoningBytes)
        let safeTurnEnc = max(0, call.turnEncryptedReasoningBytes)
        if call.turn.isEmpty || call.turn != mState.currentTurn {
            mState.currentTurn = call.turn
            mState.turnMaxInput = safeIn
            mState.turnOutput = safeOut
            mState.turnReasoning = max(safeRsn, safeTurnRsn)
            mState.turnEncrypted = max(safeEnc, safeTurnEnc)
        } else {
            mState.turnMaxInput = max(mState.turnMaxInput, safeIn)
            mState.turnOutput = Self.cappedAdd(mState.turnOutput, safeOut)
            mState.turnReasoning = max(Self.cappedAdd(mState.turnReasoning, safeRsn), safeTurnRsn)
            mState.turnEncrypted = max(Self.cappedAdd(mState.turnEncrypted, safeEnc), safeTurnEnc)
        }
        let effTurnMaxInput = max(mState.turnMaxInput, turnRollup?.maxInput ?? 0)
        let effTurnOutput = max(mState.turnOutput, turnRollup?.totalOutput ?? 0)
        let effTurnReasoning = max(mState.turnReasoning, turnRollup?.totalReasoning ?? 0)
        let effTurnEncrypted = max(mState.turnEncrypted, turnRollup?.totalEncrypted ?? 0)
        if effTurnReasoning > 0 || effTurnEncrypted > 0 {
            mState.zeroReasoningTurnStreak = 0
        }

        var hardFindings: [(String, EvidenceTag, String, String)] = []      // (label, tag, title, detail)
        var memoryFindings: [(EvidenceTag, String, String)] = []            // (tag, title, detail)
        var cacheFindings: [(EvidenceTag, String, String)] = []
        var computeFindings: [(String, EvidenceTag, String, String)] = []   // (label, tag, title, detail)
        var anomalyFindings: [(String, EvidenceTag, String, String)] = []   // (label, tag, title, detail)

        // --- H1: Model Mismatch ---
        if call.hasModelMismatch {
            hardFindings.append((
                "硬降智 · 模型失配", .logProof, "模型失配",
                "客户端请求 \(call.requestedModel)，日志记录实际返回 \(call.responseModel)"
            ))
        }

        // --- H3: Fake / ChatCompletions-Translated Responses & Stripped Ciphertext ---
        let nonRespId = !call.responseId.isEmpty && !call.responseId.lowercased().hasPrefix("resp_")
        if reasoningCapable && nonRespId && call.encryptedReasoningBytes == 0 &&
            (call.reasoning > 0 || expectsReasoning) {
            hardFindings.append((
                "硬降智 · 伪造Responses", .logProof, "伪造 Responses 协议",
                "响应 ID (\(call.responseId)) 非原生 resp_ 前缀且无加密推理密文，疑似经 ChatCompletions 转换丢失思维链状态"
            ))
        } else if reasoningCapable && call.sawResponseItems {
            let stripped = call.encryptedReasoningBytes == 0 &&
                (call.reasoning >= 96 || (call.reasoning >= 64 && call.output > call.reasoning))
            if stripped {
                mState.strippedCiphertextStreak += 1
                if mState.strippedCiphertextStreak >= 2 {
                    hardFindings.append((
                        "硬降智 · 密文剥离", .logProof, "推理密文连续剥离",
                        "连续 \(mState.strippedCiphertextStreak) 个思考步产出了思考用量（本步 \(call.reasoning) tok）但 encrypted_content 为 0 B"
                    ))
                } else if mState.priorEncryptedSteps > 0 && !call.contextCompacted {
                    memoryFindings.append((
                        .logProof, "推理密文中断",
                        "前序步骤存在加密推理块，本步思考 \(call.reasoning) tok 却未返回 encrypted_content（0 B）"
                    ))
                } else {
                    anomalyFindings.append((
                        "未见加密推理块", .logProof, "未见加密推理块",
                        "本步记录到思考 \(call.reasoning) tok 但 encrypted_content 为 0 B，继续观察后续步骤"
                    ))
                }
            } else if call.encryptedReasoningBytes > 0 {
                mState.strippedCiphertextStreak = 0
            }
        }
        if call.encryptedReasoningBytes > 0 {
            mState.priorEncryptedSteps += 1
        }

        // --- H2: Turn-Scoped Zero-Reasoning Degradation ---
        if finalTurnStep && reasoningCapable && expectsReasoning &&
            effTurnMaxInput >= 1500 && effTurnOutput >= 96 {
            if effTurnReasoning == 0 && effTurnEncrypted == 0 {
                mState.zeroReasoningTurnStreak += 1
                if mState.zeroReasoningTurnStreak >= 2 {
                    hardFindings.append((
                        "硬降智 · 零思考降级", .statistical, "连续整轮零思考",
                        "请求思考强度 \(call.effort)，连续 \(mState.zeroReasoningTurnStreak) 个完整轮次思考 Token 与推理密文均为 0"
                    ))
                } else {
                    anomalyFindings.append((
                        "单步零思考", .statistical, "单轮零思考",
                        "请求思考强度 \(call.effort)（输入 \(PulseFmt.count(effTurnMaxInput)) / 输出 \(effTurnOutput) tok），本轮未记录任何思考输出"
                    ))
                }
            } else {
                mState.zeroReasoningTurnStreak = 0
            }
        }

        // --- Active Layer-2 Probes (H4 & Verified Healthy / Tier Filter) ---
        var probeVerifiedPass = false
        if let wire {
            switch wire.outcome {
            case .failed:
                let label = wire.failureKind == "模型失配" ? "硬降智 · 模型失配"
                    : (wire.failureKind == "伪造Responses" ? "硬降智 · 伪造Responses" : "硬降智 · 验真未通过")
                hardFindings.append((label, .probeProof, "反代协议验真未通过", wire.summary))
            case .warning:
                if wire.failureKind == "缓存失锁" {
                    cacheFindings.append((.probeProof, "探针前缀缓存未命中", wire.summary))
                }
            case .passed:
                probeVerifiedPass = true
            case .toolCheated:
                break
            }
        }
        let scopedBlind = scopedBlindProbes[Self.blindScopeKey(threadId: call.threadId, provider: providerKey, family: primaryFamily)]
        if let blind = scopedBlind ?? blindProbes[call.threadId] {
            let blindProvider = blind.provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let sameProvider = blindProvider == providerKey
            let matchesThisCall = blind.matchedCallId == call.id && sameProvider
            let appliesToSubsequent = sameProvider &&
                blind.canonicalModel == primaryFamily &&
                call.time >= blind.evaluatedAt
            if matchesThisCall || appliesToSubsequent {
                switch blind.outcome {
                case .failed:
                    hardFindings.append(("硬降智 · 验真未通过", .probeProof, "认知思考盲测未通过", blind.summary))
                case .warning:
                    memoryFindings.append((.probeProof, "盲测思考缩水", blind.summary))
                case .passed:
                    probeVerifiedPass = true
                case .toolCheated where matchesThisCall:
                    signal.findings.append(DiagnosticFinding(
                        tag: .probeProof, code: "probe_tool_cheat", title: "工具代算 · 盲测无效", detail: blind.summary
                    ))
                default:
                    break
                }
            }
        }

        // --- M1 & M2: Memory / Context Truncation & Continuity ---
        let curCachePct: Double? = call.input > 0
            ? (1000 * Double(call.cached) / Double(call.input)).rounded(.toNearestOrEven) / 10
            : nil
        let prev = mState.prevCall
        let sameTurn = prev != nil && !call.turn.isEmpty && call.turn == prev?.turn
        let gapSeconds = prev.map { call.time.timeIntervalSince($0.time) } ?? 0
        let idleExpired = prev != nil && gapSeconds > 360.0
        var m1Triggered = false

        if let prev, !call.contextCompacted {
            let drop = prev.input - call.input
            let cPct = curCachePct ?? 0
            let pPct = mState.prevCachePct ?? (prev.input > 0 ? 100.0 * Double(prev.cached) / Double(prev.input) : 0)
            let benignSubAgentFold = call.sawSubAgentActivity && cPct >= 95.0
            if sameTurn && prev.input >= 4000 && drop >= max(256, Int(Double(prev.input) * 0.02)) &&
                !benignSubAgentFold && (call.cached < prev.cached - 1024 || cPct < 95.0) {
                m1Triggered = true
                memoryFindings.append((
                    .logProof, "同轮上下文异常缩水",
                    "未发生本地压缩，同轮输入从 \(PulseFmt.number(prev.input)) 降至 \(PulseFmt.number(call.input))（-\(PulseFmt.number(drop)) tok，缓存率 \(String(format: "%.1f%%", cPct))）"
                ))
            } else if !sameTurn && !idleExpired && !call.sawSubAgentActivity &&
                      prev.input >= 30000 && drop >= 500 && pPct >= 70.0 && cPct < 25.0 {
                m1Triggered = true
                memoryFindings.append((
                    .logProof, "跨轮上下文剥离与缓存崩塌",
                    "未发生本地压缩，输入减少 \(PulseFmt.number(drop)) tok 且缓存命中从 \(String(format: "%.1f%%", pPct)) 骤降至 \(String(format: "%.1f%%", cPct))，疑似换号丢失历史推理项"
                ))
            } else if sameTurn && mState.priorEncryptedSteps > 0 && call.input >= 12000 &&
                      pPct >= 65.0 && cPct < 25.0 && call.encryptedReasoningBytes == 0 &&
                      reasoningCapable && expectsReasoning {
                memoryFindings.append((
                    .statistical, "同轮推理连续性断裂",
                    "同轮前缀缓存从 \(String(format: "%.1f%%", pPct)) 跌至 \(String(format: "%.1f%%", cPct)) 且未见加密推理密文"
                ))
            }
        }

        // --- C1: Sustained Prefix Cache Unlock (with 6-Minute KV Idle-TTL Guard) ---
        let cPctVal = curCachePct ?? 100.0
        let condSameTurnZero = !call.contextCompacted && sameTurn && call.input >= 4096 && call.cached == 0
        let condPostPeak = !call.contextCompacted && call.input >= 16000 && cPctVal < 20.0 && mState.peakCachePct >= 70.0
        let condLow12k = !call.contextCompacted && prev != nil && (prev?.input ?? 0) >= 8000 &&
            call.input >= 12000 && cPctVal < 20.0

        if call.contextCompacted || prev == nil {
            mState.sameTurnZeroCacheStreak = 0
            mState.postPeakCollapseStreak = 0
            mState.lowCache12kStreak = 0
        } else if idleExpired {
            mState.sameTurnZeroCacheStreak = condSameTurnZero ? 1 : 0
            mState.postPeakCollapseStreak = condPostPeak ? 1 : 0
            mState.lowCache12kStreak = condLow12k ? 1 : 0
        } else {
            mState.sameTurnZeroCacheStreak = condSameTurnZero ? (mState.sameTurnZeroCacheStreak + 1) : 0
            mState.postPeakCollapseStreak = condPostPeak ? (mState.postPeakCollapseStreak + 1) : 0
            mState.lowCache12kStreak = condLow12k ? (mState.lowCache12kStreak + 1) : 0
        }

        var c1Triggered = false
        if !idleExpired && (mState.sameTurnZeroCacheStreak >= 2 ||
                            mState.postPeakCollapseStreak >= 2 ||
                            mState.lowCache12kStreak >= 3) {
            c1Triggered = true
            let streak = max(mState.sameTurnZeroCacheStreak, max(mState.postPeakCollapseStreak, mState.lowCache12kStreak))
            cacheFindings.append((
                .statistical, "前缀缓存持续失锁",
                "活跃间隔（≤6 分钟）内连续 \(streak) 步前缀缓存低命中（本步 \(String(format: "%.1f%%", cPctVal))），疑似上游轮询换号或缓存键失效"
            ))
        }

        // --- P1 & P2: Tier-Aware + Adaptive P10 Decode Throttling & TTFE Stalls ---
        let reasoningFloor = effFast ? 24.0 : 15.0
        var streamFloor = effFast ? 32.0 : 16.0
        if pState.streamSamples.count >= 6 {
            let p10 = pState.streamSamples[(pState.streamSamples.count - 1) / 10]
            streamFloor = max(streamFloor, p10 * 0.72)
        }
        let reasoningRate = call.localReasoningTokPerSec ?? 0
        let streamRate = call.localStreamTokPerSec ?? 0
        let canCheckReasoning = reasoningRate > 0 && call.reasoning >= 96 && (call.localThinkingMs ?? 400) >= 400
        let canCheckStream = streamRate > 0 && call.localStreamTokens >= 80 && (call.localStreamSpanMs ?? 400) >= 400
        let slowReasoning = canCheckReasoning && reasoningRate < reasoningFloor
        let slowText = canCheckStream && streamRate < streamFloor
        let enoughDecode = canCheckReasoning || canCheckStream
        signal.slow = slowReasoning || slowText

        if enoughDecode {
            pState.recentSlow.append(signal.slow)
            if pState.recentSlow.count > 3 { pState.recentSlow.removeFirst() }
        }
        let slowCount = pState.recentSlow.filter { $0 }.count
        let slowWindow = pState.recentSlow.count

        let localFirstMs: Double? = (!call.firstResponseFromTool && call.firstResponseSeconds > 0)
            ? (call.firstResponseSeconds * 1000).rounded(.toNearestOrEven)
            : nil
        let firstMs = localFirstMs ?? 0
        var medFirstMs: Double?
        if pState.firstSamples.count >= 3 {
            let mid = pState.firstSamples.count / 2
            medFirstMs = (pState.firstSamples[(pState.firstSamples.count - 1) / 2] + pState.firstSamples[mid]) / 2
        }
        let ttfeWarnLimit = medFirstMs.map { max(4500.0, $0 * 2.5) } ?? 6500.0
        let ttfeSevereLimit = medFirstMs.map { max(8000.0, $0 * 3.0) } ?? 9500.0
        let ttfeEligible = curCachePct == nil || (curCachePct ?? 0) >= 50.0 || call.input < 30000
        let highFirst = localFirstMs != nil && firstMs >= ttfeWarnLimit && ttfeEligible
        let severeFirst = localFirstMs != nil && firstMs >= ttfeSevereLimit && ttfeEligible

        if severeFirst {
            pState.severeTtfeStreak += 1
        } else if localFirstMs != nil {
            pState.severeTtfeStreak = 0
        }
        let p2QueueStall = severeFirst && pState.severeTtfeStreak >= 3

        if signal.slow && slowCount >= 2 {
            computeFindings.append((
                "算力残血 \(slowCount)/\(slowWindow)", .statistical, "解码速率持续偏低",
                "最近 \(slowWindow) 个可比测速步中有 \(slowCount) 步低于当前档位参考线"
            ))
        } else if p2QueueStall {
            computeFindings.append((
                "算力残血 3/3", .statistical, "首响连续严重排队",
                "连续 \(pState.severeTtfeStreak) 步首响达到严重排队阈值（本步 \(String(format: "%.2f", firstMs / 1000)) 秒）"
            ))
        } else if tierFiltered && ((canCheckStream && streamRate < 32.0) || (canCheckReasoning && reasoningRate < 24.0)) {
            let tag: EvidenceTag = !call.reportedServiceTier.isEmpty ? .logProof : .probeProof
            computeFindings.append((
                "算力残血", tag, "Fast 档位被降级且增速丢失",
                "请求 Fast 档位实际回落为 Std，且实测流速低于 Fast 参考线"
            ))
        }

        // --- L1: Single-Step Anomalies ---
        if tierFiltered {
            let tag: EvidenceTag = !call.reportedServiceTier.isEmpty ? .logProof : .probeProof
            anomalyFindings.append((
                "Fast 档位被过滤", tag, "Fast 档位被过滤",
                "客户端请求 \(StepSignal.tierName(call.serviceTier))，实际服务档位核实为 Std"
            ))
        }
        if slowReasoning {
            let title = effFast ? "Fast 思考掉速" : "思考偏慢"
            anomalyFindings.append((
                title, .statistical, title,
                String(format: "思考速率 %.1f tok/s，低于本机参考线 %.0f tok/s", reasoningRate, reasoningFloor)
            ))
        }
        if slowText {
            let title = effFast ? "Fast 吐字掉速" : "正文偏慢"
            anomalyFindings.append((
                title, .statistical, title,
                String(format: "正文流速 %.1f tok/s，低于本机参考线 %.1f tok/s", streamRate, streamFloor)
            ))
        }
        if highFirst {
            anomalyFindings.append((
                "首响偏慢", .statistical, "首响偏慢",
                String(format: "本机首响 %.2f 秒，达到提醒线 %.2f 秒", firstMs / 1000, ttfeWarnLimit / 1000)
            ))
        }
        if !call.contextCompacted, !c1Triggered, !m1Triggered, let curCachePct {
            if let prevPct = mState.prevCachePct, call.input >= 20000, prevPct >= 70.0, curCachePct < 30.0 {
                let ttlSuffix = idleExpired ? "（距上步超过 6 分钟，可能为服务端 KV 缓存自然过期）" : ""
                anomalyFindings.append((
                    "单步缓存骤降", .statistical, "单步缓存骤降",
                    String(format: "缓存命中率从 %.1f%% 降至 %.1f%%", prevPct, curCachePct) + ttlSuffix
                ))
            } else if condSameTurnZero {
                anomalyFindings.append((
                    "单步缓存骤降", .statistical, "同轮缓存零命中",
                    "同轮输入 \(PulseFmt.number(call.input)) tok 缓存命中为 0%"
                ))
            }
        }
        if call.contextCompacted {
            anomalyFindings.append((
                "上下文已压缩", .logProof, "上下文已压缩",
                "本步前记录到本地 Codex 上下文压缩（非上游异常截断）"
            ))
        }
        let visibleOut = call.output - call.reasoning
        if ((512...524).contains(call.reasoning) || (1024...1036).contains(call.reasoning) || (2048...2060).contains(call.reasoning)),
           (1...48).contains(visibleOut), !isToolStep {
            anomalyFindings.append((
                "疑似思考截断", .statistical, "疑似思考幂次截断",
                "思考 \(call.reasoning) tok 贴近 2 的幂次上限，正文仅 \(visibleOut) tok"
            ))
        }

        // Assemble structured findings list in severity order.
        for item in hardFindings {
            signal.findings.append(DiagnosticFinding(tag: item.1, code: "L3", title: item.2, detail: item.3))
        }
        for item in memoryFindings {
            signal.findings.append(DiagnosticFinding(tag: item.0, code: "M", title: item.1, detail: item.2))
        }
        for item in cacheFindings {
            signal.findings.append(DiagnosticFinding(tag: item.0, code: "C1", title: item.1, detail: item.2))
        }
        for item in computeFindings {
            signal.findings.append(DiagnosticFinding(tag: item.1, code: "P", title: item.2, detail: item.3))
        }
        for item in anomalyFindings {
            if !signal.findings.contains(where: { $0.title == item.2 }) {
                signal.findings.append(DiagnosticFinding(tag: item.1, code: "L1", title: item.2, detail: item.3))
            }
        }

        // Determine canonical 5-bucket health verdict.
        let hasTextTiming = call.firstLabel != "工具" && call.firstLabel != "思考" && call.firstSeconds > 0
        let hasRespContinuationEvidence = !call.responseId.isEmpty &&
            call.responseId.lowercased().hasPrefix("resp_") &&
            call.input >= 4000 &&
            call.cached > 0 &&
            call.seconds > 0 &&
            (call.reasoning > 0 || effTurnReasoning > 0 || !reasoningCapable)
        let hasEvidence = enoughDecode || firstMs > 0 || hasTextTiming ||
            call.encryptedReasoningBytes > 0 || hasRespContinuationEvidence

        if let hard = hardFindings.first {
            signal.health = "硬降智"
            signal.level = 3
            signal.subKind = hard.0.replacingOccurrences(of: "硬降智 · ", with: "")
            signal.evidenceTag = hard.1
            signal.label = hard.0
            signal.summary = "\(hard.1.bracketed) \(hard.3)。"
            signal.honestyNote = "命中结构性协议失配、推理剥离或主动探针失败，非单纯网络波动。"
        } else if let mem = memoryFindings.first {
            signal.health = "残血"
            signal.level = 2
            signal.subKind = "记忆残血"
            signal.evidenceTag = mem.0
            signal.label = "记忆残血"
            signal.summary = "\(mem.0.bracketed) \(mem.2)。"
            signal.honestyNote = "区分于本地 /compact 压缩，上游历史上下文或加密推理连续性出现缺损。"
        } else if let cache = cacheFindings.first {
            signal.health = "残血"
            signal.level = 2
            signal.subKind = "缓存失锁"
            signal.evidenceTag = cache.0
            signal.label = "缓存失锁"
            signal.summary = "\(cache.0.bracketed) \(cache.2)。"
            signal.honestyNote = "已排除 >6 分钟自然过期；连续缓存失锁通常源于多号池轮询或缓存键未透传。"
        } else if let comp = computeFindings.first {
            signal.health = "残血"
            signal.level = 2
            signal.subKind = "算力残血"
            signal.evidenceTag = comp.1
            signal.label = comp.0
            signal.summary = "\(comp.1.bracketed) \(comp.3)。"
            signal.honestyNote = "基于本机多步滑动窗口测速推断，持续低于当前请求档位的解码基线。"
        } else if let anomaly = anomalyFindings.first {
            signal.health = "单步异动"
            signal.level = 1
            signal.subKind = anomaly.0
            signal.evidenceTag = anomaly.1
            signal.label = anomaly.0
            signal.summary = "\(anomaly.1.bracketed) \(anomaly.3)。"
            signal.honestyNote = "单步指标波动，尚未达到连续残血或硬降智阈值。"
        } else if hasEvidence || probeVerifiedPass {
            signal.health = "满血"
            signal.level = 0
            signal.subKind = probeVerifiedPass ? "已验真" : "满血"
            signal.evidenceTag = probeVerifiedPass ? .probeProof : .logProof
            signal.recentProbeVerified = probeVerifiedPass
            signal.label = probeVerifiedPass ? "满血 · 已验真" : "满血"
            signal.summary = probeVerifiedPass
                ? "[探针实证] 本机日志取证与主动验真探针均正常通过。"
                : "本机日志取证正常；未执行探针时，服务档位与隐藏思考强度为客户端请求值。"
            signal.honestyNote = "本机日志取证正常；未执行探针时，服务档位与隐藏思考强度为客户端请求值。"
        } else {
            signal.health = "未判定"
            signal.level = 0
            signal.label = "本机记录"
            signal.summary = "本步缺少有效的分段测速与协议密文证据，仅计入全部。"
        }

        // Update sliding baselines after evaluating current step.
        if canCheckStream && !(slowText && pState.streamSamples.count >= 12) {
            PerfState.insert(streamRate, into: &pState.streamSamples)
        }
        if let localFirstMs, localFirstMs > 0, localFirstMs < 30000 {
            PerfState.insert(localFirstMs, into: &pState.firstSamples)
        }
        if let curCachePct {
            mState.prevCachePct = curCachePct
            if call.input >= 4096 {
                mState.peakCachePct = max(mState.peakCachePct, curCachePct)
            }
        }
        mState.prevCall = call

        modelHistory[mKey] = mState
        perfHistory[pKey] = pState
        return signal
    }
}
