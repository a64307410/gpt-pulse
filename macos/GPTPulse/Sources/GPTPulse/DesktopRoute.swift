import Foundation
import SQLite3

extension WindowSession {
    /// A read-only connection sees committed WAL changes. The database belongs
    /// to the host; never create it or write a setting to disambiguate a tab.
    static func desktopId(in home: URL, hostBundleId: String) -> String? {
        // ChatGPT can be the only open host after Codex exits. Its window
        // cannot be identified by a stale Codex desktop route.
        guard hostBundleId.lowercased() == "com.openai.codex" else { return nil }
        let file = home.appendingPathComponent(".codex-global-state.sqlite")
        guard FileManager.default.fileExists(atPath: file.path) else { return nil }
        var db: OpaquePointer?
        defer { if let db { sqlite3_close(db) } }
        guard sqlite3_open_v2(file.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK else { return nil }
        var statement: OpaquePointer?
        defer { if let statement { sqlite3_finalize(statement) } }
        let sql = "SELECT DISTINCT value FROM settings WHERE key='desktop-last-route-v1' LIMIT 2"
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK,
              sqlite3_step(statement) == SQLITE_ROW,
              sqlite3_column_bytes(statement, 0) <= 4096,
              let raw = sqlite3_column_text(statement, 0) else { return nil }
        let route = String(cString: raw)
        guard sqlite3_step(statement) == SQLITE_DONE else { return nil }
        return WindowSession.threadId(in: route)
    }
}
