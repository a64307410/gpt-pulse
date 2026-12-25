import Foundation

struct MacRelease: Decodable, Sendable {
    let version: String
    let notes: String
    let files: [String: String]
    let urls: [String: String]

    /// Stamped by clean release packaging when publishing to a specific GitHub repository ("owner/repo").
    /// When empty and no custom manifest URL is configured, automatic update checks remain off.
    static let githubRepo = "a64307410/gpt-pulse"
    static let identifier = "com.gptpulse.app"
    #if arch(arm64)
    static let arch = "arm64"
    #else
    static let arch = "x86_64"
    #endif

    private enum CodingKeys: String, CodingKey {
        case version, notes, files, urls
    }

    private struct FileSpec: Decodable {
        let sha256: String
        let url: String?

        private enum SpecKeys: String, CodingKey {
            case sha256, url
        }

        init(from decoder: Decoder) throws {
            if let single = try? decoder.singleValueContainer(),
               let digest = try? single.decode(String.self) {
                self.sha256 = digest
                self.url = nil
                return
            }
            let c = try decoder.container(keyedBy: SpecKeys.self)
            self.sha256 = try c.decode(String.self, forKey: .sha256)
            self.url = try c.decodeIfPresent(String.self, forKey: .url)
        }
    }

    init(version: String, notes: String, files: [String: String], urls: [String: String] = [:]) {
        self.version = version
        self.notes = notes
        self.files = files
        self.urls = urls
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.version = try c.decode(String.self, forKey: .version)
        self.notes = try c.decodeIfPresent(String.self, forKey: .notes) ?? ""
        let rawFiles = try c.decodeIfPresent([String: FileSpec].self, forKey: .files) ?? [:]
        var parsedFiles: [String: String] = [:]
        var parsedURLs = try c.decodeIfPresent([String: String].self, forKey: .urls) ?? [:]
        for (key, spec) in rawFiles {
            parsedFiles[key] = spec.sha256
            if let u = spec.url, !u.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, parsedURLs[key] == nil {
                parsedURLs[key] = u
            }
        }
        self.files = parsedFiles
        self.urls = parsedURLs
    }

    static func validRepo(_ raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !trimmed.contains(".."), !trimmed.contains("\\"),
              !trimmed.contains("<"), !trimmed.contains(">") else { return nil }
        let segments = trimmed.split(separator: "/", omittingEmptySubsequences: false)
        guard segments.count == 2 else { return nil }
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "._-"))
        for part in segments {
            guard !part.isEmpty, part != ".", part.utf8.count <= 100,
                  part.unicodeScalars.allSatisfy({ allowed.contains($0) }) else { return nil }
        }
        return trimmed
    }

    static func validHTTPS(_ raw: String) -> URL? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !trimmed.contains("\\"),
              let parts = URLComponents(string: trimmed),
              parts.scheme?.lowercased() == "https",
              parts.host?.isEmpty == false,
              parts.user == nil, parts.password == nil,
              parts.query == nil, parts.fragment == nil else { return nil }
        return parts.url
    }

    static func validSHA256(_ raw: String) -> String? {
        let normalized = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard normalized.utf8.count == 64,
              normalized.utf8.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }) else {
            return nil
        }
        return normalized
    }

    static func resolvedRepo(defaults: UserDefaults = .standard,
                             env: [String: String] = ProcessInfo.processInfo.environment,
                             defaultRepo: String = githubRepo) -> String? {
        if let envRepo = env["GPTPULSE_GITHUB_REPO"] {
            return validRepo(envRepo)
        }
        if let saved = defaults.string(forKey: "githubRepo"), !saved.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return validRepo(saved)
        }
        return validRepo(defaultRepo)
    }

    static func rawBase(for repo: String) -> String? {
        guard let slug = validRepo(repo) else { return nil }
        return "https://raw.githubusercontent.com/\(slug)/main/macos/GPTPulse/"
    }

    static func releaseArchiveURL(for repo: String, version: String, arch: String = Self.arch) -> URL? {
        guard let slug = validRepo(repo), parts(version) != nil else { return nil }
        return validHTTPS("https://github.com/\(slug)/releases/download/v\(version)/GPTPulse-\(version)-\(arch).tar")
    }

    private static func manifestArchiveURL(from manifest: URL, version: String, arch: String) -> URL {
        let fileName = "GPTPulse-\(version)-\(arch).tar"
        let lowerPath = manifest.path.lowercased()
        if manifest.host?.lowercased() == "github.com", lowerPath.contains("/releases/") {
            return manifest.deletingLastPathComponent().appendingPathComponent(fileName)
        }
        return manifest.deletingLastPathComponent()
            .appendingPathComponent("releases")
            .appendingPathComponent(fileName)
    }

    static func manifestURL(defaults: UserDefaults = .standard,
                            env: [String: String] = ProcessInfo.processInfo.environment,
                            defaultRepo: String = githubRepo) -> URL? {
        if let envManifest = env["GPTPULSE_MANIFEST_URL"] {
            let trimmed = envManifest.trimmingCharacters(in: .whitespacesAndNewlines)
            return trimmed.isEmpty ? nil : validHTTPS(trimmed)
        }
        if let savedManifest = defaults.string(forKey: "manifestURL"),
           !savedManifest.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return validHTTPS(savedManifest)
        }
        guard let repo = resolvedRepo(defaults: defaults, env: env, defaultRepo: defaultRepo),
              let base = rawBase(for: repo) else { return nil }
        return URL(string: base + "release.json")
    }

    static func isConfigured(defaults: UserDefaults = .standard,
                             env: [String: String] = ProcessInfo.processInfo.environment,
                             defaultRepo: String = githubRepo) -> Bool {
        manifestURL(defaults: defaults, env: env, defaultRepo: defaultRepo) != nil
    }

    static func parts(_ version: String) -> [Int]? {
        let components = version.split(separator: ".", omittingEmptySubsequences: false)
        guard components.count == 3, components.allSatisfy({ token in
            !token.isEmpty && token.utf8.count <= 8 && token.utf8.allSatisfy { (48...57).contains($0) }
        }) else { return nil }
        return components.compactMap { Int($0) }
    }

    func newer(than installed: String) throws -> Bool {
        guard let next = Self.parts(version), let old = Self.parts(installed) else {
            throw UpdateIssue("版本信息无效")
        }
        return old.lexicographicallyPrecedes(next)
    }

    func archive(defaults: UserDefaults = .standard,
                 env: [String: String] = ProcessInfo.processInfo.environment,
                 defaultRepo: String = Self.githubRepo) -> (URL, String)? {
        guard Self.parts(version) != nil,
              let rawHash = files[Self.arch],
              let hash = Self.validSHA256(rawHash)
        else { return nil }
        if let explicitURL = urls[Self.arch],
           !explicitURL.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            guard let validURL = Self.validHTTPS(explicitURL) else { return nil }
            return (validURL, hash)
        }
        if let envManifest = env["GPTPULSE_MANIFEST_URL"] {
            let trimmed = envManifest.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, let manifest = Self.validHTTPS(trimmed) else { return nil }
            return (Self.manifestArchiveURL(from: manifest, version: version, arch: Self.arch), hash)
        }
        if let savedManifest = defaults.string(forKey: "manifestURL"),
           !savedManifest.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            guard let manifest = Self.validHTTPS(savedManifest) else { return nil }
            return (Self.manifestArchiveURL(from: manifest, version: version, arch: Self.arch), hash)
        }
        guard let repo = Self.resolvedRepo(defaults: defaults, env: env, defaultRepo: defaultRepo),
              let url = Self.releaseArchiveURL(for: repo, version: version, arch: Self.arch)
        else { return nil }
        return (url, hash)
    }

    var archive: (URL, String)? {
        archive(defaults: .standard, env: ProcessInfo.processInfo.environment, defaultRepo: Self.githubRepo)
    }
}

struct UpdateIssue: LocalizedError {
    let errorDescription: String?
    init(_ text: String) { errorDescription = text }
}

enum MacUpdatePackage {
    private static let contents = ["Info.plist", "MacOS/GPTPulse", "_CodeSignature/CodeResources"]
    static let files = FileManager.default
    /// Read only the exact flat USTAR layout written by scripts/package-update.sh.
    /// Never pass a remote archive to a general-purpose extractor or a shell.
    static func unpack(_ archive: Data, into app: URL) throws {
        let invalid = UpdateIssue("更新包格式无效")
        let directory = app.appendingPathComponent("Contents", isDirectory: true)
        for folder in ["MacOS", "Resources", "_CodeSignature"] {
            try files.createDirectory(at: directory.appendingPathComponent(folder), withIntermediateDirectories: true)
        }
        var offset = archive.startIndex
        for name in contents {
            guard archive.endIndex - offset >= 512 else { throw invalid }
            let header = archive[offset..<(offset + 512)]
            let path = String(decoding: header.prefix(100).prefix { $0 != 0 }, as: UTF8.self)
            let size = String(decoding: header.dropFirst(124).prefix(12).prefix { $0 != 0 }, as: UTF8.self)
                .trimmingCharacters(in: .whitespaces)
            guard path == name, archive[offset + 156] == 48,
                  header.dropFirst(257).prefix(5).elementsEqual("ustar".utf8),
                  header.dropFirst(345).prefix(155).allSatisfy({ $0 == 0 }),
                  let count = Int(size, radix: 8), count > 0, count <= archive.endIndex - offset - 512
            else { throw invalid }
            offset += 512
            let file = directory.appendingPathComponent(name)
            try archive[offset..<(offset + count)].write(to: file, options: .withoutOverwriting)
            if name == "MacOS/GPTPulse" {
                try files.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
            }
            offset += (count + 511) / 512 * 512
        }
        guard archive.endIndex - offset >= 1024, archive[offset...].allSatisfy({ $0 == 0 }) else { throw invalid }
    }
}
