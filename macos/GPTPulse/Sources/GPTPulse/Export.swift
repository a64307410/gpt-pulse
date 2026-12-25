import Foundation

extension ReportRow {
    private static let isoFormatter = ISO8601DateFormatter()
    static let headers = ["序号", "时间", "模型", "调用", "输入", "缓存输入", "未缓存输入", "思考",
                          "其余输出", "总输出", "总用量", "缓存率 (%)", "计时 (s)", "首响 (s)", "首响来源",
                          "首字 (s)", "均速 (tok/s)", "正文流速 (tok/s)", "思考速率 (tok/s)", "费用 (USD)", "状态", "依据"]
    var fields: [String] {
        let t = totals
        func number(_ x: Double?) -> String {
            guard let x, x.isFinite else { return "" }
            return String(format: "%.6f", locale: Locale(identifier: "en_US_POSIX"), x)
        }
        let units = [t.count, t.input, t.cached, t.input - t.cached, t.reasoning, t.output - t.reasoning, t.output, t.tokens]
        let time = Self.isoFormatter.string(from: last.time)
        var result = [label, time, models] + units.map { String($0) }
        result += [number(t.hit.map { $0 * 100 }), number(t.seconds > 0 ? t.seconds : nil), number(signal?.response)]
        result += [signal?.response == nil ? "" : (signal?.responseSource ?? ""), number(t.first), number(t.speed)]
        result += [number(signal?.textRate), number(signal?.reasoningRate), number(t.cost)]
        result += [signal?.label ?? "", signal?.summary ?? ""]
        return result
    }
}

enum ReportExport {
    static func markdown(headers: [String], rows: [[String]]) -> String {
        func line(_ row: [String]) -> String {
            let cells = row.map { $0.replacingOccurrences(of: "\\", with: "\\\\")
                .replacingOccurrences(of: "|", with: "\\|")
                .replacingOccurrences(of: "\n", with: " ").replacingOccurrences(of: "\r", with: " ") }
            return "| " + cells.joined(separator: " | ") + " |"
        }
        return ([line(headers), line(Array(repeating: "---",count: headers.count))] + rows.map(line)).joined(separator: "\n")
    }
    static func csv(headers: [String], rows: [[String]]) -> String {
        func escape(_ value: String) -> String {
            let first = value.trimmingCharacters(in: .whitespacesAndNewlines).first
            let prefix = first.map { "=+-@".contains($0) } == true ? "'" : ""
            return "\"" + prefix + value.replacingOccurrences(of: "\"", with: "\"\"") + "\""
        }
        return "\u{feff}" + ([headers] + rows).map { $0.map(escape).joined(separator: ",") }.joined(separator: "\r\n")
    }

    static func worksheet(headers: [String], rows: [[String]]) -> String {
        var xml = #"<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>"#
        for (idx, values) in ([headers] + rows).enumerated() {
            xml += "<row>"
            for field in values {
                if idx > 0, let integer = Int(field) {
                    xml += "<c><v>\(integer)</v></c>"
                } else if idx > 0, let x = Double(field), x.isFinite {
                    xml += "<c><v>\(x)</v></c>"
                } else {
                    let escaped = String(field.unicodeScalars.filter { $0.value >= 32 || [9,10,13].contains($0.value) }.prefix(32_767))
                        .replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
                        .replacingOccurrences(of: ">", with: "&gt;")
                    xml += "<c t=\"inlineStr\"><is><t xml:space=\"preserve\">\(escaped)</t></is></c>"
                }
            }
            xml += "</row>"
        }
        return xml + "</sheetData></worksheet>"
    }

    static func write(headers: [String], rows: [[String]], to url: URL, excel: Bool) throws {
        if !excel {
            try csv(headers: headers, rows: rows).write(to: url, atomically: true, encoding: .utf8)
            return
        }
        let files = [
            "[Content_Types].xml": #"<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>"#,
            "_rels/.rels": #"<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>"#,
            "xl/workbook.xml": #"<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="GPT Pulse" sheetId="1" r:id="rId1"/></sheets></workbook>"#,
            "xl/_rels/workbook.xml.rels": #"<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>"#,
            "xl/worksheets/sheet1.xml": worksheet(headers: headers, rows: rows)
        ]
        let fm = FileManager.default
        let scratch = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try fm.createDirectory(at: scratch, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: scratch) }
        for (name, content) in files {
            let f = scratch.appendingPathComponent(name)
            try fm.createDirectory(at: f.deletingLastPathComponent(), withIntermediateDirectories: true)
            try content.write(to: f, atomically: true, encoding: .utf8)
        }
        let archive = scratch.appendingPathComponent("pulse.zip")
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        process.currentDirectoryURL = scratch
        process.arguments = ["-q", "-X", "pulse.zip", "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml",
                             "xl/_rels/workbook.xml.rels", "xl/worksheets/sheet1.xml"]
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw CocoaError(.fileWriteUnknown) }
        try Data(contentsOf: archive).write(to: url, options: .atomic)
    }
}
