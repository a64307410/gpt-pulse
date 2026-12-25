import AppKit
import ApplicationServices
import SwiftUI

private let pulseShowNotification = Notification.Name("com.gptpulse.app.showPanel")

final class CapsulePanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

final class DetailsPanel: NSPanel {
    var onEscape: (() -> Void)?
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
    override func cancelOperation(_ sender: Any?) {
        onEscape?()
    }
}

final class CapsuleHostingView: NSHostingView<CapsuleView> {
    var onClick: ((CGFloat) -> Void)?
    var onContextMenu: ((NSEvent) -> Void)?
    var onHoverChange: ((Bool) -> Void)?
    var onDragStart: (() -> Void)?
    var onDragEnd: ((NSPoint?) -> Void)?

    private var dragStartMouse: NSPoint = .zero
    private var dragStartOrigin: NSPoint = .zero
    private var didDrag = false
    private var tracking: NSTrackingArea?

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func rightMouseDown(with event: NSEvent) {
        onContextMenu?(event)
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let t = tracking { removeTrackingArea(t) }
        let area = NSTrackingArea(
            rect: .zero,
            options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
            owner: self,
            userInfo: nil
        )
        addTrackingArea(area)
        tracking = area
    }

    override func resetCursorRects() {
        discardCursorRects()
        addCursorRect(bounds, cursor: .pointingHand)
    }

    override func mouseEntered(with event: NSEvent) {
        onHoverChange?(true)
    }

    override func mouseExited(with event: NSEvent) {
        onHoverChange?(false)
    }

    override func mouseDown(with event: NSEvent) {
        dragStartMouse = NSEvent.mouseLocation
        dragStartOrigin = window?.frame.origin ?? .zero
        didDrag = false
    }

    override func mouseDragged(with event: NSEvent) {
        let cur = NSEvent.mouseLocation
        let dx = cur.x - dragStartMouse.x
        let dy = cur.y - dragStartMouse.y
        if !didDrag && hypot(dx, dy) > 6 {
            didDrag = true
            onDragStart?()
        }
        if didDrag {
            let newOrigin = NSPoint(x: dragStartOrigin.x + dx, y: dragStartOrigin.y + dy)
            window?.setFrameOrigin(newOrigin)
        }
    }

    override func mouseUp(with event: NSEvent) {
        if didDrag {
            onDragEnd?(window?.frame.origin)
        } else {
            let x = convert(event.locationInWindow, from: nil).x
            if x >= bounds.maxX - 25 { onContextMenu?(event) }
            else { onClick?(x) }
        }
        didDrag = false
    }
}

@MainActor
final class FollowController: NSObject, NSWindowDelegate {
    let state: PulseState
    let capsulePanel: CapsulePanel
    let detailsPanel: DetailsPanel
    private let capsuleHostView: CapsuleHostingView

    private var timer: Timer?
    private let selfPid = ProcessInfo.processInfo.processIdentifier
    private var hostPid: pid_t = 0
    private let probeQueue = DispatchQueue(label: "com.gptpulse.app.window", qos: .userInitiated)
    private var hostKey: String?
    private var monitoring: Bool?
    private var generation = 0
    private var nextProbe = Date.distantPast
    private var probing = false
    private var syncing = false
    private var lastHostRect: NSRect?
    private var lastWasOwn = false
    private var lastOpenAt = Date.distantPast
    private var isDraggingCapsule = false
    private var standaloneDetails = false

    init(state: PulseState) {
        self.state = state

        capsulePanel = CapsulePanel(
            contentRect: NSRect(x: 0, y: 0, width: 230, height: 30),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        detailsPanel = DetailsPanel(
            contentRect: NSRect(x: 0, y: 0, width: 840, height: 560),
            styleMask: [.borderless, .resizable],
            backing: .buffered,
            defer: false
        )
        capsuleHostView = CapsuleHostingView(rootView: CapsuleView(state: state, hover: state.hoverState))

        super.init()

        capsulePanel.isOpaque = false
        capsulePanel.backgroundColor = .clear
        capsulePanel.hasShadow = true
        capsulePanel.isFloatingPanel = true
        capsulePanel.hidesOnDeactivate = false
        capsulePanel.level = .floating
        capsulePanel.ignoresMouseEvents = false
        capsulePanel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        capsulePanel.contentView = capsuleHostView

        let detailsRoot = DetailsView(state: state)
            .clipShape(RoundedRectangle(cornerRadius: 10))
            .overlay(RoundedRectangle(cornerRadius: 10).stroke(PulsePalette.border, lineWidth: 1))
        let detailsHost = NSHostingView(rootView: detailsRoot)
        detailsPanel.isOpaque = false
        detailsPanel.backgroundColor = .clear
        detailsPanel.hasShadow = true
        detailsPanel.isFloatingPanel = true
        detailsPanel.hidesOnDeactivate = false
        detailsPanel.isMovableByWindowBackground = true
        detailsPanel.isReleasedWhenClosed = false
        detailsPanel.level = .floating
        detailsPanel.minSize = NSSize(width: 740, height: 480)
        detailsPanel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        detailsPanel.delegate = self
        detailsPanel.contentView = detailsHost
        detailsPanel.onEscape = { [weak self] in
            self?.setDetailsVisible(false)
        }

        capsuleHostView.onHoverChange = { [weak self] hovering in
            self?.state.hoverState.isHovering = hovering
        }
        capsuleHostView.onClick = { [weak self] x in
            guard let self else { return }
            if x >= 0 && x < 85 {
                if !self.state.showDetails { self.setDetailsVisible(true) }
                self.state.showRunning = true
                return
            }
            if !self.state.showDetails { self.state.prepareCapsuleOpen() }
            self.setDetailsVisible(!self.state.showDetails)
        }
        capsuleHostView.onContextMenu = { [weak self] event in
            self?.quickMenu(event)
        }
        capsuleHostView.onDragStart = { [weak self] in
            self?.isDraggingCapsule = true
        }
        capsuleHostView.onDragEnd = { [weak self] origin in
            guard let self, self.isDraggingCapsule else { return }
            self.isDraggingCapsule = false
            if let origin, let rect = self.lastHostRect {
                let w = self.capsulePanel.frame.width
                let h = self.capsulePanel.frame.height
                let rightGap = Double(rect.maxX - origin.x - w)
                let topGap = Double(rect.maxY - origin.y - h)
                self.state.setAbsoluteOffset(rightGap: rightGap, topGap: topGap)
            }
            self.sync()
        }

        state.onCapsuleSizeHint = { [weak self] in
            self?.fitCapsuleSize()
            self?.sync()
        }
        state.onOffsetChanged = { [weak self] in
            self?.sync()
        }
        state.onCloseRequested = { [weak self] in
            self?.setDetailsVisible(false)
        }

        fitCapsuleSize()

        timer = Timer.scheduledTimer(withTimeInterval: 0.08, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.sync() }
        }
    }

    func windowWillClose(_ notification: Notification) {
        state.showDetails = false
        state.showRunning = false
        standaloneDetails = false
        if hostKey == nil { setMonitoring(false) }
    }

    private func quickMenu(_ event: NSEvent) {
        let menu = NSMenu()
        let titles = ["实时监控", "用量统计", "调用明细", "控制中心"]
        for (index, title) in titles.enumerated() {
            let item = menu.addItem(withTitle: title, action: #selector(selectTab(_:)), keyEquivalent: "")
            item.tag = index
            item.target = self
            if index == state.selectedTab { item.state = .on }
        }
        menu.addItem(.separator())
        menu.addItem(withTitle: state.paused ? "继续监测" : "暂停监测",
                     action: #selector(togglePause), keyEquivalent: "").target = self
        menu.addItem(withTitle: "立即刷新", action: #selector(refreshWindow), keyEquivalent: "").target = self
        menu.popUp(positioning: nil, at: capsuleHostView.convert(event.locationInWindow, from: nil),
                   in: capsuleHostView)
    }

    @objc private func selectTab(_ sender: NSMenuItem) {
        state.selectedTab = sender.tag
        setDetailsVisible(true)
    }

    @objc private func togglePause() {
        state.paused.toggle()
        if !state.paused { refreshWindow() }
    }

    @objc func refreshWindow() {
        nextProbe = .distantPast
        sync()
        state.refresh(force: true)
    }

    func showFromMenuOrPlugin() {
        if let host = frontWindow() {
            standaloneDetails = false
            follow(host)
            setDetailsVisible(true)
        } else {
            detach()
            standaloneDetails = true
            state.showDetails = true
            lastOpenAt = Date()
            setMonitoring(true)
            state.refresh(force: true)
            detailsPanel.center()
            NSApp.activate(ignoringOtherApps: true)
            detailsPanel.makeKeyAndOrderFront(nil)
        }
    }

    func setDetailsVisible(_ open: Bool) {
        if !open {
            state.showDetails = false
            state.showRunning = false
            standaloneDetails = false
            detailsPanel.orderOut(nil)
            if hostKey == nil { setMonitoring(false) }
            return
        }
        state.refresh(force: true)
        state.showDetails = true
        lastOpenAt = Date()
        if let rect = lastHostRect {
            positionDetails(relativeTo: rect)
        } else {
            detailsPanel.center()
        }
        NSApp.activate(ignoringOtherApps: true)
        detailsPanel.makeKeyAndOrderFront(nil)
    }

    private func matchesHost(_ app: NSRunningApplication) -> Bool {
        guard !app.isTerminated, app.processIdentifier != selfPid else { return false }
        let bid = (app.bundleIdentifier ?? "").lowercased()
        let name = (app.localizedName ?? "").lowercased()
        if bid == "com.gptpulse.app" || bid.contains(".helper") || name.contains("helper") ||
            name.contains("autofill") || name.contains("dock extra") || name.contains("computer use") {
            return false
        }
        return bid == "com.openai.codex" || bid == "com.openai.chat" ||
            bid == "com.openai.chatgpt" || name == "codex" || name == "chatgpt"
    }

    private struct HostWindow {
        let pid: pid_t
        let number: CGWindowID
        let bounds: CGRect

        var key: String { "\(pid):\(number)" }

        @MainActor var rect: NSRect {
            let height = NSScreen.screens.first?.frame.height ?? 0
            return NSRect(x: bounds.minX, y: height - bounds.maxY, width: bounds.width, height: bounds.height)
        }
    }

    /// The Quartz window number (unlike the process ID) changes when switching
    /// between two windows in the same host. Only inspect geometry, not titles.
    private func frontWindow(for requestedPid: pid_t? = nil) -> HostWindow? {
        let pids: Set<pid_t>
        if let requestedPid {
            pids = [requestedPid]
        } else {
            pids = Set(NSWorkspace.shared.runningApplications.filter(matchesHost).map(\.processIdentifier))
        }
        guard !pids.isEmpty,
              let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                   kCGNullWindowID) as? [[String: Any]] else { return nil }
        for info in list {
            guard let pid = (info[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value,
                  pids.contains(pid),
                  let number = (info[kCGWindowNumber as String] as? NSNumber)?.uint32Value,
                  (info[kCGWindowLayer as String] as? Int) == 0,
                  ((info[kCGWindowAlpha as String] as? Double) ?? 1) > 0.01,
                  let raw = info[kCGWindowBounds as String] as? [String: NSNumber],
                  let x = raw["X"], let y = raw["Y"], let w = raw["Width"], let h = raw["Height"],
                  w.doubleValue >= 300, h.doubleValue >= 200 else { continue }
            return HostWindow(pid: pid, number: number, bounds: CGRect(
                x: x.doubleValue, y: y.doubleValue, width: w.doubleValue, height: h.doubleValue))
        }
        return nil
    }

    private func setMonitoring(_ visible: Bool) {
        guard monitoring != visible else { return }
        monitoring = visible
        state.setVisible(visible)
    }

    private func detach() {
        hostPid = 0
        hostKey = nil
        lastHostRect = nil
        generation += 1
        nextProbe = .distantPast
        isDraggingCapsule = false
        state.followWindow(key: nil, sessionId: nil)
    }

    private func follow(_ host: HostWindow) {
        if hostKey != host.key || monitoring != true {
            generation += 1
            hostPid = host.pid
            hostKey = host.key
            isDraggingCapsule = false
            nextProbe = .distantPast
            // Clear synchronously, before showing this window's capsule.
            state.followWindow(key: host.key, sessionId: nil)
        }
        setMonitoring(true)
        let rect = host.rect
        let moved = rect != lastHostRect
        lastHostRect = rect
        if !isDraggingCapsule {
            positionCapsule(relativeTo: rect)
            if moved && state.showDetails && !standaloneDetails { positionDetails(relativeTo: rect) }
        }
        guard !probing, Date() >= nextProbe else { return }
        nextProbe = Date().addingTimeInterval(0.5)
        probing = true
        let stamp = generation
        let hosts = NSWorkspace.shared.runningApplications.filter(matchesHost)
        let sessions = state.sessions
        let onlyHost = hosts.count == 1 && hosts.first?.processIdentifier == host.pid
        let probe = WindowSessionProbe(pid: host.pid, number: host.number, bounds: host.bounds,
                                       singleHostBundleId: onlyHost ? hosts.first?.bundleIdentifier : nil)
        probeQueue.async { [weak self] in
            let sessionId = probe.resolve(in: sessions)
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.probing = false
                guard self.generation == stamp, self.hostKey == probe.key else { return }
                self.state.followWindow(key: probe.key, sessionId: sessionId)
            }
        }
    }

    private func fitCapsuleSize() {
        capsuleHostView.layoutSubtreeIfNeeded()
        let fit = capsuleHostView.fittingSize
        let width = max(168, ceil(fit.width) + 2)
        let height: CGFloat = max(32, ceil(fit.height))
        if abs(capsulePanel.frame.width - width) > 1 || abs(capsulePanel.frame.height - height) > 1 {
            var f = capsulePanel.frame
            f.size = NSSize(width: width, height: height)
            capsulePanel.setFrame(f, display: true)
        }
    }

    private func positionCapsule(relativeTo rect: NSRect) {
        fitCapsuleSize()
        let w = capsulePanel.frame.width
        let h = capsulePanel.frame.height
        let maxRightGap = max(12.0, Double(rect.width - w) - 100.0)
        let effectiveRightGap = min(state.offset.rightGap, maxRightGap)
        let x = round(max(rect.minX + 6, rect.maxX - w - CGFloat(effectiveRightGap)))
        let y = round(max(rect.minY + 8, rect.maxY - h - CGFloat(state.offset.topGap)))
        let target = NSPoint(x: x, y: y)
        if abs(capsulePanel.frame.origin.x - target.x) > 0.5 || abs(capsulePanel.frame.origin.y - target.y) > 0.5 {
            capsulePanel.setFrameOrigin(target)
        }
    }

    private func positionDetails(relativeTo rect: NSRect) {
        let pw = detailsPanel.frame.width
        let ph = detailsPanel.frame.height
        let capsuleRight = capsulePanel.isVisible ? capsulePanel.frame.maxX : (rect.maxX - CGFloat(state.offset.rightGap))
        var x = capsuleRight - pw + 40
        var y = (capsulePanel.isVisible ? capsulePanel.frame.minY : (rect.maxY - 40)) - ph - 8

        let hostCenter = NSPoint(x: rect.midX, y: rect.midY)
        let screen = NSScreen.screens.first(where: { $0.frame.contains(hostCenter) }) ?? NSScreen.screens.first
        if let vf = screen?.visibleFrame {
            x = max(vf.minX + 8, min(x, vf.maxX - pw - 8))
            y = max(vf.minY + 8, min(y, vf.maxY - ph - 8))
        }
        detailsPanel.setFrameOrigin(NSPoint(x: round(x), y: round(y)))
    }

    func sync() {
        // followWindow may publish a size hint synchronously.
        guard !syncing else { return }
        syncing = true
        defer { syncing = false }

        let fgApp = NSWorkspace.shared.frontmostApplication
        let isOwn = fgApp?.processIdentifier == selfPid
        let isHost = fgApp.map(matchesHost) ?? false
        let target = isHost ? fgApp?.processIdentifier : (isOwn && hostPid != 0 ? hostPid : nil)

        if let target, let host = frontWindow(for: target) {
            if isHost && standaloneDetails {
                standaloneDetails = false
                setDetailsVisible(false)
            }
            if state.showDetails && lastWasOwn && isHost && Date().timeIntervalSince(lastOpenAt) > 0.35 {
                setDetailsVisible(false)
            }
            follow(host)
            if !capsulePanel.isVisible { capsulePanel.orderFrontRegardless() }
            if state.showDetails && !detailsPanel.isVisible {
                positionDetails(relativeTo: host.rect)
                detailsPanel.orderFrontRegardless()
            }
        } else {
            if capsulePanel.isVisible {
                generation += 1
                nextProbe = .distantPast
                isDraggingCapsule = false
                state.hoverState.isHovering = false
                capsulePanel.orderOut(nil)
            }
            if !standaloneDetails && state.showDetails {
                setDetailsVisible(false)
            }
            // Keep a manual selection across temporary app changes, but stop
            // polling and invalidate in-flight responses until the host returns.
            setMonitoring(standaloneDetails && state.showDetails)
        }
        lastWasOwn = isOwn
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    let state = PulseState()
    var statusItem: NSStatusItem!
    var follow: FollowController!

    func applicationDidFinishLaunching(_ notification: Notification) {
        // 单实例守卫：如果已有 GPT Pulse 运行，通知已有实例弹出面板后退出
        let bid = Bundle.main.bundleIdentifier ?? "com.gptpulse.app"
        let selfPid = ProcessInfo.processInfo.processIdentifier
        // An in-place update keeps the previous process alive until the new
        // instance finishes launching, so it can restore the backup on failure.
        let args = CommandLine.arguments
        let replacing = args.count == 4 && args[1] == "--follow" && args[2] == "--replace-pid"
            ? pid_t(args[3]) : nil
        let others = NSRunningApplication.runningApplications(withBundleIdentifier: bid)
            .filter { $0.processIdentifier != selfPid && $0.processIdentifier != replacing }
        if !others.isEmpty {
            if !CommandLine.arguments.contains("--follow") {
                DistributedNotificationCenter.default().post(name: pulseShowNotification, object: nil)
            }
            NSApp.terminate(nil)
            return
        }

        NSApp.setActivationPolicy(.accessory)
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = NSImage(systemSymbolName: "waveform.path.ecg", accessibilityDescription: "GPT Pulse")

        let menu = NSMenu()
        let show = menu.addItem(withTitle: "显示监测面板", action: #selector(showDetails), keyEquivalent: "")
        show.target = self
        let refresh = menu.addItem(withTitle: "立即刷新", action: #selector(refresh), keyEquivalent: "r")
        refresh.target = self
        let resetPos = menu.addItem(withTitle: "重置胶囊位置", action: #selector(resetPosition), keyEquivalent: "")
        resetPos.target = self
        menu.addItem(withTitle: "打开辅助功能权限设置", action: #selector(accessibilitySettings),
                     keyEquivalent: "").target = self
        menu.addItem(.separator())
        let quit = menu.addItem(withTitle: "退出 GPT Pulse", action: #selector(quit), keyEquivalent: "q")
        quit.target = self
        statusItem.menu = menu

        follow = FollowController(state: state)

        DistributedNotificationCenter.default().addObserver(
            self,
            selector: #selector(handleExternalShow(_:)),
            name: pulseShowNotification,
            object: nil
        )
        if CommandLine.arguments.contains("--follow") {
            follow.sync()
        } else {
            // A cold plugin launch (open ".../GPT Pulse.app") should behave
            // like a reopen. Login and updater launches pass --follow.
            follow.showFromMenuOrPlugin()
        }
        state.start()
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        follow?.showFromMenuOrPlugin()
        return true
    }

    @objc private func handleExternalShow(_ notification: Notification) {
        follow?.showFromMenuOrPlugin()
    }

    @objc func showDetails() {
        follow?.showFromMenuOrPlugin()
    }

    @objc func refresh() {
        follow?.refreshWindow()
    }

    @objc func accessibilitySettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc func resetPosition() {
        state.shiftOffset(reset: true)
    }

    @objc func quit() {
        NSApp.terminate(nil)
    }
}

MainActor.assumeIsolated {
    let appDelegate = AppDelegate()
    let app = NSApplication.shared
    app.delegate = appDelegate
    withExtendedLifetime(appDelegate) { app.run() }
}
