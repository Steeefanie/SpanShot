using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Tasks;

namespace SpanShot
{
    public enum ScrollDirection
    {
        Vertical = 0,   // Top-to-Bottom scrolling (content moves up)
        Horizontal = 1  // Left-to-Right scrolling (content moves left)
    }

    public enum StitchStatus
    {
        FirstFrame,
        NoMovement,
        Stitched,
        ScrolledBackward,
        LowConfidence,
        MaxLengthReached
    }

    public struct StitchResult
    {
        public StitchStatus Status;
        public int DeltaPixels;
        public double Confidence;
        public int TotalLength;
        public int FrameCount;
        public int DetectedStickyHead;
        public int DetectedStickyTail;
    }

    /// <summary>
    /// High-precision 1D+2D hybrid image stitching engine for both Vertical and Horizontal scrolling captures.
    /// Specifically hardened for complex enterprise tables (Element UI, Ant Design, Excel, Feishu):
    /// 1. Supports wide frozen left columns / sticky headers up to 70% of capture width/height.
    /// 2. Cross-axis active band isolation (BuildActiveCrossBinMask): automatically isolates the scrolling table rows
    ///    even when the user's selection includes static top toolbars, static bottom summary rows ("合计:"), or opposite-moving scrollbars.
    /// 3. Scroll-axis derivative filtering & TextComplexity weighting (24x over periodic grid lines).
    /// 4. Minimum-energy seam cutting (FindCleanSeamSlice).
    /// 5. Performance-hardened with flat memory layout, row-major horizontal extraction, 4x coarse-to-fine pyramid + hash voting,
    ///    single-LockBits exact branch-and-bound 2D verification, cropped strip storage, and O(1) incremental preview rendering.
    /// </summary>
    public sealed class StitchEngine : IDisposable
    {
        private const int SAMPLE_COUNT = 64;
        private const int SAMPLE_SHIFT = 6; // 1 << 6 == 64
        private const int COARSE_FACTOR = 4;
        private const int SCROLLBAR_MARGIN = 18;
        private const int LEADING_BORDER_MARGIN = 6;
        private const int MAX_CANVAS_LENGTH = 30000;
        private const int PREVIEW_MAX_CROSS = 384;
        private const int PREVIEW_MAX_LENGTH = 8192;

        private readonly ScrollDirection _direction;
        private NormalizedFrame _prevFrame;
        private Bitmap _prevBitmap;

        private readonly List<CanvasStrip> _strips = new List<CanvasStrip>();
        private readonly List<HistorySnapshot> _undoStack = new List<HistorySnapshot>();

        private int _crossDimension;
        private int _primaryFrameDimension;
        private int _pxScale = 1;
        private int _globalOffset;
        private int _totalCanvasLength;
        private int _frameCount;
        private int _runningStickyHead;
        private int _runningStickyTail;
        private bool[] _runningCrossMask;
        private int _consecutiveLowConfidence;
        private NormalizedFrame _lastUnmatchedFrame;
        private Bitmap _lastUnmatchedBitmap;

        // 2D viewport-fixed overlay detection (floating FABs, "scroll to bottom" buttons, sticky headers/footers, mid-screen widgets)
        private ViewportStaticMap _staticMap;
        private Bitmap _staticAnchorBitmap;
        private int _staticAnchorGlobalOffset;

        // O(1) incremental low-resolution preview canvas
        private Bitmap _previewCanvas;
        private double _previewScale;
        private int _previewCrossDim;
        private int _previewAllocLen;
        private bool _previewDirty;

        private struct CanvasStrip
        {
            public int GlobalStart;
            public int Length;
            public Bitmap Bitmap;
            public int SrcOffset;
            public int FrameGlobalOffset;
        }

        private struct HistorySnapshot
        {
            public int StripCountBefore;
            public int LastStripLengthBefore;
            public int GlobalOffsetBefore;
            public int TotalCanvasLengthBefore;
            public int FrameCountBefore;
            public Bitmap PrevBitmapClone;
            public NormalizedFrame PrevFrameRef;
        }

        private struct PixelRange
        {
            public int Start;
            public int End;
        }

        /// <summary>
        /// 2D block-level viewport static overlay detector.
        /// Identifies ANY viewport-fixed UI (partial-width floating buttons like "scroll to bottom ↓" / "back to top ↑",
        /// floating top pills, mid-screen FABs, translucent frosted navbars, padded sticky footers/input boxes) by detecting
        /// blocks that remain stationary across scroll frames (stayDiff small) while differing from rigidly scrolled content (moveDiff large).
        /// </summary>
        internal sealed class ViewportStaticMap
        {
            public readonly ScrollDirection Direction;
            public readonly int PrimaryLen;
            public readonly int CrossLen;
            public readonly int PxScale;
            public readonly int BlockSize;
            public readonly int GridP;
            public readonly int GridC;

            public readonly sbyte[] StaticScore;
            public readonly bool[] LaneHasScrolling;
            public readonly bool[] LanePatchable;
            public readonly bool[] ConfirmedRaw;
            public readonly bool[] DilatedMask;
            public readonly bool[] EffectiveMask;
            public readonly int[] PrimaryOverlayCount;

            private int _updateCount;
            public bool HasConfirmedOverlays { get; private set; }
            public int OverlayHeadPx { get; private set; }
            public int OverlayTailPx { get; private set; }

            public ViewportStaticMap(ScrollDirection direction, int primaryLen, int crossLen, int pxScale)
            {
                Direction = direction;
                PrimaryLen = primaryLen;
                CrossLen = crossLen;
                PxScale = Math.Max(1, pxScale);
                BlockSize = 8 * PxScale;
                GridP = Math.Max(1, (primaryLen + BlockSize - 1) / BlockSize);
                GridC = Math.Max(1, (crossLen + BlockSize - 1) / BlockSize);

                int total = GridP * GridC;
                StaticScore = new sbyte[total];
                LaneHasScrolling = new bool[GridC];
                LanePatchable = new bool[GridC];
                ConfirmedRaw = new bool[total];
                DilatedMask = new bool[total];
                EffectiveMask = new bool[total];
                PrimaryOverlayCount = new int[GridP];
            }

            public bool IsEffectiveOverlay(int bp, int bc)
            {
                if (bp < 0 || bp >= GridP || bc < 0 || bc >= GridC) return false;
                return EffectiveMask[bp * GridC + bc];
            }

            /// <summary>
            /// Checks whether pixel span [pStart .. pEnd) along primary axis at cross block bc is completely free of static overlays.
            /// </summary>
            public bool IsPrimarySpanClean(int pStart, int pEnd, int bc)
            {
                if (bc < 0 || bc >= GridC) return false;
                int bp0 = Math.Max(0, pStart / BlockSize);
                int bp1 = Math.Min(GridP - 1, Math.Max(bp0, (pEnd - 1) / BlockSize));
                for (int bp = bp0; bp <= bp1; bp++)
                {
                    if (EffectiveMask[bp * GridC + bc]) return false;
                }
                return true;
            }

            private static unsafe int MaxRgbDiff(byte* a, byte* b)
            {
                int db = a[0] - b[0]; if (db < 0) db = -db;
                int dg = a[1] - b[1]; if (dg < 0) dg = -dg;
                int dr = a[2] - b[2]; if (dr < 0) dr = -dr;
                int m = db > dg ? db : dg;
                return m > dr ? m : dr;
            }

            /// <summary>
            /// Updates 2D block static/scrolling evidence from a confirmed scroll pair (refBmp, currBmp) separated by delta > 0.
            /// Guards counterpart lookups against known sticky head/tail, trailing scrollbars, and already-confirmed static blocks
            /// AND distinguishes proven moving counterparts (stayCounterpart >= 10 or two-sided agreement) from one-sided echoes.
            /// </summary>
            public unsafe void Update(Bitmap refBmp, Bitmap currBmp, int delta, int knownHead, int knownTail)
            {
                if (refBmp == null || currBmp == null || delta < 5 || delta >= PrimaryLen) return;

                Rectangle rect = new Rectangle(0, 0, refBmp.Width, refBmp.Height);
                BitmapData refData = refBmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                BitmapData currData = currBmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

                try
                {
                    byte* ptrRef = (byte*)refData.Scan0;
                    byte* ptrCurr = (byte*)currData.Scan0;
                    int strideRef = refData.Stride;
                    int strideCurr = currData.Stride;
                    int bSize = BlockSize;
                    int sampleStep = Math.Max(1, bSize / 4); // 4x4 grid = 16 samples per 8x8pt block
                    bool isVert = (Direction == ScrollDirection.Vertical);

                    // Guard counterpart lookups away from sticky headers/footers and trailing borders/scrollbars
                    // so static chrome never casts phantom echoes into scrolling body regions.
                    int minCounterpartP = Math.Max(knownHead, 4 * PxScale);
                    int maxCounterpartP = PrimaryLen - Math.Max(knownTail, 14 * PxScale);

                    // Snapshot prior confirmed mask & high-score blocks so counterpart checks don't depend on loop order
                    bool[] priorConfirmed = (bool[])ConfirmedRaw.Clone();
                    sbyte[] priorScores = (sbyte[])StaticScore.Clone();

                    for (int bp = 0; bp < GridP; bp++)
                    {
                        int p0 = bp * bSize;
                        int p1 = Math.Min(PrimaryLen, p0 + bSize);
                        for (int bc = 0; bc < GridC; bc++)
                        {
                            int c0 = bc * bSize;
                            int c1 = Math.Min(CrossLen, c0 + bSize);

                            int provenStatic = 0;
                            int softStatic = 0;
                            int unprovenStatic = 0;
                            int scrollCount = 0;
                            int subtleScrollCount = 0;

                            for (int p = p0 + (sampleStep >> 1); p < p1; p += sampleStep)
                            {
                                int pBwd = p - delta;
                                int pFwd = p + delta;
                                bool canBwd = pBwd >= minCounterpartP;
                                if (canBwd)
                                {
                                    int bwdIdx = (pBwd / bSize) * GridC + bc;
                                    if (priorConfirmed[bwdIdx] || priorScores[bwdIdx] >= 3)
                                    {
                                        canBwd = false;
                                    }
                                }
                                bool canFwd = pFwd < maxCounterpartP;
                                if (canFwd)
                                {
                                    int fwdIdx = (pFwd / bSize) * GridC + bc;
                                    if (priorConfirmed[fwdIdx] || priorScores[fwdIdx] >= 3)
                                    {
                                        canFwd = false;
                                    }
                                }

                                if (canBwd || canFwd)
                                {
                                    for (int c = c0 + (sampleStep >> 1); c < c1; c += sampleStep)
                                    {
                                        int refOff = isVert ? (p * strideRef + (c << 2)) : (c * strideRef + (p << 2));
                                        int currOff = isVert ? (p * strideCurr + (c << 2)) : (c * strideCurr + (p << 2));
                                        byte* refPx = ptrRef + refOff;
                                        byte* currPx = ptrCurr + currOff;

                                        int stay = MaxRgbDiff(refPx, currPx);
                                        int move = int.MaxValue;

                                        if (canBwd)
                                        {
                                            int bwdCurrOff = isVert ? (pBwd * strideCurr + (c << 2)) : (c * strideCurr + (pBwd << 2));
                                            int dBwd = MaxRgbDiff(refPx, ptrCurr + bwdCurrOff);
                                            if (dBwd < move) move = dBwd;
                                        }
                                        if (canFwd)
                                        {
                                            int fwdRefOff = isVert ? (pFwd * strideRef + (c << 2)) : (c * strideRef + (pFwd << 2));
                                            int dFwd = MaxRgbDiff(currPx, ptrRef + fwdRefOff);
                                            if (dFwd < move) move = dFwd;
                                        }

                                        if (stay <= 10 && move >= 18 && move >= stay * 2 + 10)
                                        {
                                            // Two-sided agreement OR lazily-verified moving counterpart eliminates single-frame phantom echoes
                                            bool proven = (canBwd && canFwd);
                                            if (!proven && canBwd)
                                            {
                                                int bwdRefOff = isVert ? (pBwd * strideRef + (c << 2)) : (c * strideRef + (pBwd << 2));
                                                int bwdCurrOff = isVert ? (pBwd * strideCurr + (c << 2)) : (c * strideCurr + (pBwd << 2));
                                                if (MaxRgbDiff(ptrRef + bwdRefOff, ptrCurr + bwdCurrOff) >= 10) proven = true;
                                            }
                                            if (!proven && canFwd)
                                            {
                                                int fwdRefOff = isVert ? (pFwd * strideRef + (c << 2)) : (c * strideRef + (pFwd << 2));
                                                int fwdCurrOff = isVert ? (pFwd * strideCurr + (c << 2)) : (c * strideCurr + (pFwd << 2));
                                                if (MaxRgbDiff(ptrRef + fwdRefOff, ptrCurr + fwdCurrOff) >= 10) proven = true;
                                            }
                                            if (proven) provenStatic++;
                                            else unprovenStatic++;
                                        }
                                        else if (stay <= 22 && move >= 30 && move >= stay * 2 + 12)
                                        {
                                            bool proven = (canBwd && canFwd);
                                            if (!proven && canBwd)
                                            {
                                                int bwdRefOff = isVert ? (pBwd * strideRef + (c << 2)) : (c * strideRef + (pBwd << 2));
                                                int bwdCurrOff = isVert ? (pBwd * strideCurr + (c << 2)) : (c * strideCurr + (pBwd << 2));
                                                if (MaxRgbDiff(ptrRef + bwdRefOff, ptrCurr + bwdCurrOff) >= 12) proven = true;
                                            }
                                            if (!proven && canFwd)
                                            {
                                                int fwdRefOff = isVert ? (pFwd * strideRef + (c << 2)) : (c * strideRef + (pFwd << 2));
                                                int fwdCurrOff = isVert ? (pFwd * strideCurr + (c << 2)) : (c * strideCurr + (pFwd << 2));
                                                if (MaxRgbDiff(ptrRef + fwdRefOff, ptrCurr + fwdCurrOff) >= 12) proven = true;
                                            }
                                            if (proven) softStatic++;
                                            else unprovenStatic++;
                                        }
                                        else if (move <= 10 && stay >= 16 && stay >= move * 2 + 8)
                                        {
                                            scrollCount++;
                                        }
                                        else if (move <= 4 && stay >= 7 && stay >= move * 2 + 4)
                                        {
                                            subtleScrollCount++;
                                        }
                                    }
                                }
                            }

                            int idx = bp * GridC + bc;
                            if (provenStatic >= 6 && scrollCount == 0)
                            {
                                // Crystal-clear proven static block (confirms immediately even before large first-frame jump)
                                StaticScore[idx] = (sbyte)Math.Min(12, StaticScore[idx] + 4);
                            }
                            else if (provenStatic >= 3 && scrollCount <= 2)
                            {
                                StaticScore[idx] = (sbyte)Math.Min(12, StaticScore[idx] + 3);
                            }
                            else if ((provenStatic + softStatic) >= 4 && provenStatic >= 1 && scrollCount <= 2)
                            {
                                StaticScore[idx] = (sbyte)Math.Min(12, StaticScore[idx] + 2);
                            }
                            else if ((provenStatic + softStatic + unprovenStatic) >= 4 && scrollCount <= 1)
                            {
                                // Unproven one-sided evidence requires 4 consistent hits at the same (bp, bc)
                                StaticScore[idx] = (sbyte)Math.Min(12, StaticScore[idx] + 1);
                            }
                            else if (scrollCount >= 3 && provenStatic <= 1)
                            {
                                StaticScore[idx] = (sbyte)Math.Max(-3, StaticScore[idx] - 3);
                                LaneHasScrolling[bc] = true;
                            }
                            else if (subtleScrollCount >= 4 && provenStatic == 0 && unprovenStatic == 0)
                            {
                                LaneHasScrolling[bc] = true;
                            }
                        }
                    }
                }
                finally
                {
                    currBmp.UnlockBits(currData);
                    refBmp.UnlockBits(refData);
                }

                _updateCount++;
                RebuildMasks(knownHead, knownTail);
            }

            private void RebuildMasks(int knownHead, int knownTail)
            {
                int total = GridP * GridC;

                // 1. Prune isolated 1-block coincidences; require score >= 4 (with neighbor >= 2) or >= 6 solo
                for (int bp = 0; bp < GridP; bp++)
                {
                    int rowOff = bp * GridC;
                    for (int bc = 0; bc < GridC; bc++)
                    {
                        int idx = rowOff + bc;
                        sbyte sc = StaticScore[idx];
                        if (sc >= 6)
                        {
                            ConfirmedRaw[idx] = true;
                        }
                        else if (sc >= 4)
                        {
                            bool hasNbr = false;
                            int pLo = Math.Max(0, bp - 1);
                            int pHi = Math.Min(GridP - 1, bp + 1);
                            int cLo = Math.Max(0, bc - 1);
                            int cHi = Math.Min(GridC - 1, bc + 1);
                            for (int np = pLo; np <= pHi && !hasNbr; np++)
                            {
                                int nOff = np * GridC;
                                for (int nc = cLo; nc <= cHi; nc++)
                                {
                                    if (np == bp && nc == bc) continue;
                                    if (StaticScore[nOff + nc] >= 2)
                                    {
                                        hasNbr = true;
                                        break;
                                    }
                                }
                            }
                            ConfirmedRaw[idx] = hasNbr;
                        }
                        else
                        {
                            ConfirmedRaw[idx] = false;
                        }
                    }
                }

                // 2. Interior hole-fill (up to 4-block interior span) so white-on-white bordered circular buttons
                //    (e.g. a white circular "↓" scroll-to-bottom button) become one solid mask without leaking outward.
                bool[] closed = (bool[])ConfirmedRaw.Clone();
                for (int bp = 0; bp < GridP; bp++)
                {
                    int rowOff = bp * GridC;
                    for (int bc = 0; bc < GridC; bc++)
                    {
                        int idx = rowOff + bc;
                        if (closed[idx]) continue;
                        bool hasL = false, hasR = false, hasU = false, hasD = false;
                        const int maxGap = 4;
                        for (int d = 1; d <= maxGap; d++)
                        {
                            if (!hasL && bc - d >= 0 && ConfirmedRaw[rowOff + bc - d]) hasL = true;
                            if (!hasR && bc + d < GridC && ConfirmedRaw[rowOff + bc + d]) hasR = true;
                            if (!hasU && bp - d >= 0 && ConfirmedRaw[(bp - d) * GridC + bc]) hasU = true;
                            if (!hasD && bp + d < GridP && ConfirmedRaw[(bp + d) * GridC + bc]) hasD = true;
                        }
                        if (hasL && hasR && hasU && hasD)
                        {
                            closed[idx] = true;
                        }
                    }
                }

                // 3. 1-block dilation to cleanly include soft drop shadows and anti-aliased borders around floating buttons
                Array.Clear(DilatedMask, 0, total);
                for (int bp = 0; bp < GridP; bp++)
                {
                    int rowOff = bp * GridC;
                    for (int bc = 0; bc < GridC; bc++)
                    {
                        if (!closed[rowOff + bc]) continue;
                        int pLo = Math.Max(0, bp - 1);
                        int pHi = Math.Min(GridP - 1, bp + 1);
                        int cLo = Math.Max(0, bc - 1);
                        int cHi = Math.Min(GridC - 1, bc + 1);
                        for (int np = pLo; np <= pHi; np++)
                        {
                            int nOff = np * GridC;
                            for (int nc = cLo; nc <= cHi; nc++)
                            {
                                DilatedMask[nOff + nc] = true;
                            }
                        }
                    }
                }

                // 4. Determine which cross-axis lanes are patchable:
                //    - Any lane with observed scrolling content (LaneHasScrolling), OR
                //    - Any clean/white margin band containing at most 1-2 compact floating buttons (<= 30% body density, <= 2 clusters),
                //      while preserving contiguous static sidebars/toolbars (e.g. Slack/Notion channel lists with >= 3 items or > 30% density).
                int leadIgnoreCols = (4 * PxScale) / BlockSize;
                int trailIgnoreCols = Math.Max(1, (14 * PxScale + BlockSize - 1) / BlockSize);
                int cStart = Math.Min(GridC, Math.Max(0, leadIgnoreCols));
                int cEnd = Math.Max(cStart, GridC - trailIgnoreCols);

                int bodyBpStart = Math.Min(GridP, Math.Max(0, (knownHead + BlockSize - 1) / BlockSize));
                int bodyBpEnd = Math.Max(bodyBpStart, GridP - Math.Max(0, (knownTail + BlockSize - 1) / BlockSize));
                int bodyBlocks = Math.Max(1, bodyBpEnd - bodyBpStart);

                Array.Clear(LanePatchable, 0, GridC);

                int colIdx = cStart;
                while (colIdx < cEnd)
                {
                    if (LaneHasScrolling[colIdx])
                    {
                        LanePatchable[colIdx] = true;
                        colIdx++;
                        continue;
                    }

                    // Group contiguous non-scrolling columns into a single band so an entire static sidebar
                    // (including its quieter trailing margin columns) is preserved as one unit.
                    int bandStart = colIdx;
                    while (colIdx < cEnd && !LaneHasScrolling[colIdx])
                    {
                        colIdx++;
                    }
                    int bandEnd = colIdx;

                    bool isStaticSidebarBand = false;
                    bool[] colHasCompactWidget = new bool[bandEnd - bandStart];

                    for (int col = bandStart; col < bandEnd; col++)
                    {
                        int bodyClosed = 0;
                        int runCount = 0;
                        bool inRun = false;
                        for (int bp = bodyBpStart; bp < bodyBpEnd; bp++)
                        {
                            if (closed[bp * GridC + col])
                            {
                                bodyClosed++;
                                if (!inRun)
                                {
                                    runCount++;
                                    inRun = true;
                                }
                            }
                            else
                            {
                                inRun = false;
                            }
                        }

                        if (runCount >= 3 || bodyClosed * 100 > bodyBlocks * 30)
                        {
                            isStaticSidebarBand = true;
                            break;
                        }
                        if (bodyClosed > 0)
                        {
                            colHasCompactWidget[col - bandStart] = true;
                        }
                    }

                    if (!isStaticSidebarBand && _updateCount >= 2)
                    {
                        for (int col = bandStart; col < bandEnd; col++)
                        {
                            if (colHasCompactWidget[col - bandStart])
                            {
                                LanePatchable[col] = true;
                            }
                        }
                    }
                }

                // 5. Build EffectiveMask & compute safe head/tail boundaries
                bool anyEffective = false;
                int headPx = 0;
                int tailPx = 0;
                int maxHeadBlocks = (GridP * 28) / 100;
                int minTailBlock = (GridP * 70) / 100;

                for (int bp = 0; bp < GridP; bp++)
                {
                    int cnt = 0;
                    int rowOff = bp * GridC;
                    for (int bc = 0; bc < GridC; bc++)
                    {
                        bool eff = DilatedMask[rowOff + bc] && LanePatchable[bc];
                        EffectiveMask[rowOff + bc] = eff;
                        if (eff)
                        {
                            cnt++;
                            anyEffective = true;
                        }
                    }
                    PrimaryOverlayCount[bp] = cnt;
                    if (cnt > 0)
                    {
                        if (bp < maxHeadBlocks)
                        {
                            headPx = Math.Max(headPx, Math.Min(PrimaryLen, (bp + 1) * BlockSize));
                        }
                        else if (bp >= minTailBlock)
                        {
                            tailPx = Math.Max(tailPx, PrimaryLen - bp * BlockSize);
                        }
                    }
                }

                HasConfirmedOverlays = anyEffective;
                OverlayHeadPx = headPx;
                OverlayTailPx = tailPx;
            }
        }

        private sealed class NormalizedFrame
        {
            public int PrimaryLen;
            public int CrossLen;
            public byte[] LumaSamples;      // [PrimaryLen * SAMPLE_COUNT] box-averaged luma
            public byte[] PeakContrast;     // [PrimaryLen * SAMPLE_COUNT] max-min contrast inside bin
            public byte[] ScrollGrad;       // [PrimaryLen * SAMPLE_COUNT] |Luma[p][k] - Luma[p-1][k]| along scroll axis
            public short[] ChromaSamples;   // [PrimaryLen * SAMPLE_COUNT] color signature
            public int[] EdgeEnergy;        // [PrimaryLen] scroll-axis edge energy (ignores parallel grid lines)
            public int[] TextComplexity;    // [PrimaryLen] high for text/characters, low for uniform grid lines or whitespace
            public ulong[] RowHash;         // [PrimaryLen] 64-bit perceptual hash

            // 4x coarse pyramid along primary axis for fast Stage 1 screening
            public int CoarseLen;
            public byte[] CoarseLuma;       // [CoarseLen * SAMPLE_COUNT]
            public byte[] CoarsePeak;       // [CoarseLen * SAMPLE_COUNT]
            public byte[] CoarseGrad;       // [CoarseLen * SAMPLE_COUNT]
            public int[] CoarseEnergy;      // [CoarseLen]
            public int[] CoarseTextComp;    // [CoarseLen]
        }

        public ScrollDirection Direction { get { return _direction; } }
        public int TotalCanvasLength { get { return _totalCanvasLength; } }
        public int CrossDimension { get { return _crossDimension; } }
        public int FrameCount { get { return _frameCount; } }
        public bool CanUndo { get { return _undoStack.Count > 0; } }

        public StitchEngine(ScrollDirection direction)
        {
            _direction = direction;
        }

        public void Reset()
        {
            ClearUndoStack();
            if (_prevBitmap != null)
            {
                _prevBitmap.Dispose();
                _prevBitmap = null;
            }
            _prevFrame = null;
            for (int i = 0; i < _strips.Count; i++)
            {
                if (_strips[i].Bitmap != null) _strips[i].Bitmap.Dispose();
            }
            _strips.Clear();
            DisposePreviewCanvas();
            _globalOffset = 0;
            _totalCanvasLength = 0;
            _frameCount = 0;
            _pxScale = 1;
            _runningStickyHead = 0;
            _runningStickyTail = 0;
            _runningCrossMask = null;
            _consecutiveLowConfidence = 0;
            _staticMap = null;
            DisposeStaticAnchor();
            ClearLastUnmatched();
        }

        private void DisposeStaticAnchor()
        {
            if (_staticAnchorBitmap != null)
            {
                _staticAnchorBitmap.Dispose();
                _staticAnchorBitmap = null;
            }
            _staticAnchorGlobalOffset = 0;
        }

        private void DisposePreviewCanvas()
        {
            if (_previewCanvas != null)
            {
                _previewCanvas.Dispose();
                _previewCanvas = null;
            }
            _previewScale = 0.0;
            _previewCrossDim = 0;
            _previewAllocLen = 0;
            _previewDirty = false;
        }

        private void ClearLastUnmatched()
        {
            _lastUnmatchedFrame = null;
            if (_lastUnmatchedBitmap != null)
            {
                _lastUnmatchedBitmap.Dispose();
                _lastUnmatchedBitmap = null;
            }
        }

        public bool UndoLastFrame()
        {
            if (_undoStack.Count == 0) return false;
            ClearLastUnmatched();

            int topIdx = _undoStack.Count - 1;
            HistorySnapshot snap = _undoStack[topIdx];
            _undoStack.RemoveAt(topIdx);

            while (_strips.Count > snap.StripCountBefore)
            {
                int lastIdx = _strips.Count - 1;
                if (_strips[lastIdx].Bitmap != null)
                {
                    _strips[lastIdx].Bitmap.Dispose();
                }
                _strips.RemoveAt(lastIdx);
            }

            if (_strips.Count > 0)
            {
                int lastIdx = _strips.Count - 1;
                CanvasStrip s = _strips[lastIdx];
                s.Length = snap.LastStripLengthBefore;
                _strips[lastIdx] = s;
            }

            _globalOffset = snap.GlobalOffsetBefore;
            _totalCanvasLength = snap.TotalCanvasLengthBefore;
            _frameCount = snap.FrameCountBefore;

            if (_staticAnchorGlobalOffset > snap.GlobalOffsetBefore)
            {
                DisposeStaticAnchor();
                if (snap.PrevBitmapClone != null)
                {
                    _staticAnchorBitmap = CloneBitmapFast(snap.PrevBitmapClone);
                }
                _staticAnchorGlobalOffset = snap.GlobalOffsetBefore;
            }

            if (_prevBitmap != null) _prevBitmap.Dispose();
            _prevBitmap = snap.PrevBitmapClone;
            _prevFrame = snap.PrevFrameRef ?? ExtractNormalizedFrame(_prevBitmap, _direction, _pxScale);
            _previewDirty = true;

            return true;
        }

        private void ClearUndoStack()
        {
            for (int i = 0; i < _undoStack.Count; i++)
            {
                if (_undoStack[i].PrevBitmapClone != null) _undoStack[i].PrevBitmapClone.Dispose();
            }
            _undoStack.Clear();
        }

        public StitchResult PushFrame(Bitmap frame, double dpiScale = 1.0)
        {
            if (frame == null) throw new ArgumentNullException("frame");

            double effectiveDpi = dpiScale > 0.0 ? dpiScale : (frame.HorizontalResolution / 96.0);
            int pxScale = Math.Max(1, (int)Math.Round(effectiveDpi));
            NormalizedFrame norm = ExtractNormalizedFrame(frame, _direction, _prevFrame == null ? pxScale : _pxScale);

            if (_prevFrame == null)
            {
                _prevFrame = norm;
                _prevBitmap = CloneBitmapFast(frame);
                _primaryFrameDimension = norm.PrimaryLen;
                _crossDimension = norm.CrossLen;
                _pxScale = pxScale;
                _globalOffset = 0;
                _totalCanvasLength = norm.PrimaryLen;
                _frameCount = 1;
                _staticMap = new ViewportStaticMap(_direction, norm.PrimaryLen, norm.CrossLen, _pxScale);
                DisposeStaticAnchor();
                _staticAnchorBitmap = CloneBitmapFast(frame);
                _staticAnchorGlobalOffset = 0;

                CanvasStrip firstStrip = new CanvasStrip
                {
                    GlobalStart = 0,
                    Length = norm.PrimaryLen,
                    Bitmap = CloneBitmapFast(frame),
                    SrcOffset = 0,
                    FrameGlobalOffset = 0
                };
                _strips.Add(firstStrip);
                UpdateIncrementalPreviewStrip(firstStrip);

                return new StitchResult
                {
                    Status = StitchStatus.FirstFrame,
                    DeltaPixels = 0,
                    Confidence = 1.0,
                    TotalLength = _totalCanvasLength,
                    FrameCount = _frameCount
                };
            }

            if (norm.PrimaryLen != _primaryFrameDimension || norm.CrossLen != _crossDimension)
            {
                throw new InvalidOperationException("Frame dimensions must remain constant during a scrolling capture session.");
            }

            if (_totalCanvasLength >= MAX_CANVAS_LENGTH)
            {
                return new StitchResult
                {
                    Status = StitchStatus.MaxLengthReached,
                    DeltaPixels = 0,
                    Confidence = 1.0,
                    TotalLength = _totalCanvasLength,
                    FrameCount = _frameCount
                };
            }

            // 1. Check whether any sub-region of the frame has moved (supports tables where 50%+ is frozen/static)
            double zeroDiff;
            if (!HasFrameMoved(_prevFrame, norm, out zeroDiff))
            {
                return new StitchResult
                {
                    Status = StitchStatus.NoMovement,
                    DeltaPixels = 0,
                    Confidence = 1.0 - (zeroDiff / 255.0),
                    TotalLength = _totalCanvasLength,
                    FrameCount = _frameCount,
                    DetectedStickyHead = _runningStickyHead,
                    DetectedStickyTail = _runningStickyTail
                };
            }

            // 2. Build initial cross-axis active bin mask from the trailing scrollable portion of the frame
            bool foundInitialBins;
            bool[] initialCrossMask = BuildActiveCrossBinMask(
                _prevFrame, norm, (norm.PrimaryLen * 52) / 100, (norm.PrimaryLen * 95) / 100, _runningCrossMask, out foundInitialBins);

            // 3. Strict Sticky Header / Frozen Left Column (up to 68% of frame!) & Sticky Footer detection
            int maxHead = (norm.PrimaryLen * 68) / 100;
            int maxTail = (norm.PrimaryLen * 32) / 100;

            int detectedHead = DetectStickyHeadStrict(_prevFrame, norm, maxHead, initialCrossMask, _pxScale);
            int detectedTail = DetectStickyTailStrict(_prevFrame, norm, maxTail, initialCrossMask, _pxScale);

            int prevOvHead = _staticMap != null ? _staticMap.OverlayHeadPx : 0;
            int prevOvTail = _staticMap != null ? _staticMap.OverlayTailPx : 0;

            int candidateStickyHead = _runningStickyHead;
            int minHeadPx = 16 * _pxScale;
            if (candidateStickyHead == 0 && detectedHead >= minHeadPx)
            {
                candidateStickyHead = detectedHead;
            }
            else if (candidateStickyHead > 0 && detectedHead >= minHeadPx)
            {
                if (detectedHead < candidateStickyHead)
                {
                    // Prevent a single blank frame from permanently collapsing a corroborated sticky header
                    if (prevOvHead < candidateStickyHead - (12 * _pxScale))
                    {
                        candidateStickyHead = detectedHead;
                    }
                }
                else if ((_frameCount <= 2 || prevOvHead >= detectedHead - (12 * _pxScale)) && detectedHead > candidateStickyHead)
                {
                    candidateStickyHead = detectedHead;
                }
            }

            int candidateStickyTail = _runningStickyTail;
            int minTailPx = 8 * _pxScale;
            if (detectedTail >= minTailPx)
            {
                if (candidateStickyTail == 0 || detectedTail < candidateStickyTail || Math.Abs(detectedTail - candidateStickyTail) <= 30 * _pxScale)
                {
                    candidateStickyTail = candidateStickyTail == 0 ? detectedTail : Math.Min(candidateStickyTail, detectedTail);
                }
                else if ((_frameCount <= 2 || prevOvTail >= detectedTail - (12 * _pxScale)) && detectedTail > candidateStickyTail)
                {
                    candidateStickyTail = detectedTail;
                }
            }

            int activeStart = Math.Min(maxHead, Math.Max(4 * _pxScale, candidateStickyHead + (candidateStickyHead > 0 ? 4 * _pxScale : 0)));
            int activeEnd = norm.PrimaryLen - Math.Min(maxTail, Math.Max(4 * _pxScale, candidateStickyTail + (candidateStickyTail > 0 ? 4 * _pxScale : 0)));
            // Exclude confirmed floating top/bottom overlays from matching window only when ample clean body remains
            int ovCapHead = (norm.PrimaryLen * 24) / 100;
            int ovCapTail = (norm.PrimaryLen * 28) / 100;
            int ovAwareStart = Math.Max(activeStart, Math.Min(ovCapHead, prevOvHead));
            int ovAwareEnd = Math.Min(activeEnd, norm.PrimaryLen - Math.Min(ovCapTail, prevOvTail));
            if (ovAwareEnd - ovAwareStart >= Math.Max(120, (norm.PrimaryLen * 45) / 100))
            {
                activeStart = ovAwareStart;
                activeEnd = ovAwareEnd;
            }
            int activeLen = activeEnd - activeStart;

            if (activeLen < 40)
            {
                activeStart = 6;
                activeEnd = norm.PrimaryLen - 6;
                activeLen = activeEnd - activeStart;
            }

            // Refine the active cross-axis bin mask specifically inside [activeStart .. activeEnd]
            bool foundActiveBins;
            bool[] activeCrossMask = BuildActiveCrossBinMask(_prevFrame, norm, activeStart, activeEnd, _runningCrossMask, out foundActiveBins);

            // 4. Coarse-to-Fine search for scroll offset delta
            int minDelta = 5;
            int maxDelta = Math.Max(minDelta + 1, (activeLen * 80) / 100);

            int bestDelta;
            double bestScore;
            bool isBackward;
            bool isNoMovement;
            bool matched = FindBestScrollDelta(
                _prevFrame, norm, _prevBitmap, frame,
                activeStart, activeEnd, minDelta, maxDelta, activeCrossMask,
                out bestDelta, out bestScore, out isBackward, out isNoMovement);

            if (isNoMovement)
            {
                return new StitchResult
                {
                    Status = StitchStatus.NoMovement,
                    DeltaPixels = 0,
                    Confidence = bestScore,
                    TotalLength = _totalCanvasLength,
                    FrameCount = _frameCount,
                    DetectedStickyHead = _runningStickyHead,
                    DetectedStickyTail = _runningStickyTail
                };
            }

            if (isBackward)
            {
                return new StitchResult
                {
                    Status = StitchStatus.ScrolledBackward,
                    DeltaPixels = bestDelta,
                    Confidence = bestScore,
                    TotalLength = _totalCanvasLength,
                    FrameCount = _frameCount,
                    DetectedStickyHead = _runningStickyHead,
                    DetectedStickyTail = _runningStickyTail
                };
            }

            if (!matched || bestDelta < minDelta)
            {
                // If the user scrolled faster than a single viewport overlap (> 80% of activeLen),
                // check if the new frame matches cleanly against the intermediate unmatched frame!
                if (_lastUnmatchedFrame != null && _lastUnmatchedBitmap != null)
                {
                    int bridgeDelta;
                    double bridgeScore;
                    bool bridgeBack;
                    bool bridgeNoMove;
                    bool bridgeMatched = FindBestScrollDelta(
                        _lastUnmatchedFrame, norm, _lastUnmatchedBitmap, frame,
                        activeStart, activeEnd, minDelta, maxDelta, activeCrossMask,
                        out bridgeDelta, out bridgeScore, out bridgeBack, out bridgeNoMove);

                    if (bridgeMatched && bridgeDelta >= minDelta && bridgeScore >= 0.78)
                    {
                        int safeRight = _prevFrame.PrimaryLen - (_prevFrame.PrimaryLen >= 200 * _pxScale ? 24 * _pxScale : 6 * _pxScale);
                        int ovTailLim = _prevFrame.PrimaryLen - (_staticMap != null ? _staticMap.OverlayTailPx : 0);
                        int bridgeCut = Math.Min(Math.Min(activeEnd, safeRight), ovTailLim > activeStart + 20 ? ovTailLim : safeRight);
                        int bridgeConfirmedEnd = _globalOffset + bridgeCut;
                        int bridgeCopyLen = _lastUnmatchedFrame.PrimaryLen - activeStart;
                        if (bridgeConfirmedEnd + bridgeCopyLen > MAX_CANVAS_LENGTH)
                        {
                            bridgeCopyLen = Math.Max(0, MAX_CANVAS_LENGTH - bridgeConfirmedEnd);
                        }

                        if (bridgeCopyLen > 0)
                        {
                            TrimStripsBeyond(bridgeConfirmedEnd);
                            int bridgeGlobalOffset = bridgeConfirmedEnd - activeStart;
                            CanvasStrip bridgeStrip = new CanvasStrip
                            {
                                GlobalStart = bridgeConfirmedEnd,
                                Length = bridgeCopyLen,
                                Bitmap = CloneBitmapFast(_lastUnmatchedBitmap),
                                SrcOffset = activeStart,
                                FrameGlobalOffset = bridgeGlobalOffset
                            };
                            _strips.Add(bridgeStrip);
                            _globalOffset = bridgeGlobalOffset;
                            _totalCanvasLength = bridgeConfirmedEnd + bridgeCopyLen;
                            _frameCount++;
                            DisposeStaticAnchor();
                            _staticAnchorBitmap = CloneBitmapFast(_lastUnmatchedBitmap);
                            _staticAnchorGlobalOffset = bridgeGlobalOffset;
                            UpdateIncrementalPreviewStrip(bridgeStrip);
                            CompactFinalizedStrips(bridgeGlobalOffset);
                        }

                        _prevBitmap.Dispose();
                        _prevBitmap = _lastUnmatchedBitmap;
                        _lastUnmatchedBitmap = null;
                        _prevFrame = _lastUnmatchedFrame;
                        _lastUnmatchedFrame = null;

                        bestDelta = bridgeDelta;
                        bestScore = bridgeScore;
                        matched = true;
                    }
                }

                if (!matched || bestDelta < minDelta)
                {
                    _consecutiveLowConfidence++;
                    double moveFromLastUnmatched = 0.0;
                    if (_lastUnmatchedFrame == null || HasFrameMoved(_lastUnmatchedFrame, norm, out moveFromLastUnmatched))
                    {
                        ClearLastUnmatched();
                        _lastUnmatchedFrame = norm;
                        _lastUnmatchedBitmap = CloneBitmapFast(frame);
                    }
                    return new StitchResult
                    {
                        Status = StitchStatus.LowConfidence,
                        DeltaPixels = 0,
                        Confidence = bestScore,
                        TotalLength = _totalCanvasLength,
                        FrameCount = _frameCount,
                        DetectedStickyHead = _runningStickyHead,
                        DetectedStickyTail = _runningStickyTail
                    };
                }
            }

            int oldGlobalOffset = _globalOffset;
            int newGlobalOffset = oldGlobalOffset + bestDelta;

            // 4b. Update 2D viewport static-overlay map BEFORE seam selection & compositing!
            // Updating against both prevBitmap (immediate detection on large steps) and _staticAnchorBitmap
            // (multi-frame detection across 30fps micro-steps) catches bottom "scroll to bottom" buttons,
            // top floating pills, mid-screen FABs, translucent frosted headers, and padded sticky footers cleanly.
            if (_staticMap != null)
            {
                int mapKnownHead = Math.Max(activeStart, candidateStickyHead);
                int mapKnownTail = Math.Max(norm.PrimaryLen - activeEnd, candidateStickyTail);
                _staticMap.Update(_prevBitmap, frame, bestDelta, mapKnownHead, mapKnownTail);
                if (_staticAnchorBitmap != null)
                {
                    int anchorDelta = newGlobalOffset - _staticAnchorGlobalOffset;
                    if (anchorDelta > bestDelta && anchorDelta >= 24 * _pxScale && anchorDelta < (norm.PrimaryLen * 75) / 100)
                    {
                        _staticMap.Update(_staticAnchorBitmap, frame, anchorDelta, mapKnownHead, mapKnownTail);
                    }
                    if (anchorDelta >= Math.Max(140 * _pxScale, norm.PrimaryLen / 3))
                    {
                        DisposeStaticAnchor();
                        _staticAnchorBitmap = CloneBitmapFast(frame);
                        _staticAnchorGlobalOffset = newGlobalOffset;
                    }
                }
            }

            _consecutiveLowConfidence = 0;
            ClearLastUnmatched();
            _runningStickyHead = candidateStickyHead;
            _runningStickyTail = candidateStickyTail;
            if (foundActiveBins)
            {
                if (_runningCrossMask == null) _runningCrossMask = new bool[SAMPLE_COUNT];
                for (int k = 0; k < SAMPLE_COUNT; k++)
                {
                    if (activeCrossMask[k]) _runningCrossMask[k] = true;
                }
            }

            // Compute overlay-safe seam range so 1D seam cuts stay strictly above bottom floating buttons
            // and strictly below top floating bars/headers whenever overlap permits.
            int seamActiveStart = activeStart;
            int seamActiveEnd = activeEnd;
            if (_staticMap != null && _staticMap.HasConfirmedOverlays)
            {
                int safeTop = Math.Max(activeStart, _staticMap.OverlayHeadPx);
                int safeBot = Math.Min(activeEnd, norm.PrimaryLen - _staticMap.OverlayTailPx);
                if (safeBot > safeTop + bestDelta + 8)
                {
                    seamActiveStart = safeTop;
                    seamActiveEnd = safeBot;
                }
                else if (safeBot > activeStart + bestDelta + 8)
                {
                    seamActiveEnd = safeBot;
                }
                else if (activeEnd > safeTop + bestDelta + 8)
                {
                    seamActiveStart = safeTop;
                }
            }

            // 5. Minimum-Energy, Overlay-Aware Seam Selection (FindCleanSeamSlice)
            int cleanCutInPrev = FindCleanSeamSlice(_prevFrame, norm, seamActiveStart, seamActiveEnd, bestDelta, activeCrossMask, _pxScale, _staticMap);

            int confirmedEnd = oldGlobalOffset + cleanCutInPrev;
            int srcStartInCurr = confirmedEnd - newGlobalOffset;

            if (srcStartInCurr < 0) srcStartInCurr = 0;
            int copyLen = norm.PrimaryLen - srcStartInCurr;

            if (confirmedEnd + copyLen > MAX_CANVAS_LENGTH)
            {
                copyLen = Math.Max(0, MAX_CANVAS_LENGTH - confirmedEnd);
            }

            Bitmap prevBmpForPatch = _prevBitmap;
            bool movedPrevToUndo = false;
            if (copyLen > 0)
            {
                if (_strips.Count > 0)
                {
                    if (_undoStack.Count >= 15)
                    {
                        if (_undoStack[0].PrevBitmapClone != null) _undoStack[0].PrevBitmapClone.Dispose();
                        _undoStack.RemoveAt(0);
                    }
                    _undoStack.Add(new HistorySnapshot
                    {
                        StripCountBefore = _strips.Count,
                        LastStripLengthBefore = _strips[_strips.Count - 1].Length,
                        GlobalOffsetBefore = oldGlobalOffset,
                        TotalCanvasLengthBefore = _totalCanvasLength,
                        FrameCountBefore = _frameCount,
                        PrevBitmapClone = _prevBitmap,
                        PrevFrameRef = _prevFrame
                    });
                    movedPrevToUndo = true;
                }

                TrimStripsBeyond(confirmedEnd);

                CanvasStrip newStrip = new CanvasStrip
                {
                    GlobalStart = confirmedEnd,
                    Length = copyLen,
                    Bitmap = CloneBitmapFast(frame),
                    SrcOffset = srcStartInCurr,
                    FrameGlobalOffset = newGlobalOffset
                };
                _strips.Add(newStrip);

                _globalOffset = newGlobalOffset;
                _totalCanvasLength = confirmedEnd + copyLen;
                _frameCount++;

                // 6. Bidirectional 2D Clean-Frame Patching:
                //    Erases mid-screen floating buttons, delayed-appear "back to top" buttons, and any overlay
                //    blocks left on earlier strips by back-patching with clean unoccluded pixels from overlapping frames.
                PatchStaticOverlays(prevBmpForPatch, oldGlobalOffset, frame, newGlobalOffset);

                UpdateIncrementalPreviewStrip(_strips[_strips.Count - 1]);
                CompactFinalizedStrips(newGlobalOffset);
            }

            if (!movedPrevToUndo && _prevBitmap != null)
            {
                _prevBitmap.Dispose();
            }
            _prevBitmap = CloneBitmapFast(frame);
            _prevFrame = norm;

            return new StitchResult
            {
                Status = StitchStatus.Stitched,
                DeltaPixels = bestDelta,
                Confidence = bestScore,
                TotalLength = _totalCanvasLength,
                FrameCount = _frameCount,
                DetectedStickyHead = activeStart,
                DetectedStickyTail = norm.PrimaryLen - activeEnd
            };
        }

        private static unsafe void CopyRectPixelsLocked(
            byte* srcScan0, int srcStride, int srcX, int srcY,
            byte* dstScan0, int dstStride, int dstX, int dstY,
            int width, int height)
        {
            if (width <= 0 || height <= 0) return;
            for (int row = 0; row < height; row++)
            {
                uint* s = (uint*)(srcScan0 + (srcY + row) * srcStride) + srcX;
                uint* d = (uint*)(dstScan0 + (dstY + row) * dstStride) + dstX;
                for (int col = 0; col < width; col++)
                {
                    d[col] = s[col];
                }
            }
        }

        /// <summary>
        /// Replaces occluded 2D static-overlay blocks on overlapping strips with real unoccluded pixels
        /// from the clean counterpart frame (both backward into earlier strips and forward into the new strip).
        /// Uses direct LockBits pixel copying to avoid any GDI+ color-space or premultiplication drift.
        /// </summary>
        private unsafe void PatchStaticOverlays(
            Bitmap prevBitmap, int prevGlobalOffset,
            Bitmap currBitmap, int currGlobalOffset)
        {
            if (_staticMap == null || !_staticMap.HasConfirmedOverlays || _strips.Count == 0) return;

            ViewportStaticMap sMap = _staticMap;
            int bSize = sMap.BlockSize;
            int primaryLen = _primaryFrameDimension;
            int crossLen = _crossDimension;
            int lastStripIdx = _strips.Count - 1;
            bool isVert = (_direction == ScrollDirection.Vertical);

            // 1. Backward patch: current frame's unoccluded regions clean earlier overlapping strips
            //    (erases bottom floating buttons from earlier frames / delayed detections / mid-screen FABs)
            int currEndGlobal = currGlobalOffset + primaryLen;
            BitmapData currLock = null;
            try
            {
                int idx = lastStripIdx - 1;
                int checkedStrips = 0;
                while (idx >= 0 && checkedStrips < 24)
                {
                    CanvasStrip strip = _strips[idx];
                    int stripEnd = strip.GlobalStart + strip.Length;
                    if (stripEnd <= currGlobalOffset) break; // Older strips do not overlap curr
                    checkedStrips++;

                    int ovStart = Math.Max(strip.GlobalStart, currGlobalOffset);
                    int ovEnd = Math.Min(stripEnd, currEndGlobal);
                    if (ovStart < ovEnd && strip.Bitmap != null)
                    {
                        int sLocalP0 = ovStart - strip.FrameGlobalOffset;
                        int sLocalP1 = ovEnd - strip.FrameGlobalOffset;
                        int bpStart = Math.Max(0, sLocalP0 / bSize);
                        int bpEnd = Math.Min(sMap.GridP - 1, Math.Max(bpStart, (sLocalP1 - 1) / bSize));

                        BitmapData stripLock = null;
                        bool stripPatched = false;
                        int stripBmpPrimary = isVert ? strip.Bitmap.Height : strip.Bitmap.Width;

                        try
                        {
                            for (int bpS = bpStart; bpS <= bpEnd; bpS++)
                            {
                                if (sMap.PrimaryOverlayCount[bpS] == 0) continue;
                                int gP0 = Math.Max(ovStart, strip.FrameGlobalOffset + bpS * bSize);
                                int gP1 = Math.Min(ovEnd, strip.FrameGlobalOffset + (bpS + 1) * bSize);
                                int patchP = gP1 - gP0;
                                if (patchP <= 0) continue;
                                // Keep the leading header/top pill intact once at the very top of Strip 0
                                if (idx == 0 && gP0 < sMap.OverlayHeadPx) continue;

                                int currP0 = gP0 - currGlobalOffset;
                                int currP1 = gP1 - currGlobalOffset;
                                if (currP0 < 0 || currP1 > primaryLen) continue;

                                int dstP = strip.SrcOffset + (gP0 - strip.GlobalStart);
                                if (dstP < 0 || dstP + patchP > stripBmpPrimary) continue;

                                for (int bc = 0; bc < sMap.GridC; bc++)
                                {
                                    if (!sMap.IsEffectiveOverlay(bpS, bc) ||
                                        !sMap.IsPrimarySpanClean(currP0, currP1, bc))
                                    {
                                        continue;
                                    }

                                    int c0 = bc * bSize;
                                    int c1 = Math.Min(crossLen, c0 + bSize);
                                    int patchC = c1 - c0;
                                    if (patchC <= 0) continue;

                                    if (currLock == null)
                                    {
                                        currLock = currBitmap.LockBits(
                                            new Rectangle(0, 0, currBitmap.Width, currBitmap.Height),
                                            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                                    }
                                    if (stripLock == null)
                                    {
                                        stripLock = strip.Bitmap.LockBits(
                                            new Rectangle(0, 0, strip.Bitmap.Width, strip.Bitmap.Height),
                                            ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                                    }

                                    if (isVert)
                                    {
                                        CopyRectPixelsLocked(
                                            (byte*)currLock.Scan0, currLock.Stride, c0, currP0,
                                            (byte*)stripLock.Scan0, stripLock.Stride, c0, dstP,
                                            patchC, patchP);
                                    }
                                    else
                                    {
                                        CopyRectPixelsLocked(
                                            (byte*)currLock.Scan0, currLock.Stride, currP0, c0,
                                            (byte*)stripLock.Scan0, stripLock.Stride, dstP, c0,
                                            patchP, patchC);
                                    }
                                    stripPatched = true;
                                }
                            }
                        }
                        finally
                        {
                            if (stripLock != null)
                            {
                                strip.Bitmap.UnlockBits(stripLock);
                            }
                        }

                        if (stripPatched)
                        {
                            UpdateIncrementalPreviewStrip(strip);
                        }
                    }

                    idx--;
                }
            }
            finally
            {
                if (currLock != null)
                {
                    currBitmap.UnlockBits(currLock);
                }
            }

            // 2. Forward patch: previous unoccluded frames clean top/mid overlays on the newly appended strip
            //    (checks prevBitmap first, then walks back up to 8 earlier uncompacted overlapping strips for small deceleration steps)
            CanvasStrip newStrip = _strips[lastStripIdx];
            int newStart = newStrip.GlobalStart;
            int newEnd = newStrip.GlobalStart + newStrip.Length;
            if (newStart < newEnd && newStrip.Bitmap != null)
            {
                int cLocalP0 = newStart - currGlobalOffset;
                int cLocalP1 = newEnd - currGlobalOffset;
                int bpStart = Math.Max(0, cLocalP0 / bSize);
                int bpEnd = Math.Min(sMap.GridP - 1, Math.Max(bpStart, (cLocalP1 - 1) / bSize));
                int newBmpPrimary = isVert ? newStrip.Bitmap.Height : newStrip.Bitmap.Width;

                BitmapData newLock = null;
                List<Bitmap> lockedSrcBmps = null;
                List<BitmapData> lockedSrcDatas = null;

                try
                {
                    for (int bpC = bpStart; bpC <= bpEnd; bpC++)
                    {
                        if (sMap.PrimaryOverlayCount[bpC] == 0) continue;
                        int gP0 = Math.Max(newStart, currGlobalOffset + bpC * bSize);
                        int gP1 = Math.Min(newEnd, currGlobalOffset + (bpC + 1) * bSize);
                        int patchP = gP1 - gP0;
                        if (patchP <= 0) continue;

                        int dstP = newStrip.SrcOffset + (gP0 - newStrip.GlobalStart);
                        if (dstP < 0 || dstP + patchP > newBmpPrimary) continue;

                        for (int bc = 0; bc < sMap.GridC; bc++)
                        {
                            if (!sMap.IsEffectiveOverlay(bpC, bc)) continue;

                            // Find the most recent prior frame that observed [gP0..gP1) cleanly without overlay occlusion
                            Bitmap cleanSrcBmp = null;
                            int cleanSrcP0 = 0;

                            int prevP0 = gP0 - prevGlobalOffset;
                            int prevP1 = gP1 - prevGlobalOffset;
                            if (prevBitmap != null && prevP0 >= 0 && prevP1 <= primaryLen &&
                                sMap.IsPrimarySpanClean(prevP0, prevP1, bc))
                            {
                                cleanSrcBmp = prevBitmap;
                                cleanSrcP0 = prevP0;
                            }
                            else
                            {
                                int sIdx = lastStripIdx - 1;
                                int stepsBack = 0;
                                while (sIdx >= 0 && stepsBack < 8)
                                {
                                    CanvasStrip st = _strips[sIdx];
                                    if (st.Bitmap != null)
                                    {
                                        int stBmpPrimary = isVert ? st.Bitmap.Height : st.Bitmap.Width;
                                        if (stBmpPrimary == primaryLen)
                                        {
                                            int p0 = gP0 - st.FrameGlobalOffset;
                                            int p1 = gP1 - st.FrameGlobalOffset;
                                            if (p0 >= 0 && p1 <= primaryLen && sMap.IsPrimarySpanClean(p0, p1, bc))
                                            {
                                                cleanSrcBmp = st.Bitmap;
                                                cleanSrcP0 = p0;
                                                break;
                                            }
                                            if (st.FrameGlobalOffset + primaryLen <= gP0) break;
                                        }
                                    }
                                    sIdx--;
                                    stepsBack++;
                                }
                            }

                            if (cleanSrcBmp == null) continue;

                            int c0 = bc * bSize;
                            int c1 = Math.Min(crossLen, c0 + bSize);
                            int patchC = c1 - c0;
                            if (patchC <= 0) continue;

                            if (newLock == null)
                            {
                                newLock = newStrip.Bitmap.LockBits(
                                    new Rectangle(0, 0, newStrip.Bitmap.Width, newStrip.Bitmap.Height),
                                    ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                            }

                            BitmapData srcLock = null;
                            if (lockedSrcBmps != null)
                            {
                                for (int li = 0; li < lockedSrcBmps.Count; li++)
                                {
                                    if (ReferenceEquals(lockedSrcBmps[li], cleanSrcBmp))
                                    {
                                        srcLock = lockedSrcDatas[li];
                                        break;
                                    }
                                }
                            }
                            if (srcLock == null)
                            {
                                srcLock = cleanSrcBmp.LockBits(
                                    new Rectangle(0, 0, cleanSrcBmp.Width, cleanSrcBmp.Height),
                                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                                if (lockedSrcBmps == null)
                                {
                                    lockedSrcBmps = new List<Bitmap>(4);
                                    lockedSrcDatas = new List<BitmapData>(4);
                                }
                                lockedSrcBmps.Add(cleanSrcBmp);
                                lockedSrcDatas.Add(srcLock);
                            }

                            if (isVert)
                            {
                                CopyRectPixelsLocked(
                                    (byte*)srcLock.Scan0, srcLock.Stride, c0, cleanSrcP0,
                                    (byte*)newLock.Scan0, newLock.Stride, c0, dstP,
                                    patchC, patchP);
                            }
                            else
                            {
                                CopyRectPixelsLocked(
                                    (byte*)srcLock.Scan0, srcLock.Stride, cleanSrcP0, c0,
                                    (byte*)newLock.Scan0, newLock.Stride, dstP, c0,
                                    patchP, patchC);
                            }
                        }
                    }
                }
                finally
                {
                    if (lockedSrcBmps != null)
                    {
                        for (int li = 0; li < lockedSrcBmps.Count; li++)
                        {
                            lockedSrcBmps[li].UnlockBits(lockedSrcDatas[li]);
                        }
                    }
                    if (newLock != null)
                    {
                        newStrip.Bitmap.UnlockBits(newLock);
                    }
                }
            }
        }

        /// <summary>
        /// Crops finalized strips that have scrolled completely past the current viewport down to only
        /// their visible slice so long high-DPI captures use ~10x less RAM while preserving 2D back-patching &amp; undo.
        /// </summary>
        private void CompactFinalizedStrips(int currentGlobalOffset)
        {
            if (_strips.Count < 4) return;
            int idx = _strips.Count - 3;
            int inspected = 0;
            bool isVert = (_direction == ScrollDirection.Vertical);

            while (idx >= 0 && inspected < 8)
            {
                inspected++;
                CanvasStrip strip = _strips[idx];
                // Only compact once current viewport has completely scrolled past this strip
                if (strip.GlobalStart + strip.Length > currentGlobalOffset || strip.Bitmap == null)
                {
                    idx--;
                    continue;
                }

                int neededLen = strip.Length;
                foreach (HistorySnapshot snap in _undoStack)
                {
                    if (snap.StripCountBefore - 1 == idx && snap.LastStripLengthBefore > neededLen)
                    {
                        neededLen = snap.LastStripLengthBefore;
                    }
                }
                if (neededLen <= 0)
                {
                    idx--;
                    continue;
                }

                int bmpPrimary = isVert ? strip.Bitmap.Height : strip.Bitmap.Width;
                if (bmpPrimary > neededLen + 48 && neededLen < (_primaryFrameDimension * 2) / 3)
                {
                    int safeLen = Math.Min(neededLen, bmpPrimary - strip.SrcOffset);
                    if (safeLen > 0)
                    {
                        Bitmap cropped = CropStripBitmap(strip.Bitmap, _direction, strip.SrcOffset, safeLen);
                        strip.Bitmap.Dispose();
                        strip.Bitmap = cropped;
                        strip.SrcOffset = 0;
                        _strips[idx] = strip;
                    }
                }
                idx--;
            }
        }

        private static unsafe Bitmap CloneBitmapFast(Bitmap src)
        {
            int w = src.Width;
            int h = src.Height;
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            CopyBitmapRegionFast(src, new Rectangle(0, 0, w, h), dst);
            return dst;
        }

        private static unsafe Bitmap CropStripBitmap(Bitmap frame, ScrollDirection direction, int srcOffset, int copyLen)
        {
            Rectangle srcRect = (direction == ScrollDirection.Vertical)
                ? new Rectangle(0, srcOffset, frame.Width, copyLen)
                : new Rectangle(srcOffset, 0, copyLen, frame.Height);
            Bitmap dst = new Bitmap(srcRect.Width, srcRect.Height, PixelFormat.Format32bppArgb);
            CopyBitmapRegionFast(frame, srcRect, dst);
            return dst;
        }

        private static unsafe void CopyBitmapRegionFast(Bitmap src, Rectangle srcRect, Bitmap dst)
        {
            BitmapData sData = src.LockBits(srcRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dData = dst.LockBits(new Rectangle(0, 0, srcRect.Width, srcRect.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* sBase = (byte*)sData.Scan0;
                byte* dBase = (byte*)dData.Scan0;
                int sStride = sData.Stride;
                int dStride = dData.Stride;
                int w = srcRect.Width;
                int h = srcRect.Height;
                int qwords = w >> 1;
                bool hasOdd = (w & 1) != 0;

                for (int y = 0; y < h; y++)
                {
                    ulong* sRow = (ulong*)(sBase + y * sStride);
                    ulong* dRow = (ulong*)(dBase + y * dStride);
                    for (int q = 0; q < qwords; q++)
                    {
                        dRow[q] = sRow[q];
                    }
                    if (hasOdd)
                    {
                        ((uint*)dRow)[w - 1] = ((uint*)sRow)[w - 1];
                    }
                }
            }
            finally
            {
                dst.UnlockBits(dData);
                src.UnlockBits(sData);
            }
        }

        private static bool HasFrameMoved(NormalizedFrame prev, NormalizedFrame curr, out double zeroDiff)
        {
            int start = prev.PrimaryLen / 12;
            int end = (prev.PrimaryLen * 11) / 12;
            double sum = 0.0;
            int count = 0;
            int movedSlices = 0;

            byte[] lumaAllA = prev.LumaSamples;
            byte[] lumaAllB = curr.LumaSamples;
            byte[] peakAllA = prev.PeakContrast;
            byte[] peakAllB = curr.PeakContrast;
            byte[] gradAllA = prev.ScrollGrad;
            byte[] gradAllB = curr.ScrollGrad;

            for (int s = start; s < end; s++)
            {
                double d = SliceDifference(prev, s, curr, s, null);
                sum += d;
                count++;

                if (d > 1.1)
                {
                    movedSlices++;
                    continue;
                }

                // Also check if a localized cross-axis sub-band moved (e.g., header-only or single-row table)
                int rowOff = s << SAMPLE_SHIFT;
                int changedBins = 0;
                for (int k = 2; k < SAMPLE_COUNT - 3; k++)
                {
                    int idx = rowOff + k;
                    int lA = lumaAllA[idx];
                    int lB = lumaAllB[idx];
                    int rawDl = Math.Abs(lA - lB);
                    int dl = (lA > 236 && lB > 236) ? Math.Max(0, rawDl - 10) : Math.Max(0, rawDl - 3);
                    int dp = Math.Max(0, Math.Abs(peakAllA[idx] - peakAllB[idx]) - 9);
                    int dg = Math.Abs(gradAllA[idx] - gradAllB[idx]);
                    int binDiff = dl + dp + dg;
                    if (binDiff > 11 || dg > 9)
                    {
                        changedBins++;
                        if (changedBins >= 2 || binDiff > 22 || dg > 16)
                        {
                            movedSlices++;
                            break;
                        }
                    }
                }
            }

            zeroDiff = count > 0 ? sum / count : 0.0;
            return zeroDiff >= 1.1 || movedSlices >= 5;
        }

        /// <summary>
        /// Identifies which cross-axis bins [0..SAMPLE_COUNT-1] actually changed between prev and curr.
        /// This isolates the scrolling table body and header from static top toolbars (e.g. "+ 添加行 / 删除"),
        /// static bottom summary rows ("合计:"), and opposite-moving scrollbar thumbs.
        /// </summary>
        private static bool[] BuildActiveCrossBinMask(
            NormalizedFrame prev, NormalizedFrame curr, int startSlice, int endSlice, bool[] runningMask, out bool foundActiveBins)
        {
            int span = Math.Max(1, endSlice - startSlice);
            int[] changedSliceCount = new int[SAMPLE_COUNT];
            int[] edgesPrev = new int[SAMPLE_COUNT];
            int[] edgesCurr = new int[SAMPLE_COUNT];

            byte[] lumaAllA = prev.LumaSamples;
            byte[] lumaAllB = curr.LumaSamples;
            byte[] peakAllA = prev.PeakContrast;
            byte[] peakAllB = curr.PeakContrast;
            byte[] gradAllA = prev.ScrollGrad;
            byte[] gradAllB = curr.ScrollGrad;

            for (int s = startSlice; s < endSlice; s++)
            {
                int rowOff = s << SAMPLE_SHIFT;
                for (int k = 1; k < SAMPLE_COUNT - 2; k++)
                {
                    int idx = rowOff + k;
                    int gA = gradAllA[idx];
                    int gB = gradAllB[idx];
                    if (gA >= 6) edgesPrev[k]++;
                    if (gB >= 6) edgesCurr[k]++;

                    int lA = lumaAllA[idx];
                    int lB = lumaAllB[idx];
                    int rawDl = Math.Abs(lA - lB);
                    int dl = (lA > 236 && lB > 236) ? Math.Max(0, rawDl - 10) : Math.Max(0, rawDl - 3);
                    int dp = Math.Max(0, Math.Abs(peakAllA[idx] - peakAllB[idx]) - 9);
                    int dg = Math.Abs(gA - gB);
                    int diff = dl + dp + dg;
                    if (diff > 7)
                    {
                        changedSliceCount[k]++;
                    }
                }
            }

            int[] minEdges = new int[SAMPLE_COUNT];
            int peakEdges = 0;
            for (int k = 1; k < SAMPLE_COUNT - 2; k++)
            {
                minEdges[k] = Math.Min(edgesPrev[k], edgesCurr[k]);
                if (minEdges[k] > peakEdges) peakEdges = minEdges[k];
            }

            int threshold = Math.Max(3, span / 60);
            int minEdgeReq = Math.Max(5, peakEdges / 11);
            bool[] rawMask = new bool[SAMPLE_COUNT];
            int activeCount = 0;

            for (int k = 1; k < SAMPLE_COUNT - 2; k++)
            {
                // Require minEdges[k] >= minEdgeReq to isolate true text/feature rows and reject 2-edge scrollbar thumbs
                if (changedSliceCount[k] >= threshold && minEdges[k] >= minEdgeReq)
                {
                    rawMask[k] = true;
                    activeCount++;
                }
            }

            foundActiveBins = activeCount >= 1;

            if (!foundActiveBins && runningMask == null)
            {
                bool[] all = new bool[SAMPLE_COUNT];
                for (int k = 1; k < SAMPLE_COUNT - 3; k++) all[k] = true;
                return all;
            }

            // Dilate by 1 bin into neighbors that also have genuine scroll-axis edges (never into scrollbar thumbs)
            bool[] dilated = new bool[SAMPLE_COUNT];
            for (int k = 1; k < SAMPLE_COUNT - 2; k++)
            {
                if (rawMask[k] ||
                    (minEdges[k] >= 5 && ((k > 1 && rawMask[k - 1]) || (k + 1 < SAMPLE_COUNT - 2 && rawMask[k + 1]))))
                {
                    dilated[k] = true;
                }
                else if (runningMask != null && runningMask[k] && minEdges[k] >= 1)
                {
                    dilated[k] = true;
                }
            }

            int finalCount = 0;
            for (int k = 0; k < SAMPLE_COUNT; k++)
            {
                if (dilated[k]) finalCount++;
            }

            if (finalCount == 0 && runningMask != null)
            {
                return (bool[])runningMask.Clone();
            }

            return dilated;
        }

        private static int FindCleanSeamSlice(
            NormalizedFrame prev, NormalizedFrame curr,
            int activeStart, int activeEnd, int delta, bool[] crossMask,
            int pxScale = 1, ViewportStaticMap staticMap = null)
        {
            int scale = Math.Max(1, pxScale);
            int overlapStartInPrev = activeStart + delta;
            int safeRightLimit = prev.PrimaryLen - (prev.PrimaryLen >= 200 * scale ? 24 * scale : 6 * scale);
            int maxCut = (safeRightLimit > overlapStartInPrev + 8 * scale) ? Math.Min(activeEnd, safeRightLimit) : activeEnd;

            int searchWindow = Math.Min(80 * scale, (maxCut - overlapStartInPrev) / 2);
            if (searchWindow <= 2) return maxCut;

            int searchStart = Math.Max(overlapStartInPrev + 4 * scale, maxCut - searchWindow);
            int bestSlice = maxCut - 1;
            double bestSeamCost = double.MaxValue;
            ViewportStaticMap ovMap = (staticMap != null && staticMap.HasConfirmedOverlays) ? staticMap : null;

            for (int sPrev = searchStart; sPrev < maxCut; sPrev++)
            {
                int sCurr = sPrev - delta;
                if (sCurr < activeStart || sCurr >= curr.PrimaryLen) continue;

                double diff = SliceDifference(prev, sPrev, curr, sCurr, crossMask);
                double gradPenalty = (prev.EdgeEnergy[sPrev] + curr.EdgeEnergy[sCurr]) * 0.45;
                double textPenalty = (prev.TextComplexity[sPrev] + curr.TextComplexity[sCurr]) * 0.35;

                double overlayPenalty = 0.0;
                if (ovMap != null)
                {
                    int bpP = Math.Min(ovMap.GridP - 1, sPrev / ovMap.BlockSize);
                    int bpC = Math.Min(ovMap.GridP - 1, sCurr / ovMap.BlockSize);
                    int ovHits = ovMap.PrimaryOverlayCount[bpP] + ovMap.PrimaryOverlayCount[bpC];
                    if (ovHits > 0)
                    {
                        overlayPenalty = 40.0 * ovHits;
                    }
                }

                double seamCost = diff * 2.0 + gradPenalty + textPenalty + overlayPenalty;
                if (seamCost < bestSeamCost)
                {
                    bestSeamCost = seamCost;
                    bestSlice = sPrev;
                }
            }

            return bestSlice;
        }

        private void TrimStripsBeyond(int confirmedEnd)
        {
            for (int i = _strips.Count - 1; i >= 0; i--)
            {
                CanvasStrip strip = _strips[i];
                int stripEnd = strip.GlobalStart + strip.Length;
                if (strip.GlobalStart >= confirmedEnd)
                {
                    strip.Bitmap.Dispose();
                    _strips.RemoveAt(i);
                }
                else if (stripEnd > confirmedEnd)
                {
                    strip.Length = confirmedEnd - strip.GlobalStart;
                    _strips[i] = strip;
                }
                else
                {
                    break;
                }
            }
        }

        private void EnsurePreviewCanvasCapacity(int requiredScaledLen)
        {
            if (_crossDimension <= 0) return;

            if (_previewCanvas == null)
            {
                _previewScale = Math.Min(1.0, (double)PREVIEW_MAX_CROSS / _crossDimension);
                _previewCrossDim = Math.Max(1, (int)Math.Round(_crossDimension * _previewScale));
                int initLen = Math.Max(512, NextPow2(requiredScaledLen + 256));
                if (initLen > PREVIEW_MAX_LENGTH) initLen = PREVIEW_MAX_LENGTH;
                _previewAllocLen = initLen;
                int bmpW = _direction == ScrollDirection.Vertical ? _previewCrossDim : _previewAllocLen;
                int bmpH = _direction == ScrollDirection.Vertical ? _previewAllocLen : _previewCrossDim;
                _previewCanvas = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb);
                return;
            }

            if (requiredScaledLen <= _previewAllocLen) return;

            if (requiredScaledLen <= PREVIEW_MAX_LENGTH)
            {
                int newLen = Math.Min(PREVIEW_MAX_LENGTH, Math.Max(requiredScaledLen + 256, _previewAllocLen * 2));
                int bmpW = _direction == ScrollDirection.Vertical ? _previewCrossDim : newLen;
                int bmpH = _direction == ScrollDirection.Vertical ? newLen : _previewCrossDim;
                Bitmap grown = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(grown))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(_previewCanvas, 0, 0);
                }
                _previewCanvas.Dispose();
                _previewCanvas = grown;
                _previewAllocLen = newLen;
            }
            else
            {
                // Extreme aspect ratio (> PREVIEW_MAX_LENGTH at current scale): shrink scale by 2x and compact
                _previewScale *= 0.5;
                int newCross = Math.Max(1, (int)Math.Round(_crossDimension * _previewScale));
                int oldUsed = _previewAllocLen;
                int newUsed = Math.Max(1, oldUsed / 2);
                int newAlloc = Math.Min(PREVIEW_MAX_LENGTH, Math.Max(512, NextPow2(Math.Max(newUsed + 256, (int)Math.Ceiling(_totalCanvasLength * _previewScale) + 256))));
                int bmpW = _direction == ScrollDirection.Vertical ? newCross : newAlloc;
                int bmpH = _direction == ScrollDirection.Vertical ? newAlloc : newCross;
                Bitmap shrunk = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(shrunk))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    Rectangle dstR = _direction == ScrollDirection.Vertical
                        ? new Rectangle(0, 0, newCross, newUsed)
                        : new Rectangle(0, 0, newUsed, newCross);
                    Rectangle srcR = _direction == ScrollDirection.Vertical
                        ? new Rectangle(0, 0, _previewCrossDim, oldUsed)
                        : new Rectangle(0, 0, oldUsed, _previewCrossDim);
                    g.DrawImage(_previewCanvas, dstR, srcR, GraphicsUnit.Pixel);
                }
                _previewCanvas.Dispose();
                _previewCanvas = shrunk;
                _previewCrossDim = newCross;
                _previewAllocLen = newAlloc;
            }
        }

        private void UpdateIncrementalPreviewStrip(CanvasStrip s)
        {
            if (s.Length <= 0 || s.Bitmap == null || _crossDimension <= 0) return;
            if (_previewDirty) return; // Will rebuild lazily on next preview render

            if (_previewCanvas == null)
            {
                double initScale = Math.Min(1.0, (double)PREVIEW_MAX_CROSS / _crossDimension);
                EnsurePreviewCanvasCapacity((int)Math.Ceiling((s.GlobalStart + s.Length) * initScale) + 4);
            }
            else
            {
                int reqLen = (int)Math.Ceiling((s.GlobalStart + s.Length) * _previewScale) + 4;
                if (reqLen > _previewAllocLen)
                {
                    EnsurePreviewCanvasCapacity(reqLen);
                }
            }

            if (_previewCanvas == null) return;

            using (Graphics g = Graphics.FromImage(_previewCanvas))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.Bilinear;
                DrawStripScaledToPreview(g, s);
            }
        }

        private void DrawStripScaledToPreview(Graphics g, CanvasStrip s)
        {
            if (_direction == ScrollDirection.Vertical)
            {
                int dy0 = (int)Math.Round(s.GlobalStart * _previewScale);
                int dy1 = (int)Math.Round((s.GlobalStart + s.Length) * _previewScale);
                if (dy0 >= _previewAllocLen) return;
                if (dy1 > _previewAllocLen) dy1 = _previewAllocLen;
                int dh = Math.Max(1, dy1 - dy0);
                Rectangle destRect = new Rectangle(0, dy0, _previewCrossDim, dh);
                Rectangle srcRect = new Rectangle(0, s.SrcOffset, _crossDimension, s.Length);
                g.DrawImage(s.Bitmap, destRect, srcRect, GraphicsUnit.Pixel);
            }
            else
            {
                int dx0 = (int)Math.Round(s.GlobalStart * _previewScale);
                int dx1 = (int)Math.Round((s.GlobalStart + s.Length) * _previewScale);
                if (dx0 >= _previewAllocLen) return;
                if (dx1 > _previewAllocLen) dx1 = _previewAllocLen;
                int dw = Math.Max(1, dx1 - dx0);
                Rectangle destRect = new Rectangle(dx0, 0, dw, _previewCrossDim);
                Rectangle srcRect = new Rectangle(s.SrcOffset, 0, s.Length, _crossDimension);
                g.DrawImage(s.Bitmap, destRect, srcRect, GraphicsUnit.Pixel);
            }
        }

        private void RebuildPreviewCanvasFromStrips()
        {
            DisposePreviewCanvas();
            if (_strips.Count == 0 || _crossDimension <= 0 || _totalCanvasLength <= 0) return;

            double scale = Math.Min(1.0, (double)PREVIEW_MAX_CROSS / _crossDimension);
            while (_totalCanvasLength * scale > PREVIEW_MAX_LENGTH && scale > 0.01)
            {
                scale *= 0.5;
            }
            _previewScale = scale;
            _previewCrossDim = Math.Max(1, (int)Math.Round(_crossDimension * _previewScale));
            _previewAllocLen = Math.Min(PREVIEW_MAX_LENGTH, Math.Max(512, NextPow2((int)Math.Ceiling(_totalCanvasLength * _previewScale) + 128)));
            int bmpW = _direction == ScrollDirection.Vertical ? _previewCrossDim : _previewAllocLen;
            int bmpH = _direction == ScrollDirection.Vertical ? _previewAllocLen : _previewCrossDim;
            _previewCanvas = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb);

            using (Graphics g = Graphics.FromImage(_previewCanvas))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.Bilinear;
                for (int i = 0; i < _strips.Count; i++)
                {
                    if (_strips[i].Length > 0 && _strips[i].Bitmap != null)
                    {
                        DrawStripScaledToPreview(g, _strips[i]);
                    }
                }
            }
            _previewDirty = false;
        }

        private static int NextPow2(int v)
        {
            int p = 1;
            while (p < v && p < (1 << 20)) p <<= 1;
            return p;
        }

        public Bitmap RenderStitchedBitmap()
        {
            if (_strips.Count == 0) return null;

            int width = _direction == ScrollDirection.Vertical ? _crossDimension : _totalCanvasLength;
            int height = _direction == ScrollDirection.Vertical ? _totalCanvasLength : _crossDimension;

            Bitmap result = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                for (int i = 0; i < _strips.Count; i++)
                {
                    CanvasStrip s = _strips[i];
                    if (s.Length <= 0) continue;

                    if (_direction == ScrollDirection.Vertical)
                    {
                        Rectangle destRect = new Rectangle(0, s.GlobalStart, _crossDimension, s.Length);
                        Rectangle srcRect = new Rectangle(0, s.SrcOffset, _crossDimension, s.Length);
                        g.DrawImage(s.Bitmap, destRect, srcRect, GraphicsUnit.Pixel);
                    }
                    else
                    {
                        Rectangle destRect = new Rectangle(s.GlobalStart, 0, s.Length, _crossDimension);
                        Rectangle srcRect = new Rectangle(s.SrcOffset, 0, s.Length, _crossDimension);
                        g.DrawImage(s.Bitmap, destRect, srcRect, GraphicsUnit.Pixel);
                    }
                }
            }
            return result;
        }

        public Bitmap RenderPreviewThumbnail(int boxW, int boxH)
        {
            if (_strips.Count == 0 || boxW <= 20 || boxH <= 20) return null;

            if (_previewDirty || _previewCanvas == null)
            {
                RebuildPreviewCanvasFromStrips();
            }

            int fullW = _direction == ScrollDirection.Vertical ? _crossDimension : _totalCanvasLength;
            int fullH = _direction == ScrollDirection.Vertical ? _totalCanvasLength : _crossDimension;

            double scale = Math.Min(1.0, Math.Min((double)boxW / fullW, (double)boxH / fullH));
            int thumbW = Math.Max(1, (int)Math.Round(fullW * scale));
            int thumbH = Math.Max(1, (int)Math.Round(fullH * scale));

            Bitmap thumb = new Bitmap(thumbW, thumbH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(thumb))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.Bilinear;
                if (_previewCanvas != null)
                {
                    int usedLen = Math.Max(1, Math.Min(_previewAllocLen, (int)Math.Round(_totalCanvasLength * _previewScale)));
                    Rectangle srcRect = _direction == ScrollDirection.Vertical
                        ? new Rectangle(0, 0, _previewCrossDim, usedLen)
                        : new Rectangle(0, 0, usedLen, _previewCrossDim);
                    g.DrawImage(_previewCanvas, new Rectangle(0, 0, thumbW, thumbH), srcRect, GraphicsUnit.Pixel);
                }
                else
                {
                    DrawScaledCanvas(g, 0, 0, thumbW, thumbH, scale);
                }
            }
            return thumb;
        }

        private void DrawScaledCanvas(Graphics g, int offsetX, int offsetY, int thumbW, int thumbH, double scale)
        {
            for (int i = 0; i < _strips.Count; i++)
            {
                CanvasStrip s = _strips[i];
                if (s.Length <= 0) continue;

                if (_direction == ScrollDirection.Vertical)
                {
                    int dy0 = offsetY + (int)Math.Round(s.GlobalStart * scale);
                    int dy1 = offsetY + (int)Math.Round((s.GlobalStart + s.Length) * scale);
                    int dh = Math.Max(1, dy1 - dy0);
                    Rectangle destRect = new Rectangle(offsetX, dy0, thumbW, dh);
                    Rectangle srcRect = new Rectangle(0, s.SrcOffset, _crossDimension, s.Length);
                    g.DrawImage(s.Bitmap, destRect, srcRect, GraphicsUnit.Pixel);
                }
                else
                {
                    int dx0 = offsetX + (int)Math.Round(s.GlobalStart * scale);
                    int dx1 = offsetX + (int)Math.Round((s.GlobalStart + s.Length) * scale);
                    int dw = Math.Max(1, dx1 - dx0);
                    Rectangle destRect = new Rectangle(dx0, offsetY, dw, thumbH);
                    Rectangle srcRect = new Rectangle(s.SrcOffset, 0, s.Length, _crossDimension);
                    g.DrawImage(s.Bitmap, destRect, srcRect, GraphicsUnit.Pixel);
                }
            }
        }

        private static int MaxActiveBinDiff(NormalizedFrame prev, int sa, NormalizedFrame curr, int sb, bool[] crossMask)
        {
            int offA = sa << SAMPLE_SHIFT;
            int offB = sb << SAMPLE_SHIFT;
            byte[] lA = prev.LumaSamples;
            byte[] lB = curr.LumaSamples;
            byte[] pA = prev.PeakContrast;
            byte[] pB = curr.PeakContrast;
            byte[] gA = prev.ScrollGrad;
            byte[] gB = curr.ScrollGrad;

            int maxDiff = 0;
            for (int k = 1; k < SAMPLE_COUNT - 2; k++)
            {
                if (crossMask != null && !crossMask[k]) continue;
                int ia = offA + k;
                int ib = offB + k;
                int rawDl = Math.Abs(lA[ia] - lB[ib]);
                int dl = (lA[ia] > 236 && lB[ib] > 236) ? Math.Max(0, rawDl - 10) : Math.Max(0, rawDl - 3);
                int dp = Math.Max(0, Math.Abs(pA[ia] - pB[ib]) - 8);
                int dg = Math.Abs(gA[ia] - gB[ib]);
                int binDiff = dl + dp + dg;
                if (binDiff > maxDiff) maxDiff = binDiff;
            }
            return maxDiff;
        }

        private static int DetectStickyHeadStrict(NormalizedFrame prev, NormalizedFrame curr, int maxHead, bool[] crossMask, int pxScale = 1)
        {
            if (maxHead <= 0) return 0;
            int scale = Math.Max(1, pxScale);
            bool[] sliceMovedArr = new bool[maxHead];
            bool[] statTextArr = new bool[maxHead];
            int totalStatCount = 0;
            int totalStatTextSlices = 0;
            int lastStatTextClusterSlice = 0;

            for (int s = 0; s < maxHead; s++)
            {
                double diff = SliceDifference(prev, s, curr, s, crossMask);
                int maxBinDiff = MaxActiveBinDiff(prev, s, curr, s, crossMask);
                bool sliceMoved = (maxBinDiff >= 18 && diff > 1.8) || (diff > 3.4);
                sliceMovedArr[s] = sliceMoved;

                if (!sliceMoved)
                {
                    totalStatCount++;
                    if (prev.TextComplexity[s] >= 2 && curr.TextComplexity[s] >= 2)
                    {
                        statTextArr[s] = true;
                        totalStatTextSlices++;

                        int recentText = 0;
                        int jStart = Math.Max(0, s - (24 * scale - 1));
                        for (int j = jStart; j <= s; j++)
                        {
                            if (statTextArr[j]) recentText++;
                        }
                        if (recentText >= 5 * scale && totalStatCount * 100 >= (s + 1) * 72)
                        {
                            lastStatTextClusterSlice = s + 1;
                        }
                    }
                }
            }

            int lastTransitionSlice = lastStatTextClusterSlice;
            int stationaryTextSlices = totalStatTextSlices;
            int startScan = (lastStatTextClusterSlice >= 24 * scale) ? Math.Max(0, lastStatTextClusterSlice - 4 * scale) : 0;

            int movingBurstCount = 0;
            int gapSlices = 0;
            int firstMovingSlice = -1;

            for (int s = startScan; s < maxHead; s++)
            {
                if (!sliceMovedArr[s])
                {
                    if (movingBurstCount > 0)
                    {
                        gapSlices++;
                        if (gapSlices > 3 * scale)
                        {
                            movingBurstCount = 0;
                            gapSlices = 0;
                            firstMovingSlice = -1;
                        }
                    }

                    if (movingBurstCount == 0)
                    {
                        if ((prev.EdgeEnergy[s] >= 2 && curr.EdgeEnergy[s] >= 2) ||
                            (stationaryTextSlices >= 6 * scale && prev.EdgeEnergy[s] >= 1 && curr.EdgeEnergy[s] >= 1))
                        {
                            lastTransitionSlice = Math.Max(lastTransitionSlice, s + 1);
                        }
                    }
                }
                else
                {
                    if (firstMovingSlice < 0) firstMovingSlice = s;
                    movingBurstCount++;
                    gapSlices = 0;

                    if (movingBurstCount >= 6 * scale)
                    {
                        int moveStart = firstMovingSlice;
                        if (stationaryTextSlices >= 8 * scale && moveStart >= 32 * scale && moveStart - lastTransitionSlice <= 24 * scale)
                        {
                            lastTransitionSlice = Math.Max(lastTransitionSlice, moveStart - 2 * scale);
                        }
                        else if (stationaryTextSlices >= 8 * scale && lastTransitionSlice == lastStatTextClusterSlice && moveStart > lastTransitionSlice)
                        {
                            lastTransitionSlice = Math.Min(moveStart - 2 * scale, lastStatTextClusterSlice + 18 * scale);
                        }
                        else if (moveStart >= 12 * scale && SliceMeanLumaDifference(prev, 0, moveStart - 1) < 1.5 &&
                                 Math.Abs(SliceMeanLuma(prev, moveStart / 2) - SliceMeanLuma(prev, Math.Min(prev.PrimaryLen - 1, moveStart + 20 * scale))) > 12.0)
                        {
                            lastTransitionSlice = moveStart;
                        }
                        break;
                    }
                }
            }

            return lastTransitionSlice >= 8 * scale ? lastTransitionSlice : 0;
        }

        private static int DetectStickyTailStrict(NormalizedFrame prev, NormalizedFrame curr, int maxTail, bool[] crossMask, int pxScale = 1)
        {
            int scale = Math.Max(1, pxScale);
            int len = prev.PrimaryLen;
            int lastTransitionTail = 0;
            int stationaryTextSlices = 0;

            for (int i = 0; i < maxTail; i++)
            {
                int s = len - 1 - i;
                double diff = SliceDifference(prev, s, curr, s, crossMask);
                if (diff <= 1.8)
                {
                    if (prev.TextComplexity[s] >= 2 && curr.TextComplexity[s] >= 2)
                    {
                        stationaryTextSlices++;
                    }
                    if (prev.EdgeEnergy[s] >= 2 && curr.EdgeEnergy[s] >= 2 && (i < 22 * scale || stationaryTextSlices >= 4 * scale))
                    {
                        lastTransitionTail = i + 1;
                    }
                }
                else
                {
                    if (i >= 10 * scale && SliceMeanLumaDifference(prev, len - 1, s + 1) < 1.5 &&
                        Math.Abs(SliceMeanLuma(prev, len - 1 - i / 2) - SliceMeanLuma(prev, Math.Max(0, s - 20 * scale))) > 12.0)
                    {
                        lastTransitionTail = i;
                    }
                    break;
                }
            }

            return lastTransitionTail >= 8 * scale ? lastTransitionTail : 0;
        }

        private static double SliceMeanLuma(NormalizedFrame f, int s)
        {
            byte[] luma = f.LumaSamples;
            int off = s << SAMPLE_SHIFT;
            int sum = 0;
            for (int i = 0; i < SAMPLE_COUNT; i++) sum += luma[off + i];
            return (double)sum / SAMPLE_COUNT;
        }

        private static double SliceMeanLumaDifference(NormalizedFrame f, int s1, int s2)
        {
            return Math.Abs(SliceMeanLuma(f, s1) - SliceMeanLuma(f, s2));
        }

        private static int FindActiveMaskMidpoint(bool[] crossMask)
        {
            if (crossMask == null) return SAMPLE_COUNT / 2;
            int first = -1;
            int last = -1;
            for (int k = 0; k < SAMPLE_COUNT; k++)
            {
                if (crossMask[k])
                {
                    if (first < 0) first = k;
                    last = k;
                }
            }
            return (first >= 0 && last > first + 3) ? ((first + last) / 2) : (SAMPLE_COUNT / 2);
        }

        private static void BuildCompactActiveBins(bool[] crossMask, int midBin, out int[] band0Bins, out int[] band1Bins)
        {
            int c0 = 0, c1 = 0;
            for (int k = 0; k < SAMPLE_COUNT; k++)
            {
                if (crossMask != null && !crossMask[k]) continue;
                if (k <= midBin) c0++;
                else c1++;
            }
            band0Bins = new int[c0];
            band1Bins = new int[c1];
            int i0 = 0, i1 = 0;
            for (int k = 0; k < SAMPLE_COUNT; k++)
            {
                if (crossMask != null && !crossMask[k]) continue;
                if (k <= midBin) band0Bins[i0++] = k;
                else band1Bins[i1++] = k;
            }
        }

        private static void BuildCrossPixelRanges(
            bool[] crossMask, int midBin, int crossStart, int crossEnd, int activeCrossSpan,
            out PixelRange[] band0Ranges, out PixelRange[] band1Ranges)
        {
            List<PixelRange> r0 = new List<PixelRange>(4);
            List<PixelRange> r1 = new List<PixelRange>(4);

            int curBand = -1; // 0 = band0, 1 = band1, -1 = inactive
            int curStart = crossStart;

            for (int c = crossStart; c < crossEnd; c++)
            {
                int bin = ((c - crossStart) * SAMPLE_COUNT) / activeCrossSpan;
                bool active = (crossMask == null) || (bin >= 0 && bin < SAMPLE_COUNT && crossMask[bin]);
                int b = active ? (bin <= midBin ? 0 : 1) : -1;

                if (b != curBand)
                {
                    if (curBand == 0) r0.Add(new PixelRange { Start = curStart, End = c });
                    else if (curBand == 1) r1.Add(new PixelRange { Start = curStart, End = c });
                    curBand = b;
                    curStart = c;
                }
            }
            if (curBand == 0) r0.Add(new PixelRange { Start = curStart, End = crossEnd });
            else if (curBand == 1) r1.Add(new PixelRange { Start = curStart, End = crossEnd });

            band0Ranges = r0.ToArray();
            band1Ranges = r1.ToArray();
        }

        private static int[] CollectHashVotedDeltas(
            NormalizedFrame prev, NormalizedFrame curr,
            int activeStart, int activeEnd, int minDelta, int maxDelta, int meanTextComp, int maxVotesToReturn)
        {
            int activeLen = activeEnd - activeStart;
            if (activeLen < 32 || maxDelta < minDelta) return new int[0];

            // Open-addressed hash table mapping curr.RowHash[s] -> slice index s (first occurrence; duplicates mark -2)
            int cap = 1;
            while (cap < activeLen * 2) cap <<= 1;
            if (cap < 256) cap = 256;
            int mask = cap - 1;
            ulong[] keys = new ulong[cap];
            int[] vals = new int[cap]; // 0 = empty, >0 = sliceIndex + 1, -1 = ambiguous

            int textThresh = Math.Max(2, meanTextComp >> 1);
            ulong[] currHash = curr.RowHash;
            int[] currText = curr.TextComplexity;

            for (int s = activeStart; s < activeEnd; s++)
            {
                if (currText[s] < textThresh) continue;
                ulong h = currHash[s];
                if (h == 0) h = 1;
                int slot = (int)(h & (ulong)mask);
                while (true)
                {
                    ulong k = keys[slot];
                    if (k == 0)
                    {
                        keys[slot] = h;
                        vals[slot] = s + 1;
                        break;
                    }
                    if (k == h)
                    {
                        vals[slot] = -1; // ambiguous repeated slice
                        break;
                    }
                    slot = (slot + 1) & mask;
                }
            }

            int[] votes = new int[maxDelta + 1];
            ulong[] prevHash = prev.RowHash;
            int[] prevText = prev.TextComplexity;
            int maxVotes = 0;

            for (int sPrev = activeStart + minDelta; sPrev < activeEnd; sPrev++)
            {
                if (prevText[sPrev] < textThresh) continue;
                ulong h = prevHash[sPrev];
                if (h == 0) h = 1;
                int slot = (int)(h & (ulong)mask);
                while (true)
                {
                    ulong k = keys[slot];
                    if (k == 0) break;
                    if (k == h)
                    {
                        int v = vals[slot];
                        if (v > 0)
                        {
                            int d = sPrev - (v - 1);
                            if (d >= minDelta && d <= maxDelta)
                            {
                                int cnt = ++votes[d];
                                if (cnt > maxVotes) maxVotes = cnt;
                            }
                        }
                        break;
                    }
                    slot = (slot + 1) & mask;
                }
            }

            if (maxVotes < 3) return new int[0];

            int[] bestD = new int[maxVotesToReturn];
            int[] bestV = new int[maxVotesToReturn];
            for (int d = minDelta; d <= maxDelta; d++)
            {
                int v = votes[d];
                if (v < 3 || v <= bestV[maxVotesToReturn - 1]) continue;
                int pos = maxVotesToReturn - 1;
                while (pos > 0 && bestV[pos - 1] < v)
                {
                    bestV[pos] = bestV[pos - 1];
                    bestD[pos] = bestD[pos - 1];
                    pos--;
                }
                bestV[pos] = v;
                bestD[pos] = d;
            }

            int count = 0;
            for (int i = 0; i < maxVotesToReturn; i++)
            {
                if (bestD[i] >= minDelta) count++;
            }
            int[] res = new int[count];
            int idx = 0;
            for (int i = 0; i < maxVotesToReturn; i++)
            {
                if (bestD[i] >= minDelta) res[idx++] = bestD[i];
            }
            return res;
        }

        private static int[] BuildStage1CandidateDeltas(
            NormalizedFrame prev, NormalizedFrame curr,
            int activeStart, int activeEnd, int minDelta, int maxDelta,
            int meanEnergy, int meanTextComp, int[] band0Bins, int[] band1Bins)
        {
            int effectiveMax = Math.Min(maxDelta, activeEnd - activeStart - 28);
            if (effectiveMax < minDelta) return new int[0];

            int range = effectiveMax - minDelta + 1;
            // For small search ranges, evaluate every integer delta directly
            if (range <= 128 || (activeEnd - activeStart) < 160 || prev.CoarseLen < 40)
            {
                int[] all = new int[range];
                for (int i = 0; i < range; i++) all[i] = minDelta + i;
                return all;
            }

            // 1. Coarse 4x pyramid scan (parallelized for large search ranges)
            int cStart = activeStart / COARSE_FACTOR;
            int cEnd = Math.Min(prev.CoarseLen, activeEnd / COARSE_FACTOR);
            int cMin = Math.Max(1, minDelta / COARSE_FACTOR);
            int cMax = Math.Min((effectiveMax + COARSE_FACTOR - 1) / COARSE_FACTOR, cEnd - cStart - 6);
            int cCount = cMax - cMin + 1;
            if (cCount <= 0) return new int[0];

            double[] coarseCosts = new double[cCount];
            int meanCoarseEnergy = Math.Max(4, meanEnergy * COARSE_FACTOR);
            int meanCoarseText = Math.Max(4, meanTextComp * COARSE_FACTOR);

            if (cCount >= 48)
            {
                Parallel.For(0, cCount, ci =>
                {
                    coarseCosts[ci] = EvaluateCoarse4xCandidate(
                        prev, curr, cStart, cEnd, cMin + ci, meanCoarseEnergy, meanCoarseText, band0Bins, band1Bins);
                });
            }
            else
            {
                for (int ci = 0; ci < cCount; ci++)
                {
                    coarseCosts[ci] = EvaluateCoarse4xCandidate(
                        prev, curr, cStart, cEnd, cMin + ci, meanCoarseEnergy, meanCoarseText, band0Bins, band1Bins);
                }
            }

            const int COARSE_TOP = 16;
            int[] topCoarseD = new int[COARSE_TOP];
            double[] topCoarseC = new double[COARSE_TOP];
            for (int i = 0; i < COARSE_TOP; i++) topCoarseC[i] = double.MaxValue;

            for (int ci = 0; ci < cCount; ci++)
            {
                int cd = cMin + ci;
                double cost = coarseCosts[ci];

                if (cost < topCoarseC[COARSE_TOP - 1])
                {
                    bool updated = false;
                    for (int k = 0; k < COARSE_TOP; k++)
                    {
                        if (topCoarseD[k] > 0 && Math.Abs(topCoarseD[k] - cd) <= 1)
                        {
                            if (cost < topCoarseC[k])
                            {
                                topCoarseC[k] = cost;
                                topCoarseD[k] = cd;
                                SortTopK(topCoarseD, topCoarseC);
                            }
                            updated = true;
                            break;
                        }
                    }
                    if (!updated)
                    {
                        topCoarseC[COARSE_TOP - 1] = cost;
                        topCoarseD[COARSE_TOP - 1] = cd;
                        SortTopK(topCoarseD, topCoarseC);
                    }
                }
            }

            // 2. Exact RowHash voting safety net (finds exact crisp digital scroll offsets in ~0.05ms)
            int[] hashDeltas = CollectHashVotedDeltas(prev, curr, activeStart, activeEnd, minDelta, effectiveMax, meanTextComp, 6);

            // 3. Union expanded coarse peaks + hash votes + small deltas
            bool[] mark = new bool[effectiveMax + 1];
            int markedCount = 0;

            int smallEnd = Math.Min(effectiveMax, minDelta + 16);
            for (int d = minDelta; d <= smallEnd; d++)
            {
                if (!mark[d]) { mark[d] = true; markedCount++; }
            }

            for (int i = 0; i < hashDeltas.Length; i++)
            {
                int hd = hashDeltas[i];
                int lo = Math.Max(minDelta, hd - 2);
                int hi = Math.Min(effectiveMax, hd + 2);
                for (int d = lo; d <= hi; d++)
                {
                    if (!mark[d]) { mark[d] = true; markedCount++; }
                }
            }

            for (int k = 0; k < COARSE_TOP; k++)
            {
                int cd = topCoarseD[k];
                if (cd <= 0) continue;
                int baseD = cd * COARSE_FACTOR;
                int lo = Math.Max(minDelta, baseD - 2);
                int hi = Math.Min(effectiveMax, baseD + 4);
                for (int d = lo; d <= hi; d++)
                {
                    if (!mark[d]) { mark[d] = true; markedCount++; }
                }
            }

            int[] result = new int[markedCount];
            int idx = 0;
            for (int d = minDelta; d <= effectiveMax; d++)
            {
                if (mark[d]) result[idx++] = d;
            }
            return result;
        }

        private static unsafe double EvaluateCoarse4xCandidate(
            NormalizedFrame prev, NormalizedFrame curr,
            int cStart, int cEnd, int cDelta,
            int meanCoarseEnergy, int meanCoarseText,
            int[] band0Bins, int[] band1Bins)
        {
            int cOverlapStart = cStart + cDelta;
            int cOverlapLen = cEnd - cOverlapStart;
            if (cOverlapLen < 6) return 255.0;

            int b0Count = band0Bins.Length;
            int b1Count = band1Bins.Length;
            int cLen = curr.CoarseLen;

            double weightedDiffSum = 0.0;
            double weightSum = 0.0;
            double textDiffSum = 0.0;
            int textSliceCount = 0;
            double band0WeightedSum = 0.0;
            double band0WeightSum = 0.0;
            double band1WeightedSum = 0.0;
            double band1WeightSum = 0.0;
            int bothFeatureSlices = 0;
            int halfMeanText = meanCoarseText >> 1;

            fixed (byte* pLumaA = prev.CoarseLuma, pLumaB = curr.CoarseLuma,
                         pPeakA = prev.CoarsePeak, pPeakB = curr.CoarsePeak,
                         pGradA = prev.CoarseGrad, pGradB = curr.CoarseGrad)
            fixed (int* pEnergyA = prev.CoarseEnergy, pEnergyB = curr.CoarseEnergy,
                        pTextA = prev.CoarseTextComp, pTextB = curr.CoarseTextComp,
                        pB0 = band0Bins, pB1 = band1Bins)
            {
                for (int cPrev = cOverlapStart; cPrev < cEnd; cPrev++)
                {
                    int cCurr = cPrev - cDelta;
                    int eA = pEnergyA[cPrev];
                    int eB = pEnergyB[cCurr];
                    int tA = pTextA[cPrev];
                    int tB = pTextB[cCurr];

                    bool prevFeat = tA >= halfMeanText || eA >= meanCoarseEnergy;
                    bool currFeat = tB >= halfMeanText || eB >= meanCoarseEnergy;
                    if (prevFeat && currFeat) bothFeatureSlices++;

                    int offA = cPrev << SAMPLE_SHIFT;
                    int offB = cCurr << SAMPLE_SHIFT;
                    int offBM1 = (cCurr > 0 ? cCurr - 1 : cCurr) << SAMPLE_SHIFT;
                    int offBP1 = (cCurr + 1 < cLen ? cCurr + 1 : cCurr) << SAMPLE_SHIFT;

                    byte* lA = pLumaA + offA;
                    byte* lB = pLumaB + offB;
                    byte* lBM1 = pLumaB + offBM1;
                    byte* lBP1 = pLumaB + offBP1;
                    byte* pkA = pPeakA + offA;
                    byte* pkB = pPeakB + offB;
                    byte* pkBM1 = pPeakB + offBM1;
                    byte* pkBP1 = pPeakB + offBP1;
                    byte* gA = pGradA + offA;
                    byte* gB = pGradB + offB;
                    byte* gBM1 = pGradB + offBM1;
                    byte* gBP1 = pGradB + offBP1;

                    int b0Diff = 0, b0W = 0, b0Edges = 0;
                    for (int j = 0; j < b0Count; j++)
                    {
                        int k = pB0[j];
                        int la = lA[k];
                        int lb = lB[k];
                        int dl0 = la - lb; if (dl0 < 0) dl0 = -dl0;
                        int dl1 = la - ((lb + lBM1[k]) >> 1); if (dl1 < 0) dl1 = -dl1;
                        int dl2 = la - ((lb + lBP1[k]) >> 1); if (dl2 < 0) dl2 = -dl2;
                        int rawDl = dl0 < dl1 ? (dl0 < dl2 ? dl0 : dl2) : (dl1 < dl2 ? dl1 : dl2);
                        int dl = (la > 236 && lb > 236) ? (rawDl > 10 ? rawDl - 10 : 0) : (rawDl > 2 ? rawDl - 2 : 0);

                        int pa = pkA[k];
                        int pb = pkB[k];
                        int dp0 = pa - pb; if (dp0 < 0) dp0 = -dp0;
                        int dp1 = pa - ((pb + pkBM1[k]) >> 1); if (dp1 < 0) dp1 = -dp1;
                        int dp2 = pa - ((pb + pkBP1[k]) >> 1); if (dp2 < 0) dp2 = -dp2;
                        int rawDp = dp0 < dp1 ? (dp0 < dp2 ? dp0 : dp2) : (dp1 < dp2 ? dp1 : dp2);
                        int dp = rawDp > 8 ? rawDp - 8 : 0;

                        int ga = gA[k];
                        int gb = gB[k];
                        int dg0 = ga - gb; if (dg0 < 0) dg0 = -dg0;
                        int dg1 = ga - ((gb + gBM1[k]) >> 1); if (dg1 < 0) dg1 = -dg1;
                        int dg2 = ga - ((gb + gBP1[k]) >> 1); if (dg2 < 0) dg2 = -dg2;
                        int dg = (dg0 < dg1 ? (dg0 < dg2 ? dg0 : dg2) : (dg1 < dg2 ? dg1 : dg2)) >> 1;

                        int binCost = dl + dp + dg;
                        bool isEdge = (ga >= 12 || gb >= 12);
                        int w = isEdge ? 6 : 1;
                        b0Diff += binCost * w;
                        b0W += w;
                        if (isEdge) b0Edges++;
                    }

                    int b1Diff = 0, b1W = 0, b1Edges = 0;
                    for (int j = 0; j < b1Count; j++)
                    {
                        int k = pB1[j];
                        int la = lA[k];
                        int lb = lB[k];
                        int dl0 = la - lb; if (dl0 < 0) dl0 = -dl0;
                        int dl1 = la - ((lb + lBM1[k]) >> 1); if (dl1 < 0) dl1 = -dl1;
                        int dl2 = la - ((lb + lBP1[k]) >> 1); if (dl2 < 0) dl2 = -dl2;
                        int rawDl = dl0 < dl1 ? (dl0 < dl2 ? dl0 : dl2) : (dl1 < dl2 ? dl1 : dl2);
                        int dl = (la > 236 && lb > 236) ? (rawDl > 10 ? rawDl - 10 : 0) : (rawDl > 2 ? rawDl - 2 : 0);

                        int pa = pkA[k];
                        int pb = pkB[k];
                        int dp0 = pa - pb; if (dp0 < 0) dp0 = -dp0;
                        int dp1 = pa - ((pb + pkBM1[k]) >> 1); if (dp1 < 0) dp1 = -dp1;
                        int dp2 = pa - ((pb + pkBP1[k]) >> 1); if (dp2 < 0) dp2 = -dp2;
                        int rawDp = dp0 < dp1 ? (dp0 < dp2 ? dp0 : dp2) : (dp1 < dp2 ? dp1 : dp2);
                        int dp = rawDp > 8 ? rawDp - 8 : 0;

                        int ga = gA[k];
                        int gb = gB[k];
                        int dg0 = ga - gb; if (dg0 < 0) dg0 = -dg0;
                        int dg1 = ga - ((gb + gBM1[k]) >> 1); if (dg1 < 0) dg1 = -dg1;
                        int dg2 = ga - ((gb + gBP1[k]) >> 1); if (dg2 < 0) dg2 = -dg2;
                        int dg = (dg0 < dg1 ? (dg0 < dg2 ? dg0 : dg2) : (dg1 < dg2 ? dg1 : dg2)) >> 1;

                        int binCost = dl + dp + dg;
                        bool isEdge = (ga >= 12 || gb >= 12);
                        int w = isEdge ? 6 : 1;
                        b1Diff += binCost * w;
                        b1W += w;
                        if (isEdge) b1Edges++;
                    }

                    int totW = b0W + b1W;
                    double d = totW > 0 ? (double)(b0Diff + b1Diff) / totW : 0.0;
                    if (b0Edges > 0 && b0W > 0)
                    {
                        double bw0 = 1.0 + b0Edges * 2.5;
                        band0WeightedSum += ((double)b0Diff / b0W) * bw0;
                        band0WeightSum += bw0;
                    }
                    if (b1Edges > 0 && b1W > 0)
                    {
                        double bw1 = 1.0 + b1Edges * 2.5;
                        band1WeightedSum += ((double)b1Diff / b1W) * bw1;
                        band1WeightSum += bw1;
                    }

                    int energy = eA > eB ? eA : eB;
                    int textComp = tA > tB ? tA : tB;
                    double sw = 1.0
                              + Math.Min(8.0, (double)energy / meanCoarseEnergy * 2.0)
                              + Math.Min(24.0, (double)textComp / meanCoarseText * 8.0);

                    weightedDiffSum += d * sw;
                    weightSum += sw;
                    if (textComp >= meanCoarseText || energy >= meanCoarseEnergy)
                    {
                        textDiffSum += d;
                        textSliceCount++;
                    }
                }
            }

            double meanWeightedDiff = weightedDiffSum / Math.Max(1.0, weightSum);
            if (textSliceCount >= 2)
            {
                meanWeightedDiff = meanWeightedDiff * 0.30 + (textDiffSum / textSliceCount) * 0.70;
            }
            if (band0WeightSum >= 6.0 && band1WeightSum >= 6.0)
            {
                double b0Err = band0WeightedSum / band0WeightSum;
                double b1Err = band1WeightedSum / band1WeightSum;
                meanWeightedDiff = meanWeightedDiff * 0.45 + Math.Max(b0Err, b1Err) * 0.55;
            }
            if (bothFeatureSlices < 1)
            {
                meanWeightedDiff += 12.0;
            }
            return meanWeightedDiff + (cDelta * 0.008);
        }

        private unsafe bool FindBestScrollDelta(
            NormalizedFrame prev, NormalizedFrame curr,
            Bitmap prevBmp, Bitmap currBmp,
            int activeStart, int activeEnd,
            int minDelta, int maxDelta,
            bool[] activeCrossMask,
            out int bestDelta, out double bestConfidence, out bool isBackward, out bool isNoMovement)
        {
            bestDelta = 0;
            bestConfidence = 0.0;
            isBackward = false;
            isNoMovement = false;

            int activeLen = activeEnd - activeStart;
            int midBin = FindActiveMaskMidpoint(activeCrossMask);

            int[] band0Bins;
            int[] band1Bins;
            BuildCompactActiveBins(activeCrossMask, midBin, out band0Bins, out band1Bins);

            long totalEnergy = 0;
            long totalTextComp = 0;
            for (int s = activeStart; s < activeEnd; s++)
            {
                totalEnergy += prev.EdgeEnergy[s];
                totalTextComp += prev.TextComplexity[s];
            }
            int meanEnergy = (int)Math.Max(4, totalEnergy / Math.Max(1, activeLen));
            int meanTextComp = (int)Math.Max(4, totalTextComp / Math.Max(1, activeLen));

            // Precompute cross-axis pixel ranges & prefix count of important slices (used by fast-path & Stage 2)
            int crossStart = Math.Min(LEADING_BORDER_MARGIN * _pxScale, _crossDimension / 8);
            int crossEnd = Math.Max(crossStart + 8, _crossDimension - Math.Min(SCROLLBAR_MARGIN * _pxScale, _crossDimension / 5));
            int activeCrossSpan = Math.Max(1, crossEnd - crossStart);

            PixelRange[] band0Ranges;
            PixelRange[] band1Ranges;
            BuildCrossPixelRanges(activeCrossMask, midBin, crossStart, crossEnd, activeCrossSpan, out band0Ranges, out band1Ranges);

            int[] prevImpPrefix = new int[activeEnd + 1];
            int impAcc = 0;
            for (int s = activeStart; s < activeEnd; s++)
            {
                if (prev.TextComplexity[s] >= meanTextComp || prev.EdgeEnergy[s] >= meanEnergy) impAcc++;
                prevImpPrefix[s + 1] = impAcc;
            }

            // Lock both bitmaps ONCE for fast-path, Stage 2, zero-check, and backward-check!
            Rectangle rect = new Rectangle(0, 0, prevBmp.Width, prevBmp.Height);
            BitmapData dataPrev = prevBmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dataCurr = currBmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

            try
            {
                byte* ptrPrev = (byte*)dataPrev.Scan0;
                byte* ptrCurr = (byte*)dataCurr.Scan0;
                int stridePrev = dataPrev.Stride;
                int strideCurr = dataCurr.Stride;

                // Stage 0 Fast Path: Exact RowHash voting (~0.05ms) + strict 2D pixel confirmation (~1ms).
                // On crisp digital scrolling (95% of desktop apps), this confirms the exact 0px-error delta immediately
                // while rejecting any periodic/ambiguous alias (requires near-zero 2D error across BOTH bands, 0 severe mismatches, >= 6 matched text slices).
                int effectiveMax = Math.Min(maxDelta, activeEnd - activeStart - 28);
                if (effectiveMax >= minDelta)
                {
                    int[] fastHashDeltas = CollectHashVotedDeltas(prev, curr, activeStart, activeEnd, minDelta, effectiveMax, meanTextComp, 3);
                    if (fastHashDeltas.Length > 0)
                    {
                        double fastBestCost = double.MaxValue;
                        int fastBestDelta = 0;
                        for (int i = 0; i < fastHashDeltas.Length; i++)
                        {
                            int fd = fastHashDeltas[i];
                            int sevMis, matchTxt;
                            double err = VerifyCandidate2DPixelsLocked(
                                prev, curr, ptrPrev, stridePrev, ptrCurr, strideCurr,
                                activeStart, activeEnd, fd, meanEnergy, meanTextComp,
                                band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, 1.0,
                                out sevMis, out matchTxt);
                            double adj = err + (fd * 0.0035);
                            if (sevMis == 0 && matchTxt >= 6 && err < 0.85 && adj < fastBestCost)
                            {
                                fastBestCost = adj;
                                fastBestDelta = fd;
                            }
                        }

                        if (fastBestDelta >= minDelta && fastBestCost < 1.2)
                        {
                            // Confirm it is not a zero-movement frame
                            double zMin = double.MaxValue;
                            double zCap = Math.Max(2.05, fastBestCost * 0.97);
                            int maxZero = Math.Min(4, minDelta - 1);
                            for (int zd = 0; zd <= maxZero; zd++)
                            {
                                int d1, d2;
                                double zc = VerifyCandidate2DPixelsLocked(
                                    prev, curr, ptrPrev, stridePrev, ptrCurr, strideCurr,
                                    activeStart, activeEnd, zd, meanEnergy, meanTextComp,
                                    band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, zCap,
                                    out d1, out d2);
                                if (zc < zMin)
                                {
                                    zMin = zc;
                                    if (zMin < 2.0) break;
                                }
                            }

                            if (zMin < 2.0 || zMin <= fastBestCost * 0.96)
                            {
                                isNoMovement = true;
                                bestConfidence = Math.Max(0.0, 1.0 - (zMin / 40.0));
                                return false;
                            }

                            bestDelta = fastBestDelta;
                            bestConfidence = Math.Max(0.0, Math.Min(1.0, 1.0 - (fastBestCost / 40.0)));
                            return true;
                        }
                    }
                }

                // Stage 1: Coarse-to-Fine 1D Candidate Generation & Evaluation
                int[] fineDeltas = BuildStage1CandidateDeltas(
                    prev, curr, activeStart, activeEnd, minDelta, maxDelta, meanEnergy, meanTextComp, band0Bins, band1Bins);

                double[] fineCosts = new double[fineDeltas.Length];
                if (fineDeltas.Length >= 48 && activeLen >= 280)
                {
                    Parallel.For(0, fineDeltas.Length, idx =>
                    {
                        fineCosts[idx] = Evaluate1DCandidateFast(
                            prev, curr, activeStart, activeEnd, fineDeltas[idx], meanEnergy, meanTextComp, band0Bins, band1Bins);
                    });
                }
                else
                {
                    for (int idx = 0; idx < fineDeltas.Length; idx++)
                    {
                        fineCosts[idx] = Evaluate1DCandidateFast(
                            prev, curr, activeStart, activeEnd, fineDeltas[idx], meanEnergy, meanTextComp, band0Bins, band1Bins);
                    }
                }

                const int TOP_K = 14;
                int[] topDeltas = new int[TOP_K];
                double[] topCosts = new double[TOP_K];
                for (int i = 0; i < TOP_K; i++) topCosts[i] = double.MaxValue;

                for (int idx = 0; idx < fineDeltas.Length; idx++)
                {
                    int delta = fineDeltas[idx];
                    double cost = fineCosts[idx];
                    if (cost < topCosts[TOP_K - 1])
                    {
                        bool updated = false;
                        for (int k = 0; k < TOP_K; k++)
                        {
                            if (topDeltas[k] > 0 && Math.Abs(topDeltas[k] - delta) <= 5)
                            {
                                if (cost < topCosts[k])
                                {
                                    topCosts[k] = cost;
                                    topDeltas[k] = delta;
                                    SortTopK(topDeltas, topCosts);
                                }
                                updated = true;
                                break;
                            }
                        }
                        if (!updated)
                        {
                            topCosts[TOP_K - 1] = cost;
                            topDeltas[TOP_K - 1] = delta;
                            SortTopK(topDeltas, topCosts);
                        }
                    }
                }

                // Stage 2: 2D pixel + scroll-gradient + multi-band verification on Top-K candidates
                double best2DCost = double.MaxValue;
                int verifiedDelta = 0;

                bool[] evaluated2D = new bool[maxDelta + 1];

                const int REFINE_K = 4;
                int[] refineDeltas = new int[REFINE_K];
                double[] refineCosts = new double[REFINE_K];
                for (int i = 0; i < REFINE_K; i++) refineCosts[i] = double.MaxValue;

                // Pass 2A: Evaluate topDeltas[0] first to establish a tight branch-and-bound ceiling,
                // then evaluate topDeltas[1..TOP_K-1] (in parallel for large frames)
                if (topDeltas[0] >= minDelta && topDeltas[0] <= maxDelta)
                {
                    int d0 = topDeltas[0];
                    evaluated2D[d0] = true;
                    int d1, d2;
                    double err0 = VerifyCandidate2DPixelsLocked(
                        prev, curr, ptrPrev, stridePrev, ptrCurr, strideCurr,
                        activeStart, activeEnd, d0, meanEnergy, meanTextComp,
                        band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, double.MaxValue,
                        out d1, out d2);
                    double adj0 = err0 + (d0 * 0.0035);
                    best2DCost = adj0;
                    verifiedDelta = d0;
                    refineCosts[0] = adj0;
                    refineDeltas[0] = d0;
                }

                int[] remDeltas = new int[TOP_K];
                int remCount = 0;
                for (int k = 1; k < TOP_K; k++)
                {
                    int d = topDeltas[k];
                    if (d < minDelta || d > maxDelta || evaluated2D[d]) continue;
                    evaluated2D[d] = true;
                    remDeltas[remCount++] = d;
                }

                if (remCount > 0)
                {
                    double[] remErrs = new double[remCount];
                    double passPruneCap = (best2DCost < 1e9)
                        ? Math.Max(4.0, best2DCost * 2.2 + 3.0)
                        : double.MaxValue;

                    if (remCount >= 4 && activeLen >= 280)
                    {
                        IntPtr prevPtrVal = (IntPtr)ptrPrev;
                        IntPtr currPtrVal = (IntPtr)ptrCurr;
                        Parallel.For(0, remCount, ri =>
                        {
                            int d = remDeltas[ri];
                            int d1, d2;
                            remErrs[ri] = VerifyCandidate2DPixelsLocked(
                                prev, curr, (byte*)prevPtrVal.ToPointer(), stridePrev, (byte*)currPtrVal.ToPointer(), strideCurr,
                                activeStart, activeEnd, d, meanEnergy, meanTextComp,
                                band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, passPruneCap,
                                out d1, out d2);
                        });
                    }
                    else
                    {
                        for (int ri = 0; ri < remCount; ri++)
                        {
                            int d = remDeltas[ri];
                            int d1, d2;
                            remErrs[ri] = VerifyCandidate2DPixelsLocked(
                                prev, curr, ptrPrev, stridePrev, ptrCurr, strideCurr,
                                activeStart, activeEnd, d, meanEnergy, meanTextComp,
                                band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, passPruneCap,
                                out d1, out d2);
                        }
                    }

                    for (int ri = 0; ri < remCount; ri++)
                    {
                        int d = remDeltas[ri];
                        double adjustedCost = remErrs[ri] + (d * 0.0035);
                        if (adjustedCost < best2DCost)
                        {
                            best2DCost = adjustedCost;
                            verifiedDelta = d;
                        }
                        if (adjustedCost < refineCosts[REFINE_K - 1])
                        {
                            refineCosts[REFINE_K - 1] = adjustedCost;
                            refineDeltas[REFINE_K - 1] = d;
                            SortTopK(refineDeltas, refineCosts);
                        }
                    }
                }

                // Pass 2B: Local ±3px 2D refinement around plausible Stage 2 winners
                for (int r = 0; r < REFINE_K; r++)
                {
                    int center = refineDeltas[r];
                    if (center < minDelta) continue;
                    if (r > 0 && refineCosts[r] > best2DCost * 1.8 + 2.5) break;
                    int radius = (r == 0) ? 3 : 2;

                    for (int offset = -radius; offset <= radius; offset++)
                    {
                        if (offset == 0) continue;
                        int d = center + offset;
                        if (d < minDelta || d > maxDelta || evaluated2D[d]) continue;
                        evaluated2D[d] = true;

                        int d1, d2;
                        double pixelError = VerifyCandidate2DPixelsLocked(
                            prev, curr, ptrPrev, stridePrev, ptrCurr, strideCurr,
                            activeStart, activeEnd, d, meanEnergy, meanTextComp,
                            band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, best2DCost,
                            out d1, out d2);

                        double adjustedCost = pixelError + (d * 0.0035);
                        if (adjustedCost < best2DCost)
                        {
                            best2DCost = adjustedCost;
                            verifiedDelta = d;
                        }
                    }
                }

                // Guard against zero-movement hover/focus changes and subpixel settling (< minDelta)
                double zero2DCost = double.MaxValue;
                double zeroPruneCap = Math.Max(2.05, best2DCost * 0.97);
                int maxZeroCheck = Math.Min(4, minDelta - 1);
                for (int zd = 0; zd <= maxZeroCheck; zd++)
                {
                    int d1, d2;
                    double zc = VerifyCandidate2DPixelsLocked(
                        prev, curr, ptrPrev, stridePrev, ptrCurr, strideCurr,
                        activeStart, activeEnd, zd, meanEnergy, meanTextComp,
                        band0Ranges, band1Ranges, activeCrossSpan, prevImpPrefix, zeroPruneCap,
                        out d1, out d2);
                    if (zc < zero2DCost)
                    {
                        zero2DCost = zc;
                        if (zero2DCost < 2.0) break;
                    }
                }

                if (zero2DCost < 2.0 || zero2DCost <= best2DCost * 0.96)
                {
                    isNoMovement = true;
                    bestConfidence = Math.Max(0.0, 1.0 - (zero2DCost / 40.0));
                    return false;
                }

                // Check for accidental backward scroll (delta < 0) only when forward match is genuinely questionable
                // Note: back2DErr must satisfy back2DErr < 6.0 && back2DErr + 2.5 < best2DCost, so best2DCost <= 2.5 can never be beaten.
                if (best2DCost > 2.5 && (best2DCost > 10.0 || topCosts[0] > 4.5))
                {
                    int maxBack = Math.Min(160, activeLen / 2);
                    int[] backCandidates = BuildStage1CandidateDeltas(
                        curr, prev, activeStart, activeEnd, minDelta, maxBack, meanEnergy, meanTextComp, band0Bins, band1Bins);

                    double[] backCosts = new double[backCandidates.Length];
                    if (backCandidates.Length >= 32 && activeLen >= 280)
                    {
                        Parallel.For(0, backCandidates.Length, bi =>
                        {
                            backCosts[bi] = Evaluate1DCandidateFast(
                                curr, prev, activeStart, activeEnd, backCandidates[bi], meanEnergy, meanTextComp, band0Bins, band1Bins);
                        });
                    }
                    else
                    {
                        for (int bi = 0; bi < backCandidates.Length; bi++)
                        {
                            backCosts[bi] = Evaluate1DCandidateFast(
                                curr, prev, activeStart, activeEnd, backCandidates[bi], meanEnergy, meanTextComp, band0Bins, band1Bins);
                        }
                    }

                    double bestBack1DCost = double.MaxValue;
                    int bestBackDelta = 0;
                    for (int bi = 0; bi < backCandidates.Length; bi++)
                    {
                        if (backCosts[bi] < bestBack1DCost)
                        {
                            bestBack1DCost = backCosts[bi];
                            bestBackDelta = -backCandidates[bi];
                        }
                    }

                    if (bestBackDelta < 0 && bestBack1DCost + 2.0 < topCosts[0])
                    {
                        int d1, d2;
                        double back2DErr = VerifyCandidate2DPixelsLocked(
                            curr, prev, ptrCurr, strideCurr, ptrPrev, stridePrev,
                            activeStart, activeEnd, -bestBackDelta, meanEnergy, meanTextComp,
                            band0Ranges, band1Ranges, activeCrossSpan, null, Math.Min(6.05, best2DCost),
                            out d1, out d2);

                        if (back2DErr < 6.0 && back2DErr + 2.5 < best2DCost)
                        {
                            isBackward = true;
                            bestDelta = bestBackDelta;
                            bestConfidence = Math.Max(0.0, 1.0 - (back2DErr / 40.0));
                            return false;
                        }
                    }
                }

                if (verifiedDelta < minDelta || best2DCost > 24.0)
                {
                    bestConfidence = Math.Max(0.0, 1.0 - (best2DCost / 64.0));
                    return false;
                }

                bestDelta = verifiedDelta;
                bestConfidence = Math.Max(0.0, Math.Min(1.0, 1.0 - (best2DCost / 40.0)));
                return true;
            }
            finally
            {
                prevBmp.UnlockBits(dataPrev);
                currBmp.UnlockBits(dataCurr);
            }
        }

        private static unsafe double Evaluate1DCandidateFast(
            NormalizedFrame prev, NormalizedFrame curr,
            int activeStart, int activeEnd, int delta,
            int meanEnergy, int meanTextComp,
            int[] band0Bins, int[] band1Bins)
        {
            int overlapStartInPrev = activeStart + delta;
            int overlapLen = activeEnd - overlapStartInPrev;
            if (overlapLen < 24) return 255.0;

            int b0Count = band0Bins.Length;
            int b1Count = band1Bins.Length;
            int primaryLenA = prev.PrimaryLen;
            int primaryLenB = curr.PrimaryLen;
            int halfMeanText = meanTextComp >> 1;

            double weightedDiffSum = 0.0;
            double weightSum = 0.0;
            double textDiffSum = 0.0;
            int textSliceCount = 0;
            double band0WeightedSum = 0.0;
            double band0WeightSum = 0.0;
            double band1WeightedSum = 0.0;
            double band1WeightSum = 0.0;
            int bothFeatureSlices = 0;
            int exactHashMatches = 0;

            fixed (byte* pLumaA = prev.LumaSamples, pLumaB = curr.LumaSamples,
                         pPeakA = prev.PeakContrast, pPeakB = curr.PeakContrast,
                         pGradA = prev.ScrollGrad, pGradB = curr.ScrollGrad)
            fixed (short* pChromaA = prev.ChromaSamples, pChromaB = curr.ChromaSamples)
            fixed (int* pEnergyA = prev.EdgeEnergy, pEnergyB = curr.EdgeEnergy,
                        pTextA = prev.TextComplexity, pTextB = curr.TextComplexity,
                        pB0 = band0Bins, pB1 = band1Bins)
            fixed (ulong* pHashA = prev.RowHash, pHashB = curr.RowHash)
            {
                for (int sPrev = overlapStartInPrev; sPrev < activeEnd; sPrev++)
                {
                    int sCurr = sPrev - delta;
                    int tA = pTextA[sPrev];
                    int tB = pTextB[sCurr];
                    int eA = pEnergyA[sPrev];
                    int eB = pEnergyB[sCurr];

                    if (pHashA[sPrev] == pHashB[sCurr] && tA > halfMeanText)
                    {
                        exactHashMatches++;
                    }

                    bool prevHasFeat = tA >= halfMeanText || eA >= meanEnergy;
                    bool currHasFeat = tB >= halfMeanText || eB >= meanEnergy;
                    if (prevHasFeat && currHasFeat)
                    {
                        bothFeatureSlices++;
                    }
                    else if (!prevHasFeat && !currHasFeat && ((sPrev - overlapStartInPrev) & 3) != 0)
                    {
                        // Both slices are low-energy/blank background: sample 1 in 4 and scale weight below
                        continue;
                    }

                    bool isSubsampledBlank = !prevHasFeat && !currHasFeat;

                    int offA = sPrev << SAMPLE_SHIFT;
                    int offAM1 = (sPrev > 0 ? sPrev - 1 : sPrev) << SAMPLE_SHIFT;
                    int offAP1 = (sPrev + 1 < primaryLenA ? sPrev + 1 : sPrev) << SAMPLE_SHIFT;
                    int offB = sCurr << SAMPLE_SHIFT;
                    int offBM1 = (sCurr > 0 ? sCurr - 1 : sCurr) << SAMPLE_SHIFT;
                    int offBP1 = (sCurr + 1 < primaryLenB ? sCurr + 1 : sCurr) << SAMPLE_SHIFT;

                    byte* lA = pLumaA + offA;
                    byte* lAM1 = pLumaA + offAM1;
                    byte* lAP1 = pLumaA + offAP1;
                    byte* lB = pLumaB + offB;
                    byte* lBM1 = pLumaB + offBM1;
                    byte* lBP1 = pLumaB + offBP1;
                    byte* pkA = pPeakA + offA;
                    byte* pkB = pPeakB + offB;
                    byte* gA = pGradA + offA;
                    byte* gAM1 = pGradA + offAM1;
                    byte* gAP1 = pGradA + offAP1;
                    byte* gB = pGradB + offB;
                    byte* gBM1 = pGradB + offBM1;
                    byte* gBP1 = pGradB + offBP1;
                    short* cA = pChromaA + offA;
                    short* cB = pChromaB + offB;

                    int b0Diff = 0, b0W = 0, b0Edges = 0;
                    for (int j = 0; j < b0Count; j++)
                    {
                        int i = pB0[j];
                        int la = lA[i];
                        int lb = lB[i];
                        int rawDl = la - lb; if (rawDl < 0) rawDl = -rawDl;
                        int dl = (la > 236 && lb > 236) ? (rawDl > 10 ? rawDl - 10 : 0) : (rawDl > 2 ? rawDl - 2 : 0);
                        int pDiff = pkA[i] - pkB[i]; if (pDiff < 0) pDiff = -pDiff;
                        int dp = pDiff > 6 ? pDiff - 6 : 0;
                        int ga = gA[i];
                        int gb = gB[i];
                        int dg = ga - gb; if (dg < 0) dg = -dg;
                        int cDiff = cA[i] - cB[i]; if (cDiff < 0) cDiff = -cDiff;
                        int dc = (cDiff >> 1) - 6; if (dc < 0) dc = 0;

                        int binCost = dl + dp + dg + dc;
                        if (binCost > 8)
                        {
                            bool hasEdgeA = ga >= 4 || gAM1[i] >= 4 || gAP1[i] >= 4 || pkA[i] >= 10;
                            bool hasEdgeB = gb >= 4 || gBM1[i] >= 4 || gBP1[i] >= 4 || pkB[i] >= 10;
                            if (hasEdgeA && hasEdgeB)
                            {
                                int dpHalf = dp >> 1;

                                int lBM = (lb + lBM1[i]) >> 1;
                                int gBM = (gb + gBM1[i]) >> 1;
                                int t1 = la - lBM; if (t1 < 0) t1 = -t1;
                                int t2 = ga - gBM; if (t2 < 0) t2 = -t2;
                                int costBM = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costBM < binCost) binCost = costBM;

                                int lBP = (lb + lBP1[i]) >> 1;
                                int gBP = (gb + gBP1[i]) >> 1;
                                t1 = la - lBP; if (t1 < 0) t1 = -t1;
                                t2 = ga - gBP; if (t2 < 0) t2 = -t2;
                                int costBP = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costBP < binCost) binCost = costBP;

                                int lAM = (la + lAM1[i]) >> 1;
                                int gAM = (ga + gAM1[i]) >> 1;
                                t1 = lAM - lb; if (t1 < 0) t1 = -t1;
                                t2 = gAM - gb; if (t2 < 0) t2 = -t2;
                                int costAM = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costAM < binCost) binCost = costAM;

                                int lAP = (la + lAP1[i]) >> 1;
                                int gAP = (ga + gAP1[i]) >> 1;
                                t1 = lAP - lb; if (t1 < 0) t1 = -t1;
                                t2 = gAP - gb; if (t2 < 0) t2 = -t2;
                                int costAP = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costAP < binCost) binCost = costAP;
                            }
                        }

                        bool isScrollEdge = (ga >= 6 || gb >= 6);
                        int w = isScrollEdge ? 6 : 1;
                        b0Diff += binCost * w;
                        b0W += w;
                        if (isScrollEdge) b0Edges++;
                    }

                    int b1Diff = 0, b1W = 0, b1Edges = 0;
                    for (int j = 0; j < b1Count; j++)
                    {
                        int i = pB1[j];
                        int la = lA[i];
                        int lb = lB[i];
                        int rawDl = la - lb; if (rawDl < 0) rawDl = -rawDl;
                        int dl = (la > 236 && lb > 236) ? (rawDl > 10 ? rawDl - 10 : 0) : (rawDl > 2 ? rawDl - 2 : 0);
                        int pDiff = pkA[i] - pkB[i]; if (pDiff < 0) pDiff = -pDiff;
                        int dp = pDiff > 6 ? pDiff - 6 : 0;
                        int ga = gA[i];
                        int gb = gB[i];
                        int dg = ga - gb; if (dg < 0) dg = -dg;
                        int cDiff = cA[i] - cB[i]; if (cDiff < 0) cDiff = -cDiff;
                        int dc = (cDiff >> 1) - 6; if (dc < 0) dc = 0;

                        int binCost = dl + dp + dg + dc;
                        if (binCost > 8)
                        {
                            bool hasEdgeA = ga >= 4 || gAM1[i] >= 4 || gAP1[i] >= 4 || pkA[i] >= 10;
                            bool hasEdgeB = gb >= 4 || gBM1[i] >= 4 || gBP1[i] >= 4 || pkB[i] >= 10;
                            if (hasEdgeA && hasEdgeB)
                            {
                                int dpHalf = dp >> 1;

                                int lBM = (lb + lBM1[i]) >> 1;
                                int gBM = (gb + gBM1[i]) >> 1;
                                int t1 = la - lBM; if (t1 < 0) t1 = -t1;
                                int t2 = ga - gBM; if (t2 < 0) t2 = -t2;
                                int costBM = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costBM < binCost) binCost = costBM;

                                int lBP = (lb + lBP1[i]) >> 1;
                                int gBP = (gb + gBP1[i]) >> 1;
                                t1 = la - lBP; if (t1 < 0) t1 = -t1;
                                t2 = ga - gBP; if (t2 < 0) t2 = -t2;
                                int costBP = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costBP < binCost) binCost = costBP;

                                int lAM = (la + lAM1[i]) >> 1;
                                int gAM = (ga + gAM1[i]) >> 1;
                                t1 = lAM - lb; if (t1 < 0) t1 = -t1;
                                t2 = gAM - gb; if (t2 < 0) t2 = -t2;
                                int costAM = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costAM < binCost) binCost = costAM;

                                int lAP = (la + lAP1[i]) >> 1;
                                int gAP = (ga + gAP1[i]) >> 1;
                                t1 = lAP - lb; if (t1 < 0) t1 = -t1;
                                t2 = gAP - gb; if (t2 < 0) t2 = -t2;
                                int costAP = (t1 > 3 ? t1 - 3 : 0) + dpHalf + (t2 >> 1) + dc + 2;
                                if (costAP < binCost) binCost = costAP;
                            }
                        }

                        bool isScrollEdge = (ga >= 6 || gb >= 6);
                        int w = isScrollEdge ? 6 : 1;
                        b1Diff += binCost * w;
                        b1W += w;
                        if (isScrollEdge) b1Edges++;
                    }

                    int totW = b0W + b1W;
                    double d = totW > 0 ? (double)(b0Diff + b1Diff) / totW : 0.0;

                    if (b0Edges > 0 && b0W > 0)
                    {
                        double bw0 = 1.0 + b0Edges * 2.5;
                        band0WeightedSum += ((double)b0Diff / b0W) * bw0;
                        band0WeightSum += bw0;
                    }
                    if (b1Edges > 0 && b1W > 0)
                    {
                        double bw1 = 1.0 + b1Edges * 2.5;
                        band1WeightedSum += ((double)b1Diff / b1W) * bw1;
                        band1WeightSum += bw1;
                    }

                    int de = eA - eB; if (de < 0) de = -de;
                    int dt = tA - tB; if (dt < 0) dt = -dt;
                    double totalSliceCost = d + (de + dt) * 0.06;

                    int energy = eA > eB ? eA : eB;
                    int textComp = tA > tB ? tA : tB;

                    double sw = 1.0
                              + Math.Min(8.0, (double)energy / meanEnergy * 2.0)
                              + Math.Min(24.0, (double)textComp / meanTextComp * 8.0);
                    if (isSubsampledBlank) sw *= 4.0;

                    weightedDiffSum += totalSliceCost * sw;
                    weightSum += sw;

                    if (textComp >= meanTextComp || energy >= meanEnergy)
                    {
                        textDiffSum += totalSliceCost;
                        textSliceCount++;
                    }
                }
            }

            double meanWeightedDiff = weightedDiffSum / Math.Max(1.0, weightSum);

            if (textSliceCount >= 3)
            {
                double textMeanDiff = textDiffSum / textSliceCount;
                meanWeightedDiff = meanWeightedDiff * 0.30 + textMeanDiff * 0.70;
            }

            if (band0WeightSum >= 12.0 && band1WeightSum >= 12.0)
            {
                double b0Err = band0WeightedSum / band0WeightSum;
                double b1Err = band1WeightedSum / band1WeightSum;
                meanWeightedDiff = meanWeightedDiff * 0.45 + Math.Max(b0Err, b1Err) * 0.55;
            }

            if (bothFeatureSlices < 3)
            {
                meanWeightedDiff += (3 - bothFeatureSlices) * 6.0;
            }

            double hashRatio = (double)exactHashMatches / overlapLen;
            return meanWeightedDiff - (hashRatio * 1.6) + (delta * 0.002);
        }

        private static void SortTopK(int[] deltas, double[] costs)
        {
            for (int i = 1; i < costs.Length; i++)
            {
                double c = costs[i];
                int d = deltas[i];
                int j = i - 1;
                while (j >= 0 && costs[j] > c)
                {
                    costs[j + 1] = costs[j];
                    deltas[j + 1] = deltas[j];
                    j--;
                }
                costs[j + 1] = c;
                deltas[j + 1] = d;
            }
        }

        private unsafe double VerifyCandidate2DPixelsLocked(
            NormalizedFrame prevNorm, NormalizedFrame currNorm,
            byte* ptrPrev, int stridePrev, byte* ptrCurr, int strideCurr,
            int activeStart, int activeEnd, int delta,
            int meanEnergy, int meanTextComp,
            PixelRange[] band0Ranges, PixelRange[] band1Ranges,
            int activeCrossSpan, int[] prevImpPrefix,
            double pruneLimit,
            out int outSevereMismatchSlices, out int outMatchedTextSlices)
        {
            outSevereMismatchSlices = 0;
            outMatchedTextSlices = 0;
            int overlapStartInPrev = activeStart + delta;
            int overlapLen = activeEnd - overlapStartInPrev;
            if (overlapLen < 20) return 255.0;

            int crossStep = Math.Max(2, activeCrossSpan / 260);
            int impStride = 1;
            if (overlapLen > 320 && prevImpPrefix != null)
            {
                int prevImpCount = prevImpPrefix[activeEnd] - prevImpPrefix[overlapStartInPrev];
                if (prevImpCount > 180)
                {
                    impStride = prevImpCount / 180;
                }
            }

            double totalWeightedErr = 0.0;
            double totalWeight = 0.0;
            double band0WeightedErr = 0.0;
            double band0Weight = 0.0;
            double band1WeightedErr = 0.0;
            double band1Weight = 0.0;
            int importantSlicesEvaluated = 0;
            int severeMismatchSlices = 0;
            int matchedTextSlices = 0;
            int impSeen = 0;
            int slicesEvalCount = 0;
            bool allowSubpixel = delta >= 0;
            bool canPrune = pruneLimit < 1e9;
            int halfMeanText = meanTextComp >> 1;
            int primaryLen = prevNorm.PrimaryLen;
            int[] prevText = prevNorm.TextComplexity;
            int[] currText = currNorm.TextComplexity;
            int[] prevEnergy = prevNorm.EdgeEnergy;
            int[] currEnergy = currNorm.EdgeEnergy;
            int b0RangeCount = band0Ranges.Length;
            int b1RangeCount = band1Ranges.Length;
            ViewportStaticMap ovMap = (_staticMap != null && _staticMap.HasConfirmedOverlays) ? _staticMap : null;
            int ovBSize = ovMap != null ? ovMap.BlockSize : 1;

            for (int sPrev = overlapStartInPrev; sPrev < activeEnd; sPrev++)
            {
                int sCurr = sPrev - delta;
                int tPrev = prevText[sPrev];
                int tCurr = currText[sCurr];
                int textComp = tPrev > tCurr ? tPrev : tCurr;
                int ePrev = prevEnergy[sPrev];
                int eCurr = currEnergy[sCurr];
                int energy = ePrev > eCurr ? ePrev : eCurr;

                bool isImportantSlice = (textComp >= meanTextComp) || (energy >= meanEnergy);
                if (isImportantSlice)
                {
                    if (impStride > 1 && (impSeen++ % impStride) != 0)
                    {
                        continue;
                    }
                    importantSlicesEvaluated++;
                }
                else if (((sPrev - overlapStartInPrev) & 3) != 0)
                {
                    continue;
                }

                int bpPrev = ovMap != null ? Math.Min(ovMap.GridP - 1, sPrev / ovBSize) : 0;
                int bpCurr = ovMap != null ? Math.Min(ovMap.GridP - 1, sCurr / ovBSize) : 0;
                bool checkOverlayMask = ovMap != null && (ovMap.PrimaryOverlayCount[bpPrev] > 0 || ovMap.PrimaryOverlayCount[bpCurr] > 0);

                double rowWeight = (textComp >= meanTextComp) ? 10.0 : (energy >= meanEnergy ? 4.0 : 0.5);

                long band0Diff = 0;
                long band0SampW = 0;
                int band0Edges = 0;
                long band1Diff = 0;
                long band1SampW = 0;
                int band1Edges = 0;

                if (_direction == ScrollDirection.Vertical)
                {
                    byte* rowPrev = ptrPrev + sPrev * stridePrev;
                    byte* rowPrevM1 = (allowSubpixel && sPrev > 0) ? (ptrPrev + (sPrev - 1) * stridePrev) : rowPrev;
                    byte* rowPrevP1 = (allowSubpixel && sPrev + 1 < primaryLen) ? (ptrPrev + (sPrev + 1) * stridePrev) : rowPrev;
                    byte* rowCurr = ptrCurr + sCurr * strideCurr;
                    byte* rowCurrM1 = (allowSubpixel && sCurr > 0) ? (ptrCurr + (sCurr - 1) * strideCurr) : rowCurr;
                    byte* rowCurrP1 = (allowSubpixel && sCurr + 1 < primaryLen) ? (ptrCurr + (sCurr + 1) * strideCurr) : rowCurr;
                    byte* rowPrevUp = (sPrev >= 2) ? (ptrPrev + (sPrev - 2) * stridePrev) : rowPrev;
                    byte* rowCurrUp = (sCurr >= 2) ? (ptrCurr + (sCurr - 2) * strideCurr) : rowCurr;

                    for (int r = 0; r < b0RangeCount; r++)
                    {
                        int xEnd = band0Ranges[r].End;
                        for (int x = band0Ranges[r].Start; x < xEnd; x += crossStep)
                        {
                            if (checkOverlayMask)
                            {
                                int bc = x / ovBSize;
                                if (ovMap.IsEffectiveOverlay(bpPrev, bc) || ovMap.IsEffectiveOverlay(bpCurr, bc)) continue;
                            }
                            int idx = x << 2;
                            int lumaPrev = rowPrev[idx + 1];
                            int lumaCurr = rowCurr[idx + 1];
                            int deadband = (lumaPrev > 236 && lumaCurr > 236) ? 10 : 2;

                            int db = rowPrev[idx] - rowCurr[idx]; if (db < 0) db = -db; db -= deadband; if (db < 0) db = 0;
                            int dg = lumaPrev - lumaCurr; if (dg < 0) dg = -dg; dg -= deadband; if (dg < 0) dg = 0;
                            int dr = rowPrev[idx + 2] - rowCurr[idx + 2]; if (dr < 0) dr = -dr; dr -= deadband; if (dr < 0) dr = 0;

                            int lumaPrevUp = rowPrevUp[idx + 1];
                            int lumaCurrUp = rowCurrUp[idx + 1];
                            int gradPrev = lumaPrev - lumaPrevUp;
                            int gradCurr = lumaCurr - lumaCurrUp;
                            int gradErr = gradPrev - gradCurr; if (gradErr < 0) gradErr = -gradErr;

                            int pixErr = db + dg + dr + gradErr;
                            if (allowSubpixel && pixErr > 8)
                            {
                                int dPM1 = lumaPrev - rowPrevM1[idx + 1]; if (dPM1 < 0) dPM1 = -dPM1;
                                int dPP1 = lumaPrev - rowPrevP1[idx + 1]; if (dPP1 < 0) dPP1 = -dPP1;
                                int absGP = gradPrev < 0 ? -gradPrev : gradPrev;
                                if (absGP > 4 || dPM1 > 4 || dPP1 > 4)
                                {
                                    int dCM1 = lumaCurr - rowCurrM1[idx + 1]; if (dCM1 < 0) dCM1 = -dCM1;
                                    int dCP1 = lumaCurr - rowCurrP1[idx + 1]; if (dCP1 < 0) dCP1 = -dCP1;
                                    int absGC = gradCurr < 0 ? -gradCurr : gradCurr;
                                    if (absGC > 4 || dCM1 > 4 || dCP1 > 4)
                                    {
                                        pixErr = ComputeSubpixelPixelErr(
                                            rowPrev[idx], lumaPrev, rowPrev[idx + 2],
                                            rowPrevM1[idx], rowPrevM1[idx + 1], rowPrevM1[idx + 2],
                                            rowPrevP1[idx], rowPrevP1[idx + 1], rowPrevP1[idx + 2],
                                            rowCurr[idx], lumaCurr, rowCurr[idx + 2],
                                            rowCurrM1[idx], rowCurrM1[idx + 1], rowCurrM1[idx + 2],
                                            rowCurrP1[idx], rowCurrP1[idx + 1], rowCurrP1[idx + 2],
                                            lumaPrevUp, lumaCurrUp, gradPrev, gradCurr, gradErr, deadband, pixErr);
                                    }
                                }
                            }

                            bool isScrollEdge = (gradPrev > 5 || gradPrev < -5 || gradCurr > 5 || gradCurr < -5);
                            int w = isScrollEdge ? 10 : 1;
                            band0Diff += pixErr * w;
                            band0SampW += 3 * w;
                            if (isScrollEdge) band0Edges++;
                        }
                    }

                    for (int r = 0; r < b1RangeCount; r++)
                    {
                        int xEnd = band1Ranges[r].End;
                        for (int x = band1Ranges[r].Start; x < xEnd; x += crossStep)
                        {
                            if (checkOverlayMask)
                            {
                                int bc = x / ovBSize;
                                if (ovMap.IsEffectiveOverlay(bpPrev, bc) || ovMap.IsEffectiveOverlay(bpCurr, bc)) continue;
                            }
                            int idx = x << 2;
                            int lumaPrev = rowPrev[idx + 1];
                            int lumaCurr = rowCurr[idx + 1];
                            int deadband = (lumaPrev > 236 && lumaCurr > 236) ? 10 : 2;

                            int db = rowPrev[idx] - rowCurr[idx]; if (db < 0) db = -db; db -= deadband; if (db < 0) db = 0;
                            int dg = lumaPrev - lumaCurr; if (dg < 0) dg = -dg; dg -= deadband; if (dg < 0) dg = 0;
                            int dr = rowPrev[idx + 2] - rowCurr[idx + 2]; if (dr < 0) dr = -dr; dr -= deadband; if (dr < 0) dr = 0;

                            int lumaPrevUp = rowPrevUp[idx + 1];
                            int lumaCurrUp = rowCurrUp[idx + 1];
                            int gradPrev = lumaPrev - lumaPrevUp;
                            int gradCurr = lumaCurr - lumaCurrUp;
                            int gradErr = gradPrev - gradCurr; if (gradErr < 0) gradErr = -gradErr;

                            int pixErr = db + dg + dr + gradErr;
                            if (allowSubpixel && pixErr > 8)
                            {
                                int dPM1 = lumaPrev - rowPrevM1[idx + 1]; if (dPM1 < 0) dPM1 = -dPM1;
                                int dPP1 = lumaPrev - rowPrevP1[idx + 1]; if (dPP1 < 0) dPP1 = -dPP1;
                                int absGP = gradPrev < 0 ? -gradPrev : gradPrev;
                                if (absGP > 4 || dPM1 > 4 || dPP1 > 4)
                                {
                                    int dCM1 = lumaCurr - rowCurrM1[idx + 1]; if (dCM1 < 0) dCM1 = -dCM1;
                                    int dCP1 = lumaCurr - rowCurrP1[idx + 1]; if (dCP1 < 0) dCP1 = -dCP1;
                                    int absGC = gradCurr < 0 ? -gradCurr : gradCurr;
                                    if (absGC > 4 || dCM1 > 4 || dCP1 > 4)
                                    {
                                        pixErr = ComputeSubpixelPixelErr(
                                            rowPrev[idx], lumaPrev, rowPrev[idx + 2],
                                            rowPrevM1[idx], rowPrevM1[idx + 1], rowPrevM1[idx + 2],
                                            rowPrevP1[idx], rowPrevP1[idx + 1], rowPrevP1[idx + 2],
                                            rowCurr[idx], lumaCurr, rowCurr[idx + 2],
                                            rowCurrM1[idx], rowCurrM1[idx + 1], rowCurrM1[idx + 2],
                                            rowCurrP1[idx], rowCurrP1[idx + 1], rowCurrP1[idx + 2],
                                            lumaPrevUp, lumaCurrUp, gradPrev, gradCurr, gradErr, deadband, pixErr);
                                    }
                                }
                            }

                            bool isScrollEdge = (gradPrev > 5 || gradPrev < -5 || gradCurr > 5 || gradCurr < -5);
                            int w = isScrollEdge ? 10 : 1;
                            band1Diff += pixErr * w;
                            band1SampW += 3 * w;
                            if (isScrollEdge) band1Edges++;
                        }
                    }
                }
                else
                {
                    int xPrevOffset = sPrev << 2;
                    int xPrevM1Offset = (allowSubpixel && sPrev > 0) ? ((sPrev - 1) << 2) : xPrevOffset;
                    int xPrevP1Offset = (allowSubpixel && sPrev + 1 < primaryLen) ? ((sPrev + 1) << 2) : xPrevOffset;
                    int xCurrOffset = sCurr << 2;
                    int xCurrM1Offset = (allowSubpixel && sCurr > 0) ? ((sCurr - 1) << 2) : xCurrOffset;
                    int xCurrP1Offset = (allowSubpixel && sCurr + 1 < primaryLen) ? ((sCurr + 1) << 2) : xCurrOffset;
                    int xPrevLeftOffset = (sPrev >= 2) ? ((sPrev - 2) << 2) : xPrevOffset;
                    int xCurrLeftOffset = (sCurr >= 2) ? ((sCurr - 2) << 2) : xCurrOffset;

                    for (int r = 0; r < b0RangeCount; r++)
                    {
                        int yEnd = band0Ranges[r].End;
                        for (int y = band0Ranges[r].Start; y < yEnd; y += crossStep)
                        {
                            if (checkOverlayMask)
                            {
                                int bc = y / ovBSize;
                                if (ovMap.IsEffectiveOverlay(bpPrev, bc) || ovMap.IsEffectiveOverlay(bpCurr, bc)) continue;
                            }
                            byte* rowPtrPrev = ptrPrev + y * stridePrev;
                            byte* rowPtrCurr = ptrCurr + y * strideCurr;
                            byte* pxPrev = rowPtrPrev + xPrevOffset;
                            byte* pxCurr = rowPtrCurr + xCurrOffset;

                            int lumaPrev = pxPrev[1];
                            int lumaCurr = pxCurr[1];
                            int deadband = (lumaPrev > 236 && lumaCurr > 236) ? 10 : 2;

                            int db = pxPrev[0] - pxCurr[0]; if (db < 0) db = -db; db -= deadband; if (db < 0) db = 0;
                            int dg = lumaPrev - lumaCurr; if (dg < 0) dg = -dg; dg -= deadband; if (dg < 0) dg = 0;
                            int dr = pxPrev[2] - pxCurr[2]; if (dr < 0) dr = -dr; dr -= deadband; if (dr < 0) dr = 0;

                            int lumaPrevLeft = (rowPtrPrev + xPrevLeftOffset)[1];
                            int lumaCurrLeft = (rowPtrCurr + xCurrLeftOffset)[1];
                            int gradPrev = lumaPrev - lumaPrevLeft;
                            int gradCurr = lumaCurr - lumaCurrLeft;
                            int gradErr = gradPrev - gradCurr; if (gradErr < 0) gradErr = -gradErr;

                            int pixErr = db + dg + dr + gradErr;
                            if (allowSubpixel && pixErr > 8)
                            {
                                byte* pxPM1 = rowPtrPrev + xPrevM1Offset;
                                byte* pxPP1 = rowPtrPrev + xPrevP1Offset;
                                int dPM1 = lumaPrev - pxPM1[1]; if (dPM1 < 0) dPM1 = -dPM1;
                                int dPP1 = lumaPrev - pxPP1[1]; if (dPP1 < 0) dPP1 = -dPP1;
                                int absGP = gradPrev < 0 ? -gradPrev : gradPrev;
                                if (absGP > 4 || dPM1 > 4 || dPP1 > 4)
                                {
                                    byte* pxCM1 = rowPtrCurr + xCurrM1Offset;
                                    byte* pxCP1 = rowPtrCurr + xCurrP1Offset;
                                    int dCM1 = lumaCurr - pxCM1[1]; if (dCM1 < 0) dCM1 = -dCM1;
                                    int dCP1 = lumaCurr - pxCP1[1]; if (dCP1 < 0) dCP1 = -dCP1;
                                    int absGC = gradCurr < 0 ? -gradCurr : gradCurr;
                                    if (absGC > 4 || dCM1 > 4 || dCP1 > 4)
                                    {
                                        pixErr = ComputeSubpixelPixelErr(
                                            pxPrev[0], lumaPrev, pxPrev[2],
                                            pxPM1[0], pxPM1[1], pxPM1[2],
                                            pxPP1[0], pxPP1[1], pxPP1[2],
                                            pxCurr[0], lumaCurr, pxCurr[2],
                                            pxCM1[0], pxCM1[1], pxCM1[2],
                                            pxCP1[0], pxCP1[1], pxCP1[2],
                                            lumaPrevLeft, lumaCurrLeft, gradPrev, gradCurr, gradErr, deadband, pixErr);
                                    }
                                }
                            }

                            bool isScrollEdge = (gradPrev > 5 || gradPrev < -5 || gradCurr > 5 || gradCurr < -5);
                            int w = isScrollEdge ? 10 : 1;
                            band0Diff += pixErr * w;
                            band0SampW += 3 * w;
                            if (isScrollEdge) band0Edges++;
                        }
                    }

                    for (int r = 0; r < b1RangeCount; r++)
                    {
                        int yEnd = band1Ranges[r].End;
                        for (int y = band1Ranges[r].Start; y < yEnd; y += crossStep)
                        {
                            if (checkOverlayMask)
                            {
                                int bc = y / ovBSize;
                                if (ovMap.IsEffectiveOverlay(bpPrev, bc) || ovMap.IsEffectiveOverlay(bpCurr, bc)) continue;
                            }
                            byte* rowPtrPrev = ptrPrev + y * stridePrev;
                            byte* rowPtrCurr = ptrCurr + y * strideCurr;
                            byte* pxPrev = rowPtrPrev + xPrevOffset;
                            byte* pxCurr = rowPtrCurr + xCurrOffset;

                            int lumaPrev = pxPrev[1];
                            int lumaCurr = pxCurr[1];
                            int deadband = (lumaPrev > 236 && lumaCurr > 236) ? 10 : 2;

                            int db = pxPrev[0] - pxCurr[0]; if (db < 0) db = -db; db -= deadband; if (db < 0) db = 0;
                            int dg = lumaPrev - lumaCurr; if (dg < 0) dg = -dg; dg -= deadband; if (dg < 0) dg = 0;
                            int dr = pxPrev[2] - pxCurr[2]; if (dr < 0) dr = -dr; dr -= deadband; if (dr < 0) dr = 0;

                            int lumaPrevLeft = (rowPtrPrev + xPrevLeftOffset)[1];
                            int lumaCurrLeft = (rowPtrCurr + xCurrLeftOffset)[1];
                            int gradPrev = lumaPrev - lumaPrevLeft;
                            int gradCurr = lumaCurr - lumaCurrLeft;
                            int gradErr = gradPrev - gradCurr; if (gradErr < 0) gradErr = -gradErr;

                            int pixErr = db + dg + dr + gradErr;
                            if (allowSubpixel && pixErr > 8)
                            {
                                byte* pxPM1 = rowPtrPrev + xPrevM1Offset;
                                byte* pxPP1 = rowPtrPrev + xPrevP1Offset;
                                int dPM1 = lumaPrev - pxPM1[1]; if (dPM1 < 0) dPM1 = -dPM1;
                                int dPP1 = lumaPrev - pxPP1[1]; if (dPP1 < 0) dPP1 = -dPP1;
                                int absGP = gradPrev < 0 ? -gradPrev : gradPrev;
                                if (absGP > 4 || dPM1 > 4 || dPP1 > 4)
                                {
                                    byte* pxCM1 = rowPtrCurr + xCurrM1Offset;
                                    byte* pxCP1 = rowPtrCurr + xCurrP1Offset;
                                    int dCM1 = lumaCurr - pxCM1[1]; if (dCM1 < 0) dCM1 = -dCM1;
                                    int dCP1 = lumaCurr - pxCP1[1]; if (dCP1 < 0) dCP1 = -dCP1;
                                    int absGC = gradCurr < 0 ? -gradCurr : gradCurr;
                                    if (absGC > 4 || dCM1 > 4 || dCP1 > 4)
                                    {
                                        pixErr = ComputeSubpixelPixelErr(
                                            pxPrev[0], lumaPrev, pxPrev[2],
                                            pxPM1[0], pxPM1[1], pxPM1[2],
                                            pxPP1[0], pxPP1[1], pxPP1[2],
                                            pxCurr[0], lumaCurr, pxCurr[2],
                                            pxCM1[0], pxCM1[1], pxCM1[2],
                                            pxCP1[0], pxCP1[1], pxCP1[2],
                                            lumaPrevLeft, lumaCurrLeft, gradPrev, gradCurr, gradErr, deadband, pixErr);
                                    }
                                }
                            }

                            bool isScrollEdge = (gradPrev > 5 || gradPrev < -5 || gradCurr > 5 || gradCurr < -5);
                            int w = isScrollEdge ? 10 : 1;
                            band1Diff += pixErr * w;
                            band1SampW += 3 * w;
                            if (isScrollEdge) band1Edges++;
                        }
                    }
                }

                long sliceDiff = band0Diff + band1Diff;
                long sampleWeight = band0SampW + band1SampW;
                double avgSliceErr = sampleWeight > 0 ? (double)sliceDiff / sampleWeight : 0.0;
                if (sampleWeight > 0)
                {
                    totalWeightedErr += avgSliceErr * rowWeight;
                    totalWeight += rowWeight;
                }
                double b0SliceAvg = (band0SampW > 0 && band0Edges > 0) ? (double)band0Diff / band0SampW : 0.0;
                if (band0SampW > 0 && band0Edges > 0)
                {
                    double b0SliceW = 1.0 + band0Edges * 2.5;
                    band0WeightedErr += b0SliceAvg * b0SliceW;
                    band0Weight += b0SliceW;
                }
                double b1SliceAvg = (band1SampW > 0 && band1Edges > 0) ? (double)band1Diff / band1SampW : 0.0;
                if (band1SampW > 0 && band1Edges > 0)
                {
                    double b1SliceW = 1.0 + band1Edges * 2.5;
                    band1WeightedErr += b1SliceAvg * b1SliceW;
                    band1Weight += b1SliceW;
                }

                if (isImportantSlice && (avgSliceErr > 16.0 || (band0Edges >= 2 && b0SliceAvg > 18.0) || (band1Edges >= 2 && b1SliceAvg > 18.0)))
                {
                    severeMismatchSlices++;
                }
                if (tPrev >= halfMeanText && tCurr >= halfMeanText && avgSliceErr < 14.0)
                {
                    matchedTextSlices++;
                }

                // Exact mathematical lower-bound branch-and-bound pruning
                slicesEvalCount++;
                if (canPrune && slicesEvalCount >= 8 && (slicesEvalCount & 7) == 0)
                {
                    int rem = activeEnd - 1 - sPrev;
                    double maxRemW = ((rem / impStride) + 1) * 10.0 + ((rem >> 2) + 1) * 0.5;
                    double lowerBound = (totalWeightedErr / (totalWeight + maxRemW)) * 0.45;
                    if (lowerBound > pruneLimit)
                    {
                        return pruneLimit + 1.0;
                    }
                }
            }

            double finalErr = totalWeight > 0 ? (totalWeightedErr / totalWeight) : 255.0;
            if (band0Weight >= 10.0 && band1Weight >= 10.0)
            {
                double b0Err = band0WeightedErr / band0Weight;
                double b1Err = band1WeightedErr / band1Weight;
                finalErr = finalErr * 0.45 + Math.Max(b0Err, b1Err) * 0.55;
            }
            if (severeMismatchSlices >= 4 && importantSlicesEvaluated > 0)
            {
                finalErr += ((double)severeMismatchSlices / importantSlicesEvaluated) * 18.0;
            }
            if (importantSlicesEvaluated < 3 && delta >= 5)
            {
                finalErr += (3 - importantSlicesEvaluated) * 5.0;
            }
            if (delta >= 5 && matchedTextSlices < 3 && importantSlicesEvaluated < 6)
            {
                finalErr += (3 - matchedTextSlices) * 4.0;
            }
            outSevereMismatchSlices = severeMismatchSlices;
            outMatchedTextSlices = matchedTextSlices;
            return finalErr;
        }

        private static int ComputeSubpixelPixelErr(
            int pB, int lumaPrev, int pR,
            int pM1B, int pM1G, int pM1R,
            int pP1B, int pP1G, int pP1R,
            int cB, int lumaCurr, int cR,
            int cM1B, int cM1G, int cM1R,
            int cP1B, int cP1G, int cP1R,
            int lumaPrevUp, int lumaCurrUp,
            int gradPrev, int gradCurr, int gradErr,
            int deadband, int pixErr)
        {
            // 1. Sharp prev vs blurred curr (half-step in curr)
            int bCM = (cB + cM1B) >> 1;
            int gCM = (lumaCurr + cM1G) >> 1;
            int rCM = (cR + cM1R) >> 1;
            int t1 = gradPrev - (gCM - lumaCurrUp); if (t1 < 0) t1 = -t1;
            int gradErrCM = (gradErr < t1 ? gradErr : t1) >> 1;
            int e1 = pB - bCM; if (e1 < 0) e1 = -e1; e1 -= deadband; if (e1 < 0) e1 = 0;
            int e2 = lumaPrev - gCM; if (e2 < 0) e2 = -e2; e2 -= deadband; if (e2 < 0) e2 = 0;
            int e3 = pR - rCM; if (e3 < 0) e3 = -e3; e3 -= deadband; if (e3 < 0) e3 = 0;
            int errCM = e1 + e2 + e3 + gradErrCM + 2;
            if (errCM < pixErr) pixErr = errCM;

            int bCP = (cB + cP1B) >> 1;
            int gCP = (lumaCurr + cP1G) >> 1;
            int rCP = (cR + cP1R) >> 1;
            t1 = gradPrev - (gCP - lumaCurrUp); if (t1 < 0) t1 = -t1;
            int t2 = gradPrev - (gCP - cM1G); if (t2 < 0) t2 = -t2;
            int gradErrCP = (t1 < t2 ? t1 : t2) >> 1;
            e1 = pB - bCP; if (e1 < 0) e1 = -e1; e1 -= deadband; if (e1 < 0) e1 = 0;
            e2 = lumaPrev - gCP; if (e2 < 0) e2 = -e2; e2 -= deadband; if (e2 < 0) e2 = 0;
            e3 = pR - rCP; if (e3 < 0) e3 = -e3; e3 -= deadband; if (e3 < 0) e3 = 0;
            int errCP = e1 + e2 + e3 + gradErrCP + 2;
            if (errCP < pixErr) pixErr = errCP;

            // 2. Blurred prev (half-step in prev) vs sharp curr
            int bPM = (pB + pM1B) >> 1;
            int gPM = (lumaPrev + pM1G) >> 1;
            int rPM = (pR + pM1R) >> 1;
            t1 = (gPM - lumaPrevUp) - gradCurr; if (t1 < 0) t1 = -t1;
            int gradErrPM = (gradErr < t1 ? gradErr : t1) >> 1;
            e1 = bPM - cB; if (e1 < 0) e1 = -e1; e1 -= deadband; if (e1 < 0) e1 = 0;
            e2 = gPM - lumaCurr; if (e2 < 0) e2 = -e2; e2 -= deadband; if (e2 < 0) e2 = 0;
            e3 = rPM - cR; if (e3 < 0) e3 = -e3; e3 -= deadband; if (e3 < 0) e3 = 0;
            int errPM = e1 + e2 + e3 + gradErrPM + 2;
            if (errPM < pixErr) pixErr = errPM;

            int bPP = (pB + pP1B) >> 1;
            int gPP = (lumaPrev + pP1G) >> 1;
            int rPP = (pR + pP1R) >> 1;
            t1 = (gPP - lumaPrevUp) - gradCurr; if (t1 < 0) t1 = -t1;
            t2 = (gPP - pM1G) - gradCurr; if (t2 < 0) t2 = -t2;
            int gradErrPP = (t1 < t2 ? t1 : t2) >> 1;
            e1 = bPP - cB; if (e1 < 0) e1 = -e1; e1 -= deadband; if (e1 < 0) e1 = 0;
            e2 = gPP - lumaCurr; if (e2 < 0) e2 = -e2; e2 -= deadband; if (e2 < 0) e2 = 0;
            e3 = rPP - cR; if (e3 < 0) e3 = -e3; e3 -= deadband; if (e3 < 0) e3 = 0;
            int errPP = e1 + e2 + e3 + gradErrPP + 2;
            if (errPP < pixErr) pixErr = errPP;

            return pixErr;
        }

        private static double SliceDifference(NormalizedFrame a, int sa, NormalizedFrame b, int sb, bool[] crossMask)
        {
            int offA = sa << SAMPLE_SHIFT;
            int offB = sb << SAMPLE_SHIFT;
            int offAM1 = (sa > 0 && sa != sb ? sa - 1 : sa) << SAMPLE_SHIFT;
            int offAP1 = (sa + 1 < a.PrimaryLen && sa != sb ? sa + 1 : sa) << SAMPLE_SHIFT;
            int offBM1 = (sb > 0 && sa != sb ? sb - 1 : sb) << SAMPLE_SHIFT;
            int offBP1 = (sb + 1 < b.PrimaryLen && sa != sb ? sb + 1 : sb) << SAMPLE_SHIFT;

            byte[] lumaA = a.LumaSamples;
            byte[] lumaB = b.LumaSamples;
            byte[] peakA = a.PeakContrast;
            byte[] peakB = b.PeakContrast;
            byte[] gradA = a.ScrollGrad;
            byte[] gradB = b.ScrollGrad;
            short[] chromaA = a.ChromaSamples;
            short[] chromaB = b.ChromaSamples;

            int diff = 0;
            int weightSum = 0;
            bool allowSub = (sa != sb);

            for (int i = 0; i < SAMPLE_COUNT; i++)
            {
                if (crossMask != null && !crossMask[i]) continue;
                int ia = offA + i;
                int ib = offB + i;
                int la = lumaA[ia];
                int lb = lumaB[ib];
                int rawDl = Math.Abs(la - lb);
                int dl = (la > 236 && lb > 236) ? Math.Max(0, rawDl - 10) : Math.Max(0, rawDl - 2);
                int dp = Math.Max(0, Math.Abs(peakA[ia] - peakB[ib]) - 6);
                int ga = gradA[ia];
                int gb = gradB[ib];
                int dg = Math.Abs(ga - gb);
                int dc = Math.Max(0, (Math.Abs(chromaA[ia] - chromaB[ib]) >> 1) - 6);

                int binCost = dl + dp + dg + dc;
                if (allowSub && binCost > 8)
                {
                    int iaM1 = offAM1 + i;
                    int iaP1 = offAP1 + i;
                    int ibM1 = offBM1 + i;
                    int ibP1 = offBP1 + i;
                    bool hasEdgeA = ga >= 4 || gradA[iaM1] >= 4 || gradA[iaP1] >= 4 || peakA[ia] >= 10;
                    bool hasEdgeB = gb >= 4 || gradB[ibM1] >= 4 || gradB[ibP1] >= 4 || peakB[ib] >= 10;
                    if (hasEdgeA && hasEdgeB)
                    {
                        int dpHalf = dp >> 1;

                        int lBM = (lb + lumaB[ibM1]) >> 1;
                        int gBM = (gb + gradB[ibM1]) >> 1;
                        int costBM = Math.Max(0, Math.Abs(la - lBM) - 3) + dpHalf + (Math.Abs(ga - gBM) >> 1) + dc + 2;
                        if (costBM < binCost) binCost = costBM;

                        int lBP = (lb + lumaB[ibP1]) >> 1;
                        int gBP = (gb + gradB[ibP1]) >> 1;
                        int costBP = Math.Max(0, Math.Abs(la - lBP) - 3) + dpHalf + (Math.Abs(ga - gBP) >> 1) + dc + 2;
                        if (costBP < binCost) binCost = costBP;

                        int lAM = (la + lumaA[iaM1]) >> 1;
                        int gAM = (ga + gradA[iaM1]) >> 1;
                        int costAM = Math.Max(0, Math.Abs(lAM - lb) - 3) + dpHalf + (Math.Abs(gAM - gb) >> 1) + dc + 2;
                        if (costAM < binCost) binCost = costAM;

                        int lAP = (la + lumaA[iaP1]) >> 1;
                        int gAP = (ga + gradA[iaP1]) >> 1;
                        int costAP = Math.Max(0, Math.Abs(lAP - lb) - 3) + dpHalf + (Math.Abs(gAP - gb) >> 1) + dc + 2;
                        if (costAP < binCost) binCost = costAP;
                    }
                }

                int w = (ga >= 6 || gb >= 6) ? 6 : 1;
                diff += binCost * w;
                weightSum += w;
            }

            return weightSum > 0 ? (double)diff / weightSum : 0.0;
        }

        private static unsafe NormalizedFrame ExtractNormalizedFrame(Bitmap bmp, ScrollDirection direction, int pxScale = 1)
        {
            int width = bmp.Width;
            int height = bmp.Height;
            int scale = Math.Max(1, pxScale);

            int primaryLen = direction == ScrollDirection.Vertical ? height : width;
            int crossLen = direction == ScrollDirection.Vertical ? width : height;
            int flatSize = primaryLen * SAMPLE_COUNT;

            byte[] lumaSamples = new byte[flatSize];
            byte[] peakContrast = new byte[flatSize];
            byte[] scrollGrad = new byte[flatSize];
            short[] chromaSamples = new short[flatSize];
            int[] edgeEnergy = new int[primaryLen];
            int[] textComplexity = new int[primaryLen];
            ulong[] rowHash = new ulong[primaryLen];

            int crossStart = Math.Min(LEADING_BORDER_MARGIN * scale, crossLen / 8);
            int crossEnd = Math.Max(crossStart + 4, crossLen - Math.Min(SCROLLBAR_MARGIN * scale, crossLen / 5));
            int activeCrossSpan = Math.Max(1, crossEnd - crossStart);

            // Precompute bin boundaries
            int* binC0 = stackalloc int[SAMPLE_COUNT];
            int* binC1 = stackalloc int[SAMPLE_COUNT];
            int* binStep = stackalloc int[SAMPLE_COUNT];
            for (int k = 0; k < SAMPLE_COUNT; k++)
            {
                int c0 = crossStart + (k * activeCrossSpan) / SAMPLE_COUNT;
                int c1 = crossStart + ((k + 1) * activeCrossSpan) / SAMPLE_COUNT;
                if (c1 <= c0) c1 = c0 + 1;
                binC0[k] = c0;
                binC1[k] = c1;
                binStep[k] = (c1 - c0) > 8 ? 2 : 1;
            }

            Rectangle rect = new Rectangle(0, 0, width, height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)data.Scan0;
                int stride = data.Stride;

                if (direction == ScrollDirection.Vertical)
                {
                    fixed (byte* pLuma = lumaSamples, pPeak = peakContrast, pGrad = scrollGrad)
                    fixed (short* pChroma = chromaSamples)
                    {
                        for (int p = 0; p < primaryLen; p++)
                        {
                            byte* row = scan0 + p * stride;
                            int rowOff = p << SAMPLE_SHIFT;
                            int prevOff = (p - 1) << SAMPLE_SHIFT;
                            int scrollAxisEnergySum = 0;
                            int textComplexitySum = 0;
                            ulong hash = 14695981039346656037UL;

                            for (int k = 0; k < SAMPLE_COUNT; k++)
                            {
                                int c0 = binC0[k];
                                int c1 = binC1[k];
                                int step = binStep[k];
                                int sumY = 0;
                                int sumC = 0;
                                int minY = 255;
                                int maxY = 0;
                                int count = 0;

                                for (int c = c0; c < c1; c += step)
                                {
                                    byte* px = row + (c << 2);
                                    int b = px[0];
                                    int g = px[1];
                                    int r = px[2];

                                    int yVal = (r * 77 + g * 150 + b * 29) >> 8;
                                    int cVal = (r - b) + (g - b);

                                    sumY += yVal;
                                    sumC += cVal;
                                    if (yVal < minY) minY = yVal;
                                    if (yVal > maxY) maxY = yVal;
                                    count++;
                                }

                                int meanY = sumY / count;
                                byte effectiveLuma = (byte)((meanY * 2 + minY) / 3);
                                byte contrastY = (byte)(maxY - minY);
                                short avgC = (short)(sumC / count);

                                int idx = rowOff + k;
                                pLuma[idx] = effectiveLuma;
                                pPeak[idx] = contrastY;
                                pChroma[idx] = avgC;

                                byte gradP = 0;
                                if (p > 0)
                                {
                                    int dl = effectiveLuma - pLuma[prevOff + k]; if (dl < 0) dl = -dl;
                                    int dp = contrastY - pPeak[prevOff + k]; if (dp < 0) dp = -dp;
                                    int gp = dl + (dp >> 1);
                                    gradP = (byte)(gp > 255 ? 255 : gp);
                                    scrollAxisEnergySum += gradP;
                                }
                                pGrad[idx] = gradP;

                                if (k > 0 && gradP > 5)
                                {
                                    int gradVar = gradP - pGrad[idx - 1]; if (gradVar < 0) gradVar = -gradVar;
                                    textComplexitySum += gradP + gradVar;
                                }

                                ulong quantized = (ulong)((effectiveLuma >> 2) ^ (contrastY >> 2) ^ (gradP >> 2));
                                hash ^= quantized;
                                hash *= 1099511628211UL;
                            }

                            edgeEnergy[p] = scrollAxisEnergySum / 8;
                            textComplexity[p] = textComplexitySum / 8;
                            rowHash[p] = hash;
                        }
                    }
                }
                else
                {
                    // Cache-friendly row-major extraction for Horizontal scrolling (eliminates column stride cache misses)
                    int[] sumYArr = new int[primaryLen];
                    int[] sumCArr = new int[primaryLen];
                    byte[] minYArr = new byte[primaryLen];
                    byte[] maxYArr = new byte[primaryLen];

                    fixed (byte* pLuma = lumaSamples, pPeak = peakContrast, pGrad = scrollGrad,
                                 pMinY = minYArr, pMaxY = maxYArr)
                    fixed (short* pChroma = chromaSamples)
                    fixed (int* pSumY = sumYArr, pSumC = sumCArr)
                    {
                        for (int k = 0; k < SAMPLE_COUNT; k++)
                        {
                            int c0 = binC0[k];
                            int c1 = binC1[k];
                            int step = binStep[k];
                            int count = 0;

                            for (int p = 0; p < primaryLen; p++)
                            {
                                pSumY[p] = 0;
                                pSumC[p] = 0;
                                pMinY[p] = 255;
                                pMaxY[p] = 0;
                            }

                            for (int c = c0; c < c1; c += step)
                            {
                                byte* row = scan0 + c * stride;
                                for (int p = 0; p < primaryLen; p++)
                                {
                                    int off = p << 2;
                                    int b = row[off];
                                    int g = row[off + 1];
                                    int r = row[off + 2];

                                    int yVal = (r * 77 + g * 150 + b * 29) >> 8;
                                    pSumY[p] += yVal;
                                    pSumC[p] += (r - b) + (g - b);
                                    if (yVal < pMinY[p]) pMinY[p] = (byte)yVal;
                                    if (yVal > pMaxY[p]) pMaxY[p] = (byte)yVal;
                                }
                                count++;
                            }

                            for (int p = 0; p < primaryLen; p++)
                            {
                                int meanY = pSumY[p] / count;
                                int minY = pMinY[p];
                                int maxY = pMaxY[p];
                                int idx = (p << SAMPLE_SHIFT) + k;
                                pLuma[idx] = (byte)((meanY * 2 + minY) / 3);
                                pPeak[idx] = (byte)(maxY - minY);
                                pChroma[idx] = (short)(pSumC[p] / count);
                            }
                        }

                        // Compute ScrollGrad, EdgeEnergy, TextComplexity, RowHash
                        for (int p = 0; p < primaryLen; p++)
                        {
                            int rowOff = p << SAMPLE_SHIFT;
                            int prevOff = (p - 1) << SAMPLE_SHIFT;
                            int scrollAxisEnergySum = 0;
                            int textComplexitySum = 0;
                            ulong hash = 14695981039346656037UL;

                            for (int k = 0; k < SAMPLE_COUNT; k++)
                            {
                                int idx = rowOff + k;
                                byte effectiveLuma = pLuma[idx];
                                byte contrastY = pPeak[idx];
                                byte gradP = 0;
                                if (p > 0)
                                {
                                    int dl = effectiveLuma - pLuma[prevOff + k]; if (dl < 0) dl = -dl;
                                    int dp = contrastY - pPeak[prevOff + k]; if (dp < 0) dp = -dp;
                                    int gp = dl + (dp >> 1);
                                    gradP = (byte)(gp > 255 ? 255 : gp);
                                    scrollAxisEnergySum += gradP;
                                }
                                pGrad[idx] = gradP;

                                if (k > 0 && gradP > 5)
                                {
                                    int gradVar = gradP - pGrad[idx - 1]; if (gradVar < 0) gradVar = -gradVar;
                                    textComplexitySum += gradP + gradVar;
                                }

                                ulong quantized = (ulong)((effectiveLuma >> 2) ^ (contrastY >> 2) ^ (gradP >> 2));
                                hash ^= quantized;
                                hash *= 1099511628211UL;
                            }

                            edgeEnergy[p] = scrollAxisEnergySum / 8;
                            textComplexity[p] = textComplexitySum / 8;
                            rowHash[p] = hash;
                        }
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            // Build 4x coarse pyramid along primary axis
            int coarseLen = primaryLen / COARSE_FACTOR;
            byte[] coarseLuma = new byte[coarseLen * SAMPLE_COUNT];
            byte[] coarsePeak = new byte[coarseLen * SAMPLE_COUNT];
            byte[] coarseGrad = new byte[coarseLen * SAMPLE_COUNT];
            int[] coarseEnergy = new int[coarseLen];
            int[] coarseTextComp = new int[coarseLen];

            fixed (byte* pL = lumaSamples, pP = peakContrast, pG = scrollGrad,
                         pCL = coarseLuma, pCP = coarsePeak, pCG = coarseGrad)
            {
                for (int c = 0; c < coarseLen; c++)
                {
                    int p0 = c * COARSE_FACTOR;
                    coarseEnergy[c] = edgeEnergy[p0] + edgeEnergy[p0 + 1] + edgeEnergy[p0 + 2] + edgeEnergy[p0 + 3];
                    coarseTextComp[c] = textComplexity[p0] + textComplexity[p0 + 1] + textComplexity[p0 + 2] + textComplexity[p0 + 3];

                    int off0 = p0 << SAMPLE_SHIFT;
                    int off1 = (p0 + 1) << SAMPLE_SHIFT;
                    int off2 = (p0 + 2) << SAMPLE_SHIFT;
                    int off3 = (p0 + 3) << SAMPLE_SHIFT;
                    int cOff = c << SAMPLE_SHIFT;

                    for (int k = 0; k < SAMPLE_COUNT; k++)
                    {
                        pCL[cOff + k] = (byte)((pL[off0 + k] + pL[off1 + k] + pL[off2 + k] + pL[off3 + k]) >> 2);

                        byte m0 = pP[off0 + k];
                        byte m1 = pP[off1 + k]; if (m1 > m0) m0 = m1;
                        byte m2 = pP[off2 + k]; if (m2 > m0) m0 = m2;
                        byte m3 = pP[off3 + k]; if (m3 > m0) m0 = m3;
                        pCP[cOff + k] = m0;

                        int gs = pG[off0 + k] + pG[off1 + k] + pG[off2 + k] + pG[off3 + k];
                        pCG[cOff + k] = (byte)(gs > 255 ? 255 : gs);
                    }
                }
            }

            return new NormalizedFrame
            {
                PrimaryLen = primaryLen,
                CrossLen = crossLen,
                LumaSamples = lumaSamples,
                PeakContrast = peakContrast,
                ScrollGrad = scrollGrad,
                ChromaSamples = chromaSamples,
                EdgeEnergy = edgeEnergy,
                TextComplexity = textComplexity,
                RowHash = rowHash,
                CoarseLen = coarseLen,
                CoarseLuma = coarseLuma,
                CoarsePeak = coarsePeak,
                CoarseGrad = coarseGrad,
                CoarseEnergy = coarseEnergy,
                CoarseTextComp = coarseTextComp
            };
        }

        public void Dispose()
        {
            ClearUndoStack();
            ClearLastUnmatched();
            DisposeStaticAnchor();
            DisposePreviewCanvas();
            _staticMap = null;
            if (_prevBitmap != null)
            {
                _prevBitmap.Dispose();
                _prevBitmap = null;
            }
            for (int i = 0; i < _strips.Count; i++)
            {
                if (_strips[i].Bitmap != null)
                {
                    _strips[i].Bitmap.Dispose();
                }
            }
            _strips.Clear();
        }
    }
}
