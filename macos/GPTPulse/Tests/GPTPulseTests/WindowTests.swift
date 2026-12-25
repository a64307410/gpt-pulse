import Foundation
import XCTest
#if canImport(SQLite3)
import SQLite3
#endif
@testable import GPTPulse

final class WindowTests: XCTestCase {
    private let a = "00000000-0000-4000-8000-00000000000a"
    private let b = "00000000-0000-4000-8000-00000000000b"

    func testExactLocalRoutes() {
        for route in ["\"/local/\(a)\"", "/local/\(a.uppercased())/?x=y",
                      "app://-/local/\(a)", "app://-/#/local/\(a)?view=chat", "codex://local/\(a)"] {
            XCTAssertEqual(WindowSession.threadId(in: route), a)
        }
        for route in ["/new", "/local/not-an-id", "/other/local/\(a)", "/local/\(a)/extra", "?id=\(a)"] {
            XCTAssertNil(WindowSession.threadId(in: route))
        }
    }

    func testVisibleDocumentWinsEvenWhenAnotherWindowIsActive() {
        let names = [(a, "历史 会话"), (b, "运行中")]
        XCTAssertEqual(WindowSession(title: "历史   会话 — Codex", desktopId: b).resolve(names), a)
        XCTAssertEqual(WindowSession(title: "历史 会话", route: "/local/\(b)", desktopId: a)
            .resolve(names), b)
        XCTAssertNil(WindowSession(title: "ChatGPT", desktopId: b).resolve(names))
        XCTAssertNil(WindowSession(title: "", desktopId: b).resolve(names))
        XCTAssertEqual(WindowSession(title: "Codex", desktopId: b, onlyWindow: true).resolve(names), b)
    }

    func testAmbiguousSessionsAndInactiveDocumentsDoNotReuseLastRoute() {
        let names = [(a, "重名会话"), (b, "重名会话")]
        XCTAssertNil(WindowSession(title: "重名会话", desktopId: b).resolve(names))
        XCTAssertEqual(WindowSession(title: "重名会话", desktopId: b, onlyWindow: true).resolve(names), b)
        XCTAssertNil(WindowSession(title: "其他未索引会话", desktopId: b, onlyWindow: true).resolve(names))
        for route in ["/new", "app://-/settings/profile", "/local/invalid"] {
            XCTAssertNil(WindowSession(title: "重名会话", route: route, desktopId: b, onlyWindow: true)
                .resolve(names))
        }
    }

    #if canImport(SQLite3)
    func testDesktopRouteIsReadOnlyAndProfileConflictsAreRejected() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }
        let file = directory.appendingPathComponent(".codex-global-state.sqlite")
        XCTAssertNil(WindowSession.desktopId(in: directory, hostBundleId: "com.openai.codex"))
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))

        var db: OpaquePointer?
        defer { if let db { sqlite3_close(db) } }
        XCTAssertEqual(sqlite3_open(file.path, &db), SQLITE_OK)
        XCTAssertEqual(sqlite3_exec(db, "PRAGMA journal_mode=WAL; CREATE TABLE settings(key, value);",
                                    nil, nil, nil), SQLITE_OK)
        func append(_ id: String) {
            let sql = "INSERT INTO settings VALUES ('desktop-last-route-v1','\"/local/\(id)\"')"
            XCTAssertEqual(sqlite3_exec(db, sql, nil, nil, nil), SQLITE_OK)
        }
        append(a)
        for host in ["com.openai.chat", "com.openai.chatgpt", ""] {
            XCTAssertNil(WindowSession.desktopId(in: directory, hostBundleId: host))
        }
        XCTAssertEqual(WindowSession.desktopId(in: directory, hostBundleId: "com.openai.codex"), a)
        append(b)
        XCTAssertNil(WindowSession.desktopId(in: directory, hostBundleId: "com.openai.codex"))
    }
    #endif
}
