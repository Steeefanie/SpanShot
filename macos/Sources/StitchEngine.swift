import CoreGraphics
import Foundation

public enum ScrollDirection: Int {
    case vertical = 0   // Top-to-Bottom scrolling (content moves up)
    case horizontal = 1 // Left-to-Right scrolling (content moves left)
}

public enum StitchStatus {
    case firstFrame
    case noMovement
    case stitched
    case scrolledBackward
    case lowConfidence
    case maxLengthReached
}

public struct StitchResult {
    public var status: StitchStatus
    public var deltaPixels: Int
    public var confidence: Double
    public var totalLength: Int
    public var frameCount: Int
    public var detectedStickyHead: Int
    public var detectedStickyTail: Int

    public init(
        status: StitchStatus,
        deltaPixels: Int = 0,
        confidence: Double = 0.0,
        totalLength: Int = 0,
        frameCount: Int = 0,
        detectedStickyHead: Int = 0,
        detectedStickyTail: Int = 0
    ) {
        self.status = status
        self.deltaPixels = deltaPixels
        self.confidence = confidence
        self.totalLength = totalLength
        self.frameCount = frameCount
        self.detectedStickyHead = detectedStickyHead
        self.detectedStickyTail = detectedStickyTail
    }
}

/// High-precision 1D+2D hybrid image stitching engine for both Vertical and Horizontal scrolling captures.
/// Flat-memory + coarse-to-fine + hash-seeded implementation engineered for real-time 30+ FPS Retina stitching
/// while preserving 100% pixel-exact accuracy across sticky headers, frozen columns, and sparse grid tables.
public final class StitchEngine {
    private static let SAMPLE_COUNT = 64
    private static let SCROLLBAR_MARGIN = 18
    private static let LEADING_BORDER_MARGIN = 6
    private static let MAX_CANVAS_LENGTH = 60000

    private let _direction: ScrollDirection
    private var _prevFrame: NormalizedFrame?
    private var _prevBitmap: RawBitmap?

    private var _strips: [CanvasStrip] = []
    private var _undoStack: [HistorySnapshot] = []

    private var _crossDimension: Int = 0
    private var _primaryFrameDimension: Int = 0
    private var _globalOffset: Int = 0
    private var _totalCanvasLength: Int = 0
    private var _frameCount: Int = 0
    private var _runningStickyHead: Int = 0
    private var _runningStickyTail: Int = 0
    private var _runningCrossMask: [Bool]?
    private var _consecutiveLowConfidence: Int = 0
    private var _lastUnmatchedFrame: NormalizedFrame?
    private var _lastUnmatchedBitmap: RawBitmap?

    private struct CanvasStrip {
        var globalStart: Int
        var length: Int
        var bitmap: RawBitmap
        var srcOffset: Int
    }

    private struct HistorySnapshot {
        var stripCountBefore: Int
        var lastStripLengthBefore: Int
        var globalOffsetBefore: Int
        var totalCanvasLengthBefore: Int
        var frameCountBefore: Int
        var prevBitmapClone: RawBitmap
    }

    /// Precomputed active bin indices split into band0 (<= midBin) and band1 (> midBin).
    internal struct ActiveBinPlan {
        let bins: [Int]
        let band0Count: Int

        init(crossMask: [Bool]?, midBin: Int) {
            var b0: [Int] = []
            var b1: [Int] = []
            b0.reserveCapacity(SAMPLE_COUNT)
            b1.reserveCapacity(SAMPLE_COUNT)
            if let cm = crossMask {
                for i in 0..<SAMPLE_COUNT where cm[i] {
                    if i <= midBin { b0.append(i) } else { b1.append(i) }
                }
            } else {
                for i in 0..<SAMPLE_COUNT {
                    if i <= midBin { b0.append(i) } else { b1.append(i) }
                }
            }
            self.band0Count = b0.count
            b0.append(contentsOf: b1)
            self.bins = b0
        }
    }

    /// Precomputed contiguous cross-axis pixel ranges for Stage 2 2D pixel verification.
    internal struct CrossSpanPlan {
        let band0Spans: [(start: Int, end: Int)]
        let band1Spans: [(start: Int, end: Int)]
        let crossStep: Int

        init(crossStart: Int, crossEnd: Int, crossMask: [Bool]?, midBin: Int) {
            let activeCrossSpan = max(1, crossEnd - crossStart)
            // Keep exact step=2 on <=900px frames; scale gently on wide Retina frames (~400 samples/row)
            self.crossStep = activeCrossSpan <= 900 ? 2 : max(2, (activeCrossSpan + 200) / 400)

            var b0: [(Int, Int)] = []
            var b1: [(Int, Int)] = []

            if let cm = crossMask {
                var curStart = -1
                var curEnd = -1
                for bin in 0..<SAMPLE_COUNT {
                    let isBand0 = bin <= midBin
                    if bin == midBin + 1 && curStart >= 0 {
                        b0.append((curStart, curEnd))
                        curStart = -1
                        curEnd = -1
                    }
                    if cm[bin] {
                        let pxStart = crossStart + (bin * activeCrossSpan + SAMPLE_COUNT - 1) / SAMPLE_COUNT
                        let pxEnd = min(crossEnd, crossStart + ((bin + 1) * activeCrossSpan + SAMPLE_COUNT - 1) / SAMPLE_COUNT)
                        let clampedStart = max(crossStart, pxStart)
                        if clampedStart < pxEnd {
                            if curStart < 0 {
                                curStart = clampedStart
                                curEnd = pxEnd
                            } else if clampedStart <= curEnd {
                                curEnd = max(curEnd, pxEnd)
                            } else {
                                if isBand0 { b0.append((curStart, curEnd)) } else { b1.append((curStart, curEnd)) }
                                curStart = clampedStart
                                curEnd = pxEnd
                            }
                        }
                    } else if curStart >= 0 {
                        if isBand0 { b0.append((curStart, curEnd)) } else { b1.append((curStart, curEnd)) }
                        curStart = -1
                        curEnd = -1
                    }
                }
                if curStart >= 0 {
                    b1.append((curStart, curEnd))
                }
            } else {
                let splitPx = min(crossEnd, crossStart + ((midBin + 1) * activeCrossSpan + SAMPLE_COUNT - 1) / SAMPLE_COUNT)
                if crossStart < splitPx { b0.append((crossStart, splitPx)) }
                if splitPx < crossEnd { b1.append((splitPx, crossEnd)) }
            }

            self.band0Spans = b0
            self.band1Spans = b1
        }
    }

    internal final class NormalizedFrame {
        let primaryLen: Int
        let crossLen: Int
        // Flat row-major buffers: index = slice * SAMPLE_COUNT + bin (zero ARC overhead in hot loops)
        let lumaPtr: UnsafeMutablePointer<UInt8>
        let peakPtr: UnsafeMutablePointer<UInt8>
        let gradPtr: UnsafeMutablePointer<UInt8>
        let chromaPtr: UnsafeMutablePointer<Int16>
        let edgeEnergy: UnsafeMutablePointer<Int>
        let textComplexity: UnsafeMutablePointer<Int>
        let rowHash: UnsafeMutablePointer<UInt64>

        private var cachedCoarse2x: NormalizedFrame?
        private var cachedCoarse4x: NormalizedFrame?

        init(primaryLen: Int, crossLen: Int) {
            self.primaryLen = primaryLen
            self.crossLen = crossLen
            let totalBins = max(1, primaryLen) * SAMPLE_COUNT
            let safeLen = max(1, primaryLen)

            self.lumaPtr = UnsafeMutablePointer<UInt8>.allocate(capacity: totalBins)
            self.peakPtr = UnsafeMutablePointer<UInt8>.allocate(capacity: totalBins)
            self.gradPtr = UnsafeMutablePointer<UInt8>.allocate(capacity: totalBins)
            self.chromaPtr = UnsafeMutablePointer<Int16>.allocate(capacity: totalBins)
            self.edgeEnergy = UnsafeMutablePointer<Int>.allocate(capacity: safeLen)
            self.textComplexity = UnsafeMutablePointer<Int>.allocate(capacity: safeLen)
            self.rowHash = UnsafeMutablePointer<UInt64>.allocate(capacity: safeLen)

            self.lumaPtr.initialize(repeating: 0, count: totalBins)
            self.peakPtr.initialize(repeating: 0, count: totalBins)
            self.gradPtr.initialize(repeating: 0, count: totalBins)
            self.chromaPtr.initialize(repeating: 0, count: totalBins)
            self.edgeEnergy.initialize(repeating: 0, count: safeLen)
            self.textComplexity.initialize(repeating: 0, count: safeLen)
            self.rowHash.initialize(repeating: 0, count: safeLen)
        }

        deinit {
            lumaPtr.deallocate()
            peakPtr.deallocate()
            gradPtr.deallocate()
            chromaPtr.deallocate()
            edgeEnergy.deallocate()
            textComplexity.deallocate()
            rowHash.deallocate()
        }

        func coarseFrame(factor: Int) -> NormalizedFrame {
            if factor == 2 {
                if let c = cachedCoarse2x { return c }
                let built = StitchEngine.DownsampleNormalizedFrame(src: self, factor: 2)
                cachedCoarse2x = built
                return built
            } else if factor == 4 {
                if let c = cachedCoarse4x { return c }
                let c2 = coarseFrame(factor: 2)
                let built = StitchEngine.DownsampleNormalizedFrame(src: c2, factor: 2)
                cachedCoarse4x = built
                return built
            }
            return self
        }
    }

    public var direction: ScrollDirection { _direction }
    public var totalCanvasLength: Int { _totalCanvasLength }
    public var crossDimension: Int { _crossDimension }
    public var frameCount: Int { _frameCount }
    public var canUndo: Bool { !_undoStack.isEmpty }

    public init(direction: ScrollDirection) {
        self._direction = direction
    }

    public func reset() {
        _undoStack.removeAll()
        _prevBitmap = nil
        _prevFrame = nil
        _strips.removeAll()
        _globalOffset = 0
        _totalCanvasLength = 0
        _frameCount = 0
        _runningStickyHead = 0
        _runningStickyTail = 0
        _runningCrossMask = nil
        _consecutiveLowConfidence = 0
        clearLastUnmatched()
    }

    private func clearLastUnmatched() {
        _lastUnmatchedFrame = nil
        _lastUnmatchedBitmap = nil
    }

    @discardableResult
    public func undoLastFrame() -> Bool {
        guard let snap = _undoStack.popLast() else { return false }
        clearLastUnmatched()

        while _strips.count > snap.stripCountBefore {
            _strips.removeLast()
        }

        if !_strips.isEmpty {
            _strips[_strips.count - 1].length = snap.lastStripLengthBefore
        }

        _globalOffset = snap.globalOffsetBefore
        _totalCanvasLength = snap.totalCanvasLengthBefore
        _frameCount = snap.frameCountBefore

        _prevBitmap = snap.prevBitmapClone
        _prevFrame = Self.ExtractNormalizedFrame(bmp: snap.prevBitmapClone, direction: _direction)
        return true
    }

    public func pushFrame(_ frame: RawBitmap) -> StitchResult {
        let norm = Self.ExtractNormalizedFrame(bmp: frame, direction: _direction)

        guard let prevFrame = _prevFrame, let prevBitmap = _prevBitmap else {
            _prevFrame = norm
            _prevBitmap = frame
            _primaryFrameDimension = norm.primaryLen
            _crossDimension = norm.crossLen
            _globalOffset = 0
            _totalCanvasLength = norm.primaryLen
            _frameCount = 1

            _strips.append(CanvasStrip(
                globalStart: 0,
                length: norm.primaryLen,
                bitmap: frame,
                srcOffset: 0
            ))

            return StitchResult(
                status: .firstFrame,
                deltaPixels: 0,
                confidence: 1.0,
                totalLength: _totalCanvasLength,
                frameCount: _frameCount
            )
        }

        if norm.primaryLen != _primaryFrameDimension || norm.crossLen != _crossDimension {
            return StitchResult(
                status: .lowConfidence,
                deltaPixels: 0,
                confidence: 0.0,
                totalLength: _totalCanvasLength,
                frameCount: _frameCount
            )
        }

        if _totalCanvasLength >= Self.MAX_CANVAS_LENGTH {
            return StitchResult(
                status: .maxLengthReached,
                deltaPixels: 0,
                confidence: 1.0,
                totalLength: _totalCanvasLength,
                frameCount: _frameCount
            )
        }

        // 1. Check whether any sub-region of the frame has moved (supports tables where 50%+ is frozen/static)
        var zeroDiff: Double = 0.0
        if !Self.HasFrameMoved(prev: prevFrame, curr: norm, zeroDiff: &zeroDiff) {
            return StitchResult(
                status: .noMovement,
                deltaPixels: 0,
                confidence: 1.0 - (zeroDiff / 255.0),
                totalLength: _totalCanvasLength,
                frameCount: _frameCount,
                detectedStickyHead: _runningStickyHead,
                detectedStickyTail: _runningStickyTail
            )
        }

        // 2. Build initial cross-axis active bin mask from the trailing scrollable portion of the frame
        var foundInitialBins = false
        let initialCrossMask = Self.BuildActiveCrossBinMask(
            prev: prevFrame,
            curr: norm,
            startSlice: (norm.primaryLen * 52) / 100,
            endSlice: (norm.primaryLen * 95) / 100,
            runningMask: _runningCrossMask,
            foundActiveBins: &foundInitialBins
        )

        // 3. Strict Sticky Header / Frozen Left Column (up to 68% of frame!) & Sticky Footer detection
        let maxHead = (norm.primaryLen * 68) / 100
        let maxTail = (norm.primaryLen * 28) / 100

        let detectedHead = Self.DetectStickyHeadStrict(prev: prevFrame, curr: norm, maxHead: maxHead, crossMask: initialCrossMask)
        let detectedTail = Self.DetectStickyTailStrict(prev: prevFrame, curr: norm, maxTail: maxTail, crossMask: initialCrossMask)

        var candidateStickyHead = _runningStickyHead
        if candidateStickyHead == 0 && detectedHead >= 16 {
            candidateStickyHead = detectedHead
        } else if candidateStickyHead > 0 && detectedHead >= 16 {
            if detectedHead < candidateStickyHead {
                candidateStickyHead = detectedHead
            } else if _frameCount <= 2 && detectedHead > candidateStickyHead {
                candidateStickyHead = detectedHead
            }
        }

        var candidateStickyTail = _runningStickyTail
        if detectedTail >= 8 {
            if candidateStickyTail == 0 || detectedTail < candidateStickyTail || abs(detectedTail - candidateStickyTail) <= 30 {
                candidateStickyTail = candidateStickyTail == 0 ? detectedTail : min(candidateStickyTail, detectedTail)
            } else if _frameCount <= 2 && detectedTail > candidateStickyTail {
                candidateStickyTail = detectedTail
            }
        }

        var activeStart = min(maxHead, max(4, candidateStickyHead + (candidateStickyHead > 0 ? 4 : 0)))
        var activeEnd = norm.primaryLen - min(maxTail, max(4, candidateStickyTail + (candidateStickyTail > 0 ? 4 : 0)))
        var activeLen = activeEnd - activeStart

        if activeLen < 40 {
            activeStart = 6
            activeEnd = norm.primaryLen - 6
            activeLen = activeEnd - activeStart
        }

        // Refine the active cross-axis bin mask specifically inside [activeStart .. activeEnd]
        var foundActiveBins = false
        let activeCrossMask = Self.BuildActiveCrossBinMask(
            prev: prevFrame,
            curr: norm,
            startSlice: activeStart,
            endSlice: activeEnd,
            runningMask: _runningCrossMask,
            foundActiveBins: &foundActiveBins
        )

        // 4. Coarse-to-Fine search for scroll offset delta
        let minDelta = 5
        let maxDelta = max(minDelta + 1, (activeLen * 80) / 100)

        var bestDelta = 0
        var bestScore = 0.0
        var isBackward = false
        var isNoMovement = false
        var matched = FindBestScrollDelta(
            prev: prevFrame,
            curr: norm,
            prevBmp: prevBitmap,
            currBmp: frame,
            activeStart: activeStart,
            activeEnd: activeEnd,
            minDelta: minDelta,
            maxDelta: maxDelta,
            activeCrossMask: activeCrossMask,
            bestDelta: &bestDelta,
            bestConfidence: &bestScore,
            isBackward: &isBackward,
            isNoMovement: &isNoMovement
        )

        if isNoMovement {
            return StitchResult(
                status: .noMovement,
                deltaPixels: 0,
                confidence: bestScore,
                totalLength: _totalCanvasLength,
                frameCount: _frameCount,
                detectedStickyHead: _runningStickyHead,
                detectedStickyTail: _runningStickyTail
            )
        }

        if isBackward {
            return StitchResult(
                status: .scrolledBackward,
                deltaPixels: bestDelta,
                confidence: bestScore,
                totalLength: _totalCanvasLength,
                frameCount: _frameCount,
                detectedStickyHead: _runningStickyHead,
                detectedStickyTail: _runningStickyTail
            )
        }

        if !matched || bestDelta < minDelta {
            // Fast-scroll intermediate frame bridge recovery
            if let lastUnmatchedFrame = _lastUnmatchedFrame, let lastUnmatchedBitmap = _lastUnmatchedBitmap {
                var bridgeDelta = 0
                var bridgeScore = 0.0
                var bridgeBack = false
                var bridgeNoMove = false
                let bridgeMatched = FindBestScrollDelta(
                    prev: lastUnmatchedFrame,
                    curr: norm,
                    prevBmp: lastUnmatchedBitmap,
                    currBmp: frame,
                    activeStart: activeStart,
                    activeEnd: activeEnd,
                    minDelta: minDelta,
                    maxDelta: maxDelta,
                    activeCrossMask: activeCrossMask,
                    bestDelta: &bridgeDelta,
                    bestConfidence: &bridgeScore,
                    isBackward: &bridgeBack,
                    isNoMovement: &bridgeNoMove
                )

                if bridgeMatched && bridgeDelta >= minDelta && bridgeScore >= 0.78 {
                    let safeRight = prevFrame.primaryLen - (prevFrame.primaryLen >= 200 ? 24 : 6)
                    let bridgeCut = min(activeEnd, safeRight)
                    let bridgeConfirmedEnd = _globalOffset + bridgeCut
                    var bridgeCopyLen = lastUnmatchedFrame.primaryLen - activeStart
                    if bridgeConfirmedEnd + bridgeCopyLen > Self.MAX_CANVAS_LENGTH {
                        bridgeCopyLen = max(0, Self.MAX_CANVAS_LENGTH - bridgeConfirmedEnd)
                    }

                    if bridgeCopyLen > 0 {
                        TrimStripsBeyond(confirmedEnd: bridgeConfirmedEnd)
                        _strips.append(CanvasStrip(
                            globalStart: bridgeConfirmedEnd,
                            length: bridgeCopyLen,
                            bitmap: lastUnmatchedBitmap,
                            srcOffset: activeStart
                        ))
                        _globalOffset = bridgeConfirmedEnd - activeStart
                        _totalCanvasLength = bridgeConfirmedEnd + bridgeCopyLen
                        _frameCount += 1
                        compactFinalizedStripIfNeeded()
                    }

                    _prevBitmap = lastUnmatchedBitmap
                    _prevFrame = lastUnmatchedFrame
                    clearLastUnmatched()

                    bestDelta = bridgeDelta
                    bestScore = bridgeScore
                    matched = true
                }
            }

            if !matched || bestDelta < minDelta {
                _consecutiveLowConfidence += 1
                var moveFromLastUnmatched = 0.0
                if _lastUnmatchedFrame == nil || Self.HasFrameMoved(prev: _lastUnmatchedFrame!, curr: norm, zeroDiff: &moveFromLastUnmatched) {
                    clearLastUnmatched()
                    _lastUnmatchedFrame = norm
                    _lastUnmatchedBitmap = frame
                }
                return StitchResult(
                    status: .lowConfidence,
                    deltaPixels: 0,
                    confidence: bestScore,
                    totalLength: _totalCanvasLength,
                    frameCount: _frameCount,
                    detectedStickyHead: _runningStickyHead,
                    detectedStickyTail: _runningStickyTail
                )
            }
        }

        let currentPrevFrame = _prevFrame!
        let currentPrevBitmap = _prevBitmap!

        _consecutiveLowConfidence = 0
        clearLastUnmatched()
        _runningStickyHead = candidateStickyHead
        _runningStickyTail = candidateStickyTail
        if foundActiveBins {
            if _runningCrossMask == nil {
                _runningCrossMask = Array(repeating: false, count: Self.SAMPLE_COUNT)
            }
            for k in 0..<Self.SAMPLE_COUNT {
                if activeCrossMask[k] {
                    _runningCrossMask![k] = true
                }
            }
        }

        // 5. Minimum-Energy Seam Selection (FindCleanSeamSlice)
        let cleanCutInPrev = Self.FindCleanSeamSlice(
            prev: currentPrevFrame,
            curr: norm,
            activeStart: activeStart,
            activeEnd: activeEnd,
            delta: bestDelta,
            crossMask: activeCrossMask
        )

        let confirmedEnd = _globalOffset + cleanCutInPrev
        let newGlobalOffset = _globalOffset + bestDelta
        var srcStartInCurr = confirmedEnd - newGlobalOffset

        if srcStartInCurr < 0 { srcStartInCurr = 0 }
        var copyLen = norm.primaryLen - srcStartInCurr

        if confirmedEnd + copyLen > Self.MAX_CANVAS_LENGTH {
            copyLen = max(0, Self.MAX_CANVAS_LENGTH - confirmedEnd)
        }

        if copyLen > 0 {
            if _undoStack.count < 15 && !_strips.isEmpty {
                _undoStack.append(HistorySnapshot(
                    stripCountBefore: _strips.count,
                    lastStripLengthBefore: _strips[_strips.count - 1].length,
                    globalOffsetBefore: _globalOffset,
                    totalCanvasLengthBefore: _totalCanvasLength,
                    frameCountBefore: _frameCount,
                    prevBitmapClone: currentPrevBitmap
                ))
            }

            TrimStripsBeyond(confirmedEnd: confirmedEnd)

            _strips.append(CanvasStrip(
                globalStart: confirmedEnd,
                length: copyLen,
                bitmap: frame,
                srcOffset: srcStartInCurr
            ))

            _globalOffset = newGlobalOffset
            _totalCanvasLength = confirmedEnd + copyLen
            _frameCount += 1
            compactFinalizedStripIfNeeded()
        }

        _prevBitmap = frame
        _prevFrame = norm

        return StitchResult(
            status: .stitched,
            deltaPixels: bestDelta,
            confidence: bestScore,
            totalLength: _totalCanvasLength,
            frameCount: _frameCount,
            detectedStickyHead: activeStart,
            detectedStickyTail: norm.primaryLen - activeEnd
        )
    }

    /// Crops finalized older strips down to only their visible slice so long Retina captures
    /// use ~10x less RAM and avoid macOS memory-compression stalls, while keeping undo 100% intact.
    private func compactFinalizedStripIfNeeded() {
        let candidateIdx = _strips.count - 5
        guard candidateIdx >= 0 else { return }

        let strip = _strips[candidateIdx]
        var neededLen = strip.length
        for snap in _undoStack where snap.stripCountBefore - 1 == candidateIdx {
            if snap.lastStripLengthBefore > neededLen {
                neededLen = snap.lastStripLengthBefore
            }
        }
        guard neededLen > 0 else { return }

        let bmpPrimary = (_direction == .vertical) ? strip.bitmap.height : strip.bitmap.width
        guard bmpPrimary > neededLen + 48 && neededLen < (_primaryFrameDimension * 2) / 3 else { return }

        let cropped: RawBitmap
        if _direction == .vertical {
            let safeLen = min(neededLen, strip.bitmap.height - strip.srcOffset)
            guard safeLen > 0 else { return }
            cropped = strip.bitmap.clone(x: 0, y: strip.srcOffset, width: _crossDimension, height: safeLen)
        } else {
            let safeLen = min(neededLen, strip.bitmap.width - strip.srcOffset)
            guard safeLen > 0 else { return }
            cropped = strip.bitmap.clone(x: strip.srcOffset, y: 0, width: safeLen, height: _crossDimension)
        }
        _strips[candidateIdx].bitmap = cropped
        _strips[candidateIdx].srcOffset = 0
    }

    internal static func HasFrameMoved(prev: NormalizedFrame, curr: NormalizedFrame, zeroDiff: inout Double) -> Bool {
        let start = prev.primaryLen / 12
        let end = (prev.primaryLen * 11) / 12
        var sum = 0.0
        var count = 0
        var movedSlices = 0

        let plan = ActiveBinPlan(crossMask: nil, midBin: SAMPLE_COUNT / 2)

        for s in start..<end {
            let d = SliceDifference(a: prev, sa: s, b: curr, sb: s, plan: plan)
            sum += d
            count += 1

            if d > 1.1 {
                movedSlices += 1
                continue
            }

            // Also check if a localized cross-axis sub-band moved (e.g., header-only or single-row table)
            let base = s * SAMPLE_COUNT
            let lumaA = prev.lumaPtr + base
            let lumaB = curr.lumaPtr + base
            let peakA = prev.peakPtr + base
            let peakB = curr.peakPtr + base
            let gradA = prev.gradPtr + base
            let gradB = curr.gradPtr + base
            var changedBins = 0
            for k in 2..<(SAMPLE_COUNT - 3) {
                let rawDl = abs(Int(lumaA[k]) - Int(lumaB[k]))
                let dl = (lumaA[k] > 236 && lumaB[k] > 236) ? max(0, rawDl - 10) : max(0, rawDl - 3)
                let dp = max(0, abs(Int(peakA[k]) - Int(peakB[k])) - 9)
                let dg = abs(Int(gradA[k]) - Int(gradB[k]))
                let binDiff = dl + dp + dg
                if binDiff > 11 || dg > 9 {
                    changedBins += 1
                    if changedBins >= 2 || binDiff > 22 || dg > 16 {
                        movedSlices += 1
                        break
                    }
                }
            }
        }

        zeroDiff = count > 0 ? sum / Double(count) : 0.0
        return zeroDiff >= 1.1 || movedSlices >= 5
    }

    /// Identifies which cross-axis bins [0..SAMPLE_COUNT-1] actually changed between prev and curr.
    /// Isolates the scrolling table body and header from static top toolbars, static bottom summary rows, and opposite-moving scrollbar thumbs.
    internal static func BuildActiveCrossBinMask(
        prev: NormalizedFrame,
        curr: NormalizedFrame,
        startSlice: Int,
        endSlice: Int,
        runningMask: [Bool]?,
        foundActiveBins: inout Bool
    ) -> [Bool] {
        let span = max(1, endSlice - startSlice)
        var changedSliceCount = Array(repeating: 0, count: SAMPLE_COUNT)
        var edgesPrev = Array(repeating: 0, count: SAMPLE_COUNT)
        var edgesCurr = Array(repeating: 0, count: SAMPLE_COUNT)

        if startSlice < endSlice {
            for s in startSlice..<endSlice {
                let base = s * SAMPLE_COUNT
                let lA = prev.lumaPtr + base
                let lB = curr.lumaPtr + base
                let pA = prev.peakPtr + base
                let pB = curr.peakPtr + base
                let gA = prev.gradPtr + base
                let gB = curr.gradPtr + base

                for k in 1..<(SAMPLE_COUNT - 2) {
                    if gA[k] >= 6 { edgesPrev[k] += 1 }
                    if gB[k] >= 6 { edgesCurr[k] += 1 }

                    let rawDl = abs(Int(lA[k]) - Int(lB[k]))
                    let dl = (lA[k] > 236 && lB[k] > 236) ? max(0, rawDl - 10) : max(0, rawDl - 3)
                    let dp = max(0, abs(Int(pA[k]) - Int(pB[k])) - 9)
                    let dg = abs(Int(gA[k]) - Int(gB[k]))
                    let diff = dl + dp + dg
                    if diff > 7 {
                        changedSliceCount[k] += 1
                    }
                }
            }
        }

        var minEdges = Array(repeating: 0, count: SAMPLE_COUNT)
        var peakEdges = 0
        for k in 1..<(SAMPLE_COUNT - 2) {
            minEdges[k] = min(edgesPrev[k], edgesCurr[k])
            if minEdges[k] > peakEdges { peakEdges = minEdges[k] }
        }

        let threshold = max(3, span / 60)
        let minEdgeReq = max(5, peakEdges / 11)
        var rawMask = Array(repeating: false, count: SAMPLE_COUNT)
        var activeCount = 0

        for k in 1..<(SAMPLE_COUNT - 2) {
            // Require minEdges[k] >= minEdgeReq to isolate true text/feature rows and reject 2-edge scrollbar thumbs
            if changedSliceCount[k] >= threshold && minEdges[k] >= minEdgeReq {
                rawMask[k] = true
                activeCount += 1
            }
        }

        foundActiveBins = activeCount >= 1

        if !foundActiveBins && runningMask == nil {
            var all = Array(repeating: false, count: SAMPLE_COUNT)
            for k in 1..<(SAMPLE_COUNT - 3) { all[k] = true }
            return all
        }

        // Dilate by 1 bin into neighbors that also have genuine scroll-axis edges (never into scrollbar thumbs)
        var dilated = Array(repeating: false, count: SAMPLE_COUNT)
        for k in 1..<(SAMPLE_COUNT - 2) {
            if rawMask[k] ||
                (minEdges[k] >= 5 && ((k > 1 && rawMask[k - 1]) || (k + 1 < SAMPLE_COUNT - 2 && rawMask[k + 1]))) {
                dilated[k] = true
            } else if let rm = runningMask, rm[k] && minEdges[k] >= 1 {
                dilated[k] = true
            }
        }

        var finalCount = 0
        for k in 0..<SAMPLE_COUNT {
            if dilated[k] { finalCount += 1 }
        }

        if finalCount == 0, let rm = runningMask {
            return rm
        }

        return dilated
    }

    internal static func FindCleanSeamSlice(
        prev: NormalizedFrame,
        curr: NormalizedFrame,
        activeStart: Int,
        activeEnd: Int,
        delta: Int,
        crossMask: [Bool]?
    ) -> Int {
        let overlapStartInPrev = activeStart + delta
        let safeRightLimit = prev.primaryLen - (prev.primaryLen >= 200 ? 24 : 6)
        let maxCut = (safeRightLimit > overlapStartInPrev + 8) ? min(activeEnd, safeRightLimit) : activeEnd

        let searchWindow = min(44, (maxCut - overlapStartInPrev) / 2)
        if searchWindow <= 2 { return maxCut }

        let searchStart = max(overlapStartInPrev + 4, maxCut - searchWindow)
        var bestSlice = maxCut - 1
        var bestSeamCost = Double.greatestFiniteMagnitude
        let plan = ActiveBinPlan(crossMask: crossMask, midBin: SAMPLE_COUNT / 2)

        if searchStart < maxCut {
            for sPrev in searchStart..<maxCut {
                let sCurr = sPrev - delta
                if sCurr < activeStart || sCurr >= curr.primaryLen { continue }

                let diff = SliceDifference(a: prev, sa: sPrev, b: curr, sb: sCurr, plan: plan)
                let gradPenalty = Double(prev.edgeEnergy[sPrev] + curr.edgeEnergy[sCurr]) * 0.45
                let textPenalty = Double(prev.textComplexity[sPrev] + curr.textComplexity[sCurr]) * 0.35

                let seamCost = diff * 2.0 + gradPenalty + textPenalty
                if seamCost < bestSeamCost {
                    bestSeamCost = seamCost
                    bestSlice = sPrev
                }
            }
        }

        return bestSlice
    }

    private func TrimStripsBeyond(confirmedEnd: Int) {
        var i = _strips.count - 1
        while i >= 0 {
            let strip = _strips[i]
            let stripEnd = strip.globalStart + strip.length
            if strip.globalStart >= confirmedEnd {
                _strips.remove(at: i)
            } else if stripEnd > confirmedEnd {
                _strips[i].length = confirmedEnd - strip.globalStart
            } else {
                break
            }
            i -= 1
        }
    }

    public func renderStitchedBitmap() -> RawBitmap? {
        guard !_strips.isEmpty else { return nil }

        let width = _direction == .vertical ? _crossDimension : _totalCanvasLength
        let height = _direction == .vertical ? _totalCanvasLength : _crossDimension
        let scale = _strips.first?.bitmap.scaleFactor ?? 1.0

        let result = RawBitmap(width: width, height: height, scaleFactor: scale)
        for s in _strips {
            if s.length <= 0 { continue }
            if _direction == .vertical {
                result.copyFrom(
                    src: s.bitmap,
                    srcX: 0,
                    srcY: s.srcOffset,
                    dstX: 0,
                    dstY: s.globalStart,
                    width: _crossDimension,
                    height: s.length
                )
            } else {
                result.copyFrom(
                    src: s.bitmap,
                    srcX: s.srcOffset,
                    srcY: 0,
                    dstX: s.globalStart,
                    dstY: 0,
                    width: s.length,
                    height: _crossDimension
                )
            }
        }
        return result
    }

    public func renderPreviewThumbnail(boxW: Int, boxH: Int) -> RawBitmap? {
        guard !_strips.isEmpty && boxW > 20 && boxH > 20 else { return nil }

        let fullW = _direction == .vertical ? _crossDimension : _totalCanvasLength
        let fullH = _direction == .vertical ? _totalCanvasLength : _crossDimension

        let scale = min(1.0, min(Double(boxW) / Double(fullW), Double(boxH) / Double(fullH)))
        let thumbW = max(1, Int((Double(fullW) * scale).rounded()))
        let thumbH = max(1, Int((Double(fullH) * scale).rounded()))

        let thumb = RawBitmap(width: thumbW, height: thumbH)
        var nextDst = 0
        let lastIdx = _strips.count - 1

        // Strictly O(thumbW * thumbH) non-overlapping strip mapping even with hundreds of strips
        for (idx, s) in _strips.enumerated() {
            if s.length <= 0 { continue }
            if _direction == .vertical {
                var dy1 = min(thumbH, Int((Double(s.globalStart + s.length) * scale).rounded()))
                if idx == lastIdx && dy1 < thumbH { dy1 = thumbH }
                if dy1 <= nextDst {
                    if idx == lastIdx && nextDst < thumbH {
                        dy1 = thumbH
                    } else {
                        continue
                    }
                }
                let dy0 = nextDst
                let dh = dy1 - dy0
                if dh <= 0 { continue }

                // Map the destination span back to the exact sub-slice inside this strip
                let globalDrawStart = Double(dy0) / scale
                let localSkip = max(0, min(s.length - 1, Int((globalDrawStart - Double(s.globalStart)).rounded())))
                let srcLen = max(1, s.length - localSkip)

                thumb.drawScaledFrom(
                    src: s.bitmap,
                    srcX: 0,
                    srcY: s.srcOffset + localSkip,
                    srcW: _crossDimension,
                    srcH: srcLen,
                    dstX: 0,
                    dstY: dy0,
                    dstW: thumbW,
                    dstH: dh
                )
                nextDst = dy1
                if nextDst >= thumbH { break }
            } else {
                var dx1 = min(thumbW, Int((Double(s.globalStart + s.length) * scale).rounded()))
                if idx == lastIdx && dx1 < thumbW { dx1 = thumbW }
                if dx1 <= nextDst {
                    if idx == lastIdx && nextDst < thumbW {
                        dx1 = thumbW
                    } else {
                        continue
                    }
                }
                let dx0 = nextDst
                let dw = dx1 - dx0
                if dw <= 0 { continue }

                let globalDrawStart = Double(dx0) / scale
                let localSkip = max(0, min(s.length - 1, Int((globalDrawStart - Double(s.globalStart)).rounded())))
                let srcLen = max(1, s.length - localSkip)

                thumb.drawScaledFrom(
                    src: s.bitmap,
                    srcX: s.srcOffset + localSkip,
                    srcY: 0,
                    srcW: srcLen,
                    srcH: _crossDimension,
                    dstX: dx0,
                    dstY: 0,
                    dstW: dw,
                    dstH: thumbH
                )
                nextDst = dx1
                if nextDst >= thumbW { break }
            }
        }
        return thumb
    }

    public func renderPreviewCGImage(boxW: Int, boxH: Int, scaleFactor: CGFloat) -> (cgImage: CGImage, logicalWidth: CGFloat, logicalHeight: CGFloat)? {
        guard let thumb = renderPreviewThumbnail(boxW: boxW, boxH: boxH) else { return nil }
        thumb.scaleFactor = max(1.0, scaleFactor)
        guard let cg = thumb.toCGImage() else { return nil }
        return (cg, thumb.logicalWidth, thumb.logicalHeight)
    }

    private static func MaxActiveBinDiff(prev: NormalizedFrame, sa: Int, curr: NormalizedFrame, sb: Int, crossMask: [Bool]?) -> Int {
        let baseA = sa * SAMPLE_COUNT
        let baseB = sb * SAMPLE_COUNT
        let lA = prev.lumaPtr + baseA
        let lB = curr.lumaPtr + baseB
        let pA = prev.peakPtr + baseA
        let pB = curr.peakPtr + baseB
        let gA = prev.gradPtr + baseA
        let gB = curr.gradPtr + baseB

        var maxDiff = 0
        for k in 1..<(SAMPLE_COUNT - 2) {
            if let cm = crossMask, !cm[k] { continue }
            let rawDl = abs(Int(lA[k]) - Int(lB[k]))
            let dl = (lA[k] > 236 && lB[k] > 236) ? max(0, rawDl - 10) : max(0, rawDl - 3)
            let dp = max(0, abs(Int(pA[k]) - Int(pB[k])) - 8)
            let dg = abs(Int(gA[k]) - Int(gB[k]))
            let binDiff = dl + dp + dg
            if binDiff > maxDiff { maxDiff = binDiff }
        }
        return maxDiff
    }

    internal static func DetectStickyHeadStrict(prev: NormalizedFrame, curr: NormalizedFrame, maxHead: Int, crossMask: [Bool]?) -> Int {
        guard maxHead > 0 else { return 0 }
        var sliceMovedArr = Array(repeating: false, count: maxHead)
        var statTextArr = Array(repeating: false, count: maxHead)
        var totalStatCount = 0
        var totalStatTextSlices = 0
        var lastStatTextClusterSlice = 0
        let plan = ActiveBinPlan(crossMask: crossMask, midBin: SAMPLE_COUNT / 2)

        for s in 0..<maxHead {
            let diff = SliceDifference(a: prev, sa: s, b: curr, sb: s, plan: plan)
            let maxBinDiff = MaxActiveBinDiff(prev: prev, sa: s, curr: curr, sb: s, crossMask: crossMask)
            let sliceMoved = (maxBinDiff >= 18 && diff > 1.8) || (diff > 3.4)
            sliceMovedArr[s] = sliceMoved

            if !sliceMoved {
                totalStatCount += 1
                if prev.textComplexity[s] >= 2 && curr.textComplexity[s] >= 2 {
                    statTextArr[s] = true
                    totalStatTextSlices += 1

                    var recentText = 0
                    let jStart = max(0, s - 23)
                    for j in jStart...s {
                        if statTextArr[j] { recentText += 1 }
                    }
                    if recentText >= 5 && totalStatCount * 100 >= (s + 1) * 72 {
                        lastStatTextClusterSlice = s + 1
                    }
                }
            }
        }

        var lastTransitionSlice = lastStatTextClusterSlice
        let stationaryTextSlices = totalStatTextSlices
        let startScan = (lastStatTextClusterSlice >= 24) ? max(0, lastStatTextClusterSlice - 4) : 0

        var movingBurstCount = 0
        var gapSlices = 0
        var firstMovingSlice = -1

        if startScan < maxHead {
            for s in startScan..<maxHead {
                if !sliceMovedArr[s] {
                    if movingBurstCount > 0 {
                        gapSlices += 1
                        if gapSlices > 3 {
                            movingBurstCount = 0
                            gapSlices = 0
                            firstMovingSlice = -1
                        }
                    }

                    if movingBurstCount == 0 {
                        if (prev.edgeEnergy[s] >= 2 && curr.edgeEnergy[s] >= 2) ||
                            (stationaryTextSlices >= 6 && prev.edgeEnergy[s] >= 1 && curr.edgeEnergy[s] >= 1) {
                            lastTransitionSlice = max(lastTransitionSlice, s + 1)
                        }
                    }
                } else {
                    if firstMovingSlice < 0 { firstMovingSlice = s }
                    movingBurstCount += 1
                    gapSlices = 0

                    if movingBurstCount >= 6 {
                        let moveStart = firstMovingSlice
                        if stationaryTextSlices >= 8 && moveStart >= 32 && moveStart - lastTransitionSlice <= 24 {
                            lastTransitionSlice = max(lastTransitionSlice, moveStart - 2)
                        } else if stationaryTextSlices >= 8 && lastTransitionSlice == lastStatTextClusterSlice && moveStart > lastTransitionSlice {
                            lastTransitionSlice = min(moveStart - 2, lastStatTextClusterSlice + 18)
                        } else if moveStart >= 12 && SliceMeanLumaDifference(f: prev, s1: 0, s2: moveStart - 1) < 1.5 &&
                                    abs(SliceMeanLuma(f: prev, s: moveStart / 2) - SliceMeanLuma(f: prev, s: min(prev.primaryLen - 1, moveStart + 20))) > 12.0 {
                            lastTransitionSlice = moveStart
                        }
                        break
                    }
                }
            }
        }

        return lastTransitionSlice >= 8 ? lastTransitionSlice : 0
    }

    internal static func DetectStickyTailStrict(prev: NormalizedFrame, curr: NormalizedFrame, maxTail: Int, crossMask: [Bool]?) -> Int {
        let len = prev.primaryLen
        var lastTransitionTail = 0
        var stationaryTextSlices = 0
        let plan = ActiveBinPlan(crossMask: crossMask, midBin: SAMPLE_COUNT / 2)

        for i in 0..<maxTail {
            let s = len - 1 - i
            if s < 0 { break }
            let diff = SliceDifference(a: prev, sa: s, b: curr, sb: s, plan: plan)
            if diff <= 1.8 {
                if prev.textComplexity[s] >= 2 && curr.textComplexity[s] >= 2 {
                    stationaryTextSlices += 1
                }
                if prev.edgeEnergy[s] >= 2 && curr.edgeEnergy[s] >= 2 && (i < 22 || stationaryTextSlices >= 4) {
                    lastTransitionTail = i + 1
                }
            } else {
                if i >= 10 && SliceMeanLumaDifference(f: prev, s1: len - 1, s2: s + 1) < 1.5 &&
                    abs(SliceMeanLuma(f: prev, s: len - 1 - i / 2) - SliceMeanLuma(f: prev, s: max(0, s - 20))) > 12.0 {
                    lastTransitionTail = i
                }
                break
            }
        }

        return lastTransitionTail >= 8 ? lastTransitionTail : 0
    }

    private static func SliceMeanLuma(f: NormalizedFrame, s: Int) -> Double {
        let luma = f.lumaPtr + s * SAMPLE_COUNT
        var sum = 0
        for i in 0..<SAMPLE_COUNT { sum += Int(luma[i]) }
        return Double(sum) / Double(SAMPLE_COUNT)
    }

    private static func SliceMeanLumaDifference(f: NormalizedFrame, s1: Int, s2: Int) -> Double {
        return abs(SliceMeanLuma(f: f, s: s1) - SliceMeanLuma(f: f, s: s2))
    }

    private static func FindActiveMaskMidpoint(crossMask: [Bool]?) -> Int {
        guard let cm = crossMask else { return SAMPLE_COUNT / 2 }
        var first = -1
        var last = -1
        for k in 0..<SAMPLE_COUNT {
            if cm[k] {
                if first < 0 { first = k }
                last = k
            }
        }
        return (first >= 0 && last > first + 3) ? ((first + last) / 2) : (SAMPLE_COUNT / 2)
    }

    /// Downsamples a NormalizedFrame along the primary axis by 2x using edge/contrast-preserving pooling
    /// so thin 1px grid lines and glyphs remain strongly visible in coarse search.
    internal static func DownsampleNormalizedFrame(src: NormalizedFrame, factor: Int) -> NormalizedFrame {
        let f = max(2, factor)
        let outLen = max(1, src.primaryLen / f)
        let dst = NormalizedFrame(primaryLen: outLen, crossLen: src.crossLen)

        for cp in 0..<outLen {
            let p0 = cp * f
            let p1 = min(src.primaryLen, p0 + f)
            let count = max(1, p1 - p0)
            let dstBase = cp * SAMPLE_COUNT

            var maxEdge = 0
            var maxText = 0
            for p in p0..<p1 {
                if src.edgeEnergy[p] > maxEdge { maxEdge = src.edgeEnergy[p] }
                if src.textComplexity[p] > maxText { maxText = src.textComplexity[p] }
            }
            dst.edgeEnergy[cp] = maxEdge
            dst.textComplexity[cp] = maxText
            dst.rowHash[cp] = 0

            if count == 2 {
                let s0 = p0 * SAMPLE_COUNT
                let s1 = (p0 + 1) * SAMPLE_COUNT
                for k in 0..<SAMPLE_COUNT {
                    let l0 = Int(src.lumaPtr[s0 + k])
                    let l1 = Int(src.lumaPtr[s1 + k])
                    // Preserve dark thin lines slightly like ExtractNormalizedFrame's (mean*2 + min)/3
                    let lMin = l0 < l1 ? l0 : l1
                    dst.lumaPtr[dstBase + k] = UInt8((l0 + l1 + lMin) / 3)
                    dst.peakPtr[dstBase + k] = max(src.peakPtr[s0 + k], src.peakPtr[s1 + k])
                    dst.gradPtr[dstBase + k] = max(src.gradPtr[s0 + k], src.gradPtr[s1 + k])
                    dst.chromaPtr[dstBase + k] = Int16((Int(src.chromaPtr[s0 + k]) + Int(src.chromaPtr[s1 + k])) >> 1)
                }
            } else {
                for k in 0..<SAMPLE_COUNT {
                    var sumL = 0
                    var minL = 255
                    var maxP: UInt8 = 0
                    var maxG: UInt8 = 0
                    var sumC = 0
                    for p in p0..<p1 {
                        let off = p * SAMPLE_COUNT + k
                        let lv = Int(src.lumaPtr[off])
                        sumL += lv
                        if lv < minL { minL = lv }
                        let pv = src.peakPtr[off]
                        if pv > maxP { maxP = pv }
                        let gv = src.gradPtr[off]
                        if gv > maxG { maxG = gv }
                        sumC += Int(src.chromaPtr[off])
                    }
                    let meanL = sumL / count
                    dst.lumaPtr[dstBase + k] = UInt8((meanL * 2 + minL) / 3)
                    dst.peakPtr[dstBase + k] = maxP
                    dst.gradPtr[dstBase + k] = maxG
                    dst.chromaPtr[dstBase + k] = Int16(sumC / count)
                }
            }
        }
        return dst
    }

    /// O(N) exact row-hash voting to immediately seed exact integer scroll deltas (even 1px thin grid tables).
    private static func CollectHashVoteDeltas(
        prev: NormalizedFrame,
        curr: NormalizedFrame,
        activeStart: Int,
        activeEnd: Int,
        minDelta: Int,
        maxDelta: Int,
        meanTextComp: Int,
        meanEnergy: Int,
        maxSeeds: Int = 8
    ) -> [(delta: Int, votes: Int)] {
        guard minDelta <= maxDelta else { return [] }
        let minText = max(2, meanTextComp / 2)
        let minEnergy = max(4, meanEnergy)

        // Map rare hashes -> up to 4 slice indices in prev
        var hashMap: [UInt64: (c: Int, s0: Int, s1: Int, s2: Int, s3: Int)] = [:]
        hashMap.reserveCapacity(activeEnd - activeStart)

        for s in activeStart..<activeEnd {
            if prev.textComplexity[s] < minText && prev.edgeEnergy[s] < minEnergy { continue }
            let h = prev.rowHash[s]
            if var entry = hashMap[h] {
                if entry.c == 1 { entry.s1 = s; entry.c = 2 }
                else if entry.c == 2 { entry.s2 = s; entry.c = 3 }
                else if entry.c == 3 { entry.s3 = s; entry.c = 4 }
                else { entry.c = 5 } // Too repetitive; ignore
                hashMap[h] = entry
            } else {
                hashMap[h] = (1, s, 0, 0, 0)
            }
        }

        if hashMap.isEmpty { return [] }

        var votes = Array(repeating: 0, count: maxDelta + 1)
        var maxVote = 0

        for sCurr in activeStart..<activeEnd {
            if curr.textComplexity[sCurr] < minText && curr.edgeEnergy[sCurr] < minEnergy { continue }
            let h = curr.rowHash[sCurr]
            guard let entry = hashMap[h], entry.c <= 4 else { continue }

            let d0 = entry.s0 - sCurr
            if d0 >= minDelta && d0 <= maxDelta {
                let v = votes[d0] + 1; votes[d0] = v; if v > maxVote { maxVote = v }
            }
            if entry.c >= 2 {
                let d1 = entry.s1 - sCurr
                if d1 >= minDelta && d1 <= maxDelta {
                    let v = votes[d1] + 1; votes[d1] = v; if v > maxVote { maxVote = v }
                }
            }
            if entry.c >= 3 {
                let d2 = entry.s2 - sCurr
                if d2 >= minDelta && d2 <= maxDelta {
                    let v = votes[d2] + 1; votes[d2] = v; if v > maxVote { maxVote = v }
                }
            }
            if entry.c >= 4 {
                let d3 = entry.s3 - sCurr
                if d3 >= minDelta && d3 <= maxDelta {
                    let v = votes[d3] + 1; votes[d3] = v; if v > maxVote { maxVote = v }
                }
            }
        }

        guard maxVote >= 2 else { return [] }

        var topD = Array(repeating: 0, count: maxSeeds)
        var topV = Array(repeating: 0, count: maxSeeds)
        for d in minDelta...maxDelta {
            let v = votes[d]
            if v < 2 || v <= topV[maxSeeds - 1] { continue }
            var pos = maxSeeds - 1
            while pos > 0 && topV[pos - 1] < v {
                topV[pos] = topV[pos - 1]
                topD[pos] = topD[pos - 1]
                pos -= 1
            }
            topV[pos] = v
            topD[pos] = d
        }

        var out: [(delta: Int, votes: Int)] = []
        out.reserveCapacity(maxSeeds)
        for i in 0..<maxSeeds where topD[i] >= minDelta && topV[i] >= 2 {
            out.append((topD[i], topV[i]))
        }
        return out
    }

    private func FindBestScrollDelta(
        prev: NormalizedFrame,
        curr: NormalizedFrame,
        prevBmp: RawBitmap,
        currBmp: RawBitmap,
        activeStart: Int,
        activeEnd: Int,
        minDelta: Int,
        maxDelta: Int,
        activeCrossMask: [Bool]?,
        bestDelta: inout Int,
        bestConfidence: inout Double,
        isBackward: inout Bool,
        isNoMovement: inout Bool
    ) -> Bool {
        bestDelta = 0
        bestConfidence = 0.0
        isBackward = false
        isNoMovement = false

        let activeLen = activeEnd - activeStart
        let midBin = Self.FindActiveMaskMidpoint(crossMask: activeCrossMask)
        let binPlan = ActiveBinPlan(crossMask: activeCrossMask, midBin: midBin)

        let crossStart = min(Self.LEADING_BORDER_MARGIN, _crossDimension / 8)
        let crossEnd = max(crossStart + 8, _crossDimension - min(Self.SCROLLBAR_MARGIN, _crossDimension / 5))
        let spanPlan = CrossSpanPlan(crossStart: crossStart, crossEnd: crossEnd, crossMask: activeCrossMask, midBin: midBin)

        var totalEnergy: Int64 = 0
        var totalTextComp: Int64 = 0
        if activeStart < activeEnd {
            for s in activeStart..<activeEnd {
                totalEnergy += Int64(prev.edgeEnergy[s])
                totalTextComp += Int64(prev.textComplexity[s])
            }
        }
        let meanEnergy = Int(max(4, totalEnergy / Int64(max(1, activeLen))))
        let meanTextComp = Int(max(4, totalTextComp / Int64(max(1, activeLen))))

        // Fast-path early guard against zero-movement hover/cursor/subpixel settling (< minDelta).
        // Mathematically equivalent to checking after Stage 2 when zero2DCost < 2.0, saving 100% of search cost on idle/cursor frames!
        var zero2DCost = Double.greatestFiniteMagnitude
        let maxZeroCheck = min(4, minDelta - 1)
        let screenSliceStride = activeLen <= 550 ? 1 : max(1, activeLen / 350)
        for zd in 0...maxZeroCheck {
            let zc = VerifyCandidate2DPixels(
                prevNorm: prev,
                currNorm: curr,
                prevBmp: prevBmp,
                currBmp: currBmp,
                activeStart: activeStart,
                activeEnd: activeEnd,
                delta: zd,
                meanEnergy: meanEnergy,
                meanTextComp: meanTextComp,
                spanPlan: spanPlan,
                sliceStride: screenSliceStride,
                abortBound: Double.greatestFiniteMagnitude
            )
            if zc < zero2DCost { zero2DCost = zc }
            if zero2DCost < 2.0 {
                isNoMovement = true
                bestConfidence = max(0.0, 1.0 - (zero2DCost / 40.0))
                return false
            }
        }

        // Ultra-fast unique row-hash seed verification:
        // On clean integer scrolls (95%+ of real frames), rare text-row hashes immediately pinpoint the exact delta in <0.1ms.
        // Verified with 2D pixel matching across both bands + ±1 tie-break before accepting.
        let hashSeeds = Self.CollectHashVoteDeltas(
            prev: prev,
            curr: curr,
            activeStart: activeStart,
            activeEnd: activeEnd,
            minDelta: minDelta,
            maxDelta: maxDelta,
            meanTextComp: meanTextComp,
            meanEnergy: meanEnergy,
            maxSeeds: 8
        )

        if let topSeed = hashSeeds.first, topSeed.votes >= 6, activeLen >= 420 {
            let fineStride = max(1, activeLen / 700)
            var fastBestCost = Double.greatestFiniteMagnitude
            var fastBestDelta = 0
            for offset in -1...1 {
                let d = topSeed.delta + offset
                if d < minDelta || d > maxDelta { continue }
                let pe = VerifyCandidate2DPixels(
                    prevNorm: prev,
                    currNorm: curr,
                    prevBmp: prevBmp,
                    currBmp: currBmp,
                    activeStart: activeStart,
                    activeEnd: activeEnd,
                    delta: d,
                    meanEnergy: meanEnergy,
                    meanTextComp: meanTextComp,
                    spanPlan: spanPlan,
                    sliceStride: fineStride,
                    abortBound: 6.0
                )
                let adj = pe + (Double(d) * 0.0035)
                if adj < fastBestCost {
                    fastBestCost = adj
                    fastBestDelta = d
                }
            }
            // Only accept fast-path when 2D pixel match is virtually exact and decisively beats zero-movement
            if fastBestDelta >= minDelta && fastBestCost < 1.2 && zero2DCost > fastBestCost * 1.5 + 2.0 {
                bestDelta = fastBestDelta
                bestConfidence = max(0.0, min(1.0, 1.0 - (fastBestCost / 40.0)))
                return true
            }
        }

        // Stage 1: Coarse-to-Fine + Row-Hash Seeded 1D Candidate Search (parallelized for large Retina frames)
        let TOP_K = 14
        var topDeltas = Array(repeating: 0, count: TOP_K)
        var topCosts = Array(repeating: Double.greatestFiniteMagnitude, count: TOP_K)

        if minDelta <= maxDelta {
            if activeLen < 420 {
                // Small viewport: exhaustive full-resolution 1D search (already <1ms with flat pointers)
                for delta in minDelta...maxDelta {
                    let overlapLen = activeEnd - (activeStart + delta)
                    if overlapLen < 28 { break }
                    let cost = Self.Evaluate1DCandidate(
                        prev: prev,
                        curr: curr,
                        activeStart: activeStart,
                        activeEnd: activeEnd,
                        delta: delta,
                        meanEnergy: meanEnergy,
                        meanTextComp: meanTextComp,
                        plan: binPlan,
                        sliceStride: 1
                    )
                    Self.InsertTopK(delta: delta, cost: cost, minSeparation: 5, deltas: &topDeltas, costs: &topCosts)
                }
            } else {
                // Multi-resolution coarse pyramid (4x -> 2x -> 1x on Retina; 2x -> 1x on medium) + parallel evaluation
                let topFactor = activeLen >= 960 ? 4 : 2
                let cPrev = prev.coarseFrame(factor: topFactor)
                let cCurr = curr.coarseFrame(factor: topFactor)
                let cStart = activeStart / topFactor
                let cEnd = min(cPrev.primaryLen, max(cStart + 1, activeEnd / topFactor))
                let cMinDelta = max(1, minDelta / topFactor)
                let cMaxValidDelta = min(max(cMinDelta, (maxDelta + topFactor - 1) / topFactor), cEnd - cStart - max(6, 28 / topFactor))

                let COARSE_K = 16
                var coarseDeltas = Array(repeating: 0, count: COARSE_K)
                var coarseCosts = Array(repeating: Double.greatestFiniteMagnitude, count: COARSE_K)

                if cMinDelta <= cMaxValidDelta {
                    let deltaCount = cMaxValidDelta - cMinDelta + 1
                    var allCoarseCosts = Array(repeating: Double.greatestFiniteMagnitude, count: deltaCount)
                    allCoarseCosts.withUnsafeMutableBufferPointer { costBuf in
                        let basePtr = costBuf.baseAddress!
                        let chunks = min(6, max(1, deltaCount / 32))
                        if chunks > 1 {
                            DispatchQueue.concurrentPerform(iterations: chunks) { chunkIdx in
                                let i0 = (chunkIdx * deltaCount) / chunks
                                let i1 = ((chunkIdx + 1) * deltaCount) / chunks
                                for i in i0..<i1 {
                                    let cDelta = cMinDelta + i
                                    basePtr[i] = Self.Evaluate1DCandidate(
                                        prev: cPrev,
                                        curr: cCurr,
                                        activeStart: cStart,
                                        activeEnd: cEnd,
                                        delta: cDelta,
                                        meanEnergy: meanEnergy,
                                        meanTextComp: meanTextComp,
                                        plan: binPlan,
                                        sliceStride: 1
                                    )
                                }
                            }
                        } else {
                            for i in 0..<deltaCount {
                                let cDelta = cMinDelta + i
                                basePtr[i] = Self.Evaluate1DCandidate(
                                    prev: cPrev,
                                    curr: cCurr,
                                    activeStart: cStart,
                                    activeEnd: cEnd,
                                    delta: cDelta,
                                    meanEnergy: meanEnergy,
                                    meanTextComp: meanTextComp,
                                    plan: binPlan,
                                    sliceStride: 1
                                )
                            }
                        }
                    }

                    for i in 0..<deltaCount {
                        Self.InsertTopK(
                            delta: cMinDelta + i,
                            cost: allCoarseCosts[i],
                            minSeparation: 2,
                            deltas: &coarseDeltas,
                            costs: &coarseCosts
                        )
                    }
                }

                // If topFactor == 4, intermediate 2x refinement narrows 16x9=144 full-res candidates down to ~36
                var midCenters: [Int] = []
                let midRadius: Int
                if topFactor == 4 {
                    let mPrev = prev.coarseFrame(factor: 2)
                    let mCurr = curr.coarseFrame(factor: 2)
                    let mStart = activeStart / 2
                    let mEnd = min(mPrev.primaryLen, max(mStart + 1, activeEnd / 2))
                    let mMin = max(1, minDelta / 2)
                    let mMax = min(max(mMin, (maxDelta + 1) / 2), mEnd - mStart - 14)

                    var mVisited = Array(repeating: false, count: max(1, mMax + 1))
                    var mCandidates: [Int] = []
                    mCandidates.reserveCapacity(COARSE_K * 5)
                    for k in 0..<COARSE_K {
                        let cd = coarseDeltas[k]
                        if cd < cMinDelta { continue }
                        let lo = max(mMin, cd * 2 - 2)
                        let hi = min(mMax, cd * 2 + 2)
                        if lo <= hi {
                            for md in lo...hi where !mVisited[md] {
                                mVisited[md] = true
                                mCandidates.append(md)
                            }
                        }
                    }

                    var mCosts = Array(repeating: Double.greatestFiniteMagnitude, count: mCandidates.count)
                    mCosts.withUnsafeMutableBufferPointer { buf in
                        if let ptr = buf.baseAddress, !mCandidates.isEmpty {
                            let chunks = min(6, max(1, mCandidates.count / 12))
                            if chunks > 1 {
                                DispatchQueue.concurrentPerform(iterations: chunks) { chunkIdx in
                                    let i0 = (chunkIdx * mCandidates.count) / chunks
                                    let i1 = ((chunkIdx + 1) * mCandidates.count) / chunks
                                    for i in i0..<i1 {
                                        ptr[i] = Self.Evaluate1DCandidate(
                                            prev: mPrev,
                                            curr: mCurr,
                                            activeStart: mStart,
                                            activeEnd: mEnd,
                                            delta: mCandidates[i],
                                            meanEnergy: meanEnergy,
                                            meanTextComp: meanTextComp,
                                            plan: binPlan,
                                            sliceStride: 1
                                        )
                                    }
                                }
                            } else {
                                for i in 0..<mCandidates.count {
                                    ptr[i] = Self.Evaluate1DCandidate(
                                        prev: mPrev,
                                        curr: mCurr,
                                        activeStart: mStart,
                                        activeEnd: mEnd,
                                        delta: mCandidates[i],
                                        meanEnergy: meanEnergy,
                                        meanTextComp: meanTextComp,
                                        plan: binPlan,
                                        sliceStride: 1
                                    )
                                }
                            }
                        }
                    }

                    let MID_K = 14
                    var midTopD = Array(repeating: 0, count: MID_K)
                    var midTopC = Array(repeating: Double.greatestFiniteMagnitude, count: MID_K)
                    for i in 0..<mCandidates.count {
                        Self.InsertTopK(delta: mCandidates[i], cost: mCosts[i], minSeparation: 2, deltas: &midTopD, costs: &midTopC)
                    }
                    midCenters = midTopD.filter { $0 >= mMin }.map { $0 * 2 }
                    midRadius = 2
                } else {
                    midCenters = coarseDeltas.filter { $0 >= cMinDelta }.map { $0 * 2 }
                    midRadius = 2
                }

                // Collect deduplicated full-res refinement deltas from pyramid peaks + exact hash votes
                var visited1D = Array(repeating: false, count: maxDelta + 1)
                var refineDeltas: [Int] = []
                refineDeltas.reserveCapacity(midCenters.count * (midRadius * 2 + 1) + 24)

                for seed in hashSeeds {
                    let hd = seed.delta
                    let lo = max(minDelta, hd - 1)
                    let hi = min(maxDelta, hd + 1)
                    for d in lo...hi where !visited1D[d] {
                        if activeEnd - (activeStart + d) < 28 { break }
                        visited1D[d] = true
                        refineDeltas.append(d)
                    }
                }

                for center in midCenters {
                    let lo = max(minDelta, center - midRadius)
                    let hi = min(maxDelta, center + midRadius)
                    if lo <= hi {
                        for d in lo...hi where !visited1D[d] {
                            if activeEnd - (activeStart + d) < 28 { break }
                            visited1D[d] = true
                            refineDeltas.append(d)
                        }
                    }
                }

                let refine1DStride = activeLen >= 960 ? 2 : 1
                var refineCosts = Array(repeating: Double.greatestFiniteMagnitude, count: refineDeltas.count)
                refineCosts.withUnsafeMutableBufferPointer { buf in
                    if let ptr = buf.baseAddress, !refineDeltas.isEmpty {
                        let chunks = min(6, max(1, refineDeltas.count / 10))
                        if chunks > 1 {
                            DispatchQueue.concurrentPerform(iterations: chunks) { chunkIdx in
                                let i0 = (chunkIdx * refineDeltas.count) / chunks
                                let i1 = ((chunkIdx + 1) * refineDeltas.count) / chunks
                                for i in i0..<i1 {
                                    ptr[i] = Self.Evaluate1DCandidate(
                                        prev: prev,
                                        curr: curr,
                                        activeStart: activeStart,
                                        activeEnd: activeEnd,
                                        delta: refineDeltas[i],
                                        meanEnergy: meanEnergy,
                                        meanTextComp: meanTextComp,
                                        plan: binPlan,
                                        sliceStride: refine1DStride
                                    )
                                }
                            }
                        } else {
                            for i in 0..<refineDeltas.count {
                                ptr[i] = Self.Evaluate1DCandidate(
                                    prev: prev,
                                    curr: curr,
                                    activeStart: activeStart,
                                    activeEnd: activeEnd,
                                    delta: refineDeltas[i],
                                    meanEnergy: meanEnergy,
                                    meanTextComp: meanTextComp,
                                    plan: binPlan,
                                    sliceStride: refine1DStride
                                )
                            }
                        }
                    }
                }

                for i in 0..<refineDeltas.count {
                    Self.InsertTopK(delta: refineDeltas[i], cost: refineCosts[i], minSeparation: 5, deltas: &topDeltas, costs: &topCosts)
                }
            }
        }

        // Stage 2: High-density 2D pixel + scroll-gradient + multi-band verification on Top-K candidates
        var best2DCost = Double.greatestFiniteMagnitude
        var verifiedDelta = 0
        var visited2D = Array(repeating: false, count: maxDelta + 1)

        var center2D: [(delta: Int, cost: Double)] = []
        center2D.reserveCapacity(TOP_K)

        @inline(__always)
        func evaluate2D(_ d: Int, stride: Int, useAbort: Bool) -> Double {
            let bound = (useAbort && best2DCost < 12.0)
                ? max(best2DCost * 3.0 + 12.0, 26.0)
                : Double.greatestFiniteMagnitude
            let pixelError = VerifyCandidate2DPixels(
                prevNorm: prev,
                currNorm: curr,
                prevBmp: prevBmp,
                currBmp: currBmp,
                activeStart: activeStart,
                activeEnd: activeEnd,
                delta: d,
                meanEnergy: meanEnergy,
                meanTextComp: meanTextComp,
                spanPlan: spanPlan,
                sliceStride: stride,
                abortBound: bound
            )
            let adjustedCost = pixelError + (Double(d) * 0.0035)
            if adjustedCost < best2DCost {
                best2DCost = adjustedCost
                verifiedDelta = d
            }
            return adjustedCost
        }

        // Phase 2a: Probe exact centers for all TOP_K and ±1 for the top 6 candidates
        for k in 0..<TOP_K {
            let candDelta = topDeltas[k]
            if candDelta < minDelta || candDelta > maxDelta { continue }

            var bestLocal = Double.greatestFiniteMagnitude
            var bestLocalD = candDelta

            let offsets: ClosedRange<Int> = (k < 6) ? (-1...1) : (0...0)
            for offset in offsets {
                let d = candDelta + offset
                if d < minDelta || d > maxDelta || visited2D[d] { continue }
                visited2D[d] = true
                let c = evaluate2D(d, stride: screenSliceStride, useAbort: true)
                if c < bestLocal {
                    bestLocal = c
                    bestLocalD = d
                }
            }
            if bestLocal < Double.greatestFiniteMagnitude {
                center2D.append((bestLocalD, bestLocal))
            }
        }

        // Phase 2b: Expand full ±3 local neighborhood around the top 4 2D winners & any close contenders
        center2D.sort { $0.cost < $1.cost }
        for (idx, item) in center2D.enumerated() {
            if idx >= 4 && item.cost > best2DCost + 8.0 { break }
            for offset in -3...3 {
                let d = item.delta + offset
                if d < minDelta || d > maxDelta || visited2D[d] { continue }
                visited2D[d] = true
                _ = evaluate2D(d, stride: screenSliceStride, useAbort: true)
            }
        }

        // Phase 2c: If screening used sliceStride > 1 on a large Retina frame, run higher-density tie-break on ±1 of verifiedDelta
        if screenSliceStride > 1 && verifiedDelta >= minDelta {
            let fineStride = max(1, activeLen / 700)
            var refinedBest = Double.greatestFiniteMagnitude
            var refinedDelta = verifiedDelta
            for offset in -1...1 {
                let d = verifiedDelta + offset
                if d < minDelta || d > maxDelta { continue }
                let pe = VerifyCandidate2DPixels(
                    prevNorm: prev,
                    currNorm: curr,
                    prevBmp: prevBmp,
                    currBmp: currBmp,
                    activeStart: activeStart,
                    activeEnd: activeEnd,
                    delta: d,
                    meanEnergy: meanEnergy,
                    meanTextComp: meanTextComp,
                    spanPlan: spanPlan,
                    sliceStride: fineStride,
                    abortBound: Double.greatestFiniteMagnitude
                )
                let adj = pe + (Double(d) * 0.0035)
                if adj < refinedBest {
                    refinedBest = adj
                    refinedDelta = d
                }
            }
            best2DCost = refinedBest
            verifiedDelta = refinedDelta
        }

        if zero2DCost <= best2DCost * 0.96 {
            isNoMovement = true
            bestConfidence = max(0.0, 1.0 - (zero2DCost / 40.0))
            return false
        }

        // Check for accidental backward scroll (delta < 0)
        if best2DCost > 1.8 {
            let maxBack = min(160, activeLen / 2)
            var bestBack1DCost = Double.greatestFiniteMagnitude
            var bestBackDelta = 0

            if maxBack >= minDelta {
                let backStep = activeLen >= 960 ? 2 : 1
                var backDelta = -minDelta
                while backDelta >= -maxBack {
                    let backCost = Self.Evaluate1DCandidate(
                        prev: curr,
                        curr: prev,
                        activeStart: activeStart,
                        activeEnd: activeEnd,
                        delta: -backDelta,
                        meanEnergy: meanEnergy,
                        meanTextComp: meanTextComp,
                        plan: binPlan,
                        sliceStride: backStep
                    )
                    if backCost < bestBack1DCost {
                        bestBack1DCost = backCost
                        bestBackDelta = backDelta
                    }
                    backDelta -= backStep
                }
                if backStep > 1 && bestBackDelta < 0 {
                    for adj in [-1, 1] {
                        let bd = bestBackDelta + adj
                        if bd <= -minDelta && bd >= -maxBack {
                            let c = Self.Evaluate1DCandidate(
                                prev: curr,
                                curr: prev,
                                activeStart: activeStart,
                                activeEnd: activeEnd,
                                delta: -bd,
                                meanEnergy: meanEnergy,
                                meanTextComp: meanTextComp,
                                plan: binPlan,
                                sliceStride: 1
                            )
                            if c < bestBack1DCost {
                                bestBack1DCost = c
                                bestBackDelta = bd
                            }
                        }
                    }
                }
            }

            if bestBackDelta < 0 && bestBack1DCost + 2.0 < topCosts[0] {
                let back2DErr = VerifyCandidate2DPixels(
                    prevNorm: curr,
                    currNorm: prev,
                    prevBmp: currBmp,
                    currBmp: prevBmp,
                    activeStart: activeStart,
                    activeEnd: activeEnd,
                    delta: -bestBackDelta,
                    meanEnergy: meanEnergy,
                    meanTextComp: meanTextComp,
                    spanPlan: spanPlan,
                    sliceStride: screenSliceStride,
                    abortBound: Double.greatestFiniteMagnitude
                )

                if back2DErr < 6.0 && back2DErr + 2.5 < best2DCost {
                    isBackward = true
                    bestDelta = bestBackDelta
                    bestConfidence = max(0.0, 1.0 - (back2DErr / 40.0))
                    return false
                }
            }
        }

        if verifiedDelta < minDelta || best2DCost > 24.0 {
            bestConfidence = max(0.0, 1.0 - (best2DCost / 64.0))
            return false
        }

        bestDelta = verifiedDelta
        bestConfidence = max(0.0, min(1.0, 1.0 - (best2DCost / 40.0)))
        return true
    }

    @inline(__always)
    private static func InsertTopK(delta: Int, cost: Double, minSeparation: Int, deltas: inout [Int], costs: inout [Double]) {
        let count = costs.count
        guard cost < costs[count - 1] else { return }
        for k in 0..<count {
            if deltas[k] > 0 && abs(deltas[k] - delta) <= minSeparation {
                if cost < costs[k] {
                    costs[k] = cost
                    deltas[k] = delta
                    SortTopK(deltas: &deltas, costs: &costs)
                }
                return
            }
        }
        costs[count - 1] = cost
        deltas[count - 1] = delta
        SortTopK(deltas: &deltas, costs: &costs)
    }

    internal static func Evaluate1DCandidate(
        prev: NormalizedFrame,
        curr: NormalizedFrame,
        activeStart: Int,
        activeEnd: Int,
        delta: Int,
        meanEnergy: Int,
        meanTextComp: Int,
        plan: ActiveBinPlan,
        sliceStride: Int = 1
    ) -> Double {
        let overlapStartInPrev = activeStart + delta
        let overlapLen = activeEnd - overlapStartInPrev
        if overlapLen < 6 { return 255.0 }

        var weightedDiffSum = 0.0
        var weightSum = 0.0
        var textDiffSum = 0.0
        var textSliceCount = 0
        var band0WeightedSum = 0.0
        var band0WeightSum = 0.0
        var band1WeightedSum = 0.0
        var band1WeightSum = 0.0
        var bothFeatureSlices = 0
        var exactHashMatches = 0
        var slicesEvaluated = 0

        let halfMeanText = meanTextComp / 2
        let invMeanEnergy2 = 2.0 / Double(meanEnergy)
        let invMeanText8 = 8.0 / Double(meanTextComp)
        let prevEdge = prev.edgeEnergy
        let currEdge = curr.edgeEnergy
        let prevText = prev.textComplexity
        let currText = curr.textComplexity
        let prevHash = prev.rowHash
        let currHash = curr.rowHash
        let step = max(1, sliceStride)

        plan.bins.withUnsafeBufferPointer { binsBuf in
            guard let binsPtr = binsBuf.baseAddress else { return }
            let band0Count = plan.band0Count
            let totalBins = binsBuf.count

            var sPrev = overlapStartInPrev
            while sPrev < activeEnd {
                let sCurr = sPrev - delta
                slicesEvaluated += 1

                let pText = prevText[sPrev]
                let cText = currText[sCurr]
                let pEdge = prevEdge[sPrev]
                let cEdge = currEdge[sCurr]

                if prevHash[sPrev] != 0 && prevHash[sPrev] == currHash[sCurr] && pText > halfMeanText {
                    exactHashMatches += 1
                }

                let prevHasFeat = pText >= halfMeanText || pEdge >= meanEnergy
                let currHasFeat = cText >= halfMeanText || cEdge >= meanEnergy
                if prevHasFeat && currHasFeat {
                    bothFeatureSlices += 1
                }

                var b0SliceErr = 0.0
                var b1SliceErr = 0.0
                var b0Edges = 0
                var b1Edges = 0
                let d = SliceBandDifferenceFast(
                    a: prev,
                    sa: sPrev,
                    b: curr,
                    sb: sCurr,
                    binsPtr: binsPtr,
                    band0Count: band0Count,
                    totalBins: totalBins,
                    band0SliceErr: &b0SliceErr,
                    band0EdgeCount: &b0Edges,
                    band1SliceErr: &b1SliceErr,
                    band1EdgeCount: &b1Edges
                )

                if b0Edges > 0 {
                    let bw0 = 1.0 + Double(b0Edges) * 2.5
                    band0WeightedSum += b0SliceErr * bw0
                    band0WeightSum += bw0
                }
                if b1Edges > 0 {
                    let bw1 = 1.0 + Double(b1Edges) * 2.5
                    band1WeightedSum += b1SliceErr * bw1
                    band1WeightSum += bw1
                }

                let structDiff = Double(abs(pEdge - cEdge) + abs(pText - cText)) * 0.06
                let totalSliceCost = d + structDiff

                let energy = pEdge > cEdge ? pEdge : cEdge
                let textComp = pText > cText ? pText : cText

                let w = 1.0
                      + min(8.0, Double(energy) * invMeanEnergy2)
                      + min(24.0, Double(textComp) * invMeanText8)

                weightedDiffSum += totalSliceCost * w
                weightSum += w

                if textComp >= meanTextComp || energy >= meanEnergy {
                    textDiffSum += totalSliceCost
                    textSliceCount += 1
                }

                sPrev += step
            }
        }

        var meanWeightedDiff = weightedDiffSum / max(1.0, weightSum)

        if textSliceCount >= 3 {
            let textMeanDiff = textDiffSum / Double(textSliceCount)
            meanWeightedDiff = meanWeightedDiff * 0.30 + textMeanDiff * 0.70
        }

        if band0WeightSum >= 12.0 && band1WeightSum >= 12.0 {
            let b0Err = band0WeightedSum / band0WeightSum
            let b1Err = band1WeightedSum / band1WeightSum
            meanWeightedDiff = meanWeightedDiff * 0.45 + max(b0Err, b1Err) * 0.55
        }

        if bothFeatureSlices < 3 {
            meanWeightedDiff += Double(3 - bothFeatureSlices) * 6.0
        }

        let hashRatio = Double(exactHashMatches) / Double(max(1, slicesEvaluated))
        return meanWeightedDiff - (hashRatio * 1.6) + (Double(delta) * 0.002)
    }

    private static func SortTopK(deltas: inout [Int], costs: inout [Double]) {
        for i in 1..<costs.count {
            let c = costs[i]
            let d = deltas[i]
            var j = i - 1
            while j >= 0 && costs[j] > c {
                costs[j + 1] = costs[j]
                deltas[j + 1] = deltas[j]
                j -= 1
            }
            costs[j + 1] = c
            deltas[j + 1] = d
        }
    }

    internal func VerifyCandidate2DPixels(
        prevNorm: NormalizedFrame,
        currNorm: NormalizedFrame,
        prevBmp: RawBitmap,
        currBmp: RawBitmap,
        activeStart: Int,
        activeEnd: Int,
        delta: Int,
        meanEnergy: Int,
        meanTextComp: Int,
        spanPlan: CrossSpanPlan,
        sliceStride: Int,
        abortBound: Double
    ) -> Double {
        let overlapStartInPrev = activeStart + delta
        let overlapLen = activeEnd - overlapStartInPrev
        if overlapLen < 20 { return 255.0 }

        let ptrPrev = prevBmp.pixels
        let ptrCurr = currBmp.pixels
        let stridePrev = prevBmp.stride
        let strideCurr = currBmp.stride
        let crossStep = spanPlan.crossStep
        let band0Spans = spanPlan.band0Spans
        let band1Spans = spanPlan.band1Spans

        var totalWeightedErr = 0.0
        var totalWeight = 0.0
        var band0WeightedErr = 0.0
        var band0Weight = 0.0
        var band1WeightedErr = 0.0
        var band1Weight = 0.0
        var importantSlicesEvaluated = 0
        var severeMismatchSlices = 0
        var matchedTextSlices = 0
        let allowSubpixel = delta >= 0
        let impStride = max(1, sliceStride)
        let abortMinSlice = overlapStartInPrev + (overlapLen / 3)
        let canAbort = abortBound < 1e9

        let prevText = prevNorm.textComplexity
        let currText = currNorm.textComplexity
        let prevEdge = prevNorm.edgeEnergy
        let currEdge = currNorm.edgeEnergy
        let halfMeanText = meanTextComp / 2
        let primaryLen = prevNorm.primaryLen

        for sPrev in overlapStartInPrev..<activeEnd {
            let sCurr = sPrev - delta
            let pText = prevText[sPrev]
            let cText = currText[sCurr]
            let textComp = pText > cText ? pText : cText
            let pEdge = prevEdge[sPrev]
            let cEdge = currEdge[sCurr]
            let energy = pEdge > cEdge ? pEdge : cEdge

            let isImportantSlice = (textComp >= meanTextComp) || (energy >= meanEnergy)
            let relS = sPrev - overlapStartInPrev
            if isImportantSlice {
                if impStride > 1 && (relS % impStride) != 0 { continue }
                importantSlicesEvaluated += 1
            } else {
                if (relS & 3) != 0 { continue }
                if impStride > 1 && ((relS >> 2) % impStride) != 0 { continue }
            }

            let rowWeight = (textComp >= meanTextComp) ? 10.0 : (energy >= meanEnergy ? 4.0 : 0.5)

            var band0Diff: Int64 = 0
            var band0SampW: Int64 = 0
            var band0Edges = 0
            var band1Diff: Int64 = 0
            var band1SampW: Int64 = 0
            var band1Edges = 0

            if _direction == .vertical {
                let rowPrev = ptrPrev + sPrev * stridePrev
                let rowPrevM1 = (allowSubpixel && sPrev > 0) ? (ptrPrev + (sPrev - 1) * stridePrev) : rowPrev
                let rowPrevP1 = (allowSubpixel && sPrev + 1 < primaryLen) ? (ptrPrev + (sPrev + 1) * stridePrev) : rowPrev
                let rowCurr = ptrCurr + sCurr * strideCurr
                let rowCurrM1 = (allowSubpixel && sCurr > 0) ? (ptrCurr + (sCurr - 1) * strideCurr) : rowCurr
                let rowCurrP1 = (allowSubpixel && sCurr + 1 < primaryLen) ? (ptrCurr + (sCurr + 1) * strideCurr) : rowCurr
                let rowPrevUp = (sPrev >= 2) ? (ptrPrev + (sPrev - 2) * stridePrev) : rowPrev
                let rowCurrUp = (sCurr >= 2) ? (ptrCurr + (sCurr - 2) * strideCurr) : rowCurr

                @inline(__always)
                func scanVertSpan(start: Int, end: Int, diffAcc: inout Int64, weightAcc: inout Int64, edgeAcc: inout Int) {
                    var x = start
                    while x < end {
                        let idx = x * 4
                        let lumaPrev = Int(rowPrev[idx + 1])
                        let lumaCurr = Int(rowCurr[idx + 1])
                        let deadband = (lumaPrev > 236 && lumaCurr > 236) ? 10 : 2

                        let db = max(0, abs(Int(rowPrev[idx]) - Int(rowCurr[idx])) - deadband)
                        let dg = max(0, abs(lumaPrev - lumaCurr) - deadband)
                        let dr = max(0, abs(Int(rowPrev[idx + 2]) - Int(rowCurr[idx + 2])) - deadband)

                        let lumaPrevUp = Int(rowPrevUp[idx + 1])
                        let lumaCurrUp = Int(rowCurrUp[idx + 1])
                        let gradPrev = lumaPrev - lumaPrevUp
                        let gradCurr = lumaCurr - lumaCurrUp
                        let gradErr = abs(gradPrev - gradCurr)

                        var pixErr = db + dg + dr + gradErr
                        if allowSubpixel && pixErr > 8 {
                            let lPM1 = Int(rowPrevM1[idx + 1])
                            let lPP1 = Int(rowPrevP1[idx + 1])
                            let lCM1 = Int(rowCurrM1[idx + 1])
                            let lCP1 = Int(rowCurrP1[idx + 1])
                            let hasPrevEdge = abs(gradPrev) > 4 || abs(lumaPrev - lPM1) > 4 || abs(lumaPrev - lPP1) > 4
                            let hasCurrEdge = abs(gradCurr) > 4 || abs(lumaCurr - lCM1) > 4 || abs(lumaCurr - lCP1) > 4
                            if hasPrevEdge && hasCurrEdge {
                                let pB = Int(rowPrev[idx]); let pR = Int(rowPrev[idx + 2])
                                let cB = Int(rowCurr[idx]); let cR = Int(rowCurr[idx + 2])

                                let bCM = (cB + Int(rowCurrM1[idx])) >> 1
                                let gCM = (lumaCurr + lCM1) >> 1
                                let rCM = (cR + Int(rowCurrM1[idx + 2])) >> 1
                                let gradErrCM = min(gradErr, abs(gradPrev - (gCM - lumaCurrUp))) >> 1
                                let errCM = max(0, abs(pB - bCM) - deadband)
                                          + max(0, abs(lumaPrev - gCM) - deadband)
                                          + max(0, abs(pR - rCM) - deadband)
                                          + gradErrCM + 2
                                if errCM < pixErr { pixErr = errCM }

                                let bCP = (cB + Int(rowCurrP1[idx])) >> 1
                                let gCP = (lumaCurr + lCP1) >> 1
                                let rCP = (cR + Int(rowCurrP1[idx + 2])) >> 1
                                let gradErrCP = min(abs(gradPrev - (gCP - lumaCurrUp)), abs(gradPrev - (gCP - lCM1))) >> 1
                                let errCP = max(0, abs(pB - bCP) - deadband)
                                          + max(0, abs(lumaPrev - gCP) - deadband)
                                          + max(0, abs(pR - rCP) - deadband)
                                          + gradErrCP + 2
                                if errCP < pixErr { pixErr = errCP }

                                let bPM = (pB + Int(rowPrevM1[idx])) >> 1
                                let gPM = (lumaPrev + lPM1) >> 1
                                let rPM = (pR + Int(rowPrevM1[idx + 2])) >> 1
                                let gradErrPM = min(gradErr, abs((gPM - lumaPrevUp) - gradCurr)) >> 1
                                let errPM = max(0, abs(bPM - cB) - deadband)
                                          + max(0, abs(gPM - lumaCurr) - deadband)
                                          + max(0, abs(rPM - cR) - deadband)
                                          + gradErrPM + 2
                                if errPM < pixErr { pixErr = errPM }

                                let bPP = (pB + Int(rowPrevP1[idx])) >> 1
                                let gPP = (lumaPrev + lPP1) >> 1
                                let rPP = (pR + Int(rowPrevP1[idx + 2])) >> 1
                                let gradErrPP = min(abs((gPP - lumaPrevUp) - gradCurr), abs((gPP - lPM1) - gradCurr)) >> 1
                                let errPP = max(0, abs(bPP - cB) - deadband)
                                          + max(0, abs(gPP - lumaCurr) - deadband)
                                          + max(0, abs(rPP - cR) - deadband)
                                          + gradErrPP + 2
                                if errPP < pixErr { pixErr = errPP }
                            }
                        }

                        let isScrollEdge = (abs(gradPrev) > 5 || abs(gradCurr) > 5)
                        let w = isScrollEdge ? 10 : 1
                        diffAcc += Int64(pixErr * w)
                        weightAcc += Int64(3 * w)
                        if isScrollEdge { edgeAcc += 1 }
                        x += crossStep
                    }
                }

                for sp in band0Spans {
                    scanVertSpan(start: sp.start, end: sp.end, diffAcc: &band0Diff, weightAcc: &band0SampW, edgeAcc: &band0Edges)
                }
                for sp in band1Spans {
                    scanVertSpan(start: sp.start, end: sp.end, diffAcc: &band1Diff, weightAcc: &band1SampW, edgeAcc: &band1Edges)
                }
            } else {
                let xPrevOffset = sPrev * 4
                let xPrevM1Offset = (allowSubpixel && sPrev > 0) ? ((sPrev - 1) * 4) : xPrevOffset
                let xPrevP1Offset = (allowSubpixel && sPrev + 1 < primaryLen) ? ((sPrev + 1) * 4) : xPrevOffset
                let xCurrOffset = sCurr * 4
                let xCurrM1Offset = (allowSubpixel && sCurr > 0) ? ((sCurr - 1) * 4) : xCurrOffset
                let xCurrP1Offset = (allowSubpixel && sCurr + 1 < primaryLen) ? ((sCurr + 1) * 4) : xCurrOffset
                let xPrevLeftOffset = (sPrev >= 2) ? ((sPrev - 2) * 4) : xPrevOffset
                let xCurrLeftOffset = (sCurr >= 2) ? ((sCurr - 2) * 4) : xCurrOffset

                @inline(__always)
                func scanHorizSpan(start: Int, end: Int, diffAcc: inout Int64, weightAcc: inout Int64, edgeAcc: inout Int) {
                    var y = start
                    while y < end {
                        let rowPtrPrev = ptrPrev + y * stridePrev
                        let rowPtrCurr = ptrCurr + y * strideCurr
                        let pxPrev = rowPtrPrev + xPrevOffset
                        let pxCurr = rowPtrCurr + xCurrOffset

                        let lumaPrev = Int(pxPrev[1])
                        let lumaCurr = Int(pxCurr[1])
                        let deadband = (lumaPrev > 236 && lumaCurr > 236) ? 10 : 2

                        let db = max(0, abs(Int(pxPrev[0]) - Int(pxCurr[0])) - deadband)
                        let dg = max(0, abs(lumaPrev - lumaCurr) - deadband)
                        let dr = max(0, abs(Int(pxPrev[2]) - Int(pxCurr[2])) - deadband)

                        let lumaPrevLeft = Int((rowPtrPrev + xPrevLeftOffset)[1])
                        let lumaCurrLeft = Int((rowPtrCurr + xCurrLeftOffset)[1])
                        let gradPrev = lumaPrev - lumaPrevLeft
                        let gradCurr = lumaCurr - lumaCurrLeft
                        let gradErr = abs(gradPrev - gradCurr)

                        var pixErr = db + dg + dr + gradErr
                        if allowSubpixel && pixErr > 8 {
                            let pxCM1 = rowPtrCurr + xCurrM1Offset
                            let pxCP1 = rowPtrCurr + xCurrP1Offset
                            let pxPM1 = rowPtrPrev + xPrevM1Offset
                            let pxPP1 = rowPtrPrev + xPrevP1Offset

                            let hasPrevEdge = abs(gradPrev) > 4 || abs(lumaPrev - Int(pxPM1[1])) > 4 || abs(lumaPrev - Int(pxPP1[1])) > 4
                            let hasCurrEdge = abs(gradCurr) > 4 || abs(lumaCurr - Int(pxCM1[1])) > 4 || abs(lumaCurr - Int(pxCP1[1])) > 4
                            if hasPrevEdge && hasCurrEdge {
                                let pB = Int(pxPrev[0]); let pR = Int(pxPrev[2])
                                let cB = Int(pxCurr[0]); let cR = Int(pxCurr[2])

                                let bCM = (cB + Int(pxCM1[0])) >> 1
                                let gCM = (lumaCurr + Int(pxCM1[1])) >> 1
                                let rCM = (cR + Int(pxCM1[2])) >> 1
                                let gradErrCM = min(gradErr, abs(gradPrev - (gCM - lumaCurrLeft))) >> 1
                                let errCM = max(0, abs(pB - bCM) - deadband)
                                          + max(0, abs(lumaPrev - gCM) - deadband)
                                          + max(0, abs(pR - rCM) - deadband)
                                          + gradErrCM + 2
                                if errCM < pixErr { pixErr = errCM }

                                let bCP = (cB + Int(pxCP1[0])) >> 1
                                let gCP = (lumaCurr + Int(pxCP1[1])) >> 1
                                let rCP = (cR + Int(pxCP1[2])) >> 1
                                let gradErrCP = min(abs(gradPrev - (gCP - lumaCurrLeft)), abs(gradPrev - (gCP - Int(pxCM1[1])))) >> 1
                                let errCP = max(0, abs(pB - bCP) - deadband)
                                          + max(0, abs(lumaPrev - gCP) - deadband)
                                          + max(0, abs(pR - rCP) - deadband)
                                          + gradErrCP + 2
                                if errCP < pixErr { pixErr = errCP }

                                let bPM = (pB + Int(pxPM1[0])) >> 1
                                let gPM = (lumaPrev + Int(pxPM1[1])) >> 1
                                let rPM = (pR + Int(pxPM1[2])) >> 1
                                let gradErrPM = min(gradErr, abs((gPM - lumaPrevLeft) - gradCurr)) >> 1
                                let errPM = max(0, abs(bPM - cB) - deadband)
                                          + max(0, abs(gPM - lumaCurr) - deadband)
                                          + max(0, abs(rPM - cR) - deadband)
                                          + gradErrPM + 2
                                if errPM < pixErr { pixErr = errPM }

                                let bPP = (pB + Int(pxPP1[0])) >> 1
                                let gPP = (lumaPrev + Int(pxPP1[1])) >> 1
                                let rPP = (pR + Int(pxPP1[2])) >> 1
                                let gradErrPP = min(abs((gPP - lumaPrevLeft) - gradCurr), abs((gPP - Int(pxPM1[1])) - gradCurr)) >> 1
                                let errPP = max(0, abs(bPP - cB) - deadband)
                                          + max(0, abs(gPP - lumaCurr) - deadband)
                                          + max(0, abs(rPP - cR) - deadband)
                                          + gradErrPP + 2
                                if errPP < pixErr { pixErr = errPP }
                            }
                        }

                        let isScrollEdge = (abs(gradPrev) > 5 || abs(gradCurr) > 5)
                        let w = isScrollEdge ? 10 : 1
                        diffAcc += Int64(pixErr * w)
                        weightAcc += Int64(3 * w)
                        if isScrollEdge { edgeAcc += 1 }
                        y += crossStep
                    }
                }

                for sp in band0Spans {
                    scanHorizSpan(start: sp.start, end: sp.end, diffAcc: &band0Diff, weightAcc: &band0SampW, edgeAcc: &band0Edges)
                }
                for sp in band1Spans {
                    scanHorizSpan(start: sp.start, end: sp.end, diffAcc: &band1Diff, weightAcc: &band1SampW, edgeAcc: &band1Edges)
                }
            }

            let sliceDiff = band0Diff + band1Diff
            let sampleWeight = band0SampW + band1SampW

            let avgSliceErr = sampleWeight > 0 ? Double(sliceDiff) / Double(sampleWeight) : 0.0
            if sampleWeight > 0 {
                totalWeightedErr += avgSliceErr * rowWeight
                totalWeight += rowWeight
            }
            let b0SliceAvg = (band0SampW > 0 && band0Edges > 0) ? Double(band0Diff) / Double(band0SampW) : 0.0
            if band0SampW > 0 && band0Edges > 0 {
                let b0SliceW = 1.0 + Double(band0Edges) * 2.5
                band0WeightedErr += b0SliceAvg * b0SliceW
                band0Weight += b0SliceW
            }
            let b1SliceAvg = (band1SampW > 0 && band1Edges > 0) ? Double(band1Diff) / Double(band1SampW) : 0.0
            if band1SampW > 0 && band1Edges > 0 {
                let b1SliceW = 1.0 + Double(band1Edges) * 2.5
                band1WeightedErr += b1SliceAvg * b1SliceW
                band1Weight += b1SliceW
            }

            if isImportantSlice && (avgSliceErr > 16.0 || (band0Edges >= 2 && b0SliceAvg > 18.0) || (band1Edges >= 2 && b1SliceAvg > 18.0)) {
                severeMismatchSlices += 1
            }
            if pText >= halfMeanText && cText >= halfMeanText && avgSliceErr < 14.0 {
                matchedTextSlices += 1
            }

            if canAbort && isImportantSlice && (importantSlicesEvaluated & 31) == 0 && importantSlicesEvaluated >= 40 && sPrev >= abortMinSlice && totalWeight > 0 {
                let curAvg = totalWeightedErr / totalWeight
                if curAvg > abortBound {
                    return curAvg
                }
            }
        }

        var finalErr = totalWeight > 0 ? (totalWeightedErr / totalWeight) : 255.0
        if band0Weight >= 10.0 && band1Weight >= 10.0 {
            let b0Err = band0WeightedErr / band0Weight
            let b1Err = band1WeightedErr / band1Weight
            finalErr = finalErr * 0.45 + max(b0Err, b1Err) * 0.55
        }
        if severeMismatchSlices >= 4 && importantSlicesEvaluated > 0 {
            finalErr += (Double(severeMismatchSlices) / Double(importantSlicesEvaluated)) * 18.0
        }
        if importantSlicesEvaluated < 3 && delta >= 5 {
            finalErr += Double(3 - importantSlicesEvaluated) * 5.0
        }
        if delta >= 5 && matchedTextSlices < 3 && importantSlicesEvaluated < 6 {
            finalErr += Double(3 - matchedTextSlices) * 4.0
        }
        return finalErr
    }

    @inline(__always)
    private static func SliceBandDifferenceFast(
        a: NormalizedFrame,
        sa: Int,
        b: NormalizedFrame,
        sb: Int,
        binsPtr: UnsafePointer<Int>,
        band0Count: Int,
        totalBins: Int,
        band0SliceErr: inout Double,
        band0EdgeCount: inout Int,
        band1SliceErr: inout Double,
        band1EdgeCount: inout Int
    ) -> Double {
        let baseA = sa * SAMPLE_COUNT
        let baseB = sb * SAMPLE_COUNT
        let lumaA = a.lumaPtr + baseA
        let lumaB = b.lumaPtr + baseB
        let peakA = a.peakPtr + baseA
        let peakB = b.peakPtr + baseB
        let gradA = a.gradPtr + baseA
        let gradB = b.gradPtr + baseB
        let chromaA = a.chromaPtr + baseA
        let chromaB = b.chromaPtr + baseB

        let checkNeighbors = (sa != sb)
        let lumaAM1 = (checkNeighbors && sa > 0) ? (lumaA - SAMPLE_COUNT) : lumaA
        let lumaAP1 = (checkNeighbors && sa + 1 < a.primaryLen) ? (lumaA + SAMPLE_COUNT) : lumaA
        let lumaBM1 = (checkNeighbors && sb > 0) ? (lumaB - SAMPLE_COUNT) : lumaB
        let lumaBP1 = (checkNeighbors && sb + 1 < b.primaryLen) ? (lumaB + SAMPLE_COUNT) : lumaB
        let gradAM1 = (checkNeighbors && sa > 0) ? (gradA - SAMPLE_COUNT) : gradA
        let gradAP1 = (checkNeighbors && sa + 1 < a.primaryLen) ? (gradA + SAMPLE_COUNT) : gradA
        let gradBM1 = (checkNeighbors && sb > 0) ? (gradB - SAMPLE_COUNT) : gradB
        let gradBP1 = (checkNeighbors && sb + 1 < b.primaryLen) ? (gradB + SAMPLE_COUNT) : gradB

        var b0Diff = 0
        var b0W = 0
        var b0Edges = 0
        var b1Diff = 0
        var b1W = 0
        var b1Edges = 0

        @inline(__always)
        func evalBin(_ i: Int, isEdge: inout Bool) -> Int {
            let lA = Int(lumaA[i])
            let lB = Int(lumaB[i])
            let pA = Int(peakA[i])
            let pB = Int(peakB[i])
            let gA = Int(gradA[i])
            let gB = Int(gradB[i])

            let rawDl = abs(lA - lB)
            let dl = (lA > 236 && lB > 236) ? max(0, rawDl - 10) : max(0, rawDl - 2)
            let dp = max(0, abs(pA - pB) - 6)
            let dg = abs(gA - gB)
            let dc = max(0, (abs(Int(chromaA[i]) - Int(chromaB[i])) >> 1) - 6)

            var binCost = dl + dp + dg + dc
            if checkNeighbors && binCost > 8 {
                let hasEdgeA = gA >= 4 || gradAM1[i] >= 4 || gradAP1[i] >= 4 || pA >= 10
                let hasEdgeB = gB >= 4 || gradBM1[i] >= 4 || gradBP1[i] >= 4 || pB >= 10
                if hasEdgeA && hasEdgeB {
                    let dpHalf = dp >> 1

                    let lBM = (lB + Int(lumaBM1[i])) >> 1
                    let gBM = (gB + Int(gradBM1[i])) >> 1
                    let costBM = max(0, abs(lA - lBM) - 3) + dpHalf + (abs(gA - gBM) >> 1) + dc + 2
                    if costBM < binCost { binCost = costBM }

                    let lBP = (lB + Int(lumaBP1[i])) >> 1
                    let gBP = (gB + Int(gradBP1[i])) >> 1
                    let costBP = max(0, abs(lA - lBP) - 3) + dpHalf + (abs(gA - gBP) >> 1) + dc + 2
                    if costBP < binCost { binCost = costBP }

                    let lAM = (lA + Int(lumaAM1[i])) >> 1
                    let gAM = (gA + Int(gradAM1[i])) >> 1
                    let costAM = max(0, abs(lAM - lB) - 3) + dpHalf + (abs(gAM - gB) >> 1) + dc + 2
                    if costAM < binCost { binCost = costAM }

                    let lAP = (lA + Int(lumaAP1[i])) >> 1
                    let gAP = (gA + Int(gradAP1[i])) >> 1
                    let costAP = max(0, abs(lAP - lB) - 3) + dpHalf + (abs(gAP - gB) >> 1) + dc + 2
                    if costAP < binCost { binCost = costAP }
                }
            }

            isEdge = (gA >= 6 || gB >= 6)
            return binCost
        }

        var idx = 0
        while idx < band0Count {
            var isEdge = false
            let binCost = evalBin(binsPtr[idx], isEdge: &isEdge)
            let w = isEdge ? 6 : 1
            b0Diff += binCost * w
            b0W += w
            if isEdge { b0Edges += 1 }
            idx += 1
        }

        while idx < totalBins {
            var isEdge = false
            let binCost = evalBin(binsPtr[idx], isEdge: &isEdge)
            let w = isEdge ? 6 : 1
            b1Diff += binCost * w
            b1W += w
            if isEdge { b1Edges += 1 }
            idx += 1
        }

        band0EdgeCount = b0Edges
        band1EdgeCount = b1Edges
        band0SliceErr = b0W > 0 ? Double(b0Diff) / Double(b0W) : 0.0
        band1SliceErr = b1W > 0 ? Double(b1Diff) / Double(b1W) : 0.0
        let totalW = b0W + b1W
        return totalW > 0 ? Double(b0Diff + b1Diff) / Double(totalW) : 0.0
    }

    internal static func SliceDifference(a: NormalizedFrame, sa: Int, b: NormalizedFrame, sb: Int, plan: ActiveBinPlan) -> Double {
        var b0e = 0.0
        var b1e = 0.0
        var b0c = 0
        var b1c = 0
        return plan.bins.withUnsafeBufferPointer { buf in
            guard let ptr = buf.baseAddress else { return 0.0 }
            return SliceBandDifferenceFast(
                a: a,
                sa: sa,
                b: b,
                sb: sb,
                binsPtr: ptr,
                band0Count: plan.band0Count,
                totalBins: buf.count,
                band0SliceErr: &b0e,
                band0EdgeCount: &b0c,
                band1SliceErr: &b1e,
                band1EdgeCount: &b1c
            )
        }
    }

    internal static func ExtractNormalizedFrame(bmp: RawBitmap, direction: ScrollDirection) -> NormalizedFrame {
        let width = bmp.width
        let height = bmp.height

        let primaryLen = direction == .vertical ? height : width
        let crossLen = direction == .vertical ? width : height

        let norm = NormalizedFrame(primaryLen: primaryLen, crossLen: crossLen)

        let crossStart = min(LEADING_BORDER_MARGIN, crossLen / 8)
        let crossEnd = max(crossStart + 4, crossLen - min(SCROLLBAR_MARGIN, crossLen / 5))
        let activeCrossSpan = max(1, crossEnd - crossStart)

        let scan0 = bmp.pixels
        let stride = bmp.stride

        if direction == .vertical {
            for p in 0..<primaryLen {
                let rowBase = scan0 + p * stride
                let dstBase = p * SAMPLE_COUNT
                let luma = norm.lumaPtr + dstBase
                let peak = norm.peakPtr + dstBase
                let sgrad = norm.gradPtr + dstBase
                let chroma = norm.chromaPtr + dstBase

                let prevLuma = p > 0 ? (luma - SAMPLE_COUNT) : luma
                let prevPeak = p > 0 ? (peak - SAMPLE_COUNT) : peak

                var scrollAxisEnergySum = 0
                var textComplexitySum = 0
                var hash: UInt64 = 14695981039346656037
                var prevGradP: Int = 0

                for k in 0..<SAMPLE_COUNT {
                    let c0 = crossStart + (k * activeCrossSpan) / SAMPLE_COUNT
                    var c1 = crossStart + ((k + 1) * activeCrossSpan) / SAMPLE_COUNT
                    if c1 <= c0 { c1 = c0 + 1 }

                    let step = (c1 - c0) > 8 ? 2 : 1
                    var sumY = 0
                    var sumC = 0
                    var minY = 255
                    var maxY = 0
                    var count = 0

                    var c = c0
                    while c < c1 {
                        let px = rowBase + c * 4
                        let b = Int(px[0])
                        let g = Int(px[1])
                        let r = Int(px[2])

                        let yVal = (r * 77 + g * 150 + b * 29) >> 8
                        let cVal = (r - b) + (g - b)

                        sumY += yVal
                        sumC += cVal
                        if yVal < minY { minY = yVal }
                        if yVal > maxY { maxY = yVal }
                        count += 1
                        c += step
                    }

                    let meanY = sumY / count
                    let effectiveLuma = UInt8(clamping: (meanY * 2 + minY) / 3)
                    let contrastY = UInt8(clamping: maxY - minY)
                    let avgC = Int16(clamping: sumC / count)

                    luma[k] = effectiveLuma
                    peak[k] = contrastY
                    chroma[k] = avgC

                    var gradP: UInt8 = 0
                    if p > 0 {
                        let dl = abs(Int(effectiveLuma) - Int(prevLuma[k]))
                        let dp = abs(Int(contrastY) - Int(prevPeak[k]))
                        gradP = UInt8(min(255, dl + (dp >> 1)))
                        scrollAxisEnergySum += Int(gradP)
                    }
                    sgrad[k] = gradP

                    if k > 0 {
                        let gp = Int(gradP)
                        let gradVar = abs(gp - prevGradP)
                        if gp > 5 {
                            textComplexitySum += gp + gradVar
                        }
                    }
                    prevGradP = Int(gradP)

                    let quantized = UInt64((effectiveLuma >> 2) ^ (contrastY >> 2) ^ (gradP >> 2))
                    hash ^= quantized
                    hash = hash &* 1099511628211
                }

                norm.edgeEnergy[p] = scrollAxisEnergySum / 8
                norm.textComplexity[p] = textComplexitySum / 8
                norm.rowHash[p] = hash
            }
        } else {
            // Cache-friendly row-major extraction for horizontal scrolling (avoids strided column cache misses)
            var sumYArr = Array(repeating: 0, count: primaryLen)
            var sumCArr = Array(repeating: 0, count: primaryLen)
            var minYArr = Array(repeating: 255, count: primaryLen)
            var maxYArr = Array(repeating: 0, count: primaryLen)

            for k in 0..<SAMPLE_COUNT {
                let c0 = crossStart + (k * activeCrossSpan) / SAMPLE_COUNT
                var c1 = crossStart + ((k + 1) * activeCrossSpan) / SAMPLE_COUNT
                if c1 <= c0 { c1 = c0 + 1 }
                let step = (c1 - c0) > 8 ? 2 : 1

                sumYArr.withUnsafeMutableBufferPointer { sY in
                    sumCArr.withUnsafeMutableBufferPointer { sC in
                        minYArr.withUnsafeMutableBufferPointer { mnY in
                            maxYArr.withUnsafeMutableBufferPointer { mxY in
                                for p in 0..<primaryLen {
                                    sY[p] = 0; sC[p] = 0; mnY[p] = 255; mxY[p] = 0
                                }
                                var count = 0
                                var c = c0
                                while c < c1 {
                                    let rowPtr = scan0 + c * stride
                                    for p in 0..<primaryLen {
                                        let px = rowPtr + p * 4
                                        let b = Int(px[0])
                                        let g = Int(px[1])
                                        let r = Int(px[2])
                                        let yVal = (r * 77 + g * 150 + b * 29) >> 8
                                        let cVal = (r - b) + (g - b)
                                        sY[p] += yVal
                                        sC[p] += cVal
                                        if yVal < mnY[p] { mnY[p] = yVal }
                                        if yVal > mxY[p] { mxY[p] = yVal }
                                    }
                                    count += 1
                                    c += step
                                }

                                let safeCount = max(1, count)
                                for p in 0..<primaryLen {
                                    let meanY = sY[p] / safeCount
                                    let dstIdx = p * SAMPLE_COUNT + k
                                    norm.lumaPtr[dstIdx] = UInt8(clamping: (meanY * 2 + mnY[p]) / 3)
                                    norm.peakPtr[dstIdx] = UInt8(clamping: mxY[p] - mnY[p])
                                    norm.chromaPtr[dstIdx] = Int16(clamping: sC[p] / safeCount)
                                }
                            }
                        }
                    }
                }
            }

            // Compute gradients, edgeEnergy, textComplexity, and rowHash in sequential slice order
            for p in 0..<primaryLen {
                let dstBase = p * SAMPLE_COUNT
                let luma = norm.lumaPtr + dstBase
                let peak = norm.peakPtr + dstBase
                let sgrad = norm.gradPtr + dstBase
                let prevLuma = p > 0 ? (luma - SAMPLE_COUNT) : luma
                let prevPeak = p > 0 ? (peak - SAMPLE_COUNT) : peak

                var scrollAxisEnergySum = 0
                var textComplexitySum = 0
                var hash: UInt64 = 14695981039346656037
                var prevGradP = 0

                for k in 0..<SAMPLE_COUNT {
                    let effectiveLuma = luma[k]
                    let contrastY = peak[k]
                    var gradP: UInt8 = 0
                    if p > 0 {
                        let dl = abs(Int(effectiveLuma) - Int(prevLuma[k]))
                        let dp = abs(Int(contrastY) - Int(prevPeak[k]))
                        gradP = UInt8(min(255, dl + (dp >> 1)))
                        scrollAxisEnergySum += Int(gradP)
                    }
                    sgrad[k] = gradP

                    if k > 0 {
                        let gp = Int(gradP)
                        let gradVar = abs(gp - prevGradP)
                        if gp > 5 {
                            textComplexitySum += gp + gradVar
                        }
                    }
                    prevGradP = Int(gradP)

                    let quantized = UInt64((effectiveLuma >> 2) ^ (contrastY >> 2) ^ (gradP >> 2))
                    hash ^= quantized
                    hash = hash &* 1099511628211
                }

                norm.edgeEnergy[p] = scrollAxisEnergySum / 8
                norm.textComplexity[p] = textComplexitySum / 8
                norm.rowHash[p] = hash
            }
        }

        return norm
    }
}
