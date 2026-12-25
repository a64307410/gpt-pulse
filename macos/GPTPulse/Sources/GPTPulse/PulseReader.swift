import Foundation

struct PulseSession: Identifiable, Equatable, Sendable {
    let id: String
    let label: String
    let path: URL
    let lastUpdated: Date
    var title = ""
    var project = ""
    // Local grouping only. Never display the full path or send it over the network.
    var projectKey = ""
    var active = false
    var archived = false
}

struct PulseCall: Identifiable, Equatable, Sendable {
    let id: Int
    var index: Int { id }
    var model: String
    var turn: String
    var time: Date
    var input: Int
    var cached: Int
    var output: Int
    var reasoning: Int
    var seconds: Double
    var firstSeconds: Double
    var requestedModel = ""
    var responseModel = ""
    var threadId = ""
    var responseId = ""
    var provider = ""
    var firstLabel = ""
    var serviceTier = ""
    var reportedServiceTier = ""
    var effort = ""
    var planType = ""
    var incompleteReason = ""
    var detectedProbeReply = ""
    var customProvider = false
    var contextCompacted = false
    var firstResponseFromTool = false
    var sawToolCall = false
    var sawResponseItems = false
    var sawSubAgentActivity = false
    var reasoningItemCount = 0
    var turnReasoningTokens = 0
    var turnEncryptedReasoningBytes = 0
    var cacheWrite = 0
    var localStreamTokens = 0
    var encryptedReasoningBytes = 0
    var firstResponseSeconds = 0.0
    var localThinkingMs: Int?
    var localStreamSpanMs: Int?
    var localReasoningTokPerSec: Double?
    var localStreamTokPerSec: Double?
    var primaryUsedPct: Double?

    var hasModelMismatch: Bool {
        let reqFamily = ModelCapabilities.canonicalFamily(requestedModel)
        let respFamily = ModelCapabilities.canonicalFamily(responseModel)
        guard !reqFamily.isEmpty, !respFamily.isEmpty else { return false }
        return reqFamily != respFamily
    }

    var displayModel: String {
        hasModelMismatch ? "\(requestedModel) → \(responseModel)" : model
    }
}

struct PulseSnapshot: Sendable {
    var sessionId: String?
    var sessions: [PulseSession] = []
    var calls: [PulseCall] = []
    var model = "—"
    var contextLimit = 0
    var active = false
    var updated: Date?
    var error: String?
    var activeTurn = ""
    var activeModel = ""
    var provider = ""
    var activeStartMs: Int64 = 0
    var customProvider = false
}

/// One serial reader for live snapshots. Historical scans own independent cursors.
final class PulseLogReader: @unchecked Sendable {
    static var home: URL {
        if let override = ProcessInfo.processInfo.environment["CODEX_HOME"]?.trimmingCharacters(in: .whitespacesAndNewlines),
           !override.isEmpty {
            return URL(fileURLWithPath: (override as NSString).expandingTildeInPath, isDirectory: true)
        }
        return FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex", isDirectory: true)
    }

    /// Parses a TOML table header line (`[a.b]` or `[a."my-key".c]`) into unquoted key segments.
    static func parseTOMLSectionPath(_ line: String) -> [String]? {
        let trim = CharacterSet.whitespacesAndNewlines
        let s = line.trimmingCharacters(in: trim)
        guard s.first == "[", !s.hasPrefix("[[") else { return nil }
        var idx = s.index(after: s.startIndex)
        var segments: [String] = []

        while idx < s.endIndex {
            while idx < s.endIndex && (s[idx] == " " || s[idx] == "\t") {
                idx = s.index(after: idx)
            }
            guard idx < s.endIndex else { return nil }
            if s[idx] == "]" {
                break
            }
            let segment: String
            if s[idx] == "\"" || s[idx] == "'" {
                let quote = s[idx]
                let start = s.index(after: idx)
                guard let close = s[start...].firstIndex(of: quote) else { return nil }
                let raw = String(s[start..<close])
                guard !raw.contains("\\") else { return nil }
                segment = raw.trimmingCharacters(in: trim)
                idx = s.index(after: close)
            } else {
                let start = idx
                while idx < s.endIndex && s[idx] != "." && s[idx] != "]" && s[idx] != " " && s[idx] != "\t" {
                    idx = s.index(after: idx)
                }
                segment = String(s[start..<idx])
            }
            guard !segment.isEmpty else { return nil }
            segments.append(segment)

            while idx < s.endIndex && (s[idx] == " " || s[idx] == "\t") {
                idx = s.index(after: idx)
            }
            guard idx < s.endIndex else { return nil }
            if s[idx] == "." {
                idx = s.index(after: idx)
                if idx < s.endIndex && s[idx] == "]" { return nil }
                continue
            } else if s[idx] == "]" {
                idx = s.index(after: idx)
                let trailing = s[idx...].trimmingCharacters(in: trim)
                guard trailing.isEmpty || trailing.first == "#" else { return nil }
                return segments
            } else {
                return nil
            }
        }
        return nil
    }

    /// Extract provider names in config.toml that explicitly set `requires_openai_auth = true`.
    static func localAuthProviders(in config: String) -> Set<String> {
        var result = Set<String>()
        var current = ""
        let trim = CharacterSet.whitespacesAndNewlines
        for raw in config.split(whereSeparator: { $0.isNewline }) {
            let line = raw.trimmingCharacters(in: trim)
            if line.isEmpty || line.first == "#" { continue }
            if line.first == "[" {
                current = ""
                if let segments = parseTOMLSectionPath(line),
                   segments.count == 2,
                   segments[0].lowercased() == "model_providers" {
                    current = segments[1].lowercased()
                }
                continue
            }
            guard !current.isEmpty else { continue }
            let pair = line.split(separator: "=", maxSplits: 1)
            guard pair.count == 2 else { continue }
            var key = pair[0].trimmingCharacters(in: trim)
            if (key.hasPrefix("\"") && key.hasSuffix("\"")) || (key.hasPrefix("'") && key.hasSuffix("'")) {
                key = String(key.dropFirst().dropLast()).trimmingCharacters(in: trim)
            }
            guard key == "requires_openai_auth" else { continue }
            let value = pair[1].prefix { $0 != "#" }.trimmingCharacters(in: trim).lowercased()
            if value == "true" {
                result.insert(current)
            }
        }
        return result
    }

    static func isCustomProvider(_ provider: String, localAuthProviders: Set<String> = []) -> Bool {
        let normalized = provider.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !normalized.isEmpty, normalized != "openai", normalized != "unknown" else { return false }
        return !localAuthProviders.contains(normalized)
    }

    static func isCustomProvider(_ provider: String, config: String?) -> Bool {
        let localAuth = config.map(localAuthProviders(in:)) ?? []
        return isCustomProvider(provider, localAuthProviders: localAuth)
    }

    private struct FileStamp: Equatable {
        let size: UInt64
        let modified: Date
        let inode: UInt64
        init(_ path: URL) throws {
            let attrs = try FileManager.default.attributesOfItem(atPath: path.path)
            guard attrs[.type] as? FileAttributeType == .typeRegular,
                  let size = attrs[.size] as? NSNumber, let written = attrs[.modificationDate] as? Date
            else { throw CocoaError(.fileReadUnknown) }
            self.size = size.uint64Value
            modified = written
            inode = (attrs[.systemFileNumber] as? NSNumber)?.uint64Value ?? 0
        }
    }

    private final class Entry {
        let id: String, path: URL, created: Date, archived: Bool
        let provider: String, project: String, projectKey: String, parent: String
        var written: FileStamp
        var last: Date
        var running = false
        var secondLineSeen = false
        var child = false
        var cursor: PulseUsageLedger?
        var position: UInt64 = 0
        var lastBoundary: UInt64 = 0
        var access: UInt64 = 0

        init(id: String, path: URL, created: Date, archived: Bool, stamp: FileStamp, meta: PulseJSON) {
            self.id = id
            self.path = path
            self.created = created
            self.archived = archived
            written = stamp
            last = created
            provider = meta.string("model_provider")
            parent = meta.string("forked_from_id").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let cwd = meta.string("cwd").replacingOccurrences(of: "\\", with: "/")
                .replacingOccurrences(of: #"/+$"#, with: "", options: .regularExpression)
            project = cwd.split(separator: "/").last.map(String.init) ?? ""
            projectKey = cwd.dropFirst().first == ":" ? cwd.uppercased() : cwd
        }

        var active: Bool {
            let age = Date().timeIntervalSince(last)
            return !archived && running && age > -60 && age < 3600
        }
    }

    private let root: URL
    private var base: URL { root.deletingLastPathComponent() }
    private var directories: [URL] {
        root.lastPathComponent == "sessions" ? [root, base.appendingPathComponent("archived_sessions")] : [root]
    }
    private let dates = PulseLogDates()
    private let labelDate: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "zh_CN")
        f.dateFormat = "MM-dd HH:mm"
        return f
    }()
    private let chunkSize = 65_536
    private let maxLineBytes = 4_194_304
    private var entries: [String: Entry] = [:]
    private var names: [String: String] = [:]
    private var namesStamp: FileStamp?
    private var localAuth: Set<String> = []
    private var configStamp: FileStamp?
    private var partial = false
    private var nextScan = Date.distantPast
    private var access: UInt64 = 0

    init(root: URL = PulseLogReader.home.appendingPathComponent("sessions")) {
        self.root = root.standardizedFileURL
    }

    private func session(_ entry: Entry) -> PulseSession {
        let title = names[entry.id] ?? ""
        let label = (title.isEmpty ? labelDate.string(from: entry.created) : title) + "  ·  " + String(entry.id.suffix(6))
        return PulseSession(id: entry.id, label: label, path: entry.path, lastUpdated: entry.last,
                            title: title, project: entry.project, projectKey: entry.projectKey,
                            active: entry.active, archived: entry.archived)
    }

    private func catalog(target: String?) -> [Entry] {
        refreshNames()
        refreshConfig()
        if Date() >= nextScan || target.map({ entries[$0] == nil }) == true {
            discover()
        } else {
            for e in Array(entries.values) where !e.child {
                do {
                    try refresh(id: e.id, path: e.path, archived: e.archived, stamp: FileStamp(e.path))
                } catch {
                    entries.removeValue(forKey: e.id)
                    nextScan = .distantPast
                }
            }
            if nextScan == .distantPast { discover() }
        }
        return entries.values.filter { !$0.child }.sorted {
            $0.last == $1.last ? $0.id < $1.id : $0.last > $1.last
        }
    }

    func sessionList() -> [PulseSession] { catalog(target: nil).map(session) }

    func read(preferredId: String?) -> PulseSnapshot {
        var result = PulseSnapshot()
        let target = preferredId?.lowercased()
        let all = catalog(target: target)
        result.sessions = all.map(session)
        let chosen: Entry?
        if let target {
            // Never silently substitute a newer background thread for an explicit selection.
            chosen = all.first { $0.id == target }
        } else {
            chosen = all.first { !$0.archived } ?? all.first
        }
        guard var selected = chosen else {
            result.error = target != nil ? "未找到所选会话，请重新选择" :
                (partial ? "本地会话暂时不可读" : "未找到可用的本地会话")
            return result
        }
        do {
            var state = try load(selected)
            if target == nil && state.calls.isEmpty && !state.active && Date().timeIntervalSince(selected.last) > 180 {
                for candidate in all.filter({ $0 !== selected && !$0.archived }).prefix(7) {
                    if let value = try? load(candidate), value.active || !value.calls.isEmpty {
                        selected = candidate
                        state = value
                        break
                    }
                }
            }
            selected.running = state.active
            result.sessionId = selected.id
            result.calls = state.calls
            result.model = state.calls.last?.model ?? (state.model.isEmpty ? "—" : state.model)
            result.contextLimit = state.limit
            result.updated = max(state.updated, selected.last)
            result.active = selected.active
            result.activeTurn = state.turn
            result.provider = state.provider
            result.customProvider = Self.isCustomProvider(state.provider, localAuthProviders: localAuth)
            if result.active, !state.startedTurn.isEmpty, state.turn == state.startedTurn, !state.incomplete {
                result.activeModel = state.activeModel
                result.activeStartMs = Int64((state.activeStart.timeIntervalSince1970 * 1000).rounded())
            }
            result.sessions = all.map(session)
            if state.incomplete { result.error = "日志有未能解析的用量记录，合计可能不完整" }
        } catch {
            nextScan = .distantPast
            result.error = "会话文件暂时不可读"
        }
        return result
    }

    func readAllHistory() -> PulseSnapshot {
        PulseLogReader(root: root).collectHistory()
    }

    private func collectHistory() -> PulseSnapshot {
        let all = catalog(target: nil)
        let byId = Dictionary(uniqueKeysWithValues: all.map { ($0.id, $0) })
        func lineageDepth(_ entry: Entry) -> Int {
            var depth = 0
            var current = entry.parent
            var seen: Set<String> = [entry.id]
            while !current.isEmpty, !seen.contains(current), let ancestor = byId[current] {
                seen.insert(current)
                depth += 1
                current = ancestor.parent
            }
            if !current.isEmpty && depth == 0 {
                return 1
            }
            return depth
        }

        var result = PulseSnapshot()
        var records: [PulseCall] = []
        var responses = Set<String>()
        var turnsBySession: [String: Set<String>] = [:]
        let ordered = all.sorted { lhs, rhs in
            let ld = lineageDepth(lhs)
            let rd = lineageDepth(rhs)
            if ld != rd { return ld < rd }
            return lhs.created == rhs.created ? lhs.id < rhs.id : lhs.created < rhs.created
        }
        for e in ordered {
            defer { e.cursor = nil; e.position = 0 }
            do {
                let state = try load(e, cache: false)
                partial = partial || state.incomplete || e.position < e.written.size
                let inheritedTurns = e.parent.isEmpty ? Set<String>() : (turnsBySession[e.parent] ?? [])
                var ownTurns = Set<String>()
                for var call in state.calls {
                    if !call.turn.isEmpty { ownTurns.insert(call.turn) }
                    if !e.parent.isEmpty && (call.time < e.created ||
                        (call.responseId.isEmpty && inheritedTurns.contains(call.turn))) { continue }
                    if !call.responseId.isEmpty && !responses.insert(call.responseId).inserted { continue }
                    let fallback = call.responseId.isEmpty ? "#\(call.id)" : call.responseId
                    call.turn = e.id + "/" + (call.turn.isEmpty ? fallback : call.turn)
                    call.customProvider = false
                    records.append(call)
                }
                turnsBySession[e.id] = inheritedTurns.union(ownTurns)
            } catch { partial = true }
        }
        result.sessions = all.map(session)
        result.updated = all.first?.last
        result.calls = records.sorted { $0.time < $1.time }
        if partial { result.error = "部分会话数据暂不可读，以下仅统计已读取记录" }
        else if all.isEmpty { result.error = "未找到可用的本地会话" }
        return result
    }

    private func refreshConfig() {
        let path = base.appendingPathComponent("config.toml")
        guard let stamp = try? FileStamp(path), stamp.size <= 512 * 1024 else {
            if configStamp != nil {
                localAuth = []
                configStamp = nil
                for e in entries.values { e.cursor?.setLocalAuthProviders([]) }
            }
            return
        }
        guard stamp != configStamp else { return }
        if let text = try? String(contentsOf: path, encoding: .utf8) {
            let parsed = Self.localAuthProviders(in: text)
            localAuth = parsed
            configStamp = stamp
            for e in entries.values { e.cursor?.setLocalAuthProviders(parsed) }
        } else {
            localAuth = []
            configStamp = nil
        }
    }

    private func refreshNames() {
        let path = base.appendingPathComponent("session_index.jsonl")
        guard let stamp = try? FileStamp(path) else {
            names = [:]
            namesStamp = nil
            return
        }
        guard stamp != namesStamp else { return }
        var titles: [String: String] = [:]
        do {
            _ = try lines(path, from: 0, to: stamp.size, limit: chunkSize, includeFinal: true) { line, truncated in
                if !truncated, let obj = PulseJSON.parse(line), let uuid = UUID(uuidString: obj.string("id")) {
                    let title = obj.string("thread_name").split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
                    titles[uuid.uuidString.lowercased()] = title.isEmpty ? nil : title
                }
                return true
            }
            names = titles
            namesStamp = stamp
        } catch {
            names = [:]
            namesStamp = nil
        }
    }

    private func discover() {
        partial = false
        let fm = FileManager.default
        var found: [String: (URL, Bool, FileStamp)] = [:]
        for (i, dir) in directories.enumerated() where fm.fileExists(atPath: dir.path) {
            guard let files = fm.enumerator(at: dir, includingPropertiesForKeys: [],
                                            options: [.skipsHiddenFiles, .skipsPackageDescendants],
                                            errorHandler: { [weak self] _, _ in self?.partial = true; return true }) else {
                partial = true
                continue
            }
            for case let path as URL in files where path.pathExtension == "jsonl" && path.lastPathComponent.hasPrefix("rollout-") {
                let suffix = String(path.deletingPathExtension().lastPathComponent.suffix(36))
                guard let id = UUID(uuidString: suffix)?.uuidString.lowercased() else { continue }
                do {
                    let stamp = try FileStamp(path)
                    if let other = found[id], other.2.modified >= stamp.modified { continue }
                    found[id] = (path, i > 0, stamp)
                } catch { partial = true }
            }
        }
        for id in Array(entries.keys) where found[id] == nil { entries.removeValue(forKey: id) }
        for (id, item) in found {
            do {
                try refresh(id: id, path: item.0, archived: item.1, stamp: item.2)
            } catch {
                entries.removeValue(forKey: id)
                partial = true
            }
        }
        nextScan = Date().addingTimeInterval(3)
    }

    private func describe(_ path: URL, id: String, archived: Bool, stamp: FileStamp) throws -> Entry {
        var entry: Entry?
        _ = try lines(path, from: 0, to: stamp.size, limit: maxLineBytes) { line, truncated in
            if let e = entry {
                e.secondLineSeen = true
                if line.range(of: Data("\"external-import-turn-".utf8)) != nil { e.child = true }
                return false
            }
            guard !truncated, let obj = PulseJSON.parse(line), obj.string("type") == "session_meta",
                  let p = obj.dict("payload") else { return false }
            let metaId = p.string("id")
            guard metaId.isEmpty || metaId.lowercased() == id else { return false }
            let created = dates.parse(p.string("timestamp")) ?? dates.parse(obj.string("timestamp")) ?? stamp.modified
            let e = Entry(id: id, path: path, created: created, archived: archived, stamp: stamp, meta: p)
            let source = p.string("source").lowercased()
            let childSource = p.dict("source")
            let thread = p.string("thread_source").lowercased()
            e.child = childSource?.present("subagent") == true || childSource?.present("sub_agent") == true
                || p.present("agent_role") || p.present("agent_nickname")
                || (p.present("parent_thread_id") && e.parent.isEmpty)
                || thread == "guardian_review" || thread.hasPrefix("sub") || thread.hasPrefix("import")
                || source.hasPrefix("subagent") || source.hasPrefix("import")
                || p.string("originator").lowercased().contains("external-agent-import")
            entry = e
            return !e.child
        }
        guard let e = entry else { throw CocoaError(.fileReadCorruptFile) }
        return e
    }

    private func refresh(id: String, path: URL, archived: Bool, stamp: FileStamp) throws {
        let e: Entry
        let floor: UInt64
        if let old = entries[id], old.path == path, old.written.inode == stamp.inode {
            if old.written == stamp { return }
            if old.child && stamp.size > old.written.size { old.written = stamp; return }
            if old.secondLineSeen && stamp.size > old.written.size {
                e = old
                floor = old.lastBoundary
            } else {
                e = try describe(path, id: id, archived: archived, stamp: stamp)
                floor = 0
            }
        } else {
            e = try describe(path, id: id, archived: archived, stamp: stamp)
            floor = 0
        }
        if !e.child { try refreshTail(e, size: stamp.size, floor: floor) }
        e.written = stamp
        entries[id] = e
    }

    // A tool result can be much larger than one chunk. Only keep the beginning
    // of each line when walking backwards to the last task marker.
    private func refreshTail(_ entry: Entry, size: UInt64, floor: UInt64) throws {
        let handle = try FileHandle(forReadingFrom: entry.path)
        defer { try? handle.close() }
        var end = size
        var suffix = Data()
        var sawNewline = false
        var needDate = true
        while end > floor {
            let start = end - min(end - floor, UInt64(chunkSize))
            try handle.seek(toOffset: start)
            guard let data = try handle.read(upToCount: Int(end - start)), data.count == Int(end - start)
            else { throw CocoaError(.fileReadUnknown) }
            var right = data.endIndex
            while right > data.startIndex {
                let nl = data[..<right].lastIndex(of: 10)
                let left = nl.map { data.index(after: $0) } ?? data.startIndex
                if sawNewline {
                    let prefix = data[left..<right].prefix(1024)
                    var header = Data(prefix)
                    header.append(suffix.prefix(1024 - header.count))
                    if nl != nil || start == floor {
                        if needDate, let stamp = dates.timestamp(in: header) {
                            entry.last = stamp
                            needDate = false
                            if entry.archived || Date().timeIntervalSince(stamp) >= 3600 {
                                entry.running = false
                                return
                            }
                        }
                        if !needDate, let running = dates.lifecycle(in: header, threadId: entry.id) {
                            entry.running = running
                            return
                        }
                        suffix.removeAll(keepingCapacity: true)
                    } else {
                        suffix = header
                    }
                }
                guard let nl else { break }
                if !sawNewline {
                    entry.lastBoundary = start + UInt64(data.distance(from: data.startIndex, to: nl)) + 1
                }
                sawNewline = true
                right = nl
            }
            end = start
        }
    }

    private func load(_ e: Entry, cache: Bool = true) throws -> PulseUsageLedger {
        access &+= 1
        e.access = access
        if e.cursor == nil {
            if cache {
                let cached = entries.values.filter { $0 !== e && $0.cursor != nil }.sorted { $0.access > $1.access }
                for old in cached.dropFirst(5) { old.cursor = nil; old.position = 0 }
            }
            e.cursor = PulseUsageLedger(threadId: e.id, provider: e.provider, dates: dates, localAuthProviders: localAuth)
        } else {
            e.cursor?.setLocalAuthProviders(localAuth)
        }
        guard let state = e.cursor else { throw CocoaError(.fileReadUnknown) }
        guard e.written.size > e.position else { return state }
        do {
            e.position = try lines(e.path, from: e.position, to: e.written.size, limit: maxLineBytes) { data, truncated in
                #if canImport(ObjectiveC)
                autoreleasepool { state.accept(data, truncated: truncated) }
                #else
                state.accept(data, truncated: truncated)
                #endif
                return true
            }
            let check = try FileStamp(e.path)
            if check.inode != e.written.inode || check.size < e.written.size ||
                (check.size == e.written.size && check.modified != e.written.modified) {
                throw CocoaError(.fileReadUnknown)
            }
            return state
        } catch {
            e.cursor = nil
            e.position = 0
            throw error
        }
    }

    // Stop at the size observed at the start of a poll. Incomplete UTF-8 and
    // JSON at the end are re-read from their line boundary after the next append.
    private func lines(_ path: URL, from offset: UInt64, to size: UInt64, limit: Int, includeFinal: Bool = false,
                       visit: (Data, Bool) -> Bool) throws -> UInt64 {
        let handle = try FileHandle(forReadingFrom: path)
        defer { try? handle.close() }
        try handle.seek(toOffset: offset)
        var cursor = offset
        var committed = offset
        var line = Data()
        var truncated = false
        while cursor < size {
            let n = Int(min(UInt64(chunkSize), size - cursor))
            guard let chunk = try handle.read(upToCount: n), !chunk.isEmpty else { throw CocoaError(.fileReadUnknown) }
            var left = chunk.startIndex
            while left < chunk.endIndex {
                let newline = chunk[left...].firstIndex(of: 10)
                let right = newline ?? chunk.endIndex
                if !truncated {
                    let bytes = chunk[left..<right]
                    if line.count + bytes.count > limit {
                        line = Data(line.prefix(1024))
                        line.append(bytes.prefix(max(0, 1024 - line.count)))
                        truncated = true
                    } else {
                        line.append(bytes)
                    }
                }
                guard let newline else { break }
                left = chunk.index(after: newline)
                committed = cursor + UInt64(chunk.distance(from: chunk.startIndex, to: left))
                if !line.isEmpty && !visit(line, truncated) { return committed }
                line.removeAll(keepingCapacity: true)
                truncated = false
            }
            cursor += UInt64(chunk.count)
        }
        if includeFinal && !line.isEmpty { _ = visit(line, truncated) }
        return committed
    }
}
