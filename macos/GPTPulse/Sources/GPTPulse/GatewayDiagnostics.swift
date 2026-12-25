import Foundation

/// Pure client-side diagnostics coordinator actor.
/// Zero background telemetry network requests and zero on-disk protocol caches;
/// caches step evaluations across unchanged polls and stores active Layer-2 probe verdicts in-memory.
actor PulseDiagnostics {
    let configURL: URL
    private var blindVerdicts: [String: BlindProbeVerdict] = [:]
    private var scopedBlindVerdicts: [String: BlindProbeVerdict] = [:]
    private var wireVerdicts: [String: WireProbeVerdict] = [:]
    private var probeRevision = 0
    private var rendered: (sessionId: String?, calls: [PulseCall], revision: Int, rows: [Int: StepSignal])?

    init(configURL: URL = PulseLogReader.home.appendingPathComponent("config.toml")) {
        self.configURL = configURL
    }

    func recordBlindProbe(_ verdict: BlindProbeVerdict) {
        let scopeKey = LocalDiagnostics.blindScopeKey(
            threadId: verdict.threadId,
            provider: verdict.provider,
            family: verdict.canonicalModel
        )
        var stored = verdict
        if let existing = scopedBlindVerdicts[scopeKey],
           existing.code == verdict.code,
           existing.matchedCallId == verdict.matchedCallId,
           existing.outcome == verdict.outcome,
           existing.score == verdict.score,
           existing.evaluatedAt < verdict.evaluatedAt {
            stored = BlindProbeVerdict(
                code: verdict.code,
                threadId: verdict.threadId,
                matchedCallId: verdict.matchedCallId,
                provider: verdict.provider,
                canonicalModel: verdict.canonicalModel,
                score: verdict.score,
                total: verdict.total,
                reasoningTokens: verdict.reasoningTokens,
                encryptedBytes: verdict.encryptedBytes,
                outcome: verdict.outcome,
                label: verdict.label,
                summary: verdict.summary,
                evaluatedAt: existing.evaluatedAt
            )
        }
        blindVerdicts[verdict.threadId] = stored
        scopedBlindVerdicts[scopeKey] = stored
        probeRevision &+= 1
        rendered = nil
    }

    func clearBlindProbe(threadId: String) {
        var removed = blindVerdicts.removeValue(forKey: threadId) != nil
        let prefix = threadId + "|"
        for key in Array(scopedBlindVerdicts.keys) where key.hasPrefix(prefix) {
            scopedBlindVerdicts.removeValue(forKey: key)
            removed = true
        }
        if removed {
            probeRevision &+= 1
            rendered = nil
        }
    }

    func blindVerdict(for threadId: String, provider: String? = nil, model: String? = nil) -> BlindProbeVerdict? {
        guard let provider else {
            return blindVerdicts[threadId]
        }
        let normalizedProvider = provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if let model {
            let family = ModelCapabilities.canonicalFamily(model)
            if !family.isEmpty,
               let exact = scopedBlindVerdicts[LocalDiagnostics.blindScopeKey(threadId: threadId, provider: normalizedProvider, family: family)] {
                return exact
            }
        }
        return scopedBlindVerdicts.values
            .filter {
                $0.threadId == threadId &&
                $0.provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() == normalizedProvider
            }
            .max(by: { $0.evaluatedAt < $1.evaluatedAt })
    }

    func recordWireProbe(_ verdict: WireProbeVerdict) {
        let family = ModelCapabilities.canonicalFamily(
            verdict.canonicalModel.isEmpty ? verdict.requestedModel : verdict.canonicalModel
        )
        if !family.isEmpty {
            wireVerdicts[LocalDiagnostics.wireKey(provider: verdict.provider, family: family)] = verdict
        }
        wireVerdicts[LocalDiagnostics.wireKey(provider: verdict.provider, family: "*")] = verdict
        probeRevision &+= 1
        rendered = nil
    }

    func clearWireProbes() {
        guard !wireVerdicts.isEmpty else { return }
        wireVerdicts.removeAll()
        probeRevision &+= 1
        rendered = nil
    }

    func wireVerdict(provider: String, model: String) -> WireProbeVerdict? {
        let family = ModelCapabilities.canonicalFamily(model)
        return LocalDiagnostics.lookupWireProbe(in: wireVerdicts, provider: provider, family: family)
    }

    /// Evaluates all calls purely locally with zero network I/O.
    func evaluate(_ view: PulseSnapshot) -> [Int: StepSignal] {
        guard !Task.isCancelled else { return [:] }
        if let rendered,
           rendered.sessionId == view.sessionId,
           rendered.revision == probeRevision,
           rendered.calls == view.calls {
            return rendered.rows
        }
        var engine = LocalDiagnostics()
        engine.blindProbes = blindVerdicts
        engine.scopedBlindProbes = scopedBlindVerdicts
        engine.wireProbes = wireVerdicts
        let rows = engine.evaluateAll(view.calls)
        rendered = (view.sessionId, view.calls, probeRevision, rows)
        return rows
    }
}
