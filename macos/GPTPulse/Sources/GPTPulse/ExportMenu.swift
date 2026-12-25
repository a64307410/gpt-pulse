import AppKit
import SwiftUI
import UniformTypeIdentifiers

extension ReportExport {
    @MainActor static func copy(headers: [String], rows: [[String]]) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(markdown(headers: headers, rows: rows), forType: .string)
    }
}

@MainActor
struct ExportMenu: View {
    let headers: [String]
    let rows: [[String]]
    @State private var failed = false
    @State private var working = false
    @State private var copied = false
    var body: some View {
        Menu {
            Button("导出 Excel") { save(excel: true) }
            Button("导出 CSV") { save(excel: false) }
            Button("复制 Markdown") {
                ReportExport.copy(headers: headers, rows: rows)
                copied = true
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { copied = false }
            }
        } label: {
            Image(systemName: copied ? "checkmark" : (working ? "hourglass" : "square.and.arrow.up"))
        }.menuStyle(.borderlessButton).fixedSize().disabled(rows.isEmpty || working)
            .help("导出当前筛选结果")
            .alert("无法保存文件，请检查位置和写入权限。", isPresented: $failed) { Button("好") {} }
    }
    private func save(excel: Bool) {
        let dialog = NSSavePanel()
        let ext = excel ? "xlsx" : "csv"
        dialog.nameFieldStringValue = "GPT Pulse." + ext
        if let type = UTType(filenameExtension: ext) { dialog.allowedContentTypes = [type] }
        guard dialog.runModal() == .OK, let url = dialog.url else { return }
        working = true
        let names = headers, saved = rows
        Task {
            defer { working = false }
            do {
                try await Task.detached(priority: .userInitiated) {
                    try ReportExport.write(headers: names, rows: saved, to: url, excel: excel)
                }.value
            } catch { failed = true }
        }
    }
}
