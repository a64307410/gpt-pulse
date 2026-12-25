import Foundation

/// Log metadata is short-lived. Only identifiers, counts, timing measurements,
/// and sanitized digits-only probe answers are retained, never message prose.
struct PulseJSON {
    private let fields: [String: Any]

    static func parse(_ data: Data) -> PulseJSON? {
        guard let values = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        return PulseJSON(fields: values)
    }

    func string(_ key: String) -> String { fields[key] as? String ?? "" }
    func has(_ key: String) -> Bool { fields[key] != nil }
    func present(_ key: String) -> Bool { has(key) && !(fields[key] is NSNull) }
    func dict(_ key: String) -> PulseJSON? {
        (fields[key] as? [String: Any]).map { PulseJSON(fields: $0) }
    }

    private func numeric(_ key: String) -> NSNumber? {
        guard let value = fields[key] as? NSNumber, String(cString: value.objCType) != "c" else { return nil }
        return value
    }
    func integer(_ key: String) -> Int {
        guard let num = numeric(key) else { return 0 }
        if let exact = num as? Int { return exact }
        let d = num.doubleValue
        guard d.isFinite else { return Int.max }
        if d >= Double(Int.max) { return Int.max }
        if d <= Double(Int.min) { return Int.min }
        return Int(d)
    }
    func number(_ key: String) -> Double? { numeric(key)?.doubleValue }
    var hasText: Bool {
        if !string("content").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return true }
        if !string("text").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return true }
        let parts = fields["content"] as? [[String: Any]] ?? []
        return parts.contains { !(($0["text"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    }

    /// Scans assistant message content in-memory and returns only a digits-only probe tuple (or empty string).
    var probeReply: String {
        let direct = string("content")
        if !direct.isEmpty {
            let hit = PulseUsageLedger.extractProbeReply(direct)
            if !hit.isEmpty { return hit }
        }
        let directText = string("text")
        if !directText.isEmpty {
            let hit = PulseUsageLedger.extractProbeReply(directText)
            if !hit.isEmpty { return hit }
        }
        if let parts = fields["content"] as? [[String: Any]] {
            for part in parts {
                if let text = part["text"] as? String, !text.isEmpty {
                    let hit = PulseUsageLedger.extractProbeReply(text)
                    if !hit.isEmpty { return hit }
                }
            }
        }
        return ""
    }
}

final class PulseLogDates {
    private let fractional: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f
    }()
    private let basic = ISO8601DateFormatter()

    func parse(_ raw: String) -> Date? {
        guard !raw.isEmpty else { return nil }
        return fractional.date(from: raw) ?? basic.date(from: raw)
    }

    func timestamp(in header: Data) -> Date? {
        let text = String(decoding: header, as: UTF8.self)
        guard let key = text.range(of: "\"timestamp\""),
              let start = text[key.upperBound...].firstIndex(of: "\"") else { return nil }
        let value = text[text.index(after: start)...]
        guard let end = value.firstIndex(of: "\"") else { return nil }
        return parse(String(value[..<end]))
    }

    func lifecycle(in header: Data, threadId: String) -> Bool? {
        let text = String(decoding: header, as: UTF8.self)
        guard text.contains("\"event_msg\""), text.contains("\"task_") ||
              text.contains("\"turn_aborted\"") || text.contains("\"turn_cancelled\"") else { return nil }
        if let obj = PulseJSON.parse(header), obj.string("type") == "event_msg", let p = obj.dict("payload") {
            let thread = p.string("thread_id")
            guard thread.isEmpty || thread.lowercased() == threadId else { return nil }
            switch p.string("type") {
            case "task_started": return true
            case "task_complete", "task_completed", "turn_aborted", "turn_cancelled", "task_cancelled": return false
            default: return nil
            }
        }
        // A completion event may include a whole answer after its type field.
        let pattern = #""payload"\s*:\s*\{\s*"type"\s*:\s*"(task_started|task_complete|task_completed|turn_aborted|turn_cancelled|task_cancelled)""#
        guard let marker = text.range(of: pattern, options: .regularExpression) else { return nil }
        return text[marker].contains("task_started")
    }
}

private struct StepTiming {
    let start: Date?
    var dispatch: Date?
    var first, response, tool: Date?
    var sawMessage = false, sawReasoning = false, sawTool = false
    var sawResponseItems = false, sawSubAgentActivity = false
    var attempted = false, invalidReasoning = false
    var reasoningMs = 0, lastReasoningEnd = 0, reasoningItems = 0
    var textItems = 0, textTokens = 0, textMs = 0, encryptedBytes = 0
    var detectedProbeReply = ""
    var responseModel = ""
    var incompleteReason = ""

    init(_ start: Date? = nil) { self.start = start; dispatch = start }

    mutating func advanceDispatch(_ date: Date) {
        guard !sawMessage, !sawReasoning, !sawTool, date > (dispatch ?? .distantPast) else { return }
        dispatch = date
    }

    mutating func acceptResponse(_ type: String, stamp: Date, assistant: Bool, bytes: Int,
                                 probeReply: String = "", itemModel: String = "",
                                 incomplete: String = "", active: Bool) {
        if !itemModel.isEmpty { responseModel = itemModel }
        if !incomplete.isEmpty { incompleteReason = incomplete }
        switch type {
        case "message":
            sawResponseItems = true
            if assistant {
                sawMessage = true
                if !probeReply.isEmpty { detectedProbeReply = probeReply }
            }
        case "reasoning":
            sawResponseItems = true
            sawReasoning = true
            reasoningItems += 1
            encryptedBytes += bytes
        case "agent_message":
            // Inbound multi-agent / subagent message injected into context, NOT assistant output.
            sawSubAgentActivity = true
            if active { advanceDispatch(stamp) }
        case "custom_tool_call_output", "function_call_output":
            if active { advanceDispatch(stamp) }
        default:
            if type.hasSuffix("_call") {
                sawResponseItems = true
                sawTool = true
                if tool == nil { tool = stamp }
            }
        }
    }

    mutating func acceptItem(_ payload: PulseJSON, item: PulseJSON, now: Date, active: Bool) {
        let kind = item.string("type")
        let startMs = payload.integer("started_at_ms")
        let endMs = payload.integer("completed_at_ms")
        let validEnd = endMs > 0 && endMs < 253_402_300_800_000
        if kind == "UserMessage" {
            if active {
                let when = validEnd ? Date(timeIntervalSince1970: Double(endMs) / 1000) : now
                advanceDispatch(when <= now.addingTimeInterval(1) ? when : now)
            }
            return
        }
        if kind == "SubAgentActivity" || kind == "CollabAgentToolCall" {
            sawSubAgentActivity = true
            return
        }
        guard kind == "Reasoning" || kind == "AgentMessage" else { return }
        let isText = kind == "AgentMessage"
        let tokens = payload.integer("content_token_count")
        if isText {
            sawMessage = true
            let reply = item.probeReply
            if !reply.isEmpty { detectedProbeReply = reply }
            guard tokens > 0 || (!payload.has("content_token_count") && item.hasText) else { return }
            textItems += 1
        } else {
            sawReasoning = true
        }
        guard startMs > 0, startMs < 253_402_300_800_000 else {
            if isText { attempted = true } else { invalidReasoning = true }
            return
        }
        let candidate = Date(timeIntervalSince1970: Double(startMs) / 1000)
        if isText && !attempted {
            attempted = true
            if let start, candidate > start, candidate <= now { first = candidate }
        }
        if let dispatch, candidate > dispatch, candidate <= now, candidate < (response ?? .distantFuture) {
            response = candidate
        }
        guard candidate <= now, candidate >= (dispatch ?? .distantPast),
              validEnd, endMs > startMs, Double(endMs) / 1000 <= now.timeIntervalSince1970 + 1 else {
            if !isText { invalidReasoning = true }
            return
        }
        if isText {
            if textItems == 1 { textMs = endMs - startMs; textTokens = tokens }
        } else if startMs < lastReasoningEnd {
            invalidReasoning = true
        } else {
            reasoningMs += endMs - startMs
            lastReasoningEnd = endMs
        }
    }

    private func validSpan(_ ms: Int, duration: Double) -> Bool {
        ms >= 250 && (duration <= 0 || Double(ms) <= duration * 1000 + 1000)
    }

    private func rate(_ tokens: Int, milliseconds: Int) -> Double {
        (Double(tokens) * 10_000 / Double(milliseconds)).rounded(.toNearestOrEven) / 10
    }

    func measure(_ call: inout PulseCall) {
        if let start, call.time > start {
            call.seconds = call.time.timeIntervalSince(start)
            if let first, first > start, first <= call.time {
                call.firstSeconds = first.timeIntervalSince(start)
            }
        }
        if let dispatch, dispatch < call.time {
            if let response, response > dispatch, response <= call.time {
                call.firstResponseSeconds = response.timeIntervalSince(dispatch)
            } else if let tool, tool > dispatch, tool <= call.time {
                call.firstResponseSeconds = tool.timeIntervalSince(dispatch)
                call.firstResponseFromTool = true
            }
        }
        if call.firstSeconds == 0 {
            if sawMessage { call.firstLabel = "缺计时" }
            else if sawTool { call.firstLabel = "工具" }
            else if call.output > 0 && call.output == call.reasoning { call.firstLabel = "思考" }
            else { call.firstLabel = "—" }
        }
        if !invalidReasoning && validSpan(reasoningMs, duration: call.seconds) {
            call.localThinkingMs = reasoningMs
            if call.reasoning >= 64 {
                call.localReasoningTokPerSec = rate(call.reasoning, milliseconds: reasoningMs)
            }
        }
        // Commentary AgentMessage spans on tool steps carry isolated [started_at_ms, completed_at_ms]
        // and content_token_count, safely measuring text stream rate even when sawTool == true.
        if textItems == 1 && textTokens >= 80 && textTokens <= call.output - call.reasoning &&
            validSpan(textMs, duration: call.seconds) {
            call.localStreamSpanMs = textMs
            call.localStreamTokens = textTokens
            call.localStreamTokPerSec = rate(textTokens, milliseconds: textMs)
        }
        call.encryptedReasoningBytes = encryptedBytes
        call.sawToolCall = sawTool
        call.sawResponseItems = sawResponseItems
        call.sawSubAgentActivity = sawSubAgentActivity
        call.reasoningItemCount = reasoningItems
        if !detectedProbeReply.isEmpty { call.detectedProbeReply = detectedProbeReply }
        if call.responseModel.isEmpty && !responseModel.isEmpty { call.responseModel = responseModel }
        if call.incompleteReason.isEmpty && !incompleteReason.isEmpty { call.incompleteReason = incompleteReason }
    }
}

final class PulseUsageLedger {
    static let maxStepTokens = 1_000_000_000

    private static func saturatingAdd(_ lhs: Int, _ rhs: Int) -> Int {
        let a = max(0, lhs)
        let b = max(0, rhs)
        if a >= Int.max - b { return Int.max / 2 }
        return a + b
    }

    /// Extracts a strictly sanitized digits-only Blind Probe v2 tuple (`\d{6}(?:\s+-?\d+){6}`, max 96 ASCII chars).
    /// Zero natural-language characters can ever pass through this extractor.
    static func extractProbeReply(_ raw: String) -> String {
        guard !raw.isEmpty else { return "" }
        let slice = raw.utf8.count > 16_384 ? String(decoding: raw.utf8.prefix(16_384), as: UTF8.self) : raw
        for rawLine in slice.split(whereSeparator: { $0.isNewline }) {
            var line = rawLine.trimmingCharacters(in: .whitespaces)
            if line.count > 2 && line.first == "`" && line.last == "`" {
                line = String(line.dropFirst().dropLast()).trimmingCharacters(in: .whitespaces)
            }
            let tokens = line.split(whereSeparator: { $0 == " " || $0 == "\t" })
            guard tokens.count == 7 else { continue }
            let code = tokens[0]
            guard code.utf8.count == 6, code.utf8.allSatisfy({ (48...57).contains($0) }) else { continue }
            var valid = true
            for answer in tokens.dropFirst() {
                let bytes = Array(answer.utf8)
                guard !bytes.isEmpty, bytes.count <= 12 else { valid = false; break }
                let start = bytes[0] == 45 ? 1 : 0 // '-'
                guard bytes.count > start,
                      bytes[start...].allSatisfy({ (48...57).contains($0) }),
                      Int(answer) != nil else {
                    valid = false
                    break
                }
            }
            guard valid else { continue }
            let normalized = tokens.joined(separator: " ")
            if normalized.utf8.count <= 96 {
                return normalized
            }
        }
        return ""
    }

    let threadId: String
    private let dates: PulseLogDates
    private var localAuthProviders: Set<String>
    private(set) var calls: [PulseCall] = []
    private(set) var requestedModel = ""
    private var lastResponseModel = ""
    var model: String { !requestedModel.isEmpty ? requestedModel : lastResponseModel }
    private(set) var turn = ""
    private(set) var provider: String
    private(set) var active = false, incomplete = false
    private(set) var updated = Date.distantPast
    private(set) var limit = 0
    private(set) var startedTurn = "", activeModel = ""
    private(set) var activeStart = Date.distantPast

    private var tier = "", effort = "", plan = ""
    private var generatedTurn = false, pendingCompaction = false
    private var responseIds = Set<String>()
    private var lastTotal = 0
    private var turnReasoningSum = 0
    private var turnEncryptedBytesSum = 0
    private var timing = StepTiming()
    private var legacyTiming: StepTiming?
    private var inherited = false
    private var authoritativeInTurn = false

    init(threadId: String, provider: String, dates: PulseLogDates, localAuthProviders: Set<String> = []) {
        self.threadId = threadId
        self.provider = provider
        self.dates = dates
        self.localAuthProviders = localAuthProviders
    }

    func setLocalAuthProviders(_ updated: Set<String>) {
        guard localAuthProviders != updated else { return }
        localAuthProviders = updated
        for i in calls.indices {
            calls[i].customProvider = PulseLogReader.isCustomProvider(calls[i].provider, localAuthProviders: updated)
        }
    }

    private func switchProviderIfNeeded(_ raw: String) {
        let source = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !source.isEmpty, source.lowercased() != provider.lowercased() else { return }
        provider = source
        plan = ""
        tier = ""
        effort = ""
        activeModel = ""
    }

    func accept(_ line: Data, truncated: Bool) {
        let head = String(decoding: line.prefix(1024), as: UTF8.self)
        // Avoid decoding tool results and large context snapshots. A scoped
        // result still goes through the normal identity checks below.
        if head.contains("\"response_item\""), !head.contains("\"thread_id\""), !head.contains("\"turn_id\""),
           head.contains("_call_output\""),
           head.range(of: #""payload"\s*:\s*\{\s*"type"\s*:\s*"(function_call_output|custom_tool_call_output)""#,
                      options: .regularExpression) != nil,
           let now = dates.timestamp(in: line.prefix(1024)) {
            if active { timing.advanceDispatch(now) }
            return
        }
        if truncated {
            if head.contains("\"token_usage_record\"") || head.contains("\"token_count\"") { incomplete = true }
            return
        }
        if head.contains("\"event_msg\"") {
            let events = ["\"token_count\"", "\"item_completed\"", "\"task_", "\"turn_aborted\"",
                          "\"turn_cancelled\"", "\"thread_settings_applied\""]
            if !events.contains(where: { head.contains($0) }) { return }
        } else if !head.contains("\"token_usage_record\"") && !head.contains("\"turn_context\"") &&
                    !head.contains("\"response_item\"") && !head.contains("\"compacted\"") {
            return
        }
        guard let row = PulseJSON.parse(line), let p = row.dict("payload"),
              let now = dates.parse(row.string("timestamp")) else {
            if head.contains("\"token_usage_record\"") || head.contains("\"token_count\"") { incomplete = true }
            return
        }
        let kind = row.string("type")
        let thread = p.string("thread_id").lowercased()
        if !thread.isEmpty && thread != threadId {
            // Cloned conversations can include an inherited record immediately
            // followed by a legacy checkpoint without its own thread ID.
            if kind == "token_usage_record" {
                inherited = true
                timing = StepTiming()
                legacyTiming = nil
            }
            return
        }
        let response = p.string("response_id")
        if kind == "token_usage_record", !response.isEmpty, responseIds.contains(response) { return }
        updated = max(now, updated)
        let event = p.string("type")
        let id = p.string("turn_id")
        let sameTurn = generatedTurn || id.isEmpty || turn.isEmpty || id == turn
        switch kind {
        case "turn_context":
            if !sameTurn {
                timing = StepTiming()
                legacyTiming = nil
                authoritativeInTurn = false
                turnReasoningSum = 0
                turnEncryptedBytesSum = 0
            }
            switchProviderIfNeeded(p.string("model_provider"))
            let currentModel = p.string("model").trimmingCharacters(in: .whitespacesAndNewlines)
            if !currentModel.isEmpty { requestedModel = currentModel }
            applySettings(p, reasoningKey: "effort")
            if !id.isEmpty { turn = id; generatedTurn = false }
            if active, !startedTurn.isEmpty, id == startedTurn, !currentModel.isEmpty { activeModel = currentModel }
        case "token_usage_record":
            if !sameTurn {
                timing = StepTiming()
                legacyTiming = nil
                authoritativeInTurn = false
                turnReasoningSum = 0
                turnEncryptedBytesSum = 0
            }
            switchProviderIfNeeded(p.string("model_provider"))
            if !id.isEmpty { turn = id; generatedTurn = false }
            let respModelRaw = p.string("response_model").trimmingCharacters(in: .whitespacesAndNewlines)
            let recordModelRaw = p.string("model").trimmingCharacters(in: .whitespacesAndNewlines)
            let respModel = !respModelRaw.isEmpty ? respModelRaw : recordModelRaw
            if !respModel.isEmpty { lastResponseModel = respModel }
            if active, !startedTurn.isEmpty, id == startedTurn, activeModel.isEmpty, !respModel.isEmpty {
                activeModel = respModel
            }
            inherited = false
            authoritative(p, response: response, responseModel: respModel, now: now)
        case "response_item" where sameTurn:
            let bytes = event == "reasoning" ? p.string("encrypted_content").utf8.count : 0
            let isAssistant = p.string("role") == "assistant"
            let probeReply = (event == "message" && isAssistant) ? p.probeReply : ""
            let itemModel = p.string("model").trimmingCharacters(in: .whitespacesAndNewlines)
            var reason = p.dict("incomplete_details")?.string("reason").trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            if reason.isEmpty && p.string("status") == "incomplete" { reason = "incomplete" }
            timing.acceptResponse(event, stamp: now, assistant: isAssistant, bytes: bytes,
                                  probeReply: probeReply, itemModel: itemModel, incomplete: reason, active: active)
        case "compacted" where sameTurn:
            pendingCompaction = true
        case "event_msg":
            guard event == "task_started" || sameTurn else { return }
            switch event {
            case "task_started":
                active = true
                inherited = false
                authoritativeInTurn = false
                turnReasoningSum = 0
                turnEncryptedBytesSum = 0
                timing = StepTiming(now)
                legacyTiming = nil
                startedTurn = id
                generatedTurn = id.isEmpty
                turn = generatedTurn ? String(Int64((now.timeIntervalSince1970 * 1000).rounded())) : id
                activeStart = now
                activeModel = p.string("model").trimmingCharacters(in: .whitespacesAndNewlines)
                if !activeModel.isEmpty { requestedModel = activeModel }
                if p.integer("model_context_window") > 0 { limit = p.integer("model_context_window") }
            case "task_complete", "task_completed", "turn_aborted", "turn_cancelled", "task_cancelled":
                if event == "task_complete" || event == "task_completed" {
                    let reply = Self.extractProbeReply(p.string("last_agent_message"))
                    if !reply.isEmpty, let idx = calls.indices.last,
                       calls[idx].turn == turn,
                       calls[idx].provider.lowercased() == provider.lowercased(),
                       calls[idx].detectedProbeReply.isEmpty {
                        calls[idx].detectedProbeReply = reply
                    }
                }
                active = false
                timing = StepTiming()
            case "thread_settings_applied":
                if let settings = p.dict("thread_settings") {
                    let providerId = settings.string("model_provider_id").trimmingCharacters(in: .whitespacesAndNewlines)
                    let fallbackProvider = settings.string("model_provider").trimmingCharacters(in: .whitespacesAndNewlines)
                    switchProviderIfNeeded(!providerId.isEmpty ? providerId : fallbackProvider)
                    applySettings(settings, reasoningKey: "reasoning_effort")
                    let settingsModel = settings.string("model").trimmingCharacters(in: .whitespacesAndNewlines)
                    if !settingsModel.isEmpty {
                        requestedModel = settingsModel
                        if active, !startedTurn.isEmpty, (id.isEmpty || id == startedTurn) {
                            activeModel = settingsModel
                        }
                    }
                }
            case "item_completed":
                if let item = p.dict("item") {
                    if item.string("type") == "ContextCompaction" { pendingCompaction = true }
                    timing.acceptItem(p, item: item, now: now, active: active)
                }
            case "token_count" where !inherited:
                let source = p.string("model_provider")
                guard source.isEmpty || source.lowercased() == provider.lowercased() else { return }
                checkpoint(p, response: response, now: now)
            default: break
            }
        default: break
        }
    }

    private func applySettings(_ p: PulseJSON, reasoningKey: String) {
        if p.has("service_tier") { tier = p.string("service_tier").trimmingCharacters(in: .whitespaces).lowercased() }
        if p.has(reasoningKey) { effort = p.string(reasoningKey).trimmingCharacters(in: .whitespaces).lowercased() }
    }

    private func authoritative(_ p: PulseJSON, response: String, responseModel: String, now: Date) {
        guard let usage = p.dict("usage") else { incomplete = true; timing = StepTiming(now); return }
        let total = p.dict("thread_token_usage")?.integer("total_tokens") ?? 0
        let rawTurnRsn = p.dict("turn_token_usage")?.integer("reasoning_output_tokens") ?? 0
        let turnRsn = (0...Self.maxStepTokens).contains(rawTurnRsn) ? rawTurnRsn : 0
        let topTier = p.string("service_tier").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let usageTier = usage.string("service_tier").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let reportedTier = !topTier.isEmpty ? topTier : usageTier
        var reason = p.dict("incomplete_details")?.string("reason").trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        if reason.isEmpty && p.string("status") == "incomplete" { reason = "incomplete" }
        if !response.isEmpty { responseIds.insert(response) }
        var used: Double?
        if let tail = calls.last, tail.turn == turn, tail.provider == provider {
            let match = total > 0 && total == lastTotal
            let sameSample = tail.time == now && tail.input == usage.integer("input_tokens") &&
                tail.output == usage.integer("output_tokens") && (total == 0 || lastTotal == 0)
            if let prior = legacyTiming, match || sameSample {
                // Same usage in reverse order. Preserve measured timing and
                // the matching quota, then replace the fallback with the final record.
                timing = prior
                used = tail.primaryUsedPct
                pendingCompaction = pendingCompaction || tail.contextCompacted
                turnReasoningSum = max(0, turnReasoningSum - tail.reasoning)
                turnEncryptedBytesSum = max(0, turnEncryptedBytesSum - tail.encryptedReasoningBytes)
                calls.removeLast()
            } else if response.isEmpty && (match || sameSample) {
                return
            }
        }
        authoritativeInTurn = true
        append(usage, time: now, response: response, responseModel: responseModel,
               reportedTier: reportedTier, incompleteReason: reason,
               turnUsageReasoning: turnRsn, total: total, used: used, legacy: false)
    }

    private func checkpoint(_ p: PulseJSON, response: String, now: Date) {
        let info = p.dict("info")
        let total = info?.dict("total_token_usage")?.integer("total_tokens") ?? 0
        let limits = p.dict("rate_limits")
        let name = limits?.string("plan_type").trimmingCharacters(in: .whitespaces) ?? ""
        var used: Double?
        if let pct = limits?.dict("primary")?.number("used_percent"), (0...100).contains(pct) {
            used = (pct * 10).rounded(.toNearestOrEven) / 10
        }
        if let context = info?.integer("model_context_window"), context > 0 { limit = context }
        if !authoritativeInTurn, let usage = info?.dict("last_token_usage"),
           usage.integer("input_tokens") > 0 || usage.integer("output_tokens") > 0,
           total == 0 || total != lastTotal, response.isEmpty || !responseIds.contains(response) {
            if total == 0, let tail = calls.last, tail.time == now, tail.turn == turn,
               tail.input == usage.integer("input_tokens"), tail.output == usage.integer("output_tokens") { return }
            if !name.isEmpty { plan = name }
            let infoModel = info?.string("model").trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            let infoTier = info?.string("service_tier").trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
            append(usage, time: now, response: "", responseModel: infoModel,
                   reportedTier: infoTier, incompleteReason: "",
                   turnUsageReasoning: 0, total: total, used: used, legacy: true)
            return
        }
        guard !name.isEmpty || used != nil else { return }
        guard let tail = calls.last, !response.isEmpty || total > 0 else {
            if !name.isEmpty { plan = name }
            return
        }
        // Only a specific response or its cumulative-token checkpoint can
        // receive a quota observation. Do not carry a percentage into later steps.
        guard tail.provider == provider, tail.turn == turn,
              response.isEmpty || tail.responseId == response, total <= 0 || total == lastTotal,
              (0...5).contains(now.timeIntervalSince(tail.time)) else { return }
        let i = calls.count - 1
        if !name.isEmpty {
            plan = name
            if tail.planType.lowercased() != name.lowercased() {
                calls[i].planType = name
                calls[i].primaryUsedPct = nil
            }
        }
        if let used { calls[i].primaryUsedPct = used }
    }

    private func append(_ usage: PulseJSON, time: Date, response: String, responseModel: String,
                        reportedTier: String, incompleteReason: String,
                        turnUsageReasoning: Int, total: Int, used: Double?, legacy: Bool) {
        let input = usage.integer("input_tokens")
        let output = usage.integer("output_tokens")
        guard input >= 0, output >= 0, input > 0 || output > 0,
              input <= Self.maxStepTokens, output <= Self.maxStepTokens else {
            if input != 0 || output != 0 { incomplete = true }
            timing = StepTiming(time)
            return
        }
        let cached = min(input, max(0, usage.integer("cached_input_tokens")))
        let reasoning = min(output, max(0, usage.integer("reasoning_output_tokens")))
        if cached != usage.integer("cached_input_tokens") || reasoning != usage.integer("reasoning_output_tokens") {
            incomplete = true
        }
        let effectiveDisplayModel = !requestedModel.isEmpty ? requestedModel : (!responseModel.isEmpty ? responseModel : "未知")
        var call = PulseCall(id: calls.count + 1, model: effectiveDisplayModel, turn: turn,
                             time: time, input: input, cached: cached, output: output, reasoning: reasoning,
                             seconds: 0, firstSeconds: 0)
        call.requestedModel = requestedModel
        call.responseModel = responseModel
        call.threadId = threadId
        call.responseId = response
        call.provider = provider
        call.customProvider = PulseLogReader.isCustomProvider(provider, localAuthProviders: localAuthProviders)
        call.serviceTier = tier
        call.reportedServiceTier = reportedTier
        call.effort = effort
        call.planType = plan
        call.incompleteReason = incompleteReason
        call.primaryUsedPct = used
        call.contextCompacted = pendingCompaction
        call.cacheWrite = min(input - cached, max(0, usage.integer("cache_write_input_tokens")))
        timing.measure(&call)
        turnReasoningSum = Self.saturatingAdd(turnReasoningSum, call.reasoning)
        turnEncryptedBytesSum = Self.saturatingAdd(turnEncryptedBytesSum, call.encryptedReasoningBytes)
        call.turnReasoningTokens = max(turnReasoningSum, turnUsageReasoning)
        call.turnEncryptedReasoningBytes = turnEncryptedBytesSum
        calls.append(call)
        if active && turn == startedTurn { activeStart = time }
        pendingCompaction = false
        lastTotal = total
        legacyTiming = legacy ? timing : nil
        timing = StepTiming(time)
    }
}
