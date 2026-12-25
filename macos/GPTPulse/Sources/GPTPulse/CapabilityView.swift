import AppKit
import SwiftUI

@MainActor
struct CapabilityView: View {
    @ObservedObject var state: PulseState
    @State private var answer = ""
    @State private var manualNote = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("认知与思考盲测 v2").font(.system(size: 15, weight: .semibold))
                if let verdict = state.latestBlindVerdict {
                    let tone: Color = verdict.outcome == .passed ? PulsePalette.green
                        : (verdict.outcome == .failed ? PulsePalette.red : PulsePalette.orange)
                    Text(verdict.label).pulseTag(tone)
                }
                Spacer()
                Text("6 题耦合状态追踪 · 自动匹配本机日志与密文").font(.caption).foregroundStyle(PulsePalette.muted)
            }
            HStack(spacing: 8) {
                PulseChoice("生成新题组并复制", true) { issue(fresh: true) }
                PulseChoice("复制当前题组") { issue(fresh: false) }
                TextField("外部客户端可在此粘贴：编号 + 6 个整数答案", text: $answer)
                    .textFieldStyle(.roundedBorder)
                    .onSubmit { scoreManual() }
                PulseChoice("手动评分", !answer.isEmpty) { scoreManual() }
            }
            if let verdict = state.latestBlindVerdict {
                Text("[探针实证] " + verdict.summary)
                    .font(.caption)
                    .foregroundStyle(verdict.outcome == .passed ? PulsePalette.green
                                     : (verdict.outcome == .failed ? PulsePalette.red : PulsePalette.orange))
            }
            if !manualNote.isEmpty {
                Text(manualNote).font(.caption).foregroundStyle(PulsePalette.text2)
            } else if state.latestBlindVerdict == nil {
                Text("把复制的题组直接发给当前 Codex 会话后，无需粘贴即可自动识别日志中的数字答卷，并联合校验是否违规调工具、思考 Token 与 encrypted_content 密文；亦支持粘贴外部网页端答卷手动评分。")
                    .font(.caption).foregroundStyle(PulsePalette.text2)
            }
            if !state.blindScoreHistory.isEmpty {
                Text("最近盲测   " + state.blindScoreHistory.split(separator: "\n").prefix(3).joined(separator: "   ·   "))
                    .font(.caption).foregroundStyle(PulsePalette.muted).help(state.blindScoreHistory)
            }
        }
        .onChange(of: state.currentSessionId) { _ in
            answer = ""
            manualNote = ""
        }
        .onChange(of: state.snapshot.provider) { _ in
            answer = ""
            manualNote = ""
        }
    }

    private func issue(fresh: Bool) {
        let check = state.issueBlindProbe(fresh: fresh)
        NSPasteboard.general.clearContents()
        let ok = NSPasteboard.general.setString(check.prompt, forType: .string)
        manualNote = ok
            ? "已复制题组 \(check.code)（6 题），发送到当前监听的 Codex 会话后将自动捕获并核验思维链密文。"
            : "剪贴板暂时不可用，请重试。"
        answer = ""
    }

    private func scoreManual() {
        guard let check = state.activeProbe else {
            manualNote = "请先点击「生成新题组并复制」。"
            return
        }
        guard let pts = check.score(answer) else {
            manualNote = "格式不匹配：请粘贴形如「\(check.code) a1 a2 a3 a4 a5 a6」的编号与 6 个整数答案。"
            return
        }
        if let verdict = state.evaluateProbeAnswer(answer, points: pts) {
            state.recordBlindScoreHistoryEntry("\(check.code)  \(verdict.score)/6  (\(verdict.label))")
            manualNote = "参考答案  " + check.expected.map(String.init).joined(separator: "  ")
        } else {
            let line = "\(check.code)  \(pts)/6 · 手动评分 · 未关联本机日志密文"
            manualNote = line + "  ·  参考答案  " + check.expected.map(String.init).joined(separator: "  ")
            state.recordBlindScoreHistoryEntry("\(check.code)  \(pts)/6  (手动)")
        }
    }
}
