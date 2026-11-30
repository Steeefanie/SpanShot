import AppKit
import CoreGraphics
import Foundation
import QuartzCore

public enum ScrollSessionExitAction: Int {
    case cancelled = 0
    case copyDirectly = 1
    case pinDirectly = 2
    case saveDirectly = 3
    case openEditor = 4
}

/// 3px green (#07C160) hollow click-through border outside the capture rect.
/// Excluded from screen capture via sharingType = .none and ignoresMouseEvents = true.
internal final class HollowBorderOverlay: NSPanel {
    private let borderThickness: CGFloat = 3.0

    private final class HollowBorderView: NSView {
        let thickness: CGFloat

        init(frame: NSRect, thickness: CGFloat) {
            self.thickness = thickness
            super.init(frame: frame)
        }

        required init?(coder: NSCoder) { fatalError() }

        override var isFlipped: Bool { true }

        override func draw(_ dirtyRect: NSRect) {
            NSColor.clear.setFill()
            bounds.fill()

            let path = NSBezierPath(rect: bounds)
            path.appendRect(bounds.insetBy(dx: thickness, dy: thickness))
            path.windingRule = .evenOdd
            UiTheme.hollowBorderGreen.setFill()
            path.fill()
        }
    }

    init(topDownTargetRect: CGRect) {
        let expandedTopDown = topDownTargetRect.integral.insetBy(dx: -borderThickness, dy: -borderThickness).integral
        let cocoaFrame = ScreenCapturer.topDownToCocoa(expandedTopDown).integral

        super.init(
            contentRect: cocoaFrame,
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )

        self.isOpaque = false
        self.backgroundColor = .clear
        self.hasShadow = false
        self.level = .statusBar
        self.ignoresMouseEvents = true
        self.sharingType = .none
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.contentView = HollowBorderView(
            frame: NSRect(x: 0, y: 0, width: cocoaFrame.width, height: cocoaFrame.height),
            thickness: borderThickness
        )
    }
}

/// Floating 210x250 live preview & control panel docked outside the capture region.
/// Uses continuous ScreenCaptureKit `SCStream` + off-main-thread stitching + GPU `CALayer` preview swaps
/// for smooth 30 FPS live preview with zero UI freezes.
public final class ScrollCaptureSessionForm: NSPanel {
    fileprivate let captureRectTopDown: CGRect
    fileprivate let direction: ScrollDirection
    fileprivate let engine: StitchEngine
    fileprivate let borderOverlay: HollowBorderOverlay

    // Async capture & stitching pipeline (engine is accessed exclusively on stitchQueue until completion)
    private let stitchQueue = DispatchQueue(label: "com.steeefanie.spanshot.scrollstitch", qos: .userInteractive)
    private let fallbackCaptureQueue = DispatchQueue(label: "com.steeefanie.spanshot.scrollfallback", qos: .userInteractive)
    private let frameLock = NSLock()
    private var liveStream: LiveRegionCaptureStream?
    private var pendingFrame: RawBitmap?
    private var stitchWorkerActive = false
    private var fallbackCaptureInFlight = false
    private var sessionCompletedAtomic = false
    private var isDraggingPanelAtomic = false
    private var hasReceivedAnyFrame = false
    private var previewBoxPxW: Int = 188
    private var previewBoxPxH: Int = 168
    private var previewScale: CGFloat = 2.0
    private var lastProgressUptime: TimeInterval = 0

    private var streamWatchdog: DispatchWorkItem?
    private var fallbackTimer: Timer?
    private var autoScrollTimer: Timer?
    private var keyMonitor: Any?
    private var localKeyMonitor: Any?

    fileprivate var autoScrolling = false
    private var autoScrollTick = 0
    private var horizMethodSwitches = 0
    private var horizMethod: HorizontalScrollMethod = .nativeHWheel

    // Smooth 30Hz auto-scroll increments (~540 px/s continuous glide instead of choppy 5Hz jumps)
    private static let autoScrollStepPx: Int32 = 18
    private static let autoScrollInterval: TimeInterval = 1.0 / 30.0

    fileprivate var draggingPanel = false
    fileprivate var dragStartScreenPt: NSPoint = .zero
    fileprivate var winStartOrigin: NSPoint = .zero
    fileprivate var mousePos: NSPoint = .zero

    fileprivate var dimensionText: String = ""
    fileprivate var stitchedFrameCount: Int = 0
    private var panelViewRef: SessionPanelView?

    fileprivate var headerDragRect: NSRect = .zero
    fileprivate var previewCanvasRect: NSRect = .zero
    fileprivate var btnAutoToggleRect: NSRect = .zero
    fileprivate var btnCancelRect: NSRect = .zero
    fileprivate var btnFinishRect: NSRect = .zero

    public private(set) var finalStitchedBitmap: RawBitmap?
    public private(set) var exitAction: ScrollSessionExitAction = .cancelled
    private var onSessionFinished: ((RawBitmap?, ScrollSessionExitAction) -> Void)?
    private var isCompleted = false

    /// Click-through, non-flipped layer-hosted view for zero-overhead GPU preview texture updates.
    private final class PreviewCanvasHostView: NSView {
        let imageLayer = CALayer()

        override init(frame frameRect: NSRect) {
            super.init(frame: frameRect)
            let hostLayer = CALayer()
            hostLayer.cornerRadius = 5.0
            hostLayer.cornerCurve = .continuous
            hostLayer.masksToBounds = true
            hostLayer.borderWidth = 1.0
            hostLayer.backgroundColor = UiTheme.canvasBg.cgColor
            hostLayer.borderColor = UiTheme.borderSubtle.cgColor

            imageLayer.contentsGravity = .resize
            imageLayer.magnificationFilter = .linear
            imageLayer.minificationFilter = .trilinear
            hostLayer.addSublayer(imageLayer)

            self.layer = hostLayer
            self.wantsLayer = true
        }

        required init?(coder: NSCoder) { fatalError() }

        override func hitTest(_ point: NSPoint) -> NSView? {
            return nil
        }

        func updatePreview(cgImage: CGImage, logicalWidth: CGFloat, logicalHeight: CGFloat, scale: CGFloat) {
            let cw = bounds.width
            let ch = bounds.height
            let maxW = max(1.0, cw - 6.0)
            let maxH = max(1.0, ch - 6.0)
            let drawW = min(maxW, logicalWidth)
            let drawH = min(maxH, logicalHeight)
            let px = floor((cw - drawW) / 2.0)
            let py = floor((ch - drawH) / 2.0)

            CATransaction.begin()
            CATransaction.setDisableActions(true)
            imageLayer.contentsScale = max(1.0, scale)
            imageLayer.frame = CGRect(x: px, y: py, width: drawW, height: drawH)
            imageLayer.contents = cgImage
            CATransaction.commit()
        }
    }

    private final class SessionPanelView: NSView {
        weak var owner: ScrollCaptureSessionForm?
        let previewHostView: PreviewCanvasHostView

        init(frame: NSRect, previewRect: NSRect) {
            self.previewHostView = PreviewCanvasHostView(frame: previewRect)
            super.init(frame: frame)
            self.wantsLayer = true
            self.layer?.cornerRadius = 12.0
            self.layer?.cornerCurve = .continuous
            self.layer?.masksToBounds = true
            self.addSubview(previewHostView)
        }

        required init?(coder: NSCoder) { fatalError() }

        override var isFlipped: Bool { true }
        override var acceptsFirstResponder: Bool { true }
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

        override func updateTrackingAreas() {
            super.updateTrackingAreas()
            for area in trackingAreas { removeTrackingArea(area) }
            addTrackingArea(NSTrackingArea(
                rect: bounds,
                options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                owner: self,
                userInfo: nil
            ))
        }

        override func draw(_ dirtyRect: NSRect) {
            guard let owner = owner else { return }

            NSColor.clear.setFill()
            bounds.fill()

            UiTheme.fillAndStrokeRoundedRect(
                bounds,
                radius: 12,
                fillColor: UiTheme.toolbarBg,
                strokeColor: UiTheme.weChatGreen,
                lineWidth: 1.0
            )

            let pad: CGFloat = 8
            let title = owner.direction == .vertical ? L10n.titleVerticalScroll : L10n.titleHorizontalScroll
            let headerInner = NSRect(x: pad, y: 0, width: bounds.width - pad * 2, height: 32)
            UiTheme.drawCenteredText(title, in: headerInner, font: UiTheme.fontPx(13, bold: true), color: UiTheme.textPrimary, alignment: .left)
            UiTheme.drawCenteredText(owner.dimensionText, in: headerInner, font: UiTheme.fontPx(12, bold: false), color: UiTheme.textSecondary, alignment: .right)

            let btnFont = UiTheme.fontPx(12, bold: false)
            UiTheme.drawPillButton(
                rect: owner.btnAutoToggleRect,
                text: owner.autoScrolling ? L10n.btnPauseScroll : L10n.btnAutoScroll,
                baseColor: owner.autoScrolling ? UiTheme.accentOrange : UiTheme.bgPill,
                hovered: owner.btnAutoToggleRect.contains(owner.mousePos),
                radius: 3,
                font: btnFont,
                textColor: owner.autoScrolling ? .black : UiTheme.textPrimary
            )

            if owner.btnCancelRect.contains(owner.mousePos) {
                UiTheme.fillRoundedRect(owner.btnCancelRect, radius: 3, color: UiTheme.toolbarHover)
            }
            let cancelIconColor = owner.btnCancelRect.contains(owner.mousePos)
                ? UiTheme.accentRed
                : UiTheme.textSecondary
            UiTheme.drawIconClose(btnRect: owner.btnCancelRect, color: cancelIconColor)

            UiTheme.drawPillButton(
                rect: owner.btnFinishRect,
                text: L10n.btnDone,
                baseColor: UiTheme.weChatGreen,
                hovered: owner.btnFinishRect.contains(owner.mousePos),
                radius: 3,
                font: btnFont,
                textColor: .white
            )
        }

        override func mouseMoved(with event: NSEvent) {
            guard let owner = owner else { return }
            let pt = convert(event.locationInWindow, from: nil)
            owner.mousePos = pt
            let clickable = owner.btnAutoToggleRect.contains(pt) ||
                            owner.btnCancelRect.contains(pt) ||
                            owner.btnFinishRect.contains(pt)
            if clickable {
                NSCursor.pointingHand.set()
            } else {
                NSCursor.arrow.set()
            }
            setNeedsDisplay(NSRect(x: 0, y: bounds.height - 40, width: bounds.width, height: 40))
        }

        override func mouseExited(with event: NSEvent) {
            guard let owner = owner else { return }
            owner.mousePos = NSPoint(x: -100, y: -100)
            NSCursor.arrow.set()
            setNeedsDisplay(NSRect(x: 0, y: bounds.height - 40, width: bounds.width, height: 40))
        }

        override func mouseDown(with event: NSEvent) {
            guard let owner = owner else { return }
            let pt = convert(event.locationInWindow, from: nil)
            if owner.headerDragRect.contains(pt) {
                owner.setDraggingPanel(true)
                owner.dragStartScreenPt = NSEvent.mouseLocation
                owner.winStartOrigin = owner.frame.origin
                return
            }
            if owner.btnAutoToggleRect.contains(pt) {
                owner.toggleAutoScroll()
                return
            }
            if owner.btnCancelRect.contains(pt) {
                owner.completeWithAction(.cancelled)
                return
            }
            if owner.btnFinishRect.contains(pt) {
                owner.completeWithAction(.openEditor)
                return
            }
        }

        override func mouseDragged(with event: NSEvent) {
            guard let owner = owner, owner.draggingPanel else { return }
            let cur = NSEvent.mouseLocation
            let dx = cur.x - owner.dragStartScreenPt.x
            let dy = cur.y - owner.dragStartScreenPt.y
            owner.setFrameOrigin(NSPoint(x: owner.winStartOrigin.x + dx, y: owner.winStartOrigin.y + dy))
        }

        override func mouseUp(with event: NSEvent) {
            guard let owner = owner else { return }
            if owner.draggingPanel {
                owner.setDraggingPanel(false)
                owner.refreshPreviewMetrics()
            }
        }
    }

    public init(physicalCaptureRect: CGRect, direction: ScrollDirection) {
        UiTheme.refreshSystemTheme()
        self.captureRectTopDown = physicalCaptureRect.integral
        self.direction = direction
        self.engine = StitchEngine(direction: direction)
        self.borderOverlay = HollowBorderOverlay(topDownTargetRect: self.captureRectTopDown)

        let panelW: CGFloat = 210
        let panelH: CGFloat = 250

        super.init(
            contentRect: NSRect(x: 0, y: 0, width: panelW, height: panelH),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )

        self.isOpaque = false
        self.backgroundColor = .clear
        self.level = .statusBar
        self.hasShadow = true
        self.sharingType = .none
        self.isReleasedWhenClosed = false
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        computeLayoutRects(width: panelW, height: panelH)
        positionPanelNearCaptureRect(width: panelW, height: panelH)

        self.dimensionText = String(format: "%d × %d", Int(captureRectTopDown.width), Int(captureRectTopDown.height))

        let view = SessionPanelView(
            frame: NSRect(x: 0, y: 0, width: panelW, height: panelH),
            previewRect: previewCanvasRect
        )
        view.owner = self
        self.panelViewRef = view
        self.contentView = view
        refreshPreviewMetrics()
    }

    override public var canBecomeKey: Bool { false }
    override public var canBecomeMain: Bool { false }

    fileprivate func setDraggingPanel(_ dragging: Bool) {
        draggingPanel = dragging
        frameLock.lock()
        isDraggingPanelAtomic = dragging
        frameLock.unlock()
    }

    fileprivate func refreshPreviewMetrics() {
        let scale = max(1.0, self.backingScaleFactor)
        let boxW = max(24, Int(((previewCanvasRect.width - 6.0) * scale).rounded()))
        let boxH = max(24, Int(((previewCanvasRect.height - 6.0) * scale).rounded()))
        frameLock.lock()
        previewScale = scale
        previewBoxPxW = boxW
        previewBoxPxH = boxH
        frameLock.unlock()
    }

    private func computeLayoutRects(width: CGFloat, height: CGFloat) {
        let pad: CGFloat = 8
        let innerW = width - pad * 2

        headerDragRect = NSRect(x: 0, y: 0, width: width, height: 32)
        previewCanvasRect = NSRect(x: pad, y: 34, width: innerW, height: height - 34 - 42)

        let barY = height - 34
        let btnH: CGFloat = 26
        let gap: CGFloat = 5
        let cancelW: CGFloat = 30
        let finishW: CGFloat = 58
        let autoW = innerW - cancelW - finishW - gap * 2

        var curX = pad
        btnAutoToggleRect = NSRect(x: curX, y: barY, width: autoW, height: btnH)
        curX += autoW + gap
        btnCancelRect = NSRect(x: curX, y: barY, width: cancelW, height: btnH)
        curX += cancelW + gap
        btnFinishRect = NSRect(x: curX, y: barY, width: finishW, height: btnH)
    }

    private func positionPanelNearCaptureRect(width: CGFloat, height: CGFloat) {
        let screen = ScreenCapturer.screenVisibleTopDownBounds(for: captureRectTopDown)
        let gap: CGFloat = 10

        let clampedY = max(screen.minY + 6, min(screen.maxY - height - 6, captureRectTopDown.maxY - height))
        let clampedX = max(screen.minX + 6, min(screen.maxX - width - 6, captureRectTopDown.maxX - width))

        let chosenTopDownOrigin: CGPoint
        if captureRectTopDown.maxY + gap + height <= screen.maxY {
            chosenTopDownOrigin = CGPoint(x: clampedX, y: captureRectTopDown.maxY + gap)
        } else if captureRectTopDown.maxX + gap + width <= screen.maxX {
            chosenTopDownOrigin = CGPoint(x: captureRectTopDown.maxX + gap, y: clampedY)
        } else if captureRectTopDown.minX - gap - width >= screen.minX {
            chosenTopDownOrigin = CGPoint(x: captureRectTopDown.minX - gap - width, y: clampedY)
        } else if captureRectTopDown.minY - gap - height >= screen.minY {
            chosenTopDownOrigin = CGPoint(x: clampedX, y: captureRectTopDown.minY - gap - height)
        } else {
            chosenTopDownOrigin = CGPoint(
                x: min(screen.maxX - width - 12, captureRectTopDown.maxX - width - 12),
                y: min(screen.maxY - height - 12, captureRectTopDown.maxY - height - 12)
            )
        }

        let topDownPanelRect = CGRect(origin: chosenTopDownOrigin, size: CGSize(width: width, height: height))
        self.setFrame(ScreenCapturer.topDownToCocoa(topDownPanelRect), display: false)
    }

    public func startSession(completion: @escaping (RawBitmap?, ScrollSessionExitAction) -> Void) {
        self.onSessionFinished = completion
        borderOverlay.orderFrontRegardless()
        self.orderFrontRegardless()
        refreshPreviewMetrics()

        frameLock.lock()
        lastProgressUptime = ProcessInfo.processInfo.systemUptime
        frameLock.unlock()

        keyMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            self?.handleKeyEvent(event)
        }
        localKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            if self?.handleKeyEvent(event) == true {
                return nil
            }
            return event
        }

        // Start continuous ScreenCaptureKit SCStream (30 FPS max, IOSurface-backed, zero main-thread blocking)
        let stream = ScreenCapturer.makeLiveRegionStream(
            topDownRect: captureRectTopDown,
            maxFPS: 30,
            shouldAcceptFrame: { [weak self] in
                guard let self = self else { return false }
                self.frameLock.lock()
                let accept = !self.sessionCompletedAtomic && !self.isDraggingPanelAtomic
                self.frameLock.unlock()
                return accept
            },
            onFrame: { [weak self] frame in
                self?.enqueueCapturedFrame(frame)
            },
            onFallbackNeeded: { [weak self] in
                DispatchQueue.main.async {
                    self?.startFallbackPollingIfNeeded()
                }
            }
        )
        self.liveStream = stream
        stream.start()

        // Watchdog: if SCStream has not delivered an initial frame within 320ms, activate background polling fallback
        let watchdog = DispatchWorkItem { [weak self] in
            guard let self = self, !self.isCompleted else { return }
            self.frameLock.lock()
            let gotFrame = self.hasReceivedAnyFrame
            self.frameLock.unlock()
            if !gotFrame {
                self.startFallbackPollingIfNeeded()
            }
        }
        self.streamWatchdog = watchdog
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.32, execute: watchdog)
    }

    private func startFallbackPollingIfNeeded() {
        guard !isCompleted, fallbackTimer == nil else { return }
        liveStream?.stop()
        liveStream = nil

        triggerAsyncFallbackCapture()
        fallbackTimer = Timer.scheduledTimer(withTimeInterval: 0.045, repeats: true) { [weak self] _ in
            self?.triggerAsyncFallbackCapture()
        }
    }

    private func triggerAsyncFallbackCapture() {
        frameLock.lock()
        if sessionCompletedAtomic || isDraggingPanelAtomic || fallbackCaptureInFlight {
            frameLock.unlock()
            return
        }
        fallbackCaptureInFlight = true
        frameLock.unlock()

        let rect = self.captureRectTopDown
        fallbackCaptureQueue.async { [weak self] in
            guard let self = self else { return }
            let frame = ScreenCapturer.captureRegion(rect)
            self.frameLock.lock()
            self.fallbackCaptureInFlight = false
            self.frameLock.unlock()
            self.enqueueCapturedFrame(frame)
        }
    }

    /// Latest-frame-wins backpressure: if stitchQueue is currently busy, replaces the single pending slot
    /// so frames never queue up and latency stays minimal.
    private func enqueueCapturedFrame(_ frame: RawBitmap) {
        frameLock.lock()
        if sessionCompletedAtomic || isDraggingPanelAtomic {
            frameLock.unlock()
            return
        }
        hasReceivedAnyFrame = true
        pendingFrame = frame
        if stitchWorkerActive {
            frameLock.unlock()
            return
        }
        stitchWorkerActive = true
        frameLock.unlock()

        stitchQueue.async { [weak self] in
            self?.drainPendingFrames()
        }
    }

    private func drainPendingFrames() {
        while true {
            frameLock.lock()
            if sessionCompletedAtomic {
                pendingFrame = nil
                stitchWorkerActive = false
                frameLock.unlock()
                return
            }
            guard let nextFrame = pendingFrame else {
                stitchWorkerActive = false
                frameLock.unlock()
                return
            }
            pendingFrame = nil
            let boxW = previewBoxPxW
            let boxH = previewBoxPxH
            let scale = previewScale
            frameLock.unlock()

            let res = engine.pushFrame(nextFrame)

            if res.status == .firstFrame || res.status == .stitched {
                let now = ProcessInfo.processInfo.systemUptime
                let totalW = direction == .vertical ? engine.crossDimension : res.totalLength
                let totalH = direction == .vertical ? res.totalLength : engine.crossDimension
                let dimStr = String(format: "%d × %d", totalW, totalH)
                let fCount = res.frameCount
                let preview = engine.renderPreviewCGImage(boxW: boxW, boxH: boxH, scaleFactor: scale)

                frameLock.lock()
                lastProgressUptime = now
                let done = sessionCompletedAtomic
                frameLock.unlock()

                if !done {
                    DispatchQueue.main.async { [weak self] in
                        self?.applyLivePreviewUpdate(
                            dimText: dimStr,
                            frameCount: fCount,
                            preview: preview,
                            scale: scale
                        )
                    }
                }
            } else if res.status == .maxLengthReached {
                DispatchQueue.main.async { [weak self] in
                    guard let self = self, !self.isCompleted else { return }
                    if self.autoScrolling { self.toggleAutoScroll() }
                    self.contentView?.needsDisplay = true
                }
            }
        }
    }

    private func applyLivePreviewUpdate(
        dimText: String,
        frameCount: Int,
        preview: (cgImage: CGImage, logicalWidth: CGFloat, logicalHeight: CGFloat)?,
        scale: CGFloat
    ) {
        guard !isCompleted else { return }
        dimensionText = dimText
        stitchedFrameCount = frameCount
        if let p = preview {
            panelViewRef?.previewHostView.updatePreview(
                cgImage: p.cgImage,
                logicalWidth: p.logicalWidth,
                logicalHeight: p.logicalHeight,
                scale: scale
            )
        }
        panelViewRef?.setNeedsDisplay(headerDragRect)
    }

    @discardableResult
    private func handleKeyEvent(_ event: NSEvent) -> Bool {
        if event.keyCode == 53 { // Escape
            if autoScrolling {
                toggleAutoScroll()
            } else if stitchedFrameCount > 1 {
                completeWithAction(.openEditor)
            } else {
                completeWithAction(.cancelled)
            }
            return true
        } else if event.keyCode == 36 || event.keyCode == 49 { // Enter or Space
            completeWithAction(.openEditor)
            return true
        }
        return false
    }

    private func getScrollTargetPointTopDown() -> CGPoint {
        if direction == .horizontal {
            // Target the right-middle scrollable body (75% X, 58% Y) to avoid frozen left columns and top/bottom bars
            return CGPoint(
                x: captureRectTopDown.minX + (captureRectTopDown.width * 3.0) / 4.0,
                y: captureRectTopDown.minY + (captureRectTopDown.height * 58.0) / 100.0
            )
        } else {
            return CGPoint(
                x: captureRectTopDown.minX + captureRectTopDown.width / 2.0,
                y: captureRectTopDown.minY + (captureRectTopDown.height * 55.0) / 100.0
            )
        }
    }

    fileprivate func toggleAutoScroll() {
        autoScrolling.toggle()
        autoScrollTick = 0
        horizMethodSwitches = 0
        if autoScrolling {
            frameLock.lock()
            lastProgressUptime = ProcessInfo.processInfo.systemUptime
            frameLock.unlock()

            let targetPt = getScrollTargetPointTopDown()
            let curTopDown = ScreenCapturer.mouseLocationTopDown()
            let panelTopDown = ScreenCapturer.cocoaToTopDown(self.frame)
            if !captureRectTopDown.contains(curTopDown) || panelTopDown.contains(curTopDown) {
                ScreenCapturer.warpMouseCursor(topDownPoint: targetPt)
            }

            autoScrollTimer?.invalidate()
            autoScrollTimer = Timer.scheduledTimer(withTimeInterval: Self.autoScrollInterval, repeats: true) { [weak self] _ in
                self?.onAutoScrollTick()
            }
        } else {
            autoScrollTimer?.invalidate()
            autoScrollTimer = nil
        }
        panelViewRef?.setNeedsDisplay(NSRect(x: 0, y: frame.height - 40, width: frame.width, height: 40))
    }

    private func onAutoScrollTick() {
        guard !isCompleted, autoScrolling else {
            autoScrollTimer?.invalidate()
            autoScrollTimer = nil
            return
        }
        guard !draggingPanel else { return }

        autoScrollTick += 1
        if direction == .vertical {
            ScreenCapturer.sendVerticalWheel(wheelDelta: -Self.autoScrollStepPx)
        } else {
            if horizMethod != .rightArrowKey || (autoScrollTick % 4 == 1) {
                ScreenCapturer.sendHorizontalScroll(amount: Self.autoScrollStepPx, method: horizMethod)
            }
        }

        let now = ProcessInfo.processInfo.systemUptime
        frameLock.lock()
        let lastProg = lastProgressUptime
        frameLock.unlock()

        let stalledSeconds = now - lastProg
        if direction == .horizontal {
            if horizMethodSwitches < 3 && stalledSeconds >= 0.55 * Double(horizMethodSwitches + 1) {
                horizMethodSwitches += 1
                let nextRaw = (horizMethod.rawValue + 1) % 4
                horizMethod = HorizontalScrollMethod(rawValue: nextRaw) ?? .nativeHWheel
            } else if stalledSeconds >= 2.4 {
                toggleAutoScroll()
            }
        } else if stalledSeconds >= 1.6 {
            toggleAutoScroll()
        }
    }

    fileprivate func completeWithAction(_ action: ScrollSessionExitAction) {
        guard !isCompleted else { return }
        isCompleted = true
        NSCursor.arrow.set()

        frameLock.lock()
        sessionCompletedAtomic = true
        pendingFrame = nil
        frameLock.unlock()

        streamWatchdog?.cancel()
        streamWatchdog = nil
        liveStream?.stop()
        liveStream = nil
        fallbackTimer?.invalidate()
        fallbackTimer = nil
        autoScrollTimer?.invalidate()
        autoScrollTimer = nil

        if let km = keyMonitor { NSEvent.removeMonitor(km); keyMonitor = nil }
        if let lkm = localKeyMonitor { NSEvent.removeMonitor(lkm); localKeyMonitor = nil }

        borderOverlay.orderOut(nil)
        self.orderOut(nil)

        // Drain any currently in-flight frame on stitchQueue so engine access is strictly synchronized
        var rendered: RawBitmap? = nil
        stitchQueue.sync {
            if action != .cancelled {
                if self.engine.frameCount == 0 {
                    let initial = ScreenCapturer.captureRegion(self.captureRectTopDown)
                    _ = self.engine.pushFrame(initial)
                }
                rendered = self.engine.renderStitchedBitmap()
            }
        }

        exitAction = action
        finalStitchedBitmap = rendered

        let callback = onSessionFinished
        onSessionFinished = nil
        callback?(finalStitchedBitmap, exitAction)
    }
}
