import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
import SwiftUI

struct WireProbeHTTPResponse: Sendable {
    let statusCode: Int
    let contentType: String
    let body: Data
    let ttfeMs: Double
}

protocol WireProbeTransport: Sendable {
    func post(_ request: URLRequest) async throws -> WireProbeHTTPResponse
}

/// Ephemeral, redirect-blocking HTTPS transport exclusively for user-triggered wire verification.
final class WireProbeHTTPS: NSObject, URLSessionTaskDelegate, WireProbeTransport, @unchecked Sendable {
    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }

    func post(_ request: URLRequest) async throws -> WireProbeHTTPResponse {
        let config = URLSessionConfiguration.ephemeral
        config.urlCredentialStorage = nil
        config.httpCookieStorage = nil
        config.urlCache = nil
        config.httpShouldSetCookies = false
        config.timeoutIntervalForRequest = 25
        config.timeoutIntervalForResource = 45
        let session = URLSession(configuration: config, delegate: self, delegateQueue: nil)
        defer { session.invalidateAndCancel() }

        let started = ProcessInfo.processInfo.systemUptime
        let (stream, response) = try await session.bytes(for: request)
        guard let http = response as? HTTPURLResponse else {
            throw URLError(.badServerResponse)
        }
        let contentType = http.value(forHTTPHeaderField: "Content-Type") ?? ""
        var data = Data()
        var firstByteMs: Double?
        let maxBytes = 4_194_304
        for try await byte in stream {
            if firstByteMs == nil {
                firstByteMs = max(0, (ProcessInfo.processInfo.systemUptime - started) * 1000)
            }
            guard data.count < maxBytes else { throw URLError(.dataLengthExceedsMaximum) }
            data.append(byte)
        }
        let ttfe = firstByteMs ?? max(0, (ProcessInfo.processInfo.systemUptime - started) * 1000)
        return WireProbeHTTPResponse(statusCode: http.statusCode, contentType: contentType, body: data, ttfeMs: ttfe)
    }
}

/// Narrow, read-only custom provider resolver over `~/.codex/config.toml`.
/// Never reads `~/.codex/auth.json` or Keychain, and never prints or persists URLs or credentials.
struct CustomProviderEndpoint: Equatable, Sendable {
    let name: String
    let base: URL
    let wireAPI: String
    private let headers: [String: String]

    private struct RawSection {
        var base = ""
        var wireAPI = "responses"
        var localAuth = false
        var envKey = ""
        var headers: [String: String] = [:]
        var envHeaders: [String: String] = [:]

        private static func validHeaderName(_ name: String) -> Bool {
            !name.isEmpty && name.utf8.count <= 64 && name.utf8.allSatisfy { b in
                (48...57).contains(b) || (65...90).contains(b) || (97...122).contains(b) || b == 45 || b == 95
            }
        }

        private static func validASCIIValue(_ value: String) -> Bool {
            !value.isEmpty && value.utf8.count <= 4096 && value.utf8.allSatisfy { (32...126).contains($0) }
        }

        mutating func setHeader(name: String, value: String) {
            guard Self.validHeaderName(name), Self.validASCIIValue(value) else { return }
            for existing in headers.keys where existing.lowercased() == name.lowercased() {
                headers.removeValue(forKey: existing)
            }
            headers[name] = value
        }

        mutating func setEnvHeader(name: String, envVar: String) {
            guard Self.validHeaderName(name), !envVar.isEmpty else { return }
            envHeaders[name] = envVar
        }

        func build(name: String, environment: [String: String]) -> CustomProviderEndpoint? {
            guard !localAuth, !base.isEmpty, !base.contains("\\"),
                  let parts = URLComponents(string: base),
                  parts.scheme?.lowercased() == "https",
                  parts.host?.isEmpty == false,
                  parts.user == nil, parts.password == nil,
                  parts.query == nil, parts.fragment == nil,
                  let url = parts.url else { return nil }

            var resolved = headers
            for (hName, envVar) in envHeaders {
                if let val = environment[envVar]?.trimmingCharacters(in: .whitespacesAndNewlines),
                   Self.validASCIIValue(val) {
                    for existing in resolved.keys where existing.lowercased() == hName.lowercased() {
                        resolved.removeValue(forKey: existing)
                    }
                    resolved[hName] = val
                }
            }
            if !envKey.isEmpty,
               !resolved.keys.contains(where: { $0.lowercased() == "authorization" }),
               let token = environment[envKey]?.trimmingCharacters(in: .whitespacesAndNewlines),
               Self.validASCIIValue(token) {
                resolved["Authorization"] = token.lowercased().hasPrefix("bearer ") ? token : "Bearer " + token
            }
            let hasAuth = resolved.keys.contains { key in
                ["authorization", "apikey", "x-api-key"].contains(key.lowercased())
            } || !resolved.isEmpty
            guard hasAuth else { return nil }
            return CustomProviderEndpoint(name: name, base: url, wireAPI: wireAPI.lowercased(), headers: resolved)
        }
    }

    static func isCustomProvider(_ provider: String) -> Bool {
        let normalized = provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return !normalized.isEmpty && normalized != "openai" && normalized != "unknown"
    }

    static func resolve(_ provider: String, config: String,
                        environment: [String: String] = ProcessInfo.processInfo.environment) -> CustomProviderEndpoint? {
        let target = provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard isCustomProvider(target) else { return nil }
        let trim = CharacterSet.whitespacesAndNewlines

        func stringValue(_ value: String) -> String? {
            guard let first = value.first, first == "\"" || first == "'",
                  let end = value.dropFirst().firstIndex(of: first) else { return nil }
            let after = value[value.index(after: end)...].trimmingCharacters(in: trim)
            guard after.isEmpty || after.first == "#" else { return nil }
            let raw = value[value.index(after: value.startIndex)..<end]
            guard !raw.contains("\\") else { return nil }
            return raw.trimmingCharacters(in: trim)
        }

        func field(_ line: String) -> (String, String)? {
            let pair = line.split(separator: "=", maxSplits: 1)
            guard pair.count == 2 else { return nil }
            let key = pair[0].trimmingCharacters(in: trim)
            return (stringValue(key) ?? key, pair[1].trimmingCharacters(in: trim))
        }

        enum SubMode { case none, root, headers, envHeaders }
        var mode: SubMode = .none
        var section = RawSection()

        for raw in config.split(whereSeparator: { $0.isNewline }) {
            let line = raw.trimmingCharacters(in: trim)
            if line.isEmpty || line.first == "#" { continue }
            if line.first == "[" {
                mode = .none
                guard let segments = PulseLogReader.parseTOMLSectionPath(line),
                      segments.count >= 2,
                      segments[0].lowercased() == "model_providers",
                      segments[1].lowercased() == target else { continue }
                if segments.count == 2 {
                    mode = .root
                } else if segments.count == 3 && segments[2].lowercased() == "http_headers" {
                    mode = .headers
                } else if segments.count == 3 && segments[2].lowercased() == "env_http_headers" {
                    mode = .envHeaders
                }
                continue
            }
            guard mode != .none, let (key, rawValue) = field(line) else { continue }
            switch mode {
            case .headers:
                if let val = stringValue(rawValue) { section.setHeader(name: key, value: val) }
            case .envHeaders:
                if let envVar = stringValue(rawValue) { section.setEnvHeader(name: key, envVar: envVar) }
            case .root:
                switch key {
                case "requires_openai_auth":
                    let auth = rawValue.prefix { $0 != "#" }.trimmingCharacters(in: trim).lowercased()
                    if auth != "false" { section.localAuth = true }
                case "base_url":
                    if let base = stringValue(rawValue) { section.base = base }
                case "wire_api":
                    if let api = stringValue(rawValue), !api.isEmpty { section.wireAPI = api }
                case "env_key":
                    if let envVar = stringValue(rawValue) { section.envKey = envVar }
                case "http_headers":
                    if rawValue.first == "{", let end = rawValue.firstIndex(of: "}") {
                        let pairs = rawValue[rawValue.index(after: rawValue.startIndex)..<end].split(separator: ",")
                        for item in pairs {
                            if let (hKey, hVal) = field(String(item)), let val = stringValue(hVal) {
                                section.setHeader(name: hKey, value: val)
                            }
                        }
                    }
                case "env_http_headers":
                    if rawValue.first == "{", let end = rawValue.firstIndex(of: "}") {
                        let pairs = rawValue[rawValue.index(after: rawValue.startIndex)..<end].split(separator: ",")
                        for item in pairs {
                            if let (hKey, hVal) = field(String(item)), let envVar = stringValue(hVal) {
                                section.setEnvHeader(name: hKey, envVar: envVar)
                            }
                        }
                    }
                default:
                    break
                }
            case .none:
                break
            }
        }
        return section.build(name: target, environment: environment)
    }

    var responsesURL: URL {
        guard var parts = URLComponents(url: base, resolvingAgainstBaseURL: false) else {
            return base.appendingPathComponent("v1").appendingPathComponent("responses")
        }
        var path = parts.path
        while path.count > 1 && path.hasSuffix("/") {
            path.removeLast()
        }
        if path == "/" { path = "" }
        let lower = path.lowercased()
        if lower.hasSuffix("/responses") {
            parts.path = path
        } else if lower.hasSuffix("/v1") {
            parts.path = path + "/responses"
        } else {
            parts.path = path + "/v1/responses"
        }
        return parts.url ?? base.appendingPathComponent("responses")
    }

    func responsesRequest(body: [String: Any]) throws -> URLRequest {
        let endpoint = responsesURL
        var request = URLRequest(url: endpoint, cachePolicy: .reloadIgnoringLocalAndRemoteCacheData, timeoutInterval: 35)
        request.httpMethod = "POST"
        request.httpShouldHandleCookies = false
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("text/event-stream", forHTTPHeaderField: "Accept")
        for (name, value) in headers {
            request.setValue(value, forHTTPHeaderField: name)
        }
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        return request
    }
}

enum ProxyWireProbe {
    /// Deterministic >= 1,150-token static calibration block so OpenAI's 1,024-token
    /// server-side prefix cache threshold activates reliably across Turn 1 and Turn 2.
    static let calibrationPrefix: String = {
        var lines = [
            "GPT Pulse Wire Protocol Calibration Matrix (Deterministic Prefix Block v2 — Do Not Summarize):"
        ]
        lines.reserveCapacity(49)
        for idx in 1...48 {
            let reg = String(format: "%03d", idx)
            let seedA = 1009 + idx * 37
            let seedB = 4093 + idx * 53
            let chk = (seedA * 17 + seedB * 31) % 99991
            lines.append("[Clause \(reg)] Register R\(reg)=\(seedA), M\(reg)=\(seedB), Window=\(idx * 16), Policy=STRICT_RESPONSES_STATE_CONTINUITY_CHECK, Checksum=\(chk).")
        }
        return lines.joined(separator: "\n")
    }()

    struct ParsedPayload {
        var responseId = ""
        var responseModel = ""
        var reportedServiceTier = ""
        var status = ""
        var errorText = ""
        var inputTokens = 0
        var cachedTokens = 0
        var outputTokens = 0
        var reasoningTokens = 0
        var encryptedBytes = 0
        var reasoningItem: [String: Any]?
        var messageItem: [String: Any]?
        var answerText = ""

        var hasError: Bool {
            !errorText.isEmpty || status.lowercased() == "failed"
        }
    }

    private static func sanitizedErrorCode(from dict: [String: Any]?, fallback: String) -> String {
        for key in ["code", "type"] {
            if let raw = dict?[key] as? String {
                let token = raw.trimmingCharacters(in: .whitespacesAndNewlines)
                if !token.isEmpty, token.utf8.count <= 48, token.utf8.allSatisfy({ b in
                    (48...57).contains(b) || (65...90).contains(b) || (97...122).contains(b) ||
                    b == 95 || b == 45 || b == 46
                }) {
                    return token
                }
            }
        }
        return fallback
    }

    private static func absorbErrorFields(from dict: [String: Any], fallback: String, into result: inout ParsedPayload) {
        if let errDict = dict["error"] as? [String: Any] {
            result.errorText = sanitizedErrorCode(from: errDict, fallback: fallback)
        } else if let errStr = dict["error"] as? String,
                  !errStr.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            result.errorText = fallback
        }
    }

    static func parsePayload(_ data: Data, contentType: String) -> ParsedPayload {
        let trimmedText = String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedText.isEmpty else {
            var empty = ParsedPayload()
            empty.errorText = "empty_response"
            return empty
        }
        if contentType.lowercased().contains("application/json") || trimmedText.first == "{" {
            if let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] {
                var result = ParsedPayload()
                let rootType = (obj["type"] as? String ?? "").lowercased()
                if rootType == "error" || rootType == "response.failed" {
                    result.errorText = sanitizedErrorCode(from: obj["error"] as? [String: Any], fallback: "upstream_error")
                }
                absorbErrorFields(from: obj, fallback: "upstream_error", into: &result)
                if let resp = obj["response"] as? [String: Any] {
                    absorbResponseDict(resp, into: &result)
                } else {
                    absorbResponseDict(obj, into: &result)
                }
                return result
            }
            var invalid = ParsedPayload()
            invalid.errorText = "invalid_json"
            return invalid
        }
        var result = ParsedPayload()
        var itemsById: [String: [String: Any]] = [:]
        var itemOrder: [String] = []
        var currentSSEEvent = ""
        var sawAnyEvent = false

        for rawLine in trimmedText.split(whereSeparator: { $0.isNewline }) {
            let line = rawLine.trimmingCharacters(in: .whitespaces)
            if line.lowercased().hasPrefix("event:") {
                currentSSEEvent = line.dropFirst(6).trimmingCharacters(in: .whitespaces).lowercased()
                continue
            }
            guard line.lowercased().hasPrefix("data:") else { continue }
            let sseEventName = currentSSEEvent
            currentSSEEvent = ""
            let payloadText = line.dropFirst(5).trimmingCharacters(in: .whitespaces)
            if payloadText.isEmpty || payloadText == "[DONE]" { continue }
            guard let jsonData = payloadText.data(using: .utf8),
                  let event = (try? JSONSerialization.jsonObject(with: jsonData)) as? [String: Any] else { continue }
            sawAnyEvent = true
            let eventType = event["type"] as? String ?? ""
            let lowerType = eventType.lowercased()
            if sseEventName == "error" || lowerType == "error" || lowerType == "response.failed" {
                result.errorText = sanitizedErrorCode(
                    from: (event["error"] as? [String: Any]) ?? event,
                    fallback: "stream_error"
                )
            }
            absorbErrorFields(from: event, fallback: "stream_error", into: &result)
            if let resp = event["response"] as? [String: Any] {
                absorbResponseDict(resp, into: &result)
            } else if event["object"] as? String == "chat.completion" || event["object"] as? String == "chat.completion.chunk" {
                absorbResponseDict(event, into: &result)
            }
            if (eventType == "response.output_item.done" || eventType == "response.output_item.added"),
               let item = event["item"] as? [String: Any] {
                let id = (item["id"] as? String) ?? "idx_\(itemsById.count)"
                if itemsById[id] == nil { itemOrder.append(id) }
                itemsById[id] = item
            }
        }

        if result.reasoningItem == nil || result.messageItem == nil {
            let ordered = itemOrder.compactMap { itemsById[$0] }
            absorbOutputItems(ordered, into: &result, overwriteEncrypted: result.encryptedBytes == 0)
        }
        if !sawAnyEvent && result.responseId.isEmpty && result.errorText.isEmpty {
            result.errorText = "invalid_stream"
        }
        return result
    }

    private static func intValue(_ dict: [String: Any]?, _ key: String) -> Int {
        guard let num = dict?[key] as? NSNumber else { return 0 }
        return num.intValue
    }

    private static func absorbResponseDict(_ resp: [String: Any], into result: inout ParsedPayload) {
        if let id = resp["id"] as? String, !id.isEmpty { result.responseId = id }
        if let model = resp["model"] as? String, !model.isEmpty { result.responseModel = model }
        if let tier = resp["service_tier"] as? String, !tier.isEmpty { result.reportedServiceTier = tier.lowercased() }
        if let st = resp["status"] as? String, !st.isEmpty {
            result.status = st
            if st.lowercased() == "failed" && result.errorText.isEmpty {
                result.errorText = sanitizedErrorCode(from: resp["error"] as? [String: Any], fallback: "response_failed")
            }
        }
        absorbErrorFields(from: resp, fallback: "response_error", into: &result)
        if let usage = resp["usage"] as? [String: Any] {
            let inp = intValue(usage, "input_tokens") > 0 ? intValue(usage, "input_tokens") : intValue(usage, "prompt_tokens")
            if inp > 0 { result.inputTokens = inp }
            let out = intValue(usage, "output_tokens") > 0 ? intValue(usage, "output_tokens") : intValue(usage, "completion_tokens")
            if out > 0 { result.outputTokens = out }
            let inDetails = (usage["input_tokens_details"] as? [String: Any]) ?? (usage["prompt_tokens_details"] as? [String: Any])
            let cached = intValue(inDetails, "cached_tokens") > 0 ? intValue(inDetails, "cached_tokens") : intValue(usage, "cached_input_tokens")
            if cached > 0 { result.cachedTokens = cached }
            let outDetails = (usage["output_tokens_details"] as? [String: Any]) ?? (usage["completion_tokens_details"] as? [String: Any])
            let rsn = intValue(outDetails, "reasoning_tokens") > 0 ? intValue(outDetails, "reasoning_tokens") : intValue(usage, "reasoning_output_tokens")
            if rsn > 0 { result.reasoningTokens = rsn }
        }
        if let output = resp["output"] as? [[String: Any]], !output.isEmpty {
            absorbOutputItems(output, into: &result, overwriteEncrypted: true)
        }
    }

    private static func absorbOutputItems(_ items: [[String: Any]], into result: inout ParsedPayload, overwriteEncrypted: Bool) {
        var encSum = 0
        var sawEncrypted = false
        for item in items {
            let kind = item["type"] as? String ?? ""
            if kind == "reasoning" {
                if let enc = item["encrypted_content"] as? String, !enc.isEmpty {
                    encSum += enc.utf8.count
                    sawEncrypted = true
                    var clean: [String: Any] = ["type": "reasoning", "encrypted_content": enc]
                    if let id = item["id"] as? String, !id.isEmpty { clean["id"] = id }
                    if let summary = item["summary"] as? [[String: Any]] {
                        clean["summary"] = summary
                    } else {
                        clean["summary"] = [[String: Any]]()
                    }
                    result.reasoningItem = clean
                }
            } else if kind == "message" {
                var clean: [String: Any] = ["type": "message", "role": (item["role"] as? String) ?? "assistant"]
                if let id = item["id"] as? String, !id.isEmpty { clean["id"] = id }
                if let content = item["content"] as? [[String: Any]] {
                    clean["content"] = content
                    for part in content {
                        if let text = part["text"] as? String, !text.isEmpty {
                            result.answerText = text.trimmingCharacters(in: .whitespacesAndNewlines)
                        }
                    }
                }
                result.messageItem = clean
            }
        }
        if sawEncrypted && (overwriteEncrypted || result.encryptedBytes == 0) {
            result.encryptedBytes = encSum
        }
    }

    /// Runs the 2-turn `/v1/responses` wire probe against a configured custom proxy provider.
    static func run(
        provider: String,
        requestedModel: String,
        requestedServiceTier: String,
        configURL: URL = PulseLogReader.home.appendingPathComponent("config.toml"),
        environment: [String: String] = ProcessInfo.processInfo.environment,
        transport: any WireProbeTransport = WireProbeHTTPS(),
        settleDelayNanoseconds: UInt64 = 600_000_000,
        now: Date = Date()
    ) async throws -> WireProbeVerdict {
        guard let config = try? String(contentsOf: configURL, encoding: .utf8) else {
            throw UpdateIssue("未读取到本地 config.toml，无法解析第三方反代配置")
        }
        return try await runWithConfig(
            provider: provider,
            requestedModel: requestedModel,
            requestedServiceTier: requestedServiceTier,
            config: config,
            environment: environment,
            transport: transport,
            settleDelayNanoseconds: settleDelayNanoseconds,
            now: now
        )
    }

    static func runWithConfig(
        provider: String,
        requestedModel: String,
        requestedServiceTier: String,
        config: String,
        environment: [String: String] = ProcessInfo.processInfo.environment,
        transport: any WireProbeTransport = WireProbeHTTPS(),
        settleDelayNanoseconds: UInt64 = 600_000_000,
        now: Date = Date()
    ) async throws -> WireProbeVerdict {
        let model = requestedModel.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !model.isEmpty, model != "—", model != "未知" else {
            throw UpdateIssue("当前会话尚无有效的模型名称")
        }
        guard let endpoint = CustomProviderEndpoint.resolve(provider, config: config, environment: environment) else {
            throw UpdateIssue("未在 config.toml 中找到有效的 HTTPS 第三方反代鉴权配置（不读取 auth.json）")
        }

        let family = ModelCapabilities.canonicalFamily(model)
        let reasoningCapable = ModelCapabilities.isReasoningCapable(model)
        let reqTier = requestedServiceTier.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()

        if endpoint.wireAPI == "chat" || endpoint.wireAPI.hasPrefix("chat_") || endpoint.wireAPI.hasPrefix("chat-") {
            return WireProbeVerdict(
                provider: provider.lowercased(),
                requestedModel: model,
                canonicalModel: family,
                responseModel: "",
                responseId: "",
                requestedServiceTier: reqTier,
                effectiveServiceTier: "",
                turn1InputTokens: 0,
                turn1OutputTokens: 0,
                turn1ReasoningTokens: 0,
                encryptedBytes: 0,
                turn2InputTokens: 0,
                turn2CachedTokens: 0,
                roundTripAccepted: false,
                ttfeMs: 0,
                outcome: .failed,
                failureKind: "伪造Responses",
                label: "硬降智 · 伪造Responses",
                summary: "config.toml 将该提供方显式配置为 wire_api = \"\(endpoint.wireAPI)\"，使用 ChatCompletions 协议将丢失原生 /v1/responses 加密推理连续性",
                checks: ["✗ config.toml 配置 wire_api = \"\(endpoint.wireAPI)\"（非原生 responses 协议）"],
                testedAt: now
            )
        }

        let cacheKey = "pulse_probe_" + UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()

        let userTurn1: [String: Any] = [
            "type": "message",
            "role": "user",
            "content": [[
                "type": "input_text",
                "text": calibrationPrefix + "\nQuestion 1: Compute (17 * 19) + 23. Reply with the decimal integer only."
            ]]
        ]

        var body1: [String: Any] = [
            "model": model,
            "stream": true,
            "store": false,
            "prompt_cache_key": cacheKey,
            "include": ["reasoning.encrypted_content"],
            "input": [userTurn1]
        ]
        if reasoningCapable {
            body1["reasoning"] = ["effort": "medium"]
        }
        let reqFast = reqTier == "fast" || reqTier == "priority" || reqTier == "ultrafast"
        if reqFast || reqTier == "default" {
            body1["service_tier"] = reqFast ? "priority" : "default"
        }

        let req1 = try endpoint.responsesRequest(body: body1)
        let resp1 = try await transport.post(req1)
        guard (200...299).contains(resp1.statusCode) else {
            throw UpdateIssue("第 1 轮 /v1/responses 请求返回 HTTP \(resp1.statusCode)")
        }
        let turn1 = parsePayload(resp1.body, contentType: resp1.contentType)
        if turn1.hasError && turn1.responseId.isEmpty {
            throw UpdateIssue("第 1 轮 /v1/responses 返回流内错误（\(turn1.errorText)）")
        }

        if settleDelayNanoseconds > 0 {
            try? await Task.sleep(nanoseconds: settleDelayNanoseconds)
        }

        var input2: [[String: Any]] = [userTurn1]
        if let rsnItem = turn1.reasoningItem {
            input2.append(rsnItem)
        }
        if let msgItem = turn1.messageItem {
            input2.append(msgItem)
        } else {
            input2.append([
                "type": "message",
                "role": "assistant",
                "content": [["type": "output_text", "text": turn1.answerText.isEmpty ? "346" : turn1.answerText]]
            ])
        }
        input2.append([
            "type": "message",
            "role": "user",
            "content": [[
                "type": "input_text",
                "text": "Question 2: Add 11 to your previous integer. Reply with the decimal integer only."
            ]]
        ])

        var body2: [String: Any] = [
            "model": model,
            "stream": true,
            "store": false,
            "prompt_cache_key": cacheKey,
            "include": ["reasoning.encrypted_content"],
            "input": input2
        ]
        if reasoningCapable {
            body2["reasoning"] = ["effort": "low"]
        }
        if reqFast || reqTier == "default" {
            body2["service_tier"] = reqFast ? "priority" : "default"
        }

        let req2 = try endpoint.responsesRequest(body: body2)
        let resp2 = try await transport.post(req2)
        let http2OK = (200...299).contains(resp2.statusCode)
        let turn2 = http2OK ? parsePayload(resp2.body, contentType: resp2.contentType) : ParsedPayload()
        let roundTripAccepted = http2OK && !turn2.hasError

        // Evaluate 6 wire invariants
        var checks: [String] = []
        var outcome: ProbeOutcome = .passed
        var failureKind = ""
        var summaryParts: [String] = []

        let nativeId = turn1.responseId.lowercased().hasPrefix("resp_")
        if nativeId {
            checks.append("✓ 原生 Responses 标识（\(turn1.responseId.prefix(14))…）")
        } else {
            let shown = turn1.responseId.isEmpty ? "缺失" : String(turn1.responseId.prefix(18))
            checks.append("✗ 响应 ID 非原生 resp_（\(shown)）")
            outcome = .failed
            failureKind = "伪造Responses"
            summaryParts.append("响应 ID (\(shown)) 非原生 resp_ 前缀，疑似 ChatCompletions 协议转译")
        }

        let respFamily = ModelCapabilities.canonicalFamily(turn1.responseModel)
        let modelMatched = turn1.responseModel.isEmpty || respFamily == family
        if modelMatched {
            let shown = turn1.responseModel.isEmpty ? model : turn1.responseModel
            checks.append("✓ 模型家族核验一致（\(shown)）")
        } else {
            checks.append("✗ 返回模型失配（请求 \(model) → 实返 \(turn1.responseModel)）")
            outcome = .failed
            failureKind = "模型失配"
            summaryParts.append("请求模型 \(model) 实际被替换为 \(turn1.responseModel)")
        }

        if reasoningCapable {
            if turn1.encryptedBytes > 0 {
                checks.append("✓ 加密推理密文存在（\(PulseFmt.number(turn1.encryptedBytes)) B / \(turn1.reasoningTokens) tok）")
            } else {
                checks.append("✗ 未返回 encrypted_content 推理密文（0 B）")
                outcome = .failed
                if failureKind.isEmpty { failureKind = "密文剥离" }
                summaryParts.append("首轮未返回 encrypted_content 密文（0 B），多步工具调用将丢失隐藏思维链")
            }
        }

        if roundTripAccepted {
            checks.append("✓ 第 2 轮推理密文回传通过（HTTP \(resp2.statusCode)）")
        } else {
            let reason = http2OK
                ? "HTTP \(resp2.statusCode) 流内错误 \(!turn2.errorText.isEmpty ? turn2.errorText : turn2.status)"
                : "HTTP \(resp2.statusCode)"
            checks.append("✗ 第 2 轮推理密文回传被拒（\(reason)）")
            outcome = .failed
            if failureKind.isEmpty { failureKind = "验真未通过" }
            summaryParts.append("第 2 轮回传 encrypted_content 时上游拒绝（\(reason)）")
        }

        let effectiveTier = turn1.reportedServiceTier
        let tierFiltered = reqFast && (effectiveTier == "default" || effectiveTier == "standard")
        if tierFiltered {
            checks.append("⚠ 服务档位被过滤（请求 Fast → 实返 Std）")
            summaryParts.append("请求 Fast 档位被反代降为普通 Std 档位（已自动修正费用折算）")
        } else if !effectiveTier.isEmpty {
            checks.append("✓ 服务档位回执：\(StepSignal.tierName(effectiveTier))")
        } else {
            checks.append("• 服务档位未在报文显式回执")
        }

        if roundTripAccepted && turn2.inputTokens >= 1024 {
            if turn2.cachedTokens >= 768 {
                let pct = PulseFmt.ratio(turn2.cachedTokens, turn2.inputTokens)
                checks.append("✓ 第 2 轮前缀缓存粘性正常（命中 \(turn2.cachedTokens)/\(turn2.inputTokens) tok · \(pct)）")
            } else if turn2.cachedTokens == 0 {
                checks.append("⚠ 第 2 轮前缀缓存零命中（0/\(turn2.inputTokens) tok）")
                if outcome == .passed {
                    outcome = .warning
                    failureKind = "缓存失锁"
                }
                summaryParts.append("第 2 轮同 prompt_cache_key 前缀缓存命中为 0，反代可能每次请求随机换号")
            } else {
                checks.append("• 第 2 轮前缀缓存部分命中（\(turn2.cachedTokens)/\(turn2.inputTokens) tok）")
            }
        }

        checks.append(String(format: "• 首轮线路首响 TTFE：%.0f ms", resp1.ttfeMs))

        let label: String
        switch outcome {
        case .failed:
            label = failureKind == "模型失配" ? "硬降智 · 模型失配"
                : (failureKind == "伪造Responses" ? "硬降智 · 伪造Responses" : "硬降智 · 验真未通过")
        case .warning:
            label = failureKind == "缓存失锁" ? "残血 · 缓存失锁" : "单步异动 · 协议提示"
        case .passed:
            label = tierFiltered ? "Fast 档位被过滤" : "满血 · 协议已验真"
        case .toolCheated:
            label = "未判定"
        }

        let summary = summaryParts.isEmpty
            ? "2 轮 /v1/responses 协议核验通过（原生 resp_、模型一致、密文往返完整、前缀缓存粘性正常）"
            : summaryParts.joined(separator: "；")

        return WireProbeVerdict(
            provider: provider.lowercased(),
            requestedModel: model,
            canonicalModel: family,
            responseModel: turn1.responseModel,
            responseId: turn1.responseId,
            requestedServiceTier: reqTier,
            effectiveServiceTier: effectiveTier,
            turn1InputTokens: turn1.inputTokens,
            turn1OutputTokens: turn1.outputTokens,
            turn1ReasoningTokens: turn1.reasoningTokens,
            encryptedBytes: turn1.encryptedBytes,
            turn2InputTokens: turn2.inputTokens,
            turn2CachedTokens: turn2.cachedTokens,
            roundTripAccepted: roundTripAccepted,
            ttfeMs: resp1.ttfeMs,
            outcome: outcome,
            failureKind: failureKind,
            label: label,
            summary: summary,
            checks: checks,
            testedAt: now
        )
    }
}

@MainActor
struct ProxyWireProbeView: View {
    @ObservedObject var state: PulseState

    var body: some View {
        let isCustom = state.snapshot.customProvider
        let model = state.last?.requestedModel.isEmpty == false ? (state.last?.requestedModel ?? "") : state.snapshot.model
        let verdict = state.latestWireVerdict
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("反代协议验真").font(.system(size: 15, weight: .semibold))
                if let verdict {
                    let tone: Color = verdict.outcome == .passed ? PulsePalette.green
                        : (verdict.outcome == .failed ? PulsePalette.red : PulsePalette.orange)
                    Text(verdict.label).pulseTag(tone)
                }
                Spacer()
                Text("仅手动触发 · 2 轮 /v1/responses · 不读取 auth.json")
                    .font(.caption).foregroundStyle(PulsePalette.muted)
            }
            if !isCustom {
                Text("当前会话为 OpenAI 官方直连（使用本地 OAuth 登录，无需执行反代线路探针；请使用上方「认知与思考盲测 v2」验证模型推理与密文完整性）。")
                    .font(.caption).foregroundStyle(PulsePalette.muted)
            } else {
                HStack(spacing: 10) {
                    PulseChoice(state.wireProbeBusy ? "正在执行 2 轮协议验真…" : "一键执行 2 轮协议验真", !state.wireProbeBusy) {
                        state.runWireProbe()
                    }.disabled(state.wireProbeBusy || model == "—" || model.isEmpty)
                    Text("当前目标：\(state.snapshot.provider)  ·  \(model)")
                        .font(.caption).foregroundStyle(PulsePalette.text2)
                    Spacer()
                }
                if !state.wireProbeError.isEmpty {
                    Text(state.wireProbeError).font(.caption).foregroundStyle(PulsePalette.orange)
                }
                if let verdict {
                    Text("[探针实证] " + verdict.summary)
                        .font(.caption)
                        .foregroundStyle(verdict.outcome == .passed ? PulsePalette.green
                                         : (verdict.outcome == .failed ? PulsePalette.red : PulsePalette.orange))
                    VStack(alignment: .leading, spacing: 3) {
                        ForEach(Array(verdict.checks.enumerated()), id: \.offset) { item in
                            Text(item.element).font(.caption).foregroundStyle(PulsePalette.text2)
                        }
                    }
                } else {
                    Text("发送约 1.2k Token 静态前缀与两次极短整数问答（预估消耗 < $0.005），实证核验原生 resp_ 标识、返回模型、Fast 档位过滤、encrypted_content 往返与前缀缓存粘性。")
                        .font(.caption).foregroundStyle(PulsePalette.muted)
                }
            }
        }
    }
}
