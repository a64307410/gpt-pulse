import AppKit
import SwiftUI

extension PulsePalette {
    static let red = Color(red: 1.000, green: 0.365, blue: 0.451)         // #FF5D73
    static let gold = Color(red: 0.949, green: 0.745, blue: 0.275)        // #F2BE46
    static func status(_ health: String) -> Color {
        switch health {
        case "满血": return green
        case "单步异动": return gold
        case "残血": return orange
        case "硬降智": return red
        default: return muted
        }
    }
}

extension View {
    func pulseCard(_ color: Color = PulsePalette.card) -> some View {
        padding(12).background(RoundedRectangle(cornerRadius: 10).fill(color))
    }
    func pulseTag(_ color: Color) -> some View {
        font(.system(size: 12, weight: .semibold)).foregroundStyle(color)
            .padding(.horizontal, 8).padding(.vertical, 4)
            .background(Capsule().fill(color.opacity(0.13)))
    }
}

struct PulseChoice: View {
    let title: String
    let selected: Bool
    let action: () -> Void
    init(_ title: String, _ selected: Bool = false, action: @escaping () -> Void) {
        self.title = title
        self.selected = selected
        self.action = action
    }
    var body: some View {
        Button(title, action: action).buttonStyle(.plain)
            .font(.system(size: 12, weight: selected ? .semibold : .regular))
            .foregroundStyle(selected ? PulsePalette.blue : PulsePalette.text2)
            .padding(.horizontal, 9).padding(.vertical, 6)
            .background(RoundedRectangle(cornerRadius: 7).fill(selected ? PulsePalette.blueBg : PulsePalette.rowAlt))
    }
}

@MainActor
struct CapsuleView: View {
    @ObservedObject var state: PulseState
    @ObservedObject var hover: CapsuleHoverState

    var body: some View {
        HStack(spacing: 9) {
            HStack(spacing: 6) {
                Circle().fill(state.running.isEmpty ? PulsePalette.muted.opacity(0.55) : PulsePalette.green)
                    .frame(width: 8, height: 8)
                Text("\(state.running.count) 运行中")
            }.padding(.horizontal, 9).padding(.vertical, 4)
                .background(Capsule().fill(PulsePalette.rowAlt))
            if state.paused {
                Text("Ⅱ  监测已暂停").foregroundStyle(PulsePalette.orange)
            } else if let error = state.error, state.calls.isEmpty {
                Text(error).foregroundStyle(PulsePalette.muted)
            } else {
                ForEach(state.slots, id: \.self) { slot in
                    if slot != state.slots.first {
                        Rectangle().fill(PulsePalette.border).frame(width: 1, height: 12)
                    }
                    metric(slot)
                }
                if let s = state.alert {
                    let color = PulsePalette.status(s.health)
                    let prefix = state.active ? "#\(state.last?.id ?? 0) " : ""
                    Text("●  " + prefix + s.label).pulseTag(color)
                }
            }
            Image(systemName: "ellipsis").rotationEffect(.degrees(90)).frame(width: 12)
                .foregroundStyle(PulsePalette.muted)
        }
        .font(.system(size: 13, weight: .semibold)).monospacedDigit().lineLimit(1)
        .foregroundStyle(PulsePalette.ink)
        .padding(.leading, 5).padding(.trailing, 10).frame(height: 30)
        .background(RoundedRectangle(cornerRadius: 10).fill(hover.isHovering ? PulsePalette.pillHover : PulsePalette.bg))
        .clipShape(RoundedRectangle(cornerRadius: 10))
        .padding(1).fixedSize().help(state.capsuleTooltip)
    }

    @ViewBuilder private func metric(_ slot: Int) -> some View {
        let c = state.last
        switch slot {
        case 0:
            let pct = state.contextLimit > 0 ? Double(c?.input ?? 0) / Double(state.contextLimit) : 0
            let tone = pct >= 0.9 ? PulsePalette.red : pct >= 0.75 ? PulsePalette.orange : PulsePalette.text2
            HStack(spacing: 5) {
                ZStack {
                    Circle().stroke(PulsePalette.border, lineWidth: 2.5)
                    Circle().trim(from: 0, to: CGFloat(min(1, max(0, pct)))).stroke(tone, lineWidth: 2.5)
                        .rotationEffect(.degrees(-90))
                }.frame(width: 12, height: 12)
                Text(state.capsuleContextText)
            }.foregroundStyle(tone)
        case 1: Text(state.capsuleRateText).foregroundStyle(state.latestSignal?.slow == true ? PulsePalette.orange : PulsePalette.text2)
        case 2: Text(state.capsuleFirstText).foregroundStyle(PulsePalette.text2)
        case 3: Text(c.map { PulseFmt.ratio($0.cached, $0.input) } ?? "—")
        case 4: Text(PulseFmt.speed(state.metrics(state.calls).speed).replacingOccurrences(of: "tok/s", with: "t/s"))
        case 5: Text(PulseFmt.duration(c?.seconds ?? 0, compact: true))
        case 6: Text(c.map { state.costString(for: [$0]) } ?? "—")
        default: Text(PulseFmt.count(state.metrics(state.calls).tokens))
        }
    }
}

@MainActor
struct DetailsView: View {
    @ObservedObject var state: PulseState
    @State private var sessionsOpen = false
    private let icons = ["waveform.path.ecg", "chart.bar.fill", "tablecells", "slider.horizontal.3"]
    private var names: [String] { ["实时监控", "用量统计", "调用明细 (\(state.calls.count))", "控制中心"] }

    var body: some View {
        let modeText = state.snapshot.customProvider ? "第三方反代会话" : "官方直连会话"
        VStack(spacing: 8) {
            HStack(spacing: 9) {
                Button { sessionsOpen.toggle() } label: {
                    HStack {
                        Text(state.currentSessionLabel).font(.system(size: 14, weight: .semibold)).lineLimit(1)
                        Spacer()
                        Image(systemName: "chevron.down").font(.caption)
                    }.padding(8).background(RoundedRectangle(cornerRadius: 8).fill(PulsePalette.rowAlt))
                }.buttonStyle(.plain)
                    .popover(isPresented: $sessionsOpen, arrowEdge: .bottom) {
                        SessionList(state: state, runningOnly: false) { sessionsOpen = false }
                    }
                Button {
                    state.paused.toggle()
                    if !state.paused { state.refresh(force: true) }
                } label: {
                    Label(state.paused ? "已暂停" : "监测中", systemImage: state.paused ? "play.fill" : "waveform.path.ecg")
                        .pulseTag(state.paused ? PulsePalette.orange : PulsePalette.green)
                }.buttonStyle(.plain)
                Button { state.refresh(force: true) } label: { Image(systemName: "arrow.clockwise") }.help("立即刷新")
                Button { state.onCloseRequested?() } label: { Image(systemName: "xmark") }.help("收起面板 (Esc)")
            }.buttonStyle(.plain)
            HStack(spacing: 5) {
                ForEach(0..<4, id: \.self) { i in
                    let selected = state.selectedTab == i
                    Button { state.selectedTab = i } label: {
                        Label(names[i], systemImage: icons[i]).lineLimit(1).font(.system(size: 14, weight: .medium))
                            .frame(maxWidth: .infinity).padding(.vertical, 9)
                            .foregroundStyle(selected ? PulsePalette.blue : PulsePalette.text2)
                            .background(RoundedRectangle(cornerRadius: 9).fill(selected ? PulsePalette.blueBg : .clear))
                    }.buttonStyle(.plain)
                }
            }.padding(.bottom, 3)
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    switch state.selectedTab {
                    case 0: MonitorView(state: state)
                    case 1: UsageView(state: state)
                    case 2: CallTable(state: state)
                    default: SettingsView(state: state)
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
            }.id(state.selectedTab)
            HStack {
                if let alert = state.alert, alert.isAlert {
                    Button {
                        state.showWarnings()
                    } label: {
                        Text(alert.label).foregroundStyle(PulsePalette.status(alert.health))
                    }.buttonStyle(.plain).help(alert.summary)
                } else {
                    Text(state.error ?? (state.selectedTab == 2 ? "均速包含等待时间，悬停在速度上查看详情。" : "\(modeText)  ·  \(state.calls.count) 次调用"))
                }
                Spacer()
                if let c = state.last {
                    Text("上下文  \(PulseFmt.count(c.input)) / \(state.contextLimit > 0 ? PulseFmt.count(state.contextLimit) : "—") Token")
                }
            }.lineLimit(1).font(.system(size: 11.5)).foregroundStyle(PulsePalette.muted)
        }
        .padding(10).background(PulsePalette.bg).foregroundStyle(PulsePalette.ink)
        .frame(minWidth: 740, minHeight: 480).preferredColorScheme(.dark)
        .sheet(isPresented: $state.showRunning) {
            SessionList(state: state, runningOnly: true) { state.showRunning = false }
        }
    }
}

@MainActor
private struct SessionList: View {
    @ObservedObject var state: PulseState
    let runningOnly: Bool
    let dismiss: () -> Void
    @State private var search = ""
    private var sessions: [PulseSession] {
        (runningOnly ? state.running : state.sessions).filter { s in
            search.isEmpty || [s.label, s.title, s.id, s.project, s.lastUpdated.formatted(date: .numeric, time: .shortened)]
                .contains { $0.localizedCaseInsensitiveContains(search) }
        }
    }
    var body: some View {
        VStack(spacing: 10) {
            HStack {
                Text(runningOnly ? "正在运行的会话" : "选择会话").font(.headline)
                Spacer()
                Button("完成", action: dismiss).buttonStyle(.plain).foregroundStyle(PulsePalette.blue)
            }
            TextField("搜索标题、项目、日期或会话标识", text: $search).textFieldStyle(.roundedBorder)
            if !runningOnly {
                Button {
                    state.selectSession(nil); dismiss()
                } label: {
                    Label(state.followingWindow ? "跟随当前窗口" : "跟随最近活跃的会话", systemImage: "macwindow")
                        .frame(maxWidth: .infinity, alignment: .leading)
                }.buttonStyle(.plain).foregroundStyle(PulsePalette.blue)
            }
            ScrollView {
                LazyVStack(spacing: 4) {
                    if sessions.isEmpty { Text("暂无匹配会话").foregroundStyle(PulsePalette.muted).padding(20) }
                    ForEach(sessions) { s in
                        Button {
                            state.selectSession(s.id); dismiss()
                        } label: {
                            HStack {
                                Circle().fill(s.active ? PulsePalette.green : PulsePalette.muted).frame(width: 6, height: 6)
                                VStack(alignment: .leading, spacing: 4) {
                                    Text(s.title.isEmpty ? s.label : s.title).lineLimit(1)
                                    Text([s.lastUpdated.formatted(date: .numeric, time: .shortened), String(s.id.suffix(6)), s.project, s.archived ? "已归档" : ""].filter { !$0.isEmpty }.joined(separator: "  ·  "))
                                        .font(.caption).foregroundStyle(PulsePalette.muted).lineLimit(1)
                                }
                                Spacer()
                                if s.id == state.currentSessionId { Image(systemName: "checkmark").foregroundStyle(PulsePalette.blue) }
                            }.padding(7).background(RoundedRectangle(cornerRadius: 6).fill(PulsePalette.card))
                        }.buttonStyle(.plain)
                    }
                }
            }
        }.padding(14).frame(width: 460, height: 380).background(PulsePalette.bg)
            .foregroundStyle(PulsePalette.ink).preferredColorScheme(.dark)
    }
}

@MainActor
struct MonitorView: View {
    @ObservedObject var state: PulseState
    var body: some View {
        if let c = state.last {
            let s = state.latestSignal
            let useText = s?.text != nil
            let title = useText ? "本机首字" : "本机首响"
            let total = state.metrics(state.calls)
            HStack(spacing: 10) {
                metric("本步均速", PulseFmt.speed(state.metrics([c]).speed), s?.slow == true ? PulsePalette.orange : PulsePalette.ink)
                metric(title, state.capsuleFirstText, PulsePalette.ink)
                metric("会话均速", PulseFmt.speed(total.speed), PulsePalette.green)
                metric("本步费用", state.costString(for: [c]), PulsePalette.ink)
            }
            alertCard
            context(c)
            trend
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    let modeBadge = state.snapshot.customProvider ? "第三方反代 (\(state.snapshot.provider))" : "官方直连"
                    Text("当前会话 · \(modeBadge)").font(.headline)
                    Spacer()
                    Button(state.snapshot.customProvider ? "盲测 / 协议验真  ›" : "认知思考盲测  ›") {
                        state.selectedTab = 3
                    }.buttonStyle(.plain).font(.caption).foregroundStyle(PulsePalette.blue)
                    Text("\(c.displayModel)   \(c.time.formatted())").font(.caption).foregroundStyle(PulsePalette.muted)
                }
                HStack {
                    metric("执行步数", "\(total.count)", PulsePalette.ink)
                    metric("本步总耗时", PulseFmt.duration(c.seconds), PulsePalette.ink)
                    metric("本步缓存率", PulseFmt.ratio(c.cached, c.input), PulsePalette.ink)
                    metric("会话费用", PulseFmt.money(total.cost), PulsePalette.ink)
                }
            }.pulseCard()
        } else {
            alertCard
            Text(state.error ?? (state.active ? "正在响应，等待本步用量记录" : "等待本地会话的首条用量记录"))
                .frame(maxWidth: .infinity, minHeight: 120).foregroundStyle(PulsePalette.muted)
        }
    }

    private func metric(_ name: String, _ value: String, _ tone: Color) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(name).font(.system(size: 12)).foregroundStyle(PulsePalette.muted)
            Text(value).font(.system(size: 18, weight: .semibold)).foregroundStyle(tone)
                .monospacedDigit().lineLimit(1).minimumScaleFactor(0.72)
        }.frame(maxWidth: .infinity, alignment: .leading).pulseCard()
    }

    @ViewBuilder private var alertCard: some View {
        let recent = state.calls.reversed().compactMap { call -> (Int, StepSignal)? in
            guard let s = state.signals[call.id], s.isAlert else { return nil }
            return (call.id, s)
        }.prefix(3)
        if state.alert != nil || !recent.isEmpty {
            VStack(alignment: .leading, spacing: 7) {
                HStack {
                    if let s = state.alert {
                        Text("步骤 #\(state.last?.id ?? 0)  ·  \(s.label)")
                            .foregroundStyle(PulsePalette.status(s.health)).font(.headline)
                    } else {
                        Text("近期提醒").font(.headline)
                    }
                    Spacer()
                    Button("主动验真  ›") { state.selectedTab = 3 }
                        .buttonStyle(.plain).font(.caption).foregroundStyle(PulsePalette.blue)
                    if !recent.isEmpty {
                        Button("查看全部提醒  ›") { state.showWarnings() }
                            .buttonStyle(.plain).foregroundStyle(PulsePalette.text2)
                    }
                }
                if let s = state.alert {
                    Text(s.summary).font(.system(size: 13, weight: .medium))
                    ForEach(Array(s.details.prefix(3).enumerated()), id: \.offset) { item in
                        Text(item.element).font(.caption).foregroundStyle(PulsePalette.text2)
                    }
                }
                ForEach(Array(recent), id: \.0) { n, signal in
                    Button {
                        state.showWarnings()
                        state.expanded = n
                        state.sortColumn = 0
                        state.descending = true
                    } label: {
                        Text("#\(n)  \(signal.evidenceTag.bracketed)  \(signal.label)")
                            .font(.system(size: 12)).foregroundStyle(PulsePalette.status(signal.health))
                    }.buttonStyle(.plain)
                }
            }.pulseCard()
        }
    }

    private func context(_ c: PulseCall) -> some View {
        let parts = [("缓存输入", c.cached, PulsePalette.blue), ("新输入", max(0, c.input - c.cached), PulsePalette.orange),
                     ("思考", c.reasoning, PulsePalette.text2), ("正文与工具", max(0, c.output - c.reasoning), PulsePalette.ink)]
        return VStack(spacing: 12) {
            HStack {
                Text("上下文窗口").font(.headline)
                Spacer()
                if c.encryptedReasoningBytes > 0 {
                    Text("推理密文 \(PulseFmt.number(c.encryptedReasoningBytes)) B  ·  ")
                        .font(.caption).foregroundStyle(PulsePalette.muted)
                }
                Text("\(PulseFmt.count(c.input)) / \(state.contextLimit > 0 ? PulseFmt.count(state.contextLimit) : "—")  (\(state.capsuleContextText))")
                    .foregroundStyle(PulsePalette.muted)
            }
            GeometryReader { geo in
                let limit = CGFloat(max(1, max(state.contextLimit, c.input)))
                HStack(spacing: 0) {
                    ForEach(0..<2, id: \.self) { i in
                        Rectangle().fill(parts[i].2).frame(width: geo.size.width * CGFloat(parts[i].1) / limit)
                    }
                }.frame(maxWidth: .infinity, alignment: .leading).background(PulsePalette.border).clipShape(Capsule())
            }.frame(height: 7)
            HStack {
                ForEach(0..<4, id: \.self) { i in
                    VStack(alignment: .leading, spacing: 4) {
                        Text(parts[i].0).font(.caption).foregroundStyle(PulsePalette.muted)
                        Text(PulseFmt.number(parts[i].1)).monospacedDigit().foregroundStyle(parts[i].2).font(.headline)
                    }.frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }.pulseCard()
    }

    private var trend: some View {
        let recent = Array(state.calls.suffix(60))
        let rates = recent.map { $0.seconds > 0 ? Double($0.output) / $0.seconds : -1.0 }
        let peak = max(1, rates.max() ?? 1)
        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("输出速度").font(.headline)
                Spacer()
                Text("最近 \(recent.count) 次调用 · 计时含等待").font(.caption).foregroundStyle(PulsePalette.muted)
            }
            GeometryReader { geo in
                let width = geo.size.width / CGFloat(max(1, recent.count))
                let height = geo.size.height - 5
                Path { line in
                    for i in rates.indices where rates[i] >= 0 {
                        let p = CGPoint(x: width * (CGFloat(i) + 0.5), y: height * (1 - CGFloat(rates[i] / peak)) + 2)
                        if i == 0 || rates[i-1] < 0 { line.move(to: p) } else { line.addLine(to: p) }
                    }
                }.stroke(PulsePalette.blue, lineWidth: 2)
                ForEach(recent.indices, id: \.self) { i in
                    let c = recent[i]
                    let y = height * (1 - CGFloat(max(rates[i], 0) / peak)) + 2
                    Circle().fill(rates[i] >= 0 ? PulsePalette.blue : PulsePalette.muted)
                        .frame(width: 5, height: 5).position(x: width * (CGFloat(i) + 0.5), y: y)
                    Color.clear.frame(width: width).contentShape(Rectangle()).offset(x: width * CGFloat(i))
                        .help("#\(c.id)   \(PulseFmt.timeOnly.string(from: c.time))  \(PulseFmt.rate(c.output, c.seconds))")
                }
            }.frame(height: 95)
            HStack {
                Text("#\(recent.first?.id ?? 0)")
                Spacer()
                if let high = rates.max(), high >= 0 { Text("峰值  \(PulseFmt.speed(high))") }
                Spacer()
                Text("#\(recent.last?.id ?? 0)")
            }.font(.caption).foregroundStyle(PulsePalette.muted)
        }.pulseCard()
    }
}
