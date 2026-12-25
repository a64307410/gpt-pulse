import SwiftUI

@MainActor
struct UsageView: View {
    @ObservedObject var state: PulseState
    @State private var history = false
    @State private var filter = UsageFilter()
    @State private var scope = "模型排行"
    @State private var order = "Token"
    @State private var limit = 25

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Picker("统计范围", selection: $history) {
                    Text("当前会话").tag(false)
                    Text("本机全部会话").tag(true)
                }.labelsHidden().pickerStyle(.segmented).frame(width: 220)
                Spacer()
                if history {
                    Text(state.loadingHistory ? "正在读取本机会话历史…" : "本机历史快照 · 零网络请求")
                        .foregroundStyle(PulsePalette.muted)
                    Button { state.loadHistory() } label: { Image(systemName: "arrow.clockwise") }
                        .disabled(state.loadingHistory).help("重新读取本机全部主会话")
                }
            }
            if let snapshot = history ? state.history : Optional(state.snapshot) {
                let report = UsageStats(snapshot: snapshot, history: history, filter: filter, scope: scope, sort: order,
                                        signals: history ? [:] : state.signals, rates: state.rates)
                if let error = snapshot.error { Text(error).foregroundStyle(PulsePalette.orange) }
                filters(report)
                if filter.period == "自定义" && report.first > report.last {
                    Text("开始日期不能晚于结束日期。").foregroundStyle(PulsePalette.orange)
                } else if report.calls.isEmpty {
                    Text("当前范围在这个时段没有调用记录").foregroundStyle(PulsePalette.muted)
                        .frame(maxWidth: .infinity, minHeight: 110)
                } else {
                    summary(report.totals)
                    if report.longRange {
                        UsageCalendar(report: report).id([report.first, report.last])
                    } else {
                        let trend = report.trend()
                        UsageTrend(unit: trend.0, bins: trend.1)
                    }
                    ranking(report)
                    Text("按本地时间汇总。输入包含缓存读取，未匹配完整单价时费用留空。")
                        .font(.caption).foregroundStyle(PulsePalette.muted)
                }
            }
        }
        .onChange(of: history) { value in
            filter = UsageFilter()
            scope = "模型排行"
            if value && state.history == nil { state.loadHistory() }
        }
        .onChange(of: state.currentSessionId) { _ in
            if !history { filter.model = nil }
        }
        .onChange(of: filter) { _ in limit = 25 }
        .onChange(of: scope) { _ in limit = 25 }
    }

    @ViewBuilder
    private func filters(_ report: UsageStats) -> some View {
        HStack(spacing: 8) {
            let first = report.first.formatted(date: .numeric, time: .omitted)
            let last = report.last.formatted(date: .numeric, time: .omitted)
            Text(first == last ? first : "\(first) – \(last)")
                .font(.system(size: 13, weight: .semibold)).lineLimit(1).minimumScaleFactor(0.7)
            Spacer(minLength: 0)
            Picker("时间范围", selection: $filter.period) {
                ForEach(UsageFilter.periods, id: \.self) { Text($0) }
            }.labelsHidden().pickerStyle(.segmented).frame(width: 382)
            ExportMenu(headers: [scope, "调用", "总 Token", "新输入", "缓存读取", "思考", "其余输出",
                                 "缓存命中率", "费用 (USD)", "均速 (tok/s)", "首字 (s)"],
                       rows: report.ranking.map(\.cells)).disabled(report.calls.isEmpty)
        }
        if filter.period == "自定义" {
            HStack {
                DatePicker("开始日期", selection: $filter.begin, displayedComponents: .date)
                DatePicker("结束日期", selection: $filter.end, displayedComponents: .date)
                Spacer()
            }
        }
        if history {
            HStack(spacing: 10) {
                Menu {
                    Button("全部模型") { filter.model = nil }
                    ForEach(report.models, id: \.self) { model in Button(model) { filter.model = model } }
                } label: { Text(filter.model ?? "全部模型").lineLimit(1) }
                Menu {
                    Button("全部项目") { filter.project = nil; filter.thread = nil }
                    ForEach(report.projects.keys.sorted(), id: \.self) { project in
                        Button(report.projects[project] ?? "未分组") {
                            filter.project = project
                            filter.thread = nil
                        }
                    }
                } label: { Text(filter.project.flatMap { report.projects[$0] } ?? "全部项目").lineLimit(1) }
                Menu {
                    Button("全部会话") { filter.thread = nil }
                    ForEach(state.history?.sessions ?? []) { item in
                        if filter.project == nil || item.projectKey == filter.project {
                            Button(UsageStats.caption(item)) { filter.thread = item.id }
                        }
                    }
                } label: {
                    Text(filter.thread.flatMap { report.sessions[$0] }.map(UsageStats.caption) ?? "全部会话").lineLimit(1)
                }
                Button("清除筛选") { filter.model = nil; filter.project = nil; filter.thread = nil }
            }.controlSize(.small)
        }
    }

    private func summary(_ totals: Totals) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                metric("总 Token · \(totals.count) 次", PulseFmt.count(totals.tokens), PulsePalette.ink)
                metric("预估费用", PulseFmt.money(totals.cost), PulsePalette.blue)
                metric("缓存命中率", PulseFmt.ratio(totals.cached, totals.input), PulsePalette.blue)
            }
            HStack {
                metric("新输入", PulseFmt.count(totals.input - totals.cached), PulsePalette.orange)
                metric("缓存读取", PulseFmt.count(totals.cached), PulsePalette.blue)
                metric("输出用量", PulseFmt.count(totals.output), PulsePalette.cyan)
            }
            bar(totals, total: totals.tokens, split: false)
        }
        .help("输入 \(PulseFmt.number(totals.input)) · 缓存 \(PulseFmt.number(totals.cached)) · 输出 \(PulseFmt.number(totals.output))")
        .usageSurface()
    }

    private func metric(_ name: String, _ value: String, _ color: Color) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(name).font(.system(size: 12)).foregroundStyle(PulsePalette.muted)
            Text(value).font(.system(size: 20, weight: .bold)).monospacedDigit().foregroundStyle(color)
        }.frame(maxWidth: .infinity, alignment: .leading)
    }

    private func bar(_ t: Totals, total: Int, split: Bool) -> some View {
        GeometryReader { g in
            let scale = g.size.width / CGFloat(max(total, 1))
            HStack(spacing: 0) {
                PulsePalette.orange.frame(width: CGFloat(max(0, t.input - t.cached)) * scale)
                Color.blue.frame(width: CGFloat(t.cached) * scale)
                if split { PulsePalette.green.frame(width: CGFloat(t.reasoning) * scale) }
                PulsePalette.cyan.frame(width: CGFloat(max(0, t.output - (split ? t.reasoning : 0))) * scale)
            }
        }.frame(height: 7).background(PulsePalette.border).clipShape(Capsule())
    }

    private func ranking(_ report: UsageStats) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                if history {
                    Picker("排行", selection: $scope) {
                        ForEach(["模型排行", "项目排行", "会话排行"], id: \.self) { Text($0) }
                    }.pickerStyle(.segmented).labelsHidden().frame(width: 252)
                } else {
                    Text("模型排行").font(.headline)
                    Text("\(report.totals.count) 次 · \(PulseFmt.count(report.totals.tokens)) tokens")
                        .foregroundStyle(PulsePalette.muted)
                }
                Spacer()
                Picker("排序", selection: $order) {
                    ForEach(["Token", "费用", "均速", "调用"], id: \.self) { Text($0) }
                }.pickerStyle(.segmented).labelsHidden().frame(width: 232)
            }
            ForEach(report.ranking.prefix(limit)) { row in
                Button { drill(row.id) } label: {
                    rankRow(row, total: report.totals.tokens).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(history && scope != "会话排行" ? "筛选相关会话" : "打开调用明细")
            }
            if report.ranking.count > limit {
                Button("加载更多 · 还剩 \(report.ranking.count - limit) 条") { limit += 25 }
                    .frame(maxWidth: .infinity)
            }
        }.usageSurface()
    }

    private func drill(_ id: String) {
        if history && scope != "会话排行" {
            if scope == "模型排行" { filter.model = id } else { filter.project = id }
            filter.thread = nil
            scope = "会话排行"
        } else {
            if history { state.selectSession(id) }
            state.resetFilters()
            state.modelFilter = history ? filter.model : id
            state.detailMode = 1
            state.selectedTab = 2
        }
    }

    private func rankRow(_ row: UsageStats.Rank, total: Int) -> some View {
        let t = row.totals
        return VStack(alignment: .leading, spacing: 7) {
            HStack {
                Text(row.title).font(.system(size: 14, weight: .semibold)).lineLimit(1).truncationMode(.middle)
                Spacer()
                Text("\(PulseFmt.ratio(t.tokens, total))    \(PulseFmt.count(t.tokens))    \(PulseFmt.money(t.cost))")
                    .foregroundStyle(PulsePalette.text2).fixedSize()
            }
            bar(t, total: total, split: true)
            HStack {
                Text("新输入  \(PulseFmt.count(t.input - t.cached))").foregroundStyle(PulsePalette.orange)
                Spacer()
                Text("缓存  \(PulseFmt.count(t.cached))").foregroundStyle(PulsePalette.blue)
                Spacer()
                Text("思考  \(PulseFmt.count(t.reasoning))").foregroundStyle(PulsePalette.green)
                Spacer()
                Text("其余输出  \(PulseFmt.count(max(0, t.output - t.reasoning)))").foregroundStyle(PulsePalette.cyan)
                Spacer()
                Text("调用  \(t.count)")
            }.font(.system(size: 12, weight: .semibold))
            let first = t.first.map(PulseFmt.timing) ?? "—"
            Text("均速  \(PulseFmt.speed(t.speed))       首字  \(first)       缓存  \(PulseFmt.ratio(t.cached, t.input))")
                .foregroundStyle(PulsePalette.muted)
        }.font(.system(size: 12)).monospacedDigit()
    }
}

private extension View {
    func usageSurface() -> some View {
        padding(14).frame(maxWidth: .infinity, alignment: .leading)
            .background(RoundedRectangle(cornerRadius: 10).fill(PulsePalette.bar))
    }
}

@MainActor
private struct UsageTrend: View {
    let unit: String
    let bins: [UsageStats.Bucket]
    @State private var selected: Int?

    private func label(_ date: Date) -> String {
        date.formatted(date: .numeric, time: unit == "按天" ? .omitted : .shortened)
    }

    var body: some View {
        let peak = bins.indices.max { bins[$0].tokens < bins[$1].tokens } ?? 0
        let index = selected.flatMap { bins.indices.contains($0) ? $0 : nil } ?? peak
        return VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("用量趋势").font(.headline)
                Spacer()
                Text("\(unit) · 悬停查看").foregroundStyle(PulsePalette.muted)
            }
            if !bins.isEmpty {
                let bin = bins[index]
                Text((selected == nil ? "峰值  " : "") + label(bin.id) + "   ·   \(PulseFmt.number(bin.tokens)) tokens    \(bin.count) 次")
                    .font(.system(size: 12, weight: .semibold)).foregroundStyle(PulsePalette.blue)
                graph(peak: bins[peak].tokens, index: index).frame(height: 115)
                HStack {
                    Text(label(bins[0].id))
                    Spacer()
                    if bins.count > 1 { Text(label(bins[bins.count - 1].id)) }
                }.font(.caption).foregroundStyle(PulsePalette.muted)
            }
        }.usageSurface()
    }

    private func graph(peak: Int, index: Int) -> some View {
        GeometryReader { g in
            let step = g.size.width / CGFloat(max(1, bins.count - 1))
            let points: [CGPoint] = bins.enumerated().map { i, bin in
                let ratio = CGFloat(bin.tokens) / CGFloat(max(1, peak))
                return CGPoint(x: bins.count == 1 ? g.size.width / 2 : CGFloat(i) * step,
                               y: 5 + (1 - ratio) * (g.size.height - 10))
            }
            let line = Path { path in path.addLines(points) }
            ZStack(alignment: .topLeading) {
                VStack { Divider(); Spacer(); Divider(); Spacer(); Divider() }
                Path { area in
                    area.addPath(line)
                    area.addLine(to: CGPoint(x: g.size.width, y: g.size.height))
                    area.addLine(to: CGPoint(x: 0, y: g.size.height))
                    area.closeSubpath()
                }.fill(PulsePalette.blue.opacity(bins.count > 1 ? 0.14 : 0))
                line.stroke(Color.blue, lineWidth: 2)
                Circle().fill(PulsePalette.blue).frame(width: 8, height: 8).position(points[index])
            }
            .frame(width: g.size.width, height: g.size.height)
            .contentShape(Rectangle())
            .onContinuousHover { phase in
                if case .active(let point) = phase {
                    selected = max(0, min(bins.count - 1, Int((point.x / max(step, 0.1)).rounded())))
                } else { selected = nil }
            }
        }
    }
}

@MainActor
private struct UsageCalendar: View {
    let report: UsageStats
    @State private var offset = 0
    @State private var hover = ""

    var body: some View {
        let calendar = report.calendar
        let endMonth = calendar.dateInterval(of: .month, for: report.last)?.start ?? report.last
        let anchor = calendar.date(byAdding: .month, value: -offset, to: endMonth) ?? endMonth
        let start = max(report.first, calendar.date(byAdding: .month, value: -11, to: anchor) ?? report.first)
        let boundary = calendar.date(byAdding: .month, value: 1, to: anchor) ?? report.last
        let last = min(report.last, calendar.date(byAdding: .day, value: -1, to: boundary) ?? report.last)
        let next = calendar.date(byAdding: .day, value: 1, to: last) ?? boundary
        let through = Date(timeIntervalSinceReferenceDate: next.timeIntervalSinceReferenceDate.nextDown)
        let days = report.buckets(from: start, through: through, unit: .day)
        let months = report.buckets(from: start, through: through, unit: .month)
        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("每日用量").font(.headline)
                Text("\(start.formatted(date: .numeric, time: .omitted)) – \(last.formatted(date: .numeric, time: .omitted))")
                    .foregroundStyle(PulsePalette.muted)
                Spacer()
                if start > report.first { Button("‹ 更早") { offset += 12; hover = "" } }
                if offset > 0 { Button("更近 ›") { offset -= 12; hover = "" } }
            }
            heat(days, skip: (calendar.component(.weekday, from: start) + 5) % 7)
            Text(hover.isEmpty ? "悬停查看每日或每月明细 · 颜色越浅，用量越高" : hover)
                .lineLimit(1).minimumScaleFactor(0.75).font(.caption).foregroundStyle(PulsePalette.muted)
            HStack {
                Text("每月用量").font(.headline)
                Spacer()
                Text("● 新输入").foregroundStyle(PulsePalette.orange)
                Text("● 缓存读取").foregroundStyle(PulsePalette.blue)
                Text("● 输出用量").foregroundStyle(PulsePalette.cyan)
            }
            monthly(months)
        }.usageSurface()
    }

    private func heat(_ days: [UsageStats.Bucket], skip: Int) -> some View {
        let columns = (days.count + skip + 6) / 7
        let peak = CGFloat(max(1, days.map(\.tokens).max() ?? 0))
        return HStack(spacing: 3) {
            VStack(spacing: 0) {
                ForEach(["一","二","三","四","五","六","日"], id: \.self) { Text($0).font(.caption2).frame(height: 14) }
            }
            GeometryReader { g in
                let width = g.size.width / CGFloat(max(1, columns))
                Canvas { context, _ in
                    for (i, bin) in days.enumerated() {
                        let level = (Double(bin.tokens) / Double(peak)).squareRoot()
                        let color = bin.tokens == 0 ? PulsePalette.border : PulsePalette.blue.opacity(0.25 + 0.75 * level)
                        let rect = CGRect(x: CGFloat((i + skip) / 7) * width, y: CGFloat((i + skip) % 7) * 14,
                                          width: max(1, width - 2), height: 12)
                        context.fill(Path(roundedRect: rect, cornerRadius: 2), with: .color(color))
                    }
                }.contentShape(Rectangle()).onContinuousHover { phase in
                    if case .active(let p) = phase {
                        let i = Int(p.x / max(1, width)) * 7 + Int(p.y / 14) - skip
                        hover = days.indices.contains(i) ? days[i].hint : ""
                    } else { hover = "" }
                }
            }
        }.frame(height: 98)
    }

    private func monthly(_ months: [UsageStats.Bucket]) -> some View {
        let scale = CGFloat(76) / CGFloat(max(1, months.map(\.tokens).max() ?? 0))
        return HStack(spacing: 3) {
            ForEach(months) { bin in
                VStack(spacing: 0) {
                    Spacer(minLength: 0)
                    PulsePalette.cyan.frame(width: 24, height: CGFloat(bin.output) * scale)
                    Color.blue.frame(width: 24, height: CGFloat(bin.cached) * scale)
                    PulsePalette.orange.frame(width: 24, height: CGFloat(bin.fresh) * scale)
                    Text(bin.id.formatted(.dateTime.month(.twoDigits)) + "月").font(.caption)
                        .foregroundStyle(PulsePalette.muted).padding(.top, 5)
                }
                .frame(maxWidth: .infinity).contentShape(Rectangle())
                .onHover { inside in
                    let month = bin.id.formatted(.dateTime.year().month(.twoDigits))
                    hover = inside ? month + "  ·  \(bin.count) 次  ·  \(PulseFmt.number(bin.tokens)) tokens" : ""
                }
            }
        }.frame(height: 104)
    }
}
