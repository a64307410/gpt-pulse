import Foundation

struct UsageFilter: Equatable {
    static let periods = ["今天", "1 天", "7 天", "14 天", "30 天", "全部", "自定义"]
    var period = "全部"
    var begin = Calendar.current.date(byAdding: .day, value: -6, to: Date()) ?? Date()
    var end = Date()
    var model: String?
    var project: String?
    var thread: String?

    func bounds(now: Date, calendar: Calendar) -> (start: Date, before: Date)? {
        switch period {
        case "全部": return nil
        case "自定义":
            let last = calendar.startOfDay(for: end)
            return (calendar.startOfDay(for: begin), calendar.date(byAdding: .day, value: 1, to: last) ?? last)
        default:
            let days = Int(period.split(separator: " ").first ?? "") ?? 0
            let first = days == 0 ? calendar.startOfDay(for: now) : calendar.date(byAdding: .day, value: -days, to: now)
            return (first ?? now, Date(timeIntervalSinceReferenceDate: now.timeIntervalSinceReferenceDate.nextUp))
        }
    }
}

struct UsageStats {
    struct Bucket: Identifiable {
        let id: Date
        var fresh = 0, cached = 0, output = 0, count = 0
        var tokens: Int { fresh + cached + output }
        mutating func add(_ c: PulseCall) {
            fresh += c.input - c.cached
            cached += c.cached
            output += c.output
            count += 1
        }

        var hint: String {
            let day = id.formatted(date: .numeric, time: .omitted)
            return day + "  ·  \(count) 次  ·  \(PulseFmt.number(tokens)) tokens   新输入 \(PulseFmt.count(fresh))   缓存 \(PulseFmt.count(cached))   输出 \(PulseFmt.count(output))"
        }
    }

    struct Rank: Identifiable {
        let id: String
        let title: String
        let totals: Totals

        func sortValue(_ key: String) -> Double {
            switch key {
            case "费用": return totals.cost ?? -1
            case "均速": return totals.speed ?? -1
            case "调用": return Double(totals.count)
            default: return Double(totals.tokens)
            }
        }
        var cells: [String] {
            let t = totals
            return [title, String(t.count), String(t.tokens), String(t.input - t.cached), String(t.cached),
                    String(t.reasoning), String(t.output - t.reasoning), PulseFmt.ratio(t.cached, t.input),
                    t.cost.map { String(format: "%.8f", $0) } ?? "", t.speed.map { String(format: "%.3f", $0) } ?? "",
                    t.first.map { String(format: "%.3f", $0) } ?? ""]
        }
    }

    let calls: [PulseCall]
    let sessions: [String: PulseSession]
    let projects: [String: String]
    let models: [String]
    let first: Date
    let last: Date
    let calendar: Calendar
    let totals: Totals
    let ranking: [Rank]
    var longRange: Bool { (calendar.dateComponents([.day], from: first, to: last).day ?? 0) >= 90 }

    init(snapshot: PulseSnapshot, history: Bool, filter: UsageFilter, scope: String, sort: String,
         signals: [Int: StepSignal], rates: [String: ModelRates], now: Date = Date(), calendar: Calendar = .current) {
        self.calendar = calendar
        let catalog = Dictionary(snapshot.sessions.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
        sessions = catalog
        let projectPairs = Dictionary(catalog.values.map { ($0.projectKey, $0.project.isEmpty ? "未分组" : $0.project) },
                                      uniquingKeysWith: { a, _ in a })
        var captions: [String: String] = [:]
        for (name, keys) in Dictionary(grouping: projectPairs.keys, by: { projectPairs[$0] ?? "" }) {
            for (n, key) in keys.sorted().enumerated() {
                captions[key] = keys.count > 1 ? "\(name) · \(n + 1)" : name
            }
        }
        projects = captions
        models = Array(Set(snapshot.calls.map(\.model))).sorted()
        let bounds = filter.bounds(now: now, calendar: calendar)
        let selected = snapshot.calls.filter { call in
            if let bounds, call.time < bounds.start || call.time >= bounds.before { return false }
            if let model = filter.model, call.model != model { return false }
            if history, let project = filter.project, catalog[call.threadId]?.projectKey != project { return false }
            if history, let thread = filter.thread, call.threadId != thread { return false }
            return true
        }
        calls = selected
        let from = filter.period == "自定义" ? filter.begin : selected.map(\.time).min() ?? now
        let through = filter.period == "自定义" ? filter.end : selected.map(\.time).max() ?? now
        first = calendar.startOfDay(for: from)
        last = calendar.startOfDay(for: through)
        // IDs are local to each session, so history cannot reuse current-session telemetry.
        let measurements = history ? [:] : signals
        totals = Totals(selected, signals: measurements, overrides: rates)
        let groups = Dictionary(grouping: selected) { c -> String in
            if scope == "项目排行" { return catalog[c.threadId]?.projectKey ?? "" }
            return scope == "会话排行" ? c.threadId : c.model
        }
        let rows: [Rank] = groups.map { key, list in
            var title = key
            if scope == "项目排行" { title = captions[key] ?? "未分组" }
            if scope == "会话排行", let session = catalog[key] {
                title = Self.caption(session)
            }
            return Rank(id: key, title: title, totals: Totals(list, signals: measurements, overrides: rates))
        }
        ranking = rows.sorted { a, b in
            let lhs = a.sortValue(sort), rhs = b.sortValue(sort)
            return lhs == rhs ? a.id < b.id : lhs > rhs
        }
    }

    static func caption(_ s: PulseSession) -> String {
        s.title.isEmpty ? s.label : s.title + " · " + String(s.id.suffix(6))
    }

    /// Use calendar increments rather than fixed 24-hour days across DST.
    func buckets(from: Date, through: Date, unit: Calendar.Component, stride: Int = 1) -> [Bucket] {
        func origin(_ date: Date) -> Date {
            let start = calendar.dateInterval(of: unit, for: date)?.start ?? date
            guard unit == .minute, stride > 1 else { return start }
            let minutes = calendar.component(.minute, from: date) % stride
            return calendar.date(byAdding: .minute, value: -minutes, to: start) ?? start
        }
        var bins: [Date: Bucket] = [:]
        for call in calls where call.time >= from && call.time <= through {
            let key = origin(call.time)
            bins[key, default: Bucket(id: key)].add(call)
        }
        var time = origin(from)
        var result: [Bucket] = []
        while time <= through {
            result.append(bins[time] ?? Bucket(id: time))
            guard let next = calendar.date(byAdding: unit, value: stride, to: time), next > time else { break }
            time = next
        }
        return result
    }

    func trend() -> (String, [Bucket]) {
        guard let start = calls.map(\.time).min(), let end = calls.map(\.time).max() else { return ("", []) }
        let elapsed = end.timeIntervalSince(start)
        if elapsed < 3600 { return ("每 5 分钟", buckets(from: start, through: end, unit: .minute, stride: 5)) }
        if elapsed <= 172800 { return ("按小时", buckets(from: start, through: end, unit: .hour)) }
        return ("按天", buckets(from: start, through: end, unit: .day))
    }
}
