import AppKit
import ApplicationServices
import Combine
import SwiftUI

struct CapsuleOffset: Codable, Equatable {
    var rightGap: Double = 320
    var topGap: Double = 10
}

enum PulsePalette {
    static let bg = Color(red: 0.055, green: 0.059, blue: 0.071)         // #0E0F12
    static let card = Color(red: 0.094, green: 0.098, blue: 0.118)       // #18191E
    static let bar = Color(red: 0.098, green: 0.102, blue: 0.122)        // #191A1F
    static let rowAlt = Color(red: 0.125, green: 0.129, blue: 0.153)     // #202127
    static let border = Color(red: 0.200, green: 0.212, blue: 0.255)     // #333641
    static let ink = Color(red: 0.953, green: 0.961, blue: 0.980)        // #F3F5FA
    static let text2 = Color(red: 0.757, green: 0.776, blue: 0.820)      // #C1C6D1
    static let muted = Color(red: 0.647, green: 0.663, blue: 0.710)      // #A5A9B5
    static let blue = Color(red: 0.439, green: 0.647, blue: 1.000)       // #70A5FF
    static let blueBg = Color(red: 0.137, green: 0.204, blue: 0.318)     // #233451
    static let green = Color(red: 0.133, green: 0.788, blue: 0.455)      // #22C974
    static let greenBg = Color(red: 0.075, green: 0.204, blue: 0.169)    // #13342B
    static let orange = Color(red: 1.000, green: 0.573, blue: 0.220)     // #FF9238
    static let cyan = Color(red: 0.220, green: 0.839, blue: 1.000)       // #38D6FF
    static let pillBg = Color(red: 0.145, green: 0.149, blue: 0.173)     // #25262C
    static let pillHover = Color(red: 0.208, green: 0.224, blue: 0.263)  // #353943
    static let pillBorder = Color(red: 0.251, green: 0.247, blue: 0.278) // #403F47
}

@MainActor
final class CapsuleHoverState: ObservableObject {
    @Published var isHovering = false
}

@MainActor
final class PulseState: ObservableObject {
    @Published private(set) var snapshot = PulseSnapshot()
    @Published private(set) var signals: [Int: StepSignal] = [:]
    @Published private(set) var history: PulseSnapshot?
    @Published private(set) var loadingHistory = false
    @Published private(set) var preferredSessionId: String?
    @Published private(set) var activeProbe: CapabilityCheck?
    @Published private(set) var latestBlindVerdict: BlindProbeVerdict?
    @Published private(set) var blindScoreHistory = ""
    @Published private(set) var latestWireVerdict: WireProbeVerdict?
    @Published private(set) var wireProbeBusy = false
    @Published private(set) var wireProbeError = ""
    @Published var paused = false
    @Published var selectedTab = 0
    @Published var detailMode = 1
    @Published var modelFilter: String?
    @Published var healthFilter = "全部"
    @Published var quick = "全部"
    @Published var search = ""
    @Published var expanded: Int?
    @Published var shownDetailRows = 100
    @Published var showDetails = false
    @Published var showRunning = false
    @Published var refreshInterval = 1
    @Published var slots: [Int] = [0, 1, 2]
    @Published var hiddenColumns: Set<Int> = [8, 9]
    @Published var density = 1
    @Published var tokenStyle = 0
    @Published var rails = true
    @Published var hideZero = false
    @Published var sortColumn = 0
    @Published var descending = true
    @Published var offset = CapsuleOffset()
    @Published var rates: [String: ModelRates] = [:]
    @Published var editingModel: String = ""
    @Published var inputPriceText: String = ""
    @Published var cachedPriceText: String = ""
    @Published var outputPriceText: String = ""
    @Published var rateMessage: String = ""
    @Published var rateMessageIsError = false
    @Published var accessibilityTrusted: Bool = AXIsProcessTrusted()

    let hoverState = CapsuleHoverState()

    var onCapsuleSizeHint: (() -> Void)?
    var onOffsetChanged: (() -> Void)?
    var onCloseRequested: (() -> Void)?

    let updater = MacUpdater()
    private var timer: Timer?
    private let reader: PulseLogReader
    private let readerQueue = DispatchQueue(label: "com.gptpulse.app.reader", qos: .utility)
    private var generation = 0
    private var reading = false
    private var forceNext = false
    private var wireProbeTask: Task<Void, Never>?
    private var hostKey: String?
    private var windowSession: String?
    private let diagnostics: PulseDiagnostics
    private let defaults: UserDefaults
    private var awaitingHost = true
    private var visible = false

    func setVisible(_ value: Bool) {
        guard visible != value else { return }
        visible = value
        if !value {
            forceNext = false
            generation += 1
        } else if !paused {
            refresh(force: true)
        }
    }

    var followingWindow: Bool { hostKey != nil }
    var sessions: [PulseSession] { snapshot.sessions }
    var currentSessionId: String? { snapshot.sessionId }
    var contextLimit: Int { snapshot.contextLimit }
    var calls: [PulseCall] { snapshot.calls }
    var last: PulseCall? { calls.last }
    var active: Bool { snapshot.active }
    var error: String? { snapshot.error }
    var running: [PulseSession] { sessions.filter(\.active) }
    var latestSignal: StepSignal? { last.flatMap { signals[$0.id] } }

    /// Unified capsule visibility rule: show badge when Level >= 1 or RecentProbeVerified,
    /// with active-turn carry-forward for up to 90s while the next step is in flight.
    var alert: StepSignal? {
        guard let last, let signal = latestSignal else { return nil }
        guard signal.level >= 1 || signal.recentProbeVerified || signal.isAlert else { return nil }
        if active {
            guard last.turn == snapshot.activeTurn,
                  Date().timeIntervalSince(last.time) <= 90 else { return nil }
        }
        return signal
    }

    private let supportDir: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support")
        return base.appendingPathComponent("GPTPulse", isDirectory: true)
    }()

    init(reader: PulseLogReader = PulseLogReader(),
         diagnostics: PulseDiagnostics = PulseDiagnostics(),
         defaults: UserDefaults = .standard) {
        self.reader = reader
        self.diagnostics = diagnostics
        self.defaults = defaults
        self.blindScoreHistory = defaults.string(forKey: "check.scores.v2") ?? ""
        loadOffset()
        loadRates()
        let saved = defaults.integer(forKey: "refresh")
        if [1, 2, 5, 10].contains(saved) { refreshInterval = saved }
        if let order = defaults.array(forKey: "slots") as? [Int], (1...5).contains(order.count),
           Set(order).count == order.count, order.allSatisfy({ Self.slotNames.indices.contains($0) }) { slots = order }
        if let hidden = defaults.array(forKey: "columns") as? [Int] {
            hiddenColumns = Set(hidden.filter { (1...9).contains($0) })
        }
        density = min(2, max(0, defaults.object(forKey: "density") as? Int ?? 1))
        tokenStyle = min(2, max(0, defaults.integer(forKey: "tokenStyle")))
        rails = defaults.object(forKey: "rails") as? Bool ?? true
        hideZero = defaults.bool(forKey: "hideZero")
    }

    func saveDisplay() {
        defaults.set(slots, forKey: "slots")
        defaults.set(Array(hiddenColumns), forKey: "columns")
        defaults.set(density, forKey: "density")
        defaults.set(tokenStyle, forKey: "tokenStyle")
        defaults.set(rails, forKey: "rails")
        defaults.set(hideZero, forKey: "hideZero")
        defaults.set(refreshInterval, forKey: "refresh")
        onCapsuleSizeHint?()
    }

    func start() {
        updater.start()
        refresh(force: true)
        rescheduleTimer()
    }

    func rescheduleTimer() {
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: TimeInterval(max(1, refreshInterval)), repeats: true) { [weak self] _ in
            Task { @MainActor in self?.refresh(force: false) }
        }
    }

    func setInterval(_ seconds: Int) {
        refreshInterval = seconds
        saveDisplay()
        rescheduleTimer()
    }

    func followWindow(key: String?, sessionId: String?) {
        guard awaitingHost || key != hostKey || sessionId != windowSession else { return }
        awaitingHost = false
        let changedWindow = key != hostKey
        hostKey = key
        windowSession = sessionId
        if changedWindow { preferredSessionId = nil }
        if preferredSessionId == nil { changeSelection() }
    }

    func selectSession(_ id: String?) {
        preferredSessionId = id
        showRunning = false
        changeSelection()
    }

    private func changeSelection() {
        generation += 1
        wireProbeTask?.cancel()
        wireProbeTask = nil
        wireProbeBusy = false
        wireProbeError = ""
        snapshot = PulseSnapshot(sessions: sessions)
        signals = [:]
        latestBlindVerdict = nil
        latestWireVerdict = nil
        resetFilters()
        onCapsuleSizeHint?()
        refresh(force: true)
    }

    func resetFilters() {
        modelFilter = nil
        healthFilter = "全部"
        quick = "全部"
        search = ""
        expanded = nil
        shownDetailRows = 100
    }

    func prepareCapsuleOpen() {
        if alert != nil { selectedTab = 0 }
    }

    func showWarnings() {
        selectedTab = 2
        detailMode = 1
        resetFilters()
        quick = "异常提醒"
    }

    func issueBlindProbe(fresh: Bool) -> CapabilityCheck {
        if fresh || activeProbe == nil {
            activeProbe = CapabilityCheck()
            latestBlindVerdict = nil
        }
        return activeProbe!
    }

    func recordBlindScoreHistoryEntry(_ entry: String) {
        let stamp = Date().formatted(date: .numeric, time: .shortened)
        let line = stamp + "  " + entry
        let existing = blindScoreHistory.split(separator: "\n").map(String.init)
        if existing.contains(where: { $0.hasSuffix("  " + entry) }) { return }
        blindScoreHistory = ([line] + existing).prefix(6).joined(separator: "\n")
        defaults.set(blindScoreHistory, forKey: "check.scores.v2")
    }

    private func recordBlindScoreHistory(code: String, verdict: BlindProbeVerdict) {
        guard verdict.outcome != .toolCheated else { return }
        recordBlindScoreHistoryEntry("\(code)  \(verdict.score)/6  (\(verdict.label))")
    }

    nonisolated static func sanitizeWireProbeError(_ error: Error) -> String {
        if let issue = error as? UpdateIssue, let text = issue.errorDescription, !text.isEmpty {
            return text
        }
        if let urlError = error as? URLError {
            switch urlError.code {
            case .timedOut:
                return "协议探针请求超时，请检查反代服务连通性"
            case .httpTooManyRedirects, .redirectToNonExistentLocation:
                return "反代端点尝试重定向，已被安全策略拦截"
            case .dataLengthExceedsMaximum:
                return "反代返回数据超出安全体积上限"
            case .serverCertificateUntrusted, .serverCertificateHasBadDate,
                 .serverCertificateHasUnknownRoot, .serverCertificateNotYetValid,
                 .secureConnectionFailed, .clientCertificateRejected, .clientCertificateRequired:
                return "HTTPS 证书或 TLS 握手校验失败"
            case .cannotFindHost, .cannotConnectToHost, .networkConnectionLost,
                 .notConnectedToInternet, .dnsLookupFailed:
                return "无法连接到配置的 HTTPS 反代端点"
            case .cancelled:
                return "协议探针已取消"
            default:
                return "HTTPS 协议探针网络请求失败（错误码 \(urlError.errorCode)）"
            }
        }
        return "协议探针请求执行异常，请检查 config.toml 配置与网络连通性"
    }

    func evaluateProbeAnswer(_ raw: String, points: Int) -> BlindProbeVerdict? {
        guard let probe = activeProbe else { return nil }
        let extracted = PulseUsageLedger.extractProbeReply(raw)
        let normalized = extracted.isEmpty
            ? raw.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
            : extracted
        let cutoff = probe.issuedAt.addingTimeInterval(-5)
        guard !normalized.isEmpty,
              let matched = calls.last(where: { $0.time >= cutoff && $0.detectedProbeReply == normalized }) else {
            return nil
        }
        if let existing = latestBlindVerdict,
           existing.code == probe.code,
           existing.matchedCallId == matched.id,
           existing.provider.lowercased() == matched.provider.lowercased(),
           existing.score == points {
            recordBlindScoreHistory(code: probe.code, verdict: existing)
            return existing
        }
        let verdict = probe.evaluateMatchedCall(matched, score: points, allCalls: calls)
        latestBlindVerdict = verdict
        recordBlindScoreHistory(code: probe.code, verdict: verdict)
        Task {
            await diagnostics.recordBlindProbe(verdict)
            if let sid = snapshot.sessionId {
                let effModel = (last?.requestedModel.isEmpty == false ? last?.requestedModel : nil) ?? snapshot.model
                if let saved = await diagnostics.blindVerdict(for: sid, provider: snapshot.provider, model: effModel) {
                    latestBlindVerdict = saved
                }
            }
            let updated = await diagnostics.evaluate(snapshot)
            if signals != updated { signals = updated }
            onCapsuleSizeHint?()
        }
        return verdict
    }

    func runWireProbe() {
        guard !wireProbeBusy, snapshot.customProvider else { return }
        let provider = snapshot.provider
        let model = (last?.requestedModel.isEmpty == false ? last?.requestedModel : nil) ?? snapshot.model
        let tier = last?.serviceTier ?? ""
        let configURL = diagnostics.configURL
        wireProbeBusy = true
        wireProbeError = ""
        wireProbeTask = Task { [weak self] in
            guard let self else { return }
            defer { self.wireProbeBusy = false; self.wireProbeTask = nil }
            do {
                let verdict = try await ProxyWireProbe.run(
                    provider: provider,
                    requestedModel: model,
                    requestedServiceTier: tier,
                    configURL: configURL
                )
                guard !Task.isCancelled else { return }
                await self.diagnostics.recordWireProbe(verdict)
                self.latestWireVerdict = verdict
                let updated = await self.diagnostics.evaluate(self.snapshot)
                if self.signals != updated { self.signals = updated }
                self.onCapsuleSizeHint?()
            } catch {
                guard !Task.isCancelled else { return }
                self.wireProbeError = Self.sanitizeWireProbeError(error)
            }
        }
    }

    func refresh(force: Bool = false) {
        if (paused || !visible) && !force { return }
        if reading { forceNext = forceNext || force; return }
        reading = true
        let requested = preferredSessionId ?? windowSession
        let unmatched = (awaitingHost && preferredSessionId == nil) || (followingWindow && requested == nil)
        let readerRef = reader
        let token = generation
        readerQueue.async { [weak self] in
            let snap: PulseSnapshot
            if unmatched {
                snap = PulseSnapshot(sessions: readerRef.sessionList(), error: "未识别当前会话，请手动选择")
            } else {
                snap = readerRef.read(preferredId: requested)
            }
            Task { @MainActor [weak self] in
                guard let self else { return }
                defer {
                    self.reading = false
                    if self.forceNext {
                        self.forceNext = false
                        self.refresh(force: true)
                    }
                }
                guard self.generation == token, !self.paused || force else { return }
                let effModel = (snap.calls.last?.requestedModel.isEmpty == false ? snap.calls.last?.requestedModel : nil) ?? snap.model
                var currentBlind: BlindProbeVerdict?
                if let sid = snap.sessionId {
                    currentBlind = await self.diagnostics.blindVerdict(for: sid, provider: snap.provider, model: effModel)
                }
                if let probe = self.activeProbe,
                   let matchedVerdict = probe.matchAndEvaluate(in: snap.calls) {
                    if let existing = await self.diagnostics.blindVerdict(
                        for: matchedVerdict.threadId,
                        provider: matchedVerdict.provider,
                        model: matchedVerdict.canonicalModel
                    ), existing.code == matchedVerdict.code, existing.matchedCallId == matchedVerdict.matchedCallId {
                        if matchedVerdict.provider.lowercased() == snap.provider.lowercased() {
                            currentBlind = existing
                        }
                    } else {
                        await self.diagnostics.recordBlindProbe(matchedVerdict)
                        self.recordBlindScoreHistory(code: probe.code, verdict: matchedVerdict)
                        let stored = await self.diagnostics.blindVerdict(
                            for: matchedVerdict.threadId,
                            provider: matchedVerdict.provider,
                            model: matchedVerdict.canonicalModel
                        ) ?? matchedVerdict
                        if matchedVerdict.provider.lowercased() == snap.provider.lowercased() {
                            currentBlind = stored
                        }
                    }
                }
                if self.latestBlindVerdict != currentBlind {
                    self.latestBlindVerdict = currentBlind
                }
                let savedWire = await self.diagnostics.wireVerdict(provider: snap.provider, model: effModel)
                if self.latestWireVerdict != savedWire { self.latestWireVerdict = savedWire }

                let result = await self.diagnostics.evaluate(snap)
                guard self.generation == token, !self.paused || force else { return }
                self.apply(snap, signals: result)
            }
        }
    }

    private func apply(_ snap: PulseSnapshot, signals result: [Int: StepSignal]) {
        let trusted = AXIsProcessTrusted()
        if accessibilityTrusted != trusted { accessibilityTrusted = trusted }
        let switched = currentSessionId != snap.sessionId || snapshot.provider != snap.provider
        if switched && currentSessionId != nil {
            resetFilters()
            wireProbeError = ""
        }
        if switched || snap.calls != snapshot.calls || snap.sessions != snapshot.sessions ||
            snap.active != active || snap.error != error || snap.contextLimit != contextLimit ||
            snap.updated != snapshot.updated || snap.activeTurn != snapshot.activeTurn ||
            snap.customProvider != snapshot.customProvider || snap.activeModel != snapshot.activeModel {
            snapshot = snap
        }
        if self.signals != result { self.signals = result }
        if let mf = modelFilter, !calls.contains(where: { $0.model == mf }) { modelFilter = nil }
        if let m = last?.model, editingModel.isEmpty || !calls.contains(where: { $0.model == editingModel }) {
            selectEditingModel(m)
        }
        onCapsuleSizeHint?()
    }

    func loadHistory() {
        guard !loadingHistory else { return }
        loadingHistory = true
        let readerRef = reader
        Task {
            let snap = await Task.detached(priority: .utility) { readerRef.readAllHistory() }.value
            history = snap
            loadingHistory = false
        }
    }

    static let slotNames = ["上下文", "本步速度", "首字延迟", "缓存率", "会话均速", "本步耗时", "本步费用", "会话用量"]
    var capsuleContextText: String { last.map { PulseFmt.ratio($0.input, contextLimit) } ?? "—" }
    var capsuleRateText: String { last.map { PulseFmt.rate($0.output, $0.seconds, short: true) } ?? "—" }
    var capsuleFirstText: String {
        if let s = latestSignal {
            if let t = s.text { return PulseFmt.timing(t) }
            if let r = s.response { return s.responseText(r) }
        }
        return last.flatMap { $0.firstLabel.isEmpty ? nil : $0.firstLabel } ?? "—"
    }
    var capsuleTooltip: String {
        var lines = [currentSessionLabel]
        if let c = last {
            lines.append("\(c.displayModel)    \(PulseFmt.timeOnly.string(from: c.time))")
            lines.append("本步均速 \(capsuleRateText) · 含等待")
            if let s = latestSignal { lines.append(s.timingNote) }
        }
        if let s = alert { lines += [s.label, s.summary] }
        lines.append("单击展开或收起面板，拖动可调整位置")
        return lines.joined(separator: "\n")
    }
    var currentSessionLabel: String {
        let prefix = preferredSessionId != nil ? "已固定" : (followingWindow ? "当前窗口" : "最近会话")
        if let sid = currentSessionId, let s = sessions.first(where: { $0.id == sid }) {
            return "\(prefix)  (\(s.title.isEmpty ? s.label : s.title))"
        }
        return error ?? prefix
    }

    var launchAgentInstalled: Bool {
        let p = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/LaunchAgents/com.gptpulse.app.plist")
        return FileManager.default.fileExists(atPath: p.path)
    }

    func shiftOffset(dxRight: Double = 0, dyTop: Double = 0, reset: Bool = false) {
        if reset {
            offset = CapsuleOffset()
        } else {
            offset.rightGap = min(900, max(16, offset.rightGap + dxRight))
            offset.topGap = min(200, max(4, offset.topGap + dyTop))
        }
        saveOffset()
        onOffsetChanged?()
    }

    func setAbsoluteOffset(rightGap: Double, topGap: Double) {
        offset.rightGap = min(1400, max(8, rightGap))
        offset.topGap = min(400, max(4, topGap))
        saveOffset()
    }

    private func loadOffset() {
        let file = supportDir.appendingPathComponent("offset.json")
        if let data = try? Data(contentsOf: file),
           let decoded = try? JSONDecoder().decode(CapsuleOffset.self, from: data) {
            offset = decoded
        }
    }

    private func saveOffset() {
        try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        let file = supportDir.appendingPathComponent("offset.json")
        if let data = try? JSONEncoder().encode(offset) {
            try? data.write(to: file, options: .atomic)
        }
    }

    func selectEditingModel(_ m: String) {
        editingModel = m
        if let r = rates[m] {
            inputPriceText = formatRateInput(r.input)
            cachedPriceText = formatRateInput(r.cached)
            outputPriceText = formatRateInput(r.output)
        } else {
            inputPriceText = ""
            cachedPriceText = ""
            outputPriceText = ""
        }
        rateMessage = ""
    }

    private func formatRateInput(_ v: Double) -> String {
        v == floor(v) ? String(format: "%.0f", v) : String(v)
    }

    func saveRatesForEditingModel() {
        guard !editingModel.isEmpty else { return }
        let a = inputPriceText.trimmingCharacters(in: .whitespaces)
        let b = cachedPriceText.trimmingCharacters(in: .whitespaces)
        let c = outputPriceText.trimmingCharacters(in: .whitespaces)
        if a.isEmpty && b.isEmpty && c.isEmpty {
            rates.removeValue(forKey: editingModel)
            guard persistRates() else { return }
            rateMessageIsError = false
            rateMessage = "已恢复该模型的内置计价"
            return
        }
        guard let va = Double(a), let vb = Double(b), let vc = Double(c),
              ModelRates(input: va, cached: vb, output: vc).valid else {
            rateMessageIsError = true
            rateMessage = "请填写三项非负数字，小数点用 ."
            return
        }
        rates[editingModel] = ModelRates(input: va, cached: vb, output: vc)
        guard persistRates() else { return }
        rateMessageIsError = false
        rateMessage = "已保存，可在调用明细查看预估费用"
    }

    func metrics(_ group: [PulseCall], history: Bool = false) -> Totals {
        Totals(group, signals: history ? [:] : signals, overrides: rates)
    }
    func costString(for group: [PulseCall]) -> String { PulseFmt.money(metrics(group).cost) }

    private func loadRates() {
        let file = supportDir.appendingPathComponent("rates.tsv")
        guard let text = try? String(contentsOf: file, encoding: .utf8) else { return }
        for line in text.split(separator: "\n") {
            let parts = line.split(separator: "\t").map(String.init)
            if parts.count == 4,
               let a = Double(parts[1]), let b = Double(parts[2]), let c = Double(parts[3]) {
                let rate = ModelRates(input: a, cached: b, output: c)
                if rate.valid { rates[parts[0]] = rate }
            }
        }
    }

    private func persistRates() -> Bool {
        try? FileManager.default.createDirectory(at: supportDir, withIntermediateDirectories: true)
        let file = supportDir.appendingPathComponent("rates.tsv")
        let lines = rates.keys.sorted().compactMap { k -> String? in
            guard let r = rates[k] else { return nil }
            return "\(k)\t\(r.input)\t\(r.cached)\t\(r.output)"
        }
        do {
            try lines.joined(separator: "\n").write(to: file, atomically: true, encoding: .utf8)
            return true
        } catch {
            rateMessageIsError = true
            rateMessage = "仅本次运行生效，请检查配置目录写入权限。"
            return false
        }
    }
}
