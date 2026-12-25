import Foundation

struct ModelRates: Equatable, Sendable {
    var input: Double
    var cached: Double
    var output: Double
    var valid: Bool { [input, cached, output].allSatisfy { $0.isFinite && (0...1_000_000).contains($0) } }
}

// Windows 1.3.7 Details.cs model aliases and API equivalents. These are estimates.
enum Pricing {
    private typealias Rates = ModelRates
    private struct Plan {
        var standard: Rates
        var priority: Rates?
        var write: Double?
        var priorityWrite: Double?
        var long: Bool
        var ultra: Double
    }
    private static let plans: [String: Plan] = {
        var table = [String: Plan]()
        func add(_ ids: [String], _ input: Double, _ cached: Double, _ output: Double, priority: Rates? = nil,
                 write: Double? = nil, priorityWrite: Double? = nil, long: Bool = false, ultra: Double = 2) {
            let plan = Plan(standard: Rates(input: input, cached: cached, output: output), priority: priority,
                            write: write, priorityWrite: priorityWrite, long: long, ultra: ultra)
            for name in ids { table[name] = plan }
        }
        add(["gpt-6.3-astra", "gpt-6.3"], 8.0, 0.40, 40.0, priority: Rates(input: 16.0, cached: 0.80, output: 80.0), write: 10.0, priorityWrite: 20.0, long: true, ultra: 6.0)
        add(["gpt-6.2-astra", "gpt-6.2"], 8.0, 0.40, 40.0, priority: Rates(input: 16.0, cached: 0.80, output: 80.0), write: 10.0, priorityWrite: 20.0, long: true, ultra: 6.0)
        add(["gpt-6.2-sol"], 2.0, 0.10, 10.0, priority: Rates(input: 4.0, cached: 0.20, output: 20.0), write: 2.5, priorityWrite: 5.0, long: true)
        add(["gpt-6.1-sol"], 2.0, 0.10, 10.0, priority: Rates(input: 4.0, cached: 0.20, output: 20.0), write: 2.5, priorityWrite: 5.0, long: true)
        add(["gpt-6.1-terra", "gpt-6.1"], 1.0, 0.05, 5.0, priority: Rates(input: 2.0, cached: 0.10, output: 10.0), write: 1.25, priorityWrite: 2.5, long: true)
        add(["gpt-6-astra", "gpt-6"], 10.0, 1.00, 50.0, priority: Rates(input: 20.0, cached: 2.00, output: 100.0), write: 12.5, priorityWrite: 25.0, long: true, ultra: 6.0)
        add(["gpt-6-sol"], 2.0, 0.20, 10.0, priority: Rates(input: 4.0, cached: 0.40, output: 20.0), write: 2.5, priorityWrite: 5.0, long: true)
        add(["gpt-6-luna"], 0.10, 0.01, 0.50, priority: Rates(input: 0.20, cached: 0.02, output: 1.00), write: 0.125, priorityWrite: 0.25, long: true)
        add(["gpt-5.6-sol", "gpt-5.6", "gpt-5.6-max", "gpt-5.6-codex"], 5.0, 0.50, 30.0, priority: Rates(input: 10.0, cached: 1.00, output: 60.0), write: 6.25, priorityWrite: 12.5, long: true)
        add(["gpt-5.6-terra"], 2.0, 0.20, 12.0, priority: Rates(input: 4.0, cached: 0.40, output: 24.0), write: 2.5, priorityWrite: 5.0, long: true)
        add(["gpt-5.6-luna"], 0.20, 0.02, 1.20, priority: Rates(input: 0.40, cached: 0.04, output: 2.40), write: 0.25, priorityWrite: 0.50, long: true)
        add(["gpt-5.4", "gpt-5.5", "gpt-5.5-pro"], 2.50, 0.25, 15.0, priority: Rates(input: 5.00, cached: 0.50, output: 30.0), write: 2.50, priorityWrite: 5.00, long: true)
        add(["gpt-5.4-mini"], 0.75, 0.075, 4.50, priority: Rates(input: 1.50, cached: 0.15, output: 9.00))
        add(["gpt-5.4-nano"], 0.20, 0.02, 1.25)
        add(["gpt-5.3-codex", "gpt-5.2", "gpt-5.2-codex"], 1.75, 0.175, 14.0, priority: Rates(input: 3.50, cached: 0.35, output: 28.0))
        add(["gpt-5.2-pro"], 21.0, 21.0, 168.0)
        add(["gpt-5.1-codex", "gpt-5.1", "gpt-5.1-codex-max", "gpt-5.3-codex-spark", "gpt-5", "gpt-5-codex"], 1.25, 0.125, 10.0, priority: Rates(input: 2.50, cached: 0.25, output: 20.0))
        add(["gpt-5-pro"], 15.0, 15.0, 120.0)
        add(["gpt-5-mini", "gpt-5.1-codex-mini"], 0.25, 0.025, 2.0, priority: Rates(input: 0.45, cached: 0.045, output: 3.60))
        add(["gpt-5-nano"], 0.05, 0.005, 0.40)
        add(["codex-auto-review"], 0.20, 0.02, 1.20)
        add(["codex-mini-latest"], 1.10, 0.275, 4.40, priority: Rates(input: 2.00, cached: 0.50, output: 8.00))
        add(["o4-mini"], 1.10, 0.275, 4.40, priority: Rates(input: 2.00, cached: 0.50, output: 8.00))
        add(["o3"], 2.00, 0.50, 8.00, priority: Rates(input: 3.50, cached: 0.875, output: 14.0))
        add(["o3-pro"], 20.0, 20.0, 80.0)
        add(["o3-mini", "o1-mini"], 1.10, 0.55, 4.40)
        add(["o1"], 15.0, 7.50, 60.0)
        add(["o1-pro"], 150.0, 150.0, 600.0)
        add(["gpt-4.1"], 2.00, 0.50, 8.00, priority: Rates(input: 3.50, cached: 0.875, output: 14.0))
        add(["gpt-4.1-mini"], 0.40, 0.10, 1.60, priority: Rates(input: 0.70, cached: 0.175, output: 2.80))
        add(["gpt-4.1-nano"], 0.10, 0.025, 0.40, priority: Rates(input: 0.20, cached: 0.05, output: 0.80))
        add(["gpt-4o", "chatgpt-4o-latest"], 2.50, 1.25, 10.0, priority: Rates(input: 4.25, cached: 2.125, output: 17.0))
        add(["gpt-4o-mini"], 0.15, 0.075, 0.60, priority: Rates(input: 0.25, cached: 0.125, output: 1.0))
        return table
    }()
    private static let families: [(String, String)] = [
        ("gpt-6.3", "gpt-6.3-astra"),
        ("gpt-6.2-sol", "gpt-6.2-sol"),
        ("gpt-6.2", "gpt-6.2-astra"),
        ("gpt-6.1-sol", "gpt-6.1-sol"),
        ("gpt-6.1", "gpt-6.1-terra"),
        ("gpt-6-luna", "gpt-6-luna"),
        ("gpt-6-sol", "gpt-6-sol"),
        ("gpt-6-astra", "gpt-6-astra"),
        ("gpt-5.6-terra", "gpt-5.6-terra"),
        ("gpt-5.6-luna", "gpt-5.6-luna"),
        ("gpt-5.6", "gpt-5.6-sol"),
        ("gpt-5.5", "gpt-5.4"),
        ("gpt-5.4-mini", "gpt-5.4-mini"),
        ("gpt-5.4-nano", "gpt-5.4-nano"),
        ("gpt-5.4", "gpt-5.4"),
        ("gpt-5.3-codex-spark", "gpt-5.1-codex"),
        ("gpt-5.3-codex", "gpt-5.3-codex"),
        ("gpt-5.2-pro", "gpt-5.2-pro"),
        ("gpt-5.2", "gpt-5.2"),
        ("gpt-5.1-codex-mini", "gpt-5-mini"),
        ("gpt-5.1", "gpt-5.1-codex"),
        ("gpt-5-pro", "gpt-5-pro"),
        ("gpt-5-mini", "gpt-5-mini"),
        ("gpt-5-nano", "gpt-5-nano"),
        ("gpt-5-codex", "gpt-5.1-codex"),
        ("gpt-4.1-mini", "gpt-4.1-mini"),
        ("gpt-4.1-nano", "gpt-4.1-nano"),
        ("gpt-4.1", "gpt-4.1"),
        ("gpt-4o-mini", "gpt-4o-mini"),
        ("gpt-4o", "gpt-4o")
    ]
    private static func plan(_ name: String) -> Plan? {
        var model = name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        model = String(model.split(separator: "/").last ?? "").replacingOccurrences(of: "_", with: "-")
        if let match = plans[model] { return match }
        let raw = model.replacingOccurrences(of: #"-(?:20\d{6}|20\d{2}-\d{2}-\d{2}|20\d{2}-\d{2})$"#, with: "", options: .regularExpression)
        if let match = plans[raw] { return match }
        guard let family = families.first(where: { raw.hasPrefix($0.0) }) else { return nil }
        return plans[family.1]
    }
    static func cost(_ c: PulseCall, tier: String = "", overrides: [String: ModelRates] = [:]) -> Double? {
        let cached = min(max(0, c.cached), max(0, c.input))
        let fresh = max(0, c.input - cached)
        if let custom = overrides[c.model], custom.valid {
            return (Double(fresh) * custom.input + Double(cached) * custom.cached +
                    Double(max(0,c.output)) * custom.output) / 1_000_000
        }
        guard let plan = plan(c.model) else { return nil }
        let service = (tier.isEmpty ? c.serviceTier : tier).lowercased()
        let priority = service == "fast" || service == "priority"
        let rate = priority ? (plan.priority ?? plan.standard) : plan.standard
        let write = (priority ? plan.priorityWrite : plan.write) ?? rate.input
        let factor: Double
        switch service {
        case "fast", "priority": factor = plan.priority == nil ? 2 : 1
        case "ultrafast": factor = plan.ultra
        case "batch", "flex": factor = 0.5
        default: factor = 1
        }
        let long = plan.long && c.input > 272_000
        let writes = min(max(c.cacheWrite, 0), fresh)
        let inputCost = Double(fresh - writes) * rate.input + Double(cached) * rate.cached + Double(writes) * write
        let outputCost = Double(max(0,c.output)) * rate.output
        return (inputCost * (long ? 2 : 1) + outputCost * (long ? 1.5 : 1)) * factor / 1_000_000
    }
}
