import Foundation
import XCTest
@testable import GPTPulse

final class UpdaterTests: XCTestCase {
    private func freshDefaults() -> UserDefaults {
        let name = "com.gptpulse.tests.updater." + UUID().uuidString
        let suite = UserDefaults(suiteName: name)!
        addTeardownBlock { suite.removePersistentDomain(forName: name) }
        return suite
    }

    func testUnconfiguredDefaultStaysOffAndNeverPhonesHome() {
        let defaults = freshDefaults()
        let digest = String(repeating: "a", count: 64)
        let release = MacRelease(version: "1.3.10", notes: "", files: [MacRelease.arch: digest])

        XCTAssertFalse(MacRelease.isConfigured(defaults: defaults, env: [:], defaultRepo: ""))
        XCTAssertNil(MacRelease.manifestURL(defaults: defaults, env: [:], defaultRepo: ""))
        XCTAssertNil(release.archive(defaults: defaults, env: [:], defaultRepo: ""))
        XCTAssertEqual(MacUpdater.initialMode(defaults: defaults, env: [:], defaultRepo: ""), "off")

        // Even when static githubRepo is stamped at export time, explicit empty env override or invalid overrides fail closed.
        let stamped = "stamped-org/gpt-pulse"
        XCTAssertTrue(MacRelease.isConfigured(defaults: defaults, env: [:], defaultRepo: stamped))
        XCTAssertEqual(MacUpdater.initialMode(defaults: defaults, env: [:], defaultRepo: stamped), "auto")
        XCTAssertFalse(MacRelease.isConfigured(defaults: defaults, env: ["GPTPULSE_GITHUB_REPO": ""], defaultRepo: stamped))
        XCTAssertEqual(MacUpdater.initialMode(defaults: defaults, env: ["GPTPULSE_GITHUB_REPO": ""], defaultRepo: stamped), "off")

        for invalidRepo in ["", "a64307410/gpt-pulse", "../evil/repo", "./.", "onlyone", "a/b/c", "bad space/repo"] {
            XCTAssertNil(MacRelease.validRepo(invalidRepo))
            XCTAssertFalse(MacRelease.isConfigured(defaults: defaults, env: ["GPTPULSE_GITHUB_REPO": invalidRepo], defaultRepo: stamped))
        }
        for invalidURL in ["", "http://example.com/release.json", "https://user@example.com/release.json",
                           "https://example.com/release.json?x=1", "https://example.com/release.json#frag"] {
            if !invalidURL.isEmpty {
                XCTAssertNil(MacRelease.validHTTPS(invalidURL))
            }
            XCTAssertFalse(MacRelease.isConfigured(defaults: defaults, env: ["GPTPULSE_MANIFEST_URL": invalidURL], defaultRepo: stamped))
        }
    }

    func testReleaseIsArchitectureSpecificConfigurableAndOnlyUpgrades() throws {
        let defaults = freshDefaults()
        let digest = String(repeating: "a", count: 64)
        let release = MacRelease(version: "1.3.10", notes: "", files: [MacRelease.arch: digest])
        XCTAssertTrue(try release.newer(than: "1.3.9"))
        XCTAssertFalse(try release.newer(than: "1.3.10"))
        XCTAssertFalse(try release.newer(than: "1.4.0"))

        let env = ["GPTPULSE_GITHUB_REPO": "example-org/gpt-pulse"]
        XCTAssertTrue(MacRelease.isConfigured(defaults: defaults, env: env))
        XCTAssertEqual(MacUpdater.initialMode(defaults: defaults, env: env), "auto")
        defaults.set("manual", forKey: "updateMode")
        XCTAssertEqual(MacUpdater.initialMode(defaults: defaults, env: env), "manual")

        let expectedBase = "https://raw.githubusercontent.com/example-org/gpt-pulse/main/macos/GPTPulse/"
        XCTAssertEqual(MacRelease.manifestURL(defaults: defaults, env: env)?.absoluteString,
                       expectedBase + "release.json")
        XCTAssertEqual(release.archive(defaults: defaults, env: env)?.0.absoluteString,
                       "https://github.com/example-org/gpt-pulse/releases/download/v1.3.10/GPTPulse-1.3.10-\(MacRelease.arch).tar")

        let customEnv = ["GPTPULSE_MANIFEST_URL": "https://releases.example.org/macos/release.json"]
        XCTAssertEqual(MacRelease.manifestURL(defaults: defaults, env: customEnv)?.absoluteString,
                       "https://releases.example.org/macos/release.json")
        XCTAssertEqual(release.archive(defaults: defaults, env: customEnv)?.0.absoluteString,
                       "https://releases.example.org/macos/releases/GPTPulse-1.3.10-\(MacRelease.arch).tar")

        let ghReleasesEnv = ["GPTPULSE_MANIFEST_URL": "https://github.com/example-org/gpt-pulse/releases/download/v1.3.10/release.json"]
        XCTAssertEqual(release.archive(defaults: defaults, env: ghReleasesEnv)?.0.absoluteString,
                       "https://github.com/example-org/gpt-pulse/releases/download/v1.3.10/GPTPulse-1.3.10-\(MacRelease.arch).tar")

        // Explicit archive URL in manifest JSON must still be strict credential-free HTTPS + 64-hex SHA-256.
        let explicitJSON = """
        {"version":"1.3.10","notes":"ok","files":{"\(MacRelease.arch)":{"sha256":"\(digest)","url":"https://cdn.example.org/dist/GPTPulse-1.3.10-\(MacRelease.arch).tar"}}}
        """
        let decodedExplicit = try JSONDecoder().decode(MacRelease.self, from: Data(explicitJSON.utf8))
        XCTAssertEqual(decodedExplicit.archive(defaults: defaults, env: env)?.0.absoluteString,
                       "https://cdn.example.org/dist/GPTPulse-1.3.10-\(MacRelease.arch).tar")

        let badExplicit = MacRelease(
            version: "1.3.10",
            notes: "",
            files: [MacRelease.arch: digest],
            urls: [MacRelease.arch: "http://cdn.example.org/GPTPulse-1.3.10-\(MacRelease.arch).tar"]
        )
        XCTAssertNil(badExplicit.archive(defaults: defaults, env: env))

        XCTAssertNil(MacRelease(version: "1.4.0", notes: "", files: [:]).archive(defaults: defaults, env: env))
        XCTAssertNil(MacRelease(version: "../1.4.0", notes: "", files: [MacRelease.arch: digest]).archive(defaults: defaults, env: env))
        XCTAssertNil(MacRelease(version: "1.4.0", notes: "", files: [MacRelease.arch: "abc"]).archive(defaults: defaults, env: env))
        XCTAssertThrowsError(try release.newer(than: ""))
    }

    func testUpdateTransportAllowsHTTPSRedirectsAndBlocksDowngradesOrCredentials() throws {
        let source = try XCTUnwrap(URL(string: "https://github.com/example-org/gpt-pulse/releases/download/v1.3.10/GPTPulse-1.3.10-arm64.tar"))
        let cdn = try XCTUnwrap(URL(string: "https://objects.githubusercontent.com/github-production-release-asset/12345?X-Amz-Algorithm=AWS4-HMAC-SHA256"))
        var redirectReq = URLRequest(url: cdn)
        redirectReq.setValue("Bearer should-not-forward", forHTTPHeaderField: "Authorization")

        let approved = try XCTUnwrap(UpdateTransport.validatedRedirectRequest(from: source, to: redirectReq))
        XCTAssertEqual(approved.url, cdn)
        XCTAssertNil(approved.value(forHTTPHeaderField: "Authorization"))
        XCTAssertFalse(approved.httpShouldHandleCookies)

        let httpDowngrade = try XCTUnwrap(URL(string: "http://objects.githubusercontent.com/asset.tar"))
        XCTAssertNil(UpdateTransport.validatedRedirectRequest(from: source, to: URLRequest(url: httpDowngrade)))

        let withUserInfo = try XCTUnwrap(URL(string: "https://token:secret@objects.githubusercontent.com/asset.tar"))
        XCTAssertNil(UpdateTransport.validatedRedirectRequest(from: source, to: URLRequest(url: withUserInfo)))
        XCTAssertFalse(UpdateTransport.isAllowedRedirectTarget(httpDowngrade))
        XCTAssertFalse(UpdateTransport.isAllowedRedirectTarget(withUserInfo))
    }

    func testCleanupBackupsRemovesOnlyOrphanedUUIDBackupDirectories() throws {
        let fm = FileManager.default
        let temp = fm.temporaryDirectory.appendingPathComponent("pulse-backups-" + UUID().uuidString, isDirectory: true)
        try fm.createDirectory(at: temp, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: temp) }

        let orphan = temp.appendingPathComponent(".GPTPulse-backup-" + UUID().uuidString, isDirectory: true)
        try fm.createDirectory(at: orphan.appendingPathComponent("GPT Pulse.app/Contents", isDirectory: true), withIntermediateDirectories: true)
        try Data("old".utf8).write(to: orphan.appendingPathComponent("GPT Pulse.app/Contents/Info.plist"))

        let installedApp = temp.appendingPathComponent("GPT Pulse.app", isDirectory: true)
        try fm.createDirectory(at: installedApp, withIntermediateDirectories: true)

        let nonUUIDHidden = temp.appendingPathComponent(".GPTPulse-backup-manual-keep", isDirectory: true)
        try fm.createDirectory(at: nonUUIDHidden, withIntermediateDirectories: true)

        let externalTarget = fm.temporaryDirectory.appendingPathComponent("pulse-ext-" + UUID().uuidString, isDirectory: true)
        try fm.createDirectory(at: externalTarget, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: externalTarget) }
        let symlinkBackup = temp.appendingPathComponent(".GPTPulse-backup-" + UUID().uuidString)
        try fm.createSymbolicLink(at: symlinkBackup, withDestinationURL: externalTarget)

        MacUpdatePackage.cleanupBackups(in: temp)

        XCTAssertFalse(fm.fileExists(atPath: orphan.path))
        XCTAssertTrue(fm.fileExists(atPath: installedApp.path))
        XCTAssertTrue(fm.fileExists(atPath: nonUUIDHidden.path))
        XCTAssertTrue(fm.fileExists(atPath: externalTarget.path))
    }

    private func entry(_ path: String, kind: UInt8 = 48) -> Data {
        var data = Data(repeating: 0, count: 1024)
        func insert(_ text: String, at offset: Int) {
            data.replaceSubrange(offset..<(offset + text.utf8.count), with: text.utf8)
        }
        insert(path, at: 0)
        insert("00000000001", at: 124)
        data[156] = kind
        insert("ustar", at: 257)
        data[512] = 65
        return data
    }

    func testFixedArchiveLayoutRejectsLinksPathsAdditionalFilesAndTruncation() throws {
        let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: temp) }
        let tail = entry("MacOS/GPTPulse") + entry("_CodeSignature/CodeResources")
        let end = Data(repeating: 0, count: 1024)
        let archive = entry("Info.plist") + tail + end
        let app = temp.appendingPathComponent("pulse.app")
        try MacUpdatePackage.unpack(archive, into: app)
        XCTAssertEqual(try Data(contentsOf: app.appendingPathComponent("Contents/MacOS/GPTPulse")), Data([65]))
        let attacks = [
            entry("../other") + tail + end,
            entry("Info.plist", kind: 50) + tail + end,
            entry("Info.plist") + tail + entry("extra") + end,
            Data(archive.prefix(700))
        ]
        for (index, data) in attacks.enumerated() {
            XCTAssertThrowsError(try MacUpdatePackage.unpack(data, into: temp.appendingPathComponent("bad\(index)")))
        }
    }
}
