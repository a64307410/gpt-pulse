import ApplicationServices
import Foundation

/// Everything here runs on a serial background queue. Query window/document
/// metadata only. Never request text/value attributes or walk a web area.
struct WindowSessionProbe: Sendable {
    let pid: pid_t
    let number: CGWindowID
    let bounds: CGRect          // Quartz coordinates, same system as AX
    let singleHostBundleId: String?

    var key: String { "\(pid):\(number)" }

    private func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success else { return nil }
        return value
    }

    private func readWindow(_ app: AXUIElement) -> AXUIElement? {
        guard let object = attribute(app, kAXFocusedWindowAttribute) ?? attribute(app, kAXMainWindowAttribute),
              CFGetTypeID(object) == AXUIElementGetTypeID() else { return nil }
        let window = object as! AXUIElement
        AXUIElementSetMessagingTimeout(window, 0.15)
        if attribute(window, kAXMinimizedAttribute) as? Bool == true { return nil }
        // AX and Quartz can observe different front windows during a switch.
        // Fail closed until their bounds agree instead of attaching stale data.
        guard let point = attribute(window, kAXPositionAttribute),
              let size = attribute(window, kAXSizeAttribute),
              CFGetTypeID(point) == AXValueGetTypeID(),
              CFGetTypeID(size) == AXValueGetTypeID() else { return nil }
        var origin = CGPoint.zero
        var dimensions = CGSize.zero
        guard AXValueGetValue(point as! AXValue, .cgPoint, &origin),
              AXValueGetValue(size as! AXValue, .cgSize, &dimensions),
              abs(bounds.minX - origin.x) < 3, abs(bounds.minY - origin.y) < 3,
              abs(bounds.width - dimensions.width) < 3, abs(bounds.height - dimensions.height) < 3
        else { return nil }
        return window
    }

    private func document(in window: AXUIElement) -> AXUIElement? {
        // Electron exposes the selected tab's document under an AXWebArea.
        // Only descend through structural containers, never through the page.
        var nodes: [AXUIElement] = [window]
        let containers = ["AXGroup", "AXSplitGroup", "AXScrollArea", "AXTabGroup", "AXLayoutArea"]
        let deadline = ProcessInfo.processInfo.systemUptime + 0.25
        var position = 0
        while position < nodes.count && position < 32 {
            let parent = nodes[position]
            position += 1
            var children: CFArray?
            guard AXUIElementCopyAttributeValues(parent, kAXChildrenAttribute as CFString,
                                                 0, 16, &children) == .success,
                  let elements = children as? [AXUIElement] else { continue }
            for child in elements {
                if ProcessInfo.processInfo.systemUptime > deadline { return nil }
                AXUIElementSetMessagingTimeout(child, 0.15)
                let role = attribute(child, kAXRoleAttribute) as? String ?? ""
                if role == "AXWebArea" || role == "AXDocument" { return child }
                if containers.contains(role) { nodes.append(child) }
            }
        }
        return nil
    }

    private func route(_ element: AXUIElement) -> String? {
        for name in [kAXDocumentAttribute, "AXURL"] {
            let raw = attribute(element, name)
            if let url = raw as? URL { return url.absoluteString }
            if let text = raw as? String, !text.isEmpty { return text }
        }
        return nil
    }

    func resolve(in sessions: [PulseSession]) -> String? {
        guard AXIsProcessTrusted() else { return nil }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.15)
        guard let window = readWindow(app) else { return nil }
        let windowRoute = route(window)
        if let id = WindowSession.threadId(in: windowRoute) { return id }
        let area = document(in: window)
        let documentTitle = area.flatMap { attribute($0, kAXTitleAttribute) as? String }
        let caption = (documentTitle?.isEmpty == false ? documentTitle : nil)
            ?? (attribute(window, kAXTitleAttribute) as? String) ?? ""
        let documentRoute = area.flatMap { route($0) } ?? windowRoute
        var session = WindowSession(title: caption, route: documentRoute)
        let names = sessions.lazy.map { ($0.id, $0.title) }
        if let id = session.resolve(names) { return id }

        // Count even minimized/off-space windows before using an app-wide route.
        // Multiple hosts or an unavailable count mean title matching only.
        var count: CFIndex = 0
        if let singleHostBundleId,
           AXUIElementGetAttributeValueCount(app, kAXWindowsAttribute as CFString, &count) == .success,
           count == 1 {
            session.onlyWindow = true
            session.desktopId = WindowSession.desktopId(in: PulseLogReader.home, hostBundleId: singleHostBundleId)
            return session.resolve(names)
        }
        return nil
    }
}
