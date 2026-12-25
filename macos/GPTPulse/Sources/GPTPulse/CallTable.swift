import SwiftUI
import AppKit

@MainActor
struct CallTable: View {
    @ObservedObject var state: PulseState
    @State private var hover: Int?
    private let filters = ["全部", "首响/首字 > 10s", "缓存 < 50%", "未命中", "用时 > 30s", "无计时", "有思考", "高费用", "异常提醒"]
    private static let healthBuckets = ["全部", "满血", "单步异动", "残血", "硬降智"]
    private var byStep: Bool { state.detailMode == 1 }

    private var baseRows: [ReportRow] {
        let calls = state.calls.filter { c in
            if let model = state.modelFilter, c.model != model { return false }
            if state.hideZero && c.input + c.output == 0 { return false }
            let signal = state.signals[c.id]
            if state.quick == "异常提醒" && signal?.isAlert != true { return false }
            if state.search.isEmpty { return true }
            return [c.model, c.displayModel, "#\(c.id)", c.turn, PulseFmt.timeOnly.string(from: c.time),
                    signal?.label ?? "", signal?.subKind ?? "", signal?.summary ?? ""]
                .contains { $0.localizedCaseInsensitiveContains(state.search) }
        }
        let all = ReportRow.group(calls, mode: state.detailMode, signals: state.signals, rates: state.rates)
        if state.quick == "异常提醒" { return all }
        return all.filter { $0.matches(state.quick) }
    }

    var body: some View {
        let base = baseRows
        let subset = byStep && state.healthFilter != "全部" ? base.filter { $0.health == state.healthFilter } : base
        let rows = ReportRow.sort(subset, column: state.sortColumn, descending: state.descending)
        let textOnly = !byStep || !rows.contains { $0.signal?.response != nil }
        VStack(alignment: .leading, spacing: 9) {
            controls(rows)
            if byStep { healthBar(base) }
            if rows.isEmpty {
                Text(state.error ?? (state.calls.isEmpty ? "等待本地会话的首条用量记录" : "没有匹配的调用"))
                    .foregroundStyle(PulsePalette.muted).frame(maxWidth: .infinity, minHeight: 100)
                if !state.calls.isEmpty { PulseChoice("清除筛选") { state.resetFilters() } }
            } else {
                ScrollView(.horizontal, showsIndicators: true) {
                    LazyVStack(alignment: .leading, spacing: 0) {
                        header(textOnly)
                        ForEach(rows.prefix(state.shownDetailRows)) { row in
                            cells(row, textOnly: textOnly)
                            if state.expanded == row.id { drawer(row) }
                        }
                    }.background(PulsePalette.card).clipShape(RoundedRectangle(cornerRadius: 7))
                }
                if rows.count > state.shownDetailRows {
                    PulseChoice("加载更多  ·  还剩 \(rows.count - state.shownDetailRows) 条") { state.shownDetailRows += 100 }
                }
            }
        }.onChange(of: state.detailMode) { _ in
            state.expanded = nil
            state.shownDetailRows = 100
            state.healthFilter = "全部"
            state.sortColumn = 0
            state.descending = true
        }.onChange(of: state.currentSessionId) { _ in hover = nil }
    }

    private func controls(_ rows: [ReportRow]) -> some View {
        HStack(spacing: 5) {
            ForEach(0..<3, id: \.self) { i in
                PulseChoice(["按轮", "按步查看 (\(state.calls.count))", "总汇总"][i], i == state.detailMode) { state.detailMode = i }
            }
            Spacer(minLength: 0)
            TextField("搜索模型、步号或状态", text: $state.search).frame(minWidth: 90, maxWidth: 155)
                .textFieldStyle(.roundedBorder)
            Menu {
                Button("全部模型") { state.modelFilter = nil }
                ForEach(Array(Set(state.calls.map(\.model))).sorted(), id: \.self) { model in
                    Button(model) { state.modelFilter = model }
                }
            } label: {
                Text(state.modelFilter ?? "全部模型").lineLimit(1).frame(maxWidth: 105)
            }.menuStyle(.borderlessButton).fixedSize()
            Menu {
                ForEach(filters, id: \.self) { name in
                    Button((state.quick == name ? "✓  " : "") + name) { state.quick = name; state.healthFilter = "全部" }
                }
                Divider()
                Button("重置筛选") { state.resetFilters() }
                if byStep {
                    Divider()
                    Button("按思考速率排序") { sort(10) }
                    Button("按正文流速排序") { sort(11) }
                    Button("按首字排序") { sort(12) }
                }
            } label: {
                Image(systemName: state.quick == "全部" ? "line.3.horizontal.decrease.circle" : "line.3.horizontal.decrease.circle.fill")
                    .foregroundStyle(state.quick == "全部" ? PulsePalette.text2 : PulsePalette.blue)
            }.menuStyle(.borderlessButton).fixedSize().help(state.quick)
            ExportMenu(headers: ReportRow.headers, rows: rows.map(\.fields))
        }
    }

    private func healthBar(_ rows: [ReportRow]) -> some View {
        let counts = Dictionary(grouping: rows, by: \.health).mapValues { $0.count }
        let crippled = rows.filter { $0.health == "残血" }
        let memCount = crippled.filter { $0.signal?.subKind == "记忆残血" }.count
        let cacheCount = crippled.filter { $0.signal?.subKind == "缓存失锁" }.count
        let perfCount = crippled.filter { $0.signal?.subKind == "算力残血" }.count
        let crippledHint = "记忆残血 \(memCount) · 缓存失锁 \(cacheCount) · 算力残血 \(perfCount)"

        return HStack(spacing: 4) {
            ForEach(Self.healthBuckets, id: \.self) { health in
                let selected = state.healthFilter == health
                let count = health == "全部" ? rows.count : (counts[health] ?? 0)
                let color = health == "全部" ? PulsePalette.ink : PulsePalette.status(health)
                Button {
                    state.healthFilter = selected ? "全部" : health
                    state.shownDetailRows = 100
                } label: {
                    Text((health == "全部" ? "" : "● ") + "\(health) \(count)")
                        .font(.system(size: 11.5, weight: .semibold)).foregroundStyle(color)
                        .padding(.horizontal, 7).padding(.vertical, 4)
                        .background(Capsule().fill(selected ? PulsePalette.blueBg : color.opacity(0.09)))
                        .overlay(Capsule().stroke(selected ? PulsePalette.blue.opacity(0.5) : .clear))
                }
                .buttonStyle(.plain)
                .opacity(count == 0 && !selected ? 0.5 : 1)
                .help(health == "残血" ? crippledHint : (health == "全部" ? "显示全部步骤" : "筛选「\(health)」步骤"))
            }
            Spacer(minLength: 0)
            if let n = counts["未判定"], n > 0 {
                Text("未判定 \(n)").help("缺少测速与协议密文证据的短步仅计入全部")
            } else if state.quick != "全部" {
                Button(state.quick + " ×") { state.quick = "全部" }.buttonStyle(.plain)
            } else {
                Text("点击行查看取证详情")
            }
        }.lineLimit(1).font(.caption).foregroundStyle(PulsePalette.muted)
    }

    private var columns: [Int] {
        let order = state.detailMode == 2 ? [0,2,3,4,5,6,7,8,9] : Array(0...9)
        return order.filter { !state.hiddenColumns.contains($0) } + (byStep ? [13] : [])
    }
    private func width(_ i: Int) -> CGFloat {
        let widths: [CGFloat] = [byStep ? 48 : 65, 67, 115, 88, 65, 132, 56, 62, 60, 68, 0, 0, 0, 170]
        return widths[i] * [0.94, 1, 1.1][state.density]
    }
    private var tableWidth: CGFloat { columns.reduce(0) { $0 + width($1) } + 16 }
    private func sort(_ i: Int) {
        state.descending = state.sortColumn == i ? !state.descending : true
        state.sortColumn = i
    }
    private func header(_ textOnly: Bool) -> some View {
        let title = ["步序", "时间", "模型", "速度", textOnly ? "首字" : "首响",
                     ["上下文 / 思考 / 其余", "输入 / 缓存 / 输出", "新入 / 缓存 / 思考"][state.tokenStyle],
                     "缓存", "费用", "耗时", "总用量"]
        return HStack(spacing: 0) {
            ForEach(columns, id: \.self) { col in
                if col == 13 {
                    Text("状态 / 档位").frame(width: width(col), alignment: .leading)
                } else {
                    let name = col == 0 ? ["轮次", "序号", "调用"][state.detailMode] : title[col]
                    Button(name + (state.sortColumn == col ? (state.descending ? " ↓" : " ↑") : "")) {
                        sort(col)
                    }.buttonStyle(.plain).frame(width: width(col), alignment: .leading)
                }
            }
        }.font(.system(size: 12, weight: .semibold)).foregroundStyle(PulsePalette.text2)
            .padding(.horizontal, 8).frame(height: 32).background(PulsePalette.bar)
    }

    private func cells(_ row: ReportRow, textOnly: Bool) -> some View {
        let selected = state.expanded == row.id
        let s = row.signal
        let t = row.totals
        let tone = PulsePalette.status(row.health)
        let tokens = [[t.input,t.reasoning,max(0,t.output-t.reasoning)], [t.input,t.cached,t.output],
                      [max(0,t.input-t.cached),t.cached,t.reasoning]][state.tokenStyle]
        let numbers = tokens.map { PulseFmt.count($0) }.joined(separator: " / ")
        let fields = [row.label, PulseFmt.timeOnly.string(from: row.last.time), row.models,
                      PulseFmt.speed(t.speed), row.displayTime(textOnly: textOnly), numbers,
                      PulseFmt.ratio(t.cached,t.input), PulseFmt.money(t.cost), PulseFmt.duration(t.seconds,compact: true), PulseFmt.count(t.tokens)]
        return HStack(spacing: 0) {
            ForEach(columns, id: \.self) { col in
                if col == 13 {
                    Text(s?.status(row.last) ?? "未判定")
                        .fontWeight(.semibold).foregroundStyle(tone).padding(.horizontal, 5).padding(.vertical, 3)
                        .background(RoundedRectangle(cornerRadius: 5).fill(s?.isAlert == true ? tone.opacity(0.11) : .clear))
                        .frame(width: width(col), alignment: .leading)
                        .help(s?.summary ?? "")
                } else if col == 3 {
                    Text(fields[col]).foregroundStyle(s?.slow == true ? PulsePalette.orange : PulsePalette.ink)
                        .fontWeight(.semibold).frame(width: width(col), alignment: .leading).contentShape(Rectangle())
                        .onHover { entered in
                            if entered { hover = row.id } else if hover == row.id { hover = nil }
                        }
                        .popover(isPresented: Binding(get: { hover == row.id }, set: { visible in
                            if !visible && hover == row.id { hover = nil }
                        }), arrowEdge: .bottom) { SpeedCard(row: row) }
                } else {
                    Text(fields[col]).foregroundStyle(cellColor(col,row))
                        .fontWeight(col == 2 ? .semibold : .regular)
                        .frame(width: width(col), alignment: .leading)
                }
            }
        }.lineLimit(1).minimumScaleFactor(0.82).font(.system(size: [11,12,13][state.density])).monospacedDigit()
            .padding(.horizontal, 8).frame(height: [29,35,42][state.density])
            .background(selected ? PulsePalette.blueBg.opacity(0.55) : (row.id.isMultiple(of: 2) ? PulsePalette.card : PulsePalette.rowAlt))
            .overlay(alignment: .leading) {
                if state.rails && byStep { Rectangle().fill(tone.opacity(s?.isAlert == true ? 1 : 0.25)).frame(width: 3).padding(.vertical, 3) }
            }.contentShape(Rectangle()).onTapGesture {
                hover = nil
                state.expanded = selected ? nil : row.id
            }
    }

    private func cellColor(_ col: Int, _ row: ReportRow) -> Color {
        if col == 0 && row.signal?.isAlert == true { return PulsePalette.status(row.health) }
        if col == 2 && row.last.hasModelMismatch { return PulsePalette.red }
        if col == 4 && (row.timing ?? 0) > 10 { return PulsePalette.orange }
        if col == 6, let hit = row.totals.hit { return hit >= 0.8 ? PulsePalette.green : (hit < 0.5 ? PulsePalette.orange : PulsePalette.text2) }
        if col == 7 && (row.totals.cost ?? 0) >= 0.1 { return PulsePalette.gold }
        return col == 1 ? PulsePalette.muted : PulsePalette.ink
    }

    private func evidenceColor(_ tag: EvidenceTag) -> Color {
        switch tag {
        case .logProof: return PulsePalette.cyan
        case .probeProof: return PulsePalette.green
        case .statistical: return PulsePalette.gold
        }
    }

    private func drawer(_ row: ReportRow) -> some View {
        let s = row.signal
        let tone = PulsePalette.status(row.health)
        let t = row.totals
        let c = row.last
        let channelTitle = !byStep ? "用量与费用" : (c.customProvider ? "第三方反代 · 上下文与密文" : "官方直连 · 订阅与上下文")
        let measurementLines = s.map { Array($0.details.dropFirst($0.findings.count)) } ?? []

        return VStack(alignment: .leading, spacing: 9) {
            HStack {
                Text(s?.label ?? row.models).pulseTag(tone)
                if let s, s.level >= 1 || s.recentProbeVerified {
                    Text(s.evidenceTag.bracketed)
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(evidenceColor(s.evidenceTag))
                }
                Text(s?.summary ?? "共 \(row.calls.count) 次调用，均速只纳入计时有效的步骤。")
                    .font(.system(size: 12, weight: .medium))
                Spacer()
                Button("复制") { ReportExport.copy(headers: ReportRow.headers, rows: [row.fields]) }
                Button("收起") { state.expanded = nil }
            }.buttonStyle(.plain)
            Divider()
            HStack(alignment: .top, spacing: 18) {
                VStack(alignment: .leading, spacing: 5) {
                    Text(channelTitle).foregroundStyle(PulsePalette.blue)
                    if byStep, c.hasModelMismatch {
                        Text("模型核对   请求 \(c.requestedModel) → 返回 \(c.responseModel)")
                            .foregroundStyle(PulsePalette.red)
                    }
                    Text("缓存命中   \(PulseFmt.ratio(t.cached, t.input))  (\(PulseFmt.count(t.cached)) / \(PulseFmt.count(t.input)))")
                    Text("思考 / 其余   \(t.reasoning) / \(max(0, t.output - t.reasoning)) tok")
                    if byStep {
                        let respKind = c.responseId.isEmpty ? "未记录响应 ID" : (c.responseId.lowercased().hasPrefix("resp_") ? "原生 resp_" : c.responseId)
                        Text("协议密文   \(PulseFmt.number(c.encryptedReasoningBytes)) B  ·  \(respKind)")
                    }
                    Text("步骤总计   \(PulseFmt.duration(t.seconds))  ·  折算 \(PulseFmt.money(t.cost))")
                }.frame(maxWidth: .infinity, alignment: .leading)
                VStack(alignment: .leading, spacing: 5) {
                    Text("取证依据与分段测速").foregroundStyle(PulsePalette.blue)
                    if let s {
                        ForEach(Array(s.findings.enumerated()), id: \.offset) { item in
                            Text(item.element.formatted)
                                .foregroundStyle(evidenceColor(item.element.tag))
                        }
                        Text(s.timingNote)
                        ForEach(Array(measurementLines.enumerated()), id: \.offset) { d in
                            Text(d.element)
                        }
                        if !s.honestyNote.isEmpty {
                            Text(s.honestyNote).font(.caption).foregroundStyle(PulsePalette.muted)
                        }
                    }
                    Text("含等待均速  \(PulseFmt.speed(t.speed))")
                }.frame(maxWidth: .infinity, alignment: .leading)
            }.font(.system(size: 12)).foregroundStyle(PulsePalette.text2).textSelection(.enabled)
        }.padding(12).background(PulsePalette.card)
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(tone.opacity(0.55)))
            .padding(.vertical, 4).frame(width: max(440, tableWidth - 16))
    }
}

struct SpeedCard: View {
    let row: ReportRow
    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            HStack {
                Text(row.mode == 1 ? "本步均速" : "平均速度")
                Spacer()
                Text(PulseFmt.speed(row.totals.speed)).foregroundStyle(PulsePalette.blue)
            }.font(.system(size: 16, weight: .semibold))
            Text("输出 \(row.totals.timedOutput) 个 Token · 用时 \(String(format: "%.2f", row.totals.seconds)) 秒（含等待）")
                .foregroundStyle(PulsePalette.muted).font(.caption)
            if let s = row.signal {
                Divider()
                item("正文流速", s.streamSource, PulseFmt.speed(s.textRate))
                item("思考速率", s.reasoningSource, PulseFmt.speed(s.reasoningRate))
                item("首响", s.responseSource, s.response.map { s.responseText($0) } ?? "—")
                item("首字", s.textSource, s.text.map { PulseFmt.timing($0) } ?? "—")
            }
        }.monospacedDigit().padding(12).frame(width: 294)
            .background(PulsePalette.card).foregroundStyle(PulsePalette.ink).preferredColorScheme(.dark)
    }
    private func item(_ label: String, _ source: String, _ text: String) -> some View {
        HStack {
            Text(text == "—" ? label : "\(label)（\(source)）").foregroundStyle(PulsePalette.text2)
            Spacer()
            Text(text == "—" ? "未测到" : text).fontWeight(.semibold)
        }
    }
}
