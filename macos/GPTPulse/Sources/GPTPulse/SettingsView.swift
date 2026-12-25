import AppKit
import SwiftUI

@MainActor
struct SettingsView: View {
    @ObservedObject var state: PulseState
    var body: some View {
        VStack(alignment: .leading, spacing: 13) {
            HStack {
                Text("自动刷新").font(.headline)
                Spacer()
                Text("会话用量与健康诊断均来自本机 Codex 日志").foregroundStyle(PulsePalette.muted)
            }
            HStack {
                ForEach([1, 2, 5, 10], id: \.self) { i in
                    PulseChoice("\(i) 秒", state.refreshInterval == i) { state.setInterval(i) }
                }
                Spacer()
                PulseChoice("收起面板") { state.onCloseRequested?() }
                PulseChoice("本次退出") { NSApp.terminate(nil) }
            }
            HStack {
                PulseChoice("← 左移") { state.shiftOffset(dxRight: 30) }
                PulseChoice("右移 →") { state.shiftOffset(dxRight: -30) }
                PulseChoice("↑ 上移") { state.shiftOffset(dyTop: -4) }
                PulseChoice("下移 ↓") { state.shiftOffset(dyTop: 4) }
                PulseChoice("重置位置") { state.shiftOffset(reset: true) }
                Spacer()
                Text(state.launchAgentInstalled ? "登录启动已开启" : "登录启动未配置").foregroundStyle(PulsePalette.muted)
            }
            if !state.accessibilityTrusted {
                HStack {
                    Text("允许辅助功能访问后，可识别窗口中的会话。无法匹配时请手动选择。")
                        .font(.caption).foregroundStyle(PulsePalette.orange)
                    Spacer()
                    Button("打开辅助功能设置") {
                        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
                            NSWorkspace.shared.open(url)
                        }
                    }
                }
            }
            Divider()
            CapabilityView(state: state)
            Divider()
            ProxyWireProbeView(state: state)
            Divider()
            capsuleOptions
            displayOptions
            Group {
                Divider()
                MacUpdateView(updater: state.updater)
                pricing
            }
        }.padding(10)
    }

    private var capsuleOptions: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("胶囊指标").font(.headline)
                Spacer()
                Text("选择 1 至 5 项 · 按点击顺序排列").font(.caption).foregroundStyle(PulsePalette.muted)
                Button("恢复默认") { state.slots = [0, 1, 2]; state.saveDisplay() }.buttonStyle(.plain)
            }
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 106), alignment: .leading)], alignment: .leading, spacing: 6) {
                ForEach(PulseState.slotNames.indices, id: \.self) { i in
                    let index = state.slots.firstIndex(of: i)
                    let prefix = index.map { "\($0 + 1)  " } ?? ""
                    PulseChoice(prefix + PulseState.slotNames[i], index != nil) {
                        if let index, state.slots.count > 1 { state.slots.remove(at: index) }
                        else if index == nil, state.slots.count < 5 { state.slots.append(i) }
                        state.saveDisplay()
                    }.disabled(index == nil && state.slots.count >= 5)
                }
            }
            Text("优先显示本机首字延迟；纯工具或纯思考步显示本机首响或阶段标记。")
                .font(.caption).foregroundStyle(PulsePalette.muted)
        }
    }

    private var displayOptions: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("明细显示").font(.headline)
            HStack {
                ForEach(0...2, id: \.self) { i in
                    PulseChoice(["紧凑", "标准", "大号"][i], state.density == i) {
                        state.density = i
                        state.saveDisplay()
                    }
                }
                PulseChoice("轮次时间线", state.rails) { state.rails.toggle(); state.saveDisplay() }
                PulseChoice("隐藏零用量", state.hideZero) { state.hideZero.toggle(); state.saveDisplay() }
                Menu("自定义列") {
                    let fields = ["序号", "时间", "模型", "速度", "首响 / 首字", "Token 明细", "缓存", "费用", "耗时", "总用量"]
                    ForEach(1...9, id: \.self) { i in
                        Button((state.hiddenColumns.contains(i) ? "" : "✓ ") + fields[i]) {
                            if state.hiddenColumns.contains(i) { state.hiddenColumns.remove(i) }
                            else if state.hiddenColumns.count < 8 { state.hiddenColumns.insert(i) }
                            state.saveDisplay()
                        }
                    }
                    Divider()
                    Button("恢复默认列") { state.hiddenColumns = [8, 9]; state.saveDisplay() }
                }.fixedSize()
                Menu("Token 明细") {
                    ForEach(0...2, id: \.self) { i in
                        Button((state.tokenStyle == i ? "✓ " : "") + ["上下文 / 思考 / 其余", "输入 / 缓存 / 输出", "新入 / 缓存 / 思考"][i]) {
                            state.tokenStyle = i
                            state.saveDisplay()
                        }
                    }
                }.fixedSize()
            }
        }
    }

    private var pricing: some View {
        VStack(alignment: .leading, spacing: 10) {
            if !state.calls.isEmpty {
                Divider().background(PulsePalette.border)
                HStack {
                    Text("费用估算").font(.system(size: 15, weight: .semibold))
                    Spacer()
                    Text("美元 / 百万 Token").font(.system(size: 12.5)).foregroundStyle(PulsePalette.muted)
                }
                let models = Array(Set(state.calls.map(\.model))).sorted()
                Menu {
                    ForEach(models, id: \.self) { m in
                        Button(m) { state.selectEditingModel(m) }
                    }
                } label: {
                    HStack(spacing: 5) {
                        Image(systemName: "square.stack.3d.up")
                        Text(state.editingModel.isEmpty ? "选择模型" : state.editingModel)
                    }
                    .font(.system(size: 13))
                    .padding(.horizontal, 10)
                    .padding(.vertical, 5)
                    .background(RoundedRectangle(cornerRadius: 6).fill(Color(red: 0.145, green: 0.153, blue: 0.180)))
                }
                .menuStyle(.borderlessButton)
                .fixedSize()

                HStack(alignment: .bottom, spacing: 10) {
                    priceField("未缓存输入", text: $state.inputPriceText)
                    priceField("缓存输入", text: $state.cachedPriceText)
                    priceField("总输出", text: $state.outputPriceText)
                    Button("保存自定义覆盖") { state.saveRatesForEditingModel() }
                        .buttonStyle(.plain)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(PulsePalette.blue)
                        .padding(.horizontal, 14)
                        .padding(.vertical, 7)
                        .background(RoundedRectangle(cornerRadius: 6).fill(PulsePalette.blueBg))
                }
                if !state.rateMessage.isEmpty {
                    Text(state.rateMessage)
                        .font(.system(size: 12.5))
                        .foregroundStyle(state.rateMessageIsError ? PulsePalette.orange : PulsePalette.green)
                }
                Text("默认按内置 API 单价表折算缓存、档位及长上下文费用。个人订阅显示等值金额，清空三项并保存可恢复内置计价。")
                    .font(.system(size: 12))
                    .foregroundStyle(PulsePalette.muted)
            }
        }
    }

    private func priceField(_ label: String, text: Binding<String>) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(label).font(.system(size: 12)).foregroundStyle(PulsePalette.text2)
            TextField("", text: text)
                .textFieldStyle(.plain)
                .padding(.horizontal, 8)
                .padding(.vertical, 6)
                .background(RoundedRectangle(cornerRadius: 6).fill(PulsePalette.bg))
                .overlay(RoundedRectangle(cornerRadius: 6).stroke(PulsePalette.border, lineWidth: 1))
        }
    }
}
