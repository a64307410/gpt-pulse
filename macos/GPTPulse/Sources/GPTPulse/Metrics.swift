import Foundation

enum PulseFmt {
    static func ratio(_ part: Int, _ total: Int, empty: String = "—") -> String {
        guard total > 0 else { return empty }
        let pct = 100.0 * Double(part) / Double(total)
        if abs(pct.rounded() - pct) < 0.05 {
            return String(format: "%.0f%%", pct)
        }
        return String(format: "%.1f%%", pct)
    }

    static func count(_ n: Int) -> String {
        if n >= 1_000_000 { return String(format: "%.2fM", Double(n) / 1_000_000.0) }
        if n >= 1_000 { return String(format: "%.1fk", Double(n) / 1_000.0) }
        return "\(n)"
    }

    private static let decimalFmt: NumberFormatter = {
        let f = NumberFormatter()
        f.numberStyle = .decimal
        return f
    }()

    static func number(_ n: Int) -> String {
        decimalFmt.string(from: NSNumber(value: n)) ?? "\(n)"
    }

    static func rate(_ output: Int, _ seconds: Double, short: Bool = false, empty: String = "—") -> String {
        guard seconds > 0, output >= 0 else { return empty }
        let v = Double(output) / seconds
        let s = abs(v.rounded() - v) < 0.05 ? String(format: "%.0f", v) : String(format: "%.1f", v)
        return s + (short ? " t/s" : " tok/s")
    }

    static func duration(_ seconds: Double, compact: Bool = false, empty: String = "—") -> String {
        guard seconds > 0 else { return empty }
        if seconds < 1 {
            let ms = Int(ceil(seconds * 1000))
            return compact ? "\(ms)ms" : "\(ms) ms"
        }
        let s = String(format: "%.1f", seconds)
        return compact ? "\(s)s" : "\(s) s"
    }

    static let timeOnly: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        return f
    }()
}

extension StepSignal {
    var isAlert: Bool {
        level >= 1 || ["单步异动", "残血", "硬降智"].contains(health) || label.contains("失败")
    }
    func responseText(_ value: Double) -> String {
        PulseFmt.timing(value)
    }
    var timingNote: String {
        let r = response.map { responseText($0) + "（\(responseSource)）" } ?? "未测到"
        let t = text.map { PulseFmt.timing($0) + "（\(textSource)）" } ?? "未测到"
        return "首响  \(r)   首字  \(t)"
    }
    func status(_ c: PulseCall) -> String {
        if health == "满血" {
            let plan = c.planType.uppercased()
            let effectiveTier = !tier.isEmpty ? StepSignal.tierName(tier)
                : (c.serviceTier.isEmpty ? "" : StepSignal.tierName(c.serviceTier))
            let info = [label, plan, effectiveTier, c.effort]
            return info.filter { !$0.isEmpty }.joined(separator: " · ")
        }
        return label
    }
}

extension PulseFmt {
    static func timing(_ seconds: Double) -> String {
        seconds == 0 ? "0ms" : duration(seconds, compact: true)
    }
    static func speed(_ rate: Double?) -> String {
        guard let rate, rate.isFinite, rate >= 0 else { return "—" }
        return (rate.rounded() == rate ? String(format: "%.0f", rate) : String(format: "%.1f", rate)) + " tok/s"
    }
    static func money(_ cost: Double?) -> String {
        guard let cost else { return "—" }
        return cost > 0 && cost < 0.001 ? "<$0.001" : String(format: "$%.3f", cost)
    }
}

struct Totals {
    var input = 0, output = 0, reasoning = 0, cached = 0, count = 0
    var seconds = 0.0, timedOutput = 0, firstCount = 0
    var firstSum = 0.0
    var cost: Double?
    var tokens: Int { input + output }
    var speed: Double? { seconds > 0 ? Double(timedOutput) / seconds : nil }
    var first: Double? { firstCount > 0 ? firstSum / Double(firstCount) : nil }
    var hit: Double? { input > 0 ? Double(cached) / Double(input) : nil }

    init(_ calls: [PulseCall], signals: [Int: StepSignal] = [:], overrides: [String: ModelRates] = [:]) {
        count = calls.count
        cost = calls.isEmpty ? nil : 0
        for c in calls {
            input += c.input
            output += c.output
            reasoning += c.reasoning
            cached += c.cached
            let s = signals[c.id]
            if c.seconds > 0 {
                seconds += c.seconds
                timedOutput += c.output
            }
            if let v = s?.text ?? (c.firstSeconds > 0 ? c.firstSeconds : nil) {
                firstCount += 1
                firstSum += v
            }
            let effectiveTier = !(s?.tier ?? "").isEmpty ? (s?.tier ?? "") : c.reportedServiceTier
            if let sum = cost, let amount = Pricing.cost(c, tier: effectiveTier, overrides: overrides) {
                cost = sum + amount
            } else { cost = nil }
        }
    }
}

struct ReportRow: Identifiable {
    let id: Int
    let calls: [PulseCall]
    let models: String
    let totals: Totals
    let signal: StepSignal?
    let mode: Int
    var last: PulseCall { calls[calls.count - 1] }
    var timing: Double? { signal?.response ?? signal?.text ?? totals.first }
    var health: String { signal?.health ?? "未判定" }
    var label: String { mode == 1 ? "#\(id)" : mode == 0 ? "第 \(id) 轮" : "\(calls.count) 次" }

    func displayTime(textOnly: Bool) -> String {
        if let s = signal, let r = s.response { return s.responseText(r) }
        if let first = totals.first { return (textOnly ? "" : "首字 ") + PulseFmt.timing(first) }
        return mode == 1 && !last.firstLabel.isEmpty ? last.firstLabel : "—"
    }
    func value(_ column: Int) -> Double? {
        switch column {
        case 1: return last.time.timeIntervalSince1970
        case 3: return totals.speed
        case 4: return timing
        case 5: return Double(totals.input)
        case 6: return totals.hit
        case 7: return totals.cost
        case 8: return totals.seconds > 0 ? totals.seconds : nil
        case 9: return Double(totals.tokens)
        case 10: return signal?.reasoningRate
        case 11: return signal?.textRate
        case 12: return signal?.text
        default: return Double(id)
        }
    }
    func matches(_ filter: String) -> Bool {
        switch filter {
        case "首响/首字 > 10s": return (timing ?? 0) > 10
        case "缓存 < 50%": return (totals.hit ?? 1) < 0.5
        case "未命中": return totals.hit == 0
        case "用时 > 30s": return totals.seconds > 30
        case "无计时": return totals.seconds == 0
        case "有思考": return totals.reasoning > 0
        case "高费用": return (totals.cost ?? 0) >= 1
        case "异常提醒": return signal?.isAlert == true
        default: return true
        }
    }
    static func group(_ calls: [PulseCall], mode: Int, signals: [Int: StepSignal], rates: [String: ModelRates]) -> [ReportRow] {
        var groups = [[PulseCall]]()
        var keys = [String: Int]()
        for c in calls {
            let key = mode == 2 ? c.model : mode == 0 && !c.turn.isEmpty ? c.turn : "step:\(c.id)"
            if let index = keys[key] { groups[index].append(c) }
            else { keys[key] = groups.count; groups.append([c]) }
        }
        return groups.enumerated().map { n, group in
            let c = group[0]
            let models = mode == 1
                ? c.displayModel
                : Set(group.map(\.displayModel)).sorted().joined(separator: "、")
            return ReportRow(id: mode == 1 ? c.id : n + 1, calls: group, models: models,
                             totals: Totals(group, signals: signals, overrides: rates),
                             signal: mode == 1 ? signals[c.id] : nil, mode: mode)
        }
    }
    static func sort(_ rows: [ReportRow], column: Int, descending: Bool) -> [ReportRow] {
        rows.sorted { a, b in
            if column == 2 && a.models != b.models { return descending ? a.models > b.models : a.models < b.models }
            let left = a.value(column), right = b.value(column)
            if left == right { return a.id > b.id }
            guard let x = left else { return false }
            guard let y = right else { return true }
            return descending ? x > y : x < y
        }
    }
}
