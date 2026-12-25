import Foundation

/// A document belonging to one host window. An unresolved document must not
/// select a background conversation just because it was the last to write.
struct WindowSession: Equatable, Sendable {
    var title: String = ""
    var route: String?
    var desktopId: String?
    var onlyWindow = false

    // The desktop stores the route either as plain text or a JSON string.
    static func path(in route: String?) -> String? {
        guard var raw = route?.trimmingCharacters(in: .whitespacesAndNewlines),
              !raw.isEmpty, raw.utf8.count <= 4_096 else { return nil }
        if raw.first == "\"" {
            guard let decoded = try? JSONDecoder().decode(String.self, from: Data(raw.utf8)) else { return nil }
            raw = decoded
        }
        guard let parts = URLComponents(string: raw) else { return nil }
        if let hash = parts.fragment, hash.hasPrefix("/") {
            return hash.components(separatedBy: "?").first
        }
        if parts.scheme?.lowercased() == "codex", parts.host?.lowercased() == "local" {
            return "/local" + parts.path
        }
        return parts.path
    }

    static func threadId(in route: String?) -> String? {
        guard let path = path(in: route), path.hasPrefix("/local/") else { return nil }
        var id = String(path.dropFirst("/local/".count))
        if id.last == "/" { id.removeLast() }
        guard id.utf8.count == 36, let uuid = UUID(uuidString: id) else { return nil }
        return uuid.uuidString.lowercased()
    }

    private static func clean(_ title: String) -> String {
        title.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
    }

    func resolve<S: Sequence>(_ names: S) -> String? where S.Element == (String, String) {
        if let id = Self.threadId(in: route) { return id }
        if let path = Self.path(in: route), let first = path.split(separator: "/").first {
            // A new chat, settings or invalid local route can retain the previous
            // window title until the web document has finished navigating.
            if ["new", "settings", "local", "login", "preferences"].contains(first.lowercased()) {
                return nil
            }
        }
        let caption = Self.clean(title)
        guard !caption.isEmpty, !["chatgpt", "codex"].contains(caption.lowercased()) else {
            return onlyWindow ? desktopId : nil
        }
        var titles: Set<String> = [caption]
        for app in ["ChatGPT", "Codex"] {
            for separator in [" - ", " — ", " – "] {
                if caption.hasSuffix(separator + app) {
                    titles.insert(String(caption.dropLast((separator + app).count)))
                }
                if caption.hasPrefix(app + separator) {
                    titles.insert(String(caption.dropFirst((app + separator).count)))
                }
            }
        }
        titles.remove("")
        var candidates = Set<String>()
        for (id, title) in names where titles.contains(Self.clean(title)) {
            candidates.insert(id)
        }
        if candidates.count == 1 { return candidates.first }
        if onlyWindow, let desktopId, candidates.contains(desktopId) { return desktopId }
        return nil
    }
}
