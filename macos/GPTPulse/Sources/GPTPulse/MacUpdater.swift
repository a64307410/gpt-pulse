import AppKit
import CryptoKit
import Darwin
import Foundation
import SwiftUI

final class UpdateTransport: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    static func isAllowedRedirectTarget(_ url: URL?) -> Bool {
        guard let url,
              let parts = URLComponents(url: url, resolvingAgainstBaseURL: false),
              parts.scheme?.lowercased() == "https",
              parts.host?.isEmpty == false,
              parts.user == nil,
              parts.password == nil else {
            return false
        }
        return true
    }

    static func validatedRedirectRequest(from sourceURL: URL?, to request: URLRequest) -> URLRequest? {
        guard isAllowedRedirectTarget(sourceURL),
              isAllowedRedirectTarget(request.url) else {
            return nil
        }
        var sanitized = request
        sanitized.httpShouldHandleCookies = false
        sanitized.setValue(nil, forHTTPHeaderField: "Authorization")
        return sanitized
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(Self.validatedRedirectRequest(from: response.url, to: request))
    }

    func read(_ url: URL, limit: Int) async throws -> Data {
        guard Self.isAllowedRedirectTarget(url) else {
            throw UpdateIssue("更新地址必须使用无凭据的 HTTPS 协议")
        }
        let config = URLSessionConfiguration.ephemeral
        config.httpShouldSetCookies = false
        config.urlCredentialStorage = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        config.timeoutIntervalForRequest = 15
        config.timeoutIntervalForResource = 90
        let session = URLSession(configuration: config, delegate: self, delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        let (stream, response) = try await session.bytes(from: url)
        guard let http = response as? HTTPURLResponse, http.statusCode == 200,
              Self.isAllowedRedirectTarget(http.url),
              http.expectedContentLength <= Int64(limit) else {
            throw UpdateIssue("无法从 GitHub 获取有效的更新文件")
        }
        var data = Data()
        if http.expectedContentLength > 0 { data.reserveCapacity(Int(http.expectedContentLength)) }
        for try await byte in stream {
            guard data.count < limit else { throw UpdateIssue("更新文件过大") }
            data.append(byte)
        }
        return data
    }
}

extension MacUpdatePackage {
    static var installed: URL {
        files.homeDirectoryForCurrentUser.appendingPathComponent("Applications/GPT Pulse.app", isDirectory: true)
    }

    private static func run(_ executable: String, _ arguments: [String]) throws -> String {
        let tool = Process()
        tool.executableURL = URL(fileURLWithPath: executable)
        tool.arguments = arguments
        let pipe = Pipe()
        tool.standardError = pipe
        tool.standardOutput = pipe
        try tool.run()
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        tool.waitUntilExit()
        guard tool.terminationStatus == 0 else { throw UpdateIssue("应用签名或处理器架构校验失败") }
        return String(decoding: data, as: UTF8.self)
    }

    /// An ad-hoc signature proves integrity only. It can never authorize auto-install.
    static func verifiedTeam(_ app: URL) throws -> String? {
        let check = ["--verify", "--strict", "--all-architectures"]
        let identifier = "identifier \"\(MacRelease.identifier)\""
        _ = try run("/usr/bin/codesign", check + ["-R=" + identifier, app.path])
        let detail = try run("/usr/bin/codesign", ["-d", "--verbose=4", app.path])
        let lines = detail.components(separatedBy: .newlines)
        if lines.contains("Signature=adhoc") { return nil }
        guard let line = lines.first(where: { $0.hasPrefix("TeamIdentifier=") }) else {
            throw UpdateIssue("签名缺少开发团队信息")
        }
        let team = String(line.dropFirst("TeamIdentifier=".count))
        guard team.utf8.count == 10,
              team.utf8.allSatisfy({ (48...57).contains($0) || (65...90).contains($0) }) else {
            throw UpdateIssue("无效的开发团队标识")
        }
        let requirement = identifier + " and anchor apple generic and certificate leaf[subject.OU] = \"\(team)\""
        _ = try run("/usr/bin/codesign", check + ["-R=" + requirement, app.path])
        return team
    }

    static func isInstalled(_ app: URL) -> Bool {
        app.standardizedFileURL.path == installed.standardizedFileURL.path &&
            app.resolvingSymlinksInPath().path == app.standardizedFileURL.path
    }

    static func cleanupBackups(in directory: URL = installed.deletingLastPathComponent()) {
        guard let items = try? files.contentsOfDirectory(
            at: directory,
            includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey],
            options: []
        ) else { return }
        let prefix = ".GPTPulse-backup-"
        for item in items {
            let name = item.lastPathComponent
            guard name.hasPrefix(prefix),
                  UUID(uuidString: String(name.dropFirst(prefix.count))) != nil else { continue }
            let values = try? item.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
            guard values?.isSymbolicLink != true, values?.isDirectory == true else { continue }
            try? files.removeItem(at: item)
        }
    }

    static func stage(_ release: MacRelease, current: String, automatic: Bool) async throws -> URL {
        guard let (url, expected) = release.archive, try release.newer(than: current) else {
            throw UpdateIssue("未发布适用架构的更新包")
        }
        let sourceTeam = try verifiedTeam(installed)
        if automatic && sourceTeam == nil { throw UpdateIssue("本地签名版本需要手动确认更新") }
        let data = try await UpdateTransport().read(url, limit: 64 * 1024 * 1024)
        let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        guard digest == expected else { throw UpdateIssue("更新包 SHA-256 校验失败") }
        let staging = installed.deletingLastPathComponent().appendingPathComponent(".GPTPulse-backup-" + UUID().uuidString)
        try files.createDirectory(at: staging, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        let candidate = staging.appendingPathComponent("GPT Pulse.app", isDirectory: true)
        do {
            try unpack(data, into: candidate)
            let plist = try Data(contentsOf: candidate.appendingPathComponent("Contents/Info.plist"))
            guard let metadata = try PropertyListSerialization.propertyList(from: plist, format: nil) as? [String: Any],
                  metadata["CFBundleIdentifier"] as? String == MacRelease.identifier,
                  metadata["CFBundleExecutable"] as? String == "GPTPulse",
                  metadata["CFBundlePackageType"] as? String == "APPL",
                  metadata["CFBundleShortVersionString"] as? String == release.version,
                  metadata["CFBundleVersion"] as? String == release.version else {
                throw UpdateIssue("更新包中的应用标识或版本不匹配")
            }
            let executable = candidate.appendingPathComponent("Contents/MacOS/GPTPulse")
            _ = try run("/usr/bin/lipo", [executable.path, "-verify_arch", MacRelease.arch])
            let newTeam = try verifiedTeam(candidate)
            if let sourceTeam, newTeam != sourceTeam { throw UpdateIssue("开发团队签名不匹配") }
            guard try verifiedTeam(installed) == sourceTeam else { throw UpdateIssue("已安装的版本发生变化") }
            return candidate
        } catch {
            try? files.removeItem(at: staging)
            throw error
        }
    }

    static func swap(with backup: URL) throws {
        guard renamex_np(installed.path, backup.path, UInt32(RENAME_SWAP)) == 0 else {
            throw UpdateIssue("无法交换应用文件，请检查 ~/Applications 的写入权限")
        }
    }

    @MainActor
    static func activate(_ candidate: URL) async throws {
        do { try swap(with: candidate) }
        catch {
            try? files.removeItem(at: candidate.deletingLastPathComponent())
            throw error
        }
        var replacement: NSRunningApplication?
        do {
            let config = NSWorkspace.OpenConfiguration()
            config.activates = false
            config.createsNewApplicationInstance = true
            config.arguments = ["--follow", "--replace-pid", String(ProcessInfo.processInfo.processIdentifier)]
            let next = try await NSWorkspace.shared.openApplication(at: installed, configuration: config)
            guard next.processIdentifier != ProcessInfo.processInfo.processIdentifier else {
                throw UpdateIssue("新版本未启动")
            }
            replacement = next
            for _ in 0..<60 {
                if next.isTerminated { break }
                if next.isFinishedLaunching {
                    try await Task.sleep(nanoseconds: 750_000_000)
                    if !next.isTerminated { NSApp.terminate(nil); return }
                    break
                }
                try await Task.sleep(nanoseconds: 200_000_000)
            }
            throw UpdateIssue("新版本启动超时")
        } catch {
            _ = replacement?.terminate()
            do { try swap(with: candidate) }
            catch { throw UpdateIssue("恢复失败，旧版保存在 \(candidate.path)") }
            try? files.removeItem(at: candidate.deletingLastPathComponent())
            throw UpdateIssue("新版本启动失败，已恢复旧版")
        }
    }
}

@MainActor
final class MacUpdater: ObservableObject {
    static let current = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "1.3.7"

    nonisolated static func initialMode(defaults: UserDefaults = .standard,
                                        env: [String: String] = ProcessInfo.processInfo.environment,
                                        defaultRepo: String = MacRelease.githubRepo) -> String {
        guard MacRelease.isConfigured(defaults: defaults, env: env, defaultRepo: defaultRepo) else { return "off" }
        let saved = defaults.string(forKey: "updateMode") ?? "auto"
        return ["auto", "manual", "off"].contains(saved) ? saved : "off"
    }

    @Published private(set) var mode = MacUpdater.initialMode()
    @Published private(set) var busy = false
    @Published private(set) var status = ""
    @Published private(set) var checked: Date?
    @Published private(set) var available: MacRelease?
    private var timer: Timer?
    private var cleanedBackups = false
    private var enabled: Bool {
        Bundle.main.bundleIdentifier == MacRelease.identifier &&
            ProcessInfo.processInfo.environment["XCTestConfigurationFilePath"] == nil &&
            NSClassFromString("XCTestCase") == nil
    }

    func start() {
        guard enabled else { return }
        if !cleanedBackups && MacUpdatePackage.isInstalled(Bundle.main.bundleURL) {
            cleanedBackups = true
            Task.detached(priority: .utility) {
                try? await Task.sleep(nanoseconds: 2_000_000_000)
                MacUpdatePackage.cleanupBackups()
            }
        }
        guard MacRelease.isConfigured(), mode != "off", timer == nil else { return }
        let timer = Timer.scheduledTimer(withTimeInterval: 1_800, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.check() }
        }
        timer.fireDate = Date().addingTimeInterval(3)
        self.timer = timer
    }

    func choose(_ mode: String) {
        guard !busy, ["auto", "manual", "off"].contains(mode) else { return }
        if mode != "off" && !MacRelease.isConfigured() {
            self.mode = "off"
            status = "尚未配置 GitHub 更新仓库，默认保持关闭"
            available = nil
            return
        }
        self.mode = mode
        UserDefaults.standard.set(mode, forKey: "updateMode")
        if mode == "off" {
            timer?.invalidate()
            timer = nil
            status = "已关闭更新检查"
            available = nil
        } else {
            start()
            check()
        }
    }

    func check() {
        guard !busy, mode != "off" else { return }
        guard let manifest = MacRelease.manifestURL() else {
            mode = "off"
            status = "尚未配置 GitHub 更新源"
            return
        }
        guard enabled else { status = "请在已安装的 GPT Pulse 中检查更新"; return }
        busy = true
        status = "正在检查 GitHub 版本…"
        available = nil
        Task {
            defer { busy = false; checked = Date() }
            do {
                let data = try await UpdateTransport().read(manifest, limit: 128 * 1024)
                let release = try JSONDecoder().decode(MacRelease.self, from: data)
                guard try release.newer(than: Self.current) else { status = "当前已是最新版本"; return }
                guard release.archive != nil else {
                    status = "发现 v\(release.version)，尚无 \(MacRelease.arch) 安装包"
                    return
                }
                guard MacUpdatePackage.isInstalled(Bundle.main.bundleURL) else {
                    status = "发现 v\(release.version)，请在 ~/Applications 中的已安装版本更新"
                    return
                }
                available = release
                status = "发现 v\(release.version)"
                if mode == "auto" {
                    let signed = try await Task.detached {
                        try MacUpdatePackage.verifiedTeam(MacUpdatePackage.installed) != nil
                    }.value
                    if signed { try await perform(release, automatic: true) }
                    else { status += " · 本地签名版本需要手动确认" }
                }
            } catch { status = "检查或更新失败 · " + error.localizedDescription }
        }
    }

    func install() {
        guard !busy, enabled, mode != "off", let release = available else { return }
        busy = true
        Task {
            defer { busy = false }
            do { try await perform(release, automatic: false) }
            catch { status = "更新失败 · " + error.localizedDescription }
        }
    }

    private func perform(_ release: MacRelease, automatic: Bool) async throws {
        guard MacUpdatePackage.isInstalled(Bundle.main.bundleURL) else { throw UpdateIssue("请在安装目录运行") }
        status = "下载并核验 v\(release.version)…"
        let candidate = try await MacUpdatePackage.stage(release, current: Self.current, automatic: automatic)
        status = "备份并重启…"
        try await MacUpdatePackage.activate(candidate)
    }
}

@MainActor
struct MacUpdateView: View {
    @ObservedObject var updater: MacUpdater
    @State private var confirming = false

    var body: some View {
        let configured = MacRelease.isConfigured()
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("版本更新").font(.system(size: 15, weight: .semibold))
                Text("v\(MacUpdater.current) · \(MacRelease.arch)").foregroundStyle(PulsePalette.text2)
                Spacer()
                if let date = updater.checked {
                    Text("最近检查 " + date.formatted(date: .omitted, time: .shortened))
                        .foregroundStyle(PulsePalette.muted)
                } else if !configured {
                    Text("未配置 GitHub 源 · 零外连").font(.caption).foregroundStyle(PulsePalette.muted)
                }
            }
            HStack {
                Picker("版本更新", selection: Binding(get: { updater.mode }, set: { updater.choose($0) })) {
                    Text("自动更新").tag("auto")
                    Text("仅提示新版本，手动更新").tag("manual")
                    Text("关闭更新").tag("off")
                }.pickerStyle(.segmented).labelsHidden()
                Button("检查更新") { updater.check() }.disabled(updater.mode == "off" || !configured)
                if let release = updater.available {
                    Button("安装 v\(release.version)") { confirming = true }
                }
            }.disabled(updater.busy)
            if !updater.status.isEmpty { Text(updater.status).foregroundStyle(PulsePalette.blue) }
            if let release = updater.available { Text(release.notes).foregroundStyle(PulsePalette.text2) }
            Text("更新源使用 GitHub 发行清单；未配置仓库标识时默认关闭更新检查，不发起任何联网请求。仅同一开发团队签名可自动安装，更新前校验 SHA-256 并备份旧版。")
                .font(.system(size: 12)).foregroundStyle(PulsePalette.muted)
        }
        .alert("安装并重启 GPT Pulse？", isPresented: $confirming) {
            Button("取消", role: .cancel) {}
            Button("安装并重启") { updater.install() }
        } message: {
            Text("更新来自已配置的 GitHub 仓库。若当前应用为本地签名，无法验证更新与当前版本的开发者身份一致。")
        }
    }
}
