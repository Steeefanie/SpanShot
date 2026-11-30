using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SpanShot
{
    public static class SelfTestRunner
    {
        public static int RunAllTests()
        {
            Console.WriteLine("====================================================");
            Console.WriteLine(" SpanShot Stitching Engine Automated Accuracy Suite ");
            Console.WriteLine("====================================================");

            bool vPass = TestVerticalStitchingWithStickyHeaderAndScrollbar();
            bool hPass = TestHorizontalStitchingWithFrozenColumnAndScrollbar();
            bool sPass = TestSparseWhitespaceAndReverseScroll();
            bool tVertPass = TestSparseExcelTableVerticalStitchingNoLineShift();
            bool tHorizPass = TestSparseExcelTableHorizontalStitchingNoLineShift();
            bool webTablePass = TestEnterpriseWebTableWithWideFrozenLeftAndStaticTopBottom();
            bool v120Pass = TestV120FeaturesAndLocalization();
            bool floatOverlayPass = TestRetinaFloatingButtonsAndOverlaysElimination();
            bool edgeOverlayPass = TestEdgeCaseOverlaysFrostedHeaderAndStaticSidebar();

            Console.WriteLine("----------------------------------------------------");
            if (vPass && hPass && sPass && tVertPass && tHorizPass && webTablePass && v120Pass && floatOverlayPass && edgeOverlayPass)
            {
                Console.WriteLine("OVERALL RESULT: ALL 9 TEST SUITES PASSED (100% Pixel-Exact, 0 Line Shift, 0 Floating Ghosting)");
                return 0;
            }
            else
            {
                Console.WriteLine("OVERALL RESULT: SOME TESTS FAILED");
                return 1;
            }
        }

        private static bool TestVerticalStitchingWithStickyHeaderAndScrollbar()
        {
            Console.WriteLine("\n[Test 1] Vertical Scrolling Stitch (Sticky Header + Moving Scrollbar + Irregular Steps)");

            int viewportW = 500;
            int viewportH = 360;
            int fullDocH = 1200;
            int stickyHeaderH = 42;
            int stickyFooterH = 24;

            using (Bitmap fullDoc = RenderSyntheticDocument(viewportW, fullDocH))
            using (StitchEngine engine = new StitchEngine(ScrollDirection.Vertical))
            {
                int[] scrollSteps = new int[] { 0, 68, 115, 0, 93, 134, 82, 108 };
                int currentScrollY = 0;
                int expectedTotalH = viewportH;

                for (int i = 0; i < scrollSteps.Length; i++)
                {
                    int expectedDelta = scrollSteps[i];
                    currentScrollY += expectedDelta;

                    using (Bitmap viewport = ExtractVerticalViewportWithChrome(
                        fullDoc, viewportW, viewportH, currentScrollY, stickyHeaderH, stickyFooterH, fullDocH))
                    {
                        StitchResult res = engine.PushFrame(viewport);

                        if (i == 0)
                        {
                            if (res.Status != StitchStatus.FirstFrame) return false;
                        }
                        else if (expectedDelta == 0)
                        {
                            if (res.Status != StitchStatus.NoMovement || res.DeltaPixels != 0) return false;
                        }
                        else
                        {
                            expectedTotalH += expectedDelta;
                            int err = Math.Abs(res.DeltaPixels - expectedDelta);
                            Console.WriteLine("  Frame {0}: ExpectedDelta={1}px, ActualDelta={2}px (Err={3}px), Confidence={4:P1}, StickyHead={5}px",
                                i, expectedDelta, res.DeltaPixels, err, res.Confidence, res.DetectedStickyHead);

                            if (res.Status != StitchStatus.Stitched || err > 1)
                            {
                                Console.WriteLine("  [FAIL] Vertical delta mismatch!");
                                return false;
                            }
                        }
                    }
                }

                using (Bitmap stitched = engine.RenderStitchedBitmap())
                {
                    Console.WriteLine("  Final Stitched Size: {0} x {1} px (Expected Height: {2} px)",
                        stitched.Width, stitched.Height, expectedTotalH);
                    if (Math.Abs(stitched.Height - expectedTotalH) > 2) return false;
                }
            }

            Console.WriteLine("  -> [PASS] Vertical Scrolling Stitch Verified!");
            return true;
        }

        private static bool TestHorizontalStitchingWithFrozenColumnAndScrollbar()
        {
            Console.WriteLine("\n[Test 2] Horizontal Scrolling Stitch (Frozen Left Column + Bottom Scrollbar + Irregular Steps)");

            int viewportW = 420;
            int viewportH = 340;
            int fullDocW = 1400;
            int frozenLeftW = 48;
            int frozenRightW = 20;

            using (Bitmap fullWideSheet = RenderSyntheticWideSpreadsheet(fullDocW, viewportH))
            using (StitchEngine engine = new StitchEngine(ScrollDirection.Horizontal))
            {
                int[] scrollSteps = new int[] { 0, 74, 126, 0, 91, 145, 88, 112 };
                int currentScrollX = 0;
                int expectedTotalW = viewportW;

                for (int i = 0; i < scrollSteps.Length; i++)
                {
                    int expectedDelta = scrollSteps[i];
                    currentScrollX += expectedDelta;

                    using (Bitmap viewport = ExtractHorizontalViewportWithChrome(
                        fullWideSheet, viewportW, viewportH, currentScrollX, frozenLeftW, frozenRightW, fullDocW))
                    {
                        StitchResult res = engine.PushFrame(viewport);

                        if (i == 0)
                        {
                            if (res.Status != StitchStatus.FirstFrame) return false;
                        }
                        else if (expectedDelta == 0)
                        {
                            if (res.Status != StitchStatus.NoMovement || res.DeltaPixels != 0) return false;
                        }
                        else
                        {
                            expectedTotalW += expectedDelta;
                            int err = Math.Abs(res.DeltaPixels - expectedDelta);
                            Console.WriteLine("  Frame {0}: ExpectedDelta={1}px, ActualDelta={2}px (Err={3}px), Confidence={4:P1}, FrozenLeft={5}px",
                                i, expectedDelta, res.DeltaPixels, err, res.Confidence, res.DetectedStickyHead);

                            if (res.Status != StitchStatus.Stitched || err > 1)
                            {
                                Console.WriteLine("  [FAIL] Horizontal delta mismatch!");
                                return false;
                            }
                        }
                    }
                }

                using (Bitmap stitched = engine.RenderStitchedBitmap())
                {
                    Console.WriteLine("  Final Stitched Size: {0} x {1} px (Expected Width: {2} px)",
                        stitched.Width, stitched.Height, expectedTotalW);
                    if (Math.Abs(stitched.Width - expectedTotalW) > 2) return false;
                }
            }

            Console.WriteLine("  -> [PASS] Horizontal Scrolling Stitch Verified!");
            return true;
        }

        private static bool TestSparseWhitespaceAndReverseScroll()
        {
            Console.WriteLine("\n[Test 3] Reverse-Scroll Protection & Undo Recovery");

            int viewportW = 460;
            int viewportH = 340;
            int fullDocH = 1000;

            using (Bitmap fullDoc = RenderSyntheticDocument(viewportW, fullDocH))
            using (StitchEngine engine = new StitchEngine(ScrollDirection.Vertical))
            {
                using (Bitmap f0 = ExtractVerticalViewportWithChrome(fullDoc, viewportW, viewportH, 100, 0, 0, fullDocH))
                {
                    engine.PushFrame(f0);
                }

                using (Bitmap f1 = ExtractVerticalViewportWithChrome(fullDoc, viewportW, viewportH, 190, 0, 0, fullDocH))
                {
                    StitchResult r1 = engine.PushFrame(f1);
                    if (r1.Status != StitchStatus.Stitched || Math.Abs(r1.DeltaPixels - 90) > 1) return false;
                }

                using (Bitmap f2 = ExtractVerticalViewportWithChrome(fullDoc, viewportW, viewportH, 145, 0, 0, fullDocH))
                {
                    StitchResult r2 = engine.PushFrame(f2);
                    if (r2.Status != StitchStatus.ScrolledBackward || r2.TotalLength != viewportH + 90) return false;
                }

                using (Bitmap f3 = ExtractVerticalViewportWithChrome(fullDoc, viewportW, viewportH, 265, 0, 0, fullDocH))
                {
                    StitchResult r3 = engine.PushFrame(f3);
                    if (r3.Status != StitchStatus.Stitched || Math.Abs(r3.DeltaPixels - 75) > 1) return false;
                }

                bool undone = engine.UndoLastFrame();
                if (!undone || engine.TotalCanvasLength != viewportH + 90 || engine.FrameCount != 2) return false;
            }

            Console.WriteLine("  -> [PASS] Reverse-Scroll Protection & Undo Verified!");
            return true;
        }

        /// <summary>
        /// Specifically tests the user-reported bug:
        /// Pure white Excel-style table with uniform 32px row height, 1px gray grid lines,
        /// and sparse cell text where grid lines previously shifted or falsely triggered sticky-tail cutting.
        /// Verifies 0-pixel error against ground truth across the entire stitched table!
        /// </summary>
        private static bool TestSparseExcelTableVerticalStitchingNoLineShift()
        {
            Console.WriteLine("\n[Test 4] Sparse Excel-Style Table Vertical Stitch (Uniform 32px Rows, 1px Grid, Pixel-Exact Verification)");

            int tableW = 540;
            int viewportH = 320;
            int fullTableH = 1100;

            using (Bitmap groundTruthTable = RenderPureWhiteExcelTable(tableW, fullTableH, 32, 130))
            using (StitchEngine engine = new StitchEngine(ScrollDirection.Vertical))
            {
                // Include steps that are multiples of row height (64px) AND non-multiples (51px, 77px, 95px, 43px)
                int[] steps = new int[] { 0, 51, 64, 77, 95, 43, 88, 70 };
                int scrollY = 0;

                for (int i = 0; i < steps.Length; i++)
                {
                    scrollY += steps[i];
                    using (Bitmap frame = groundTruthTable.Clone(new Rectangle(0, scrollY, tableW, viewportH), PixelFormat.Format32bppArgb))
                    {
                        StitchResult res = engine.PushFrame(frame);
                        if (i > 0)
                        {
                            int err = Math.Abs(res.DeltaPixels - steps[i]);
                            Console.WriteLine("  Table Vert Step {0}: Expected={1}px, Actual={2}px (Err={3}px), StickyHead={4}px, StickyTail={5}px",
                                i, steps[i], res.DeltaPixels, err, res.DetectedStickyHead, res.DetectedStickyTail);
                            if (res.Status != StitchStatus.Stitched || err != 0)
                            {
                                Console.WriteLine("  [FAIL] Table vertical step had non-zero pixel error!");
                                return false;
                            }
                        }
                    }
                }

                int totalExpectedH = viewportH + scrollY;
                using (Bitmap stitched = engine.RenderStitchedBitmap())
                {
                    if (stitched.Height != totalExpectedH)
                    {
                        Console.WriteLine("  [FAIL] Stitched height {0} != expected {1}", stitched.Height, totalExpectedH);
                        return false;
                    }

                    // Pixel-by-pixel verification against groundTruthTable to ensure ZERO line shift or text occlusion!
                    int mismatchedPixels = CountMismatchedPixels(stitched, groundTruthTable, tableW, totalExpectedH);
                    Console.WriteLine("  Pixel-by-Pixel Ground Truth Comparison: {0} mismatched pixels out of {1}",
                        mismatchedPixels, tableW * totalExpectedH);
                    if (mismatchedPixels != 0)
                    {
                        Console.WriteLine("  [FAIL] Stitched table has pixel discrepancy / line shift!");
                        return false;
                    }
                }
            }

            Console.WriteLine("  -> [PASS] Sparse Excel Table Vertical Stitch: 0 Line Shift, 100% Identical to Ground Truth!");
            return true;
        }

        private static bool TestSparseExcelTableHorizontalStitchingNoLineShift()
        {
            Console.WriteLine("\n[Test 5] Sparse Excel-Style Table Horizontal Stitch (Uniform 120px Cols, 1px Grid, Pixel-Exact Verification)");

            int viewportW = 440;
            int tableH = 340;
            int fullTableW = 1300;

            using (Bitmap groundTruthTable = RenderPureWhiteExcelTable(fullTableW, tableH, 32, 120))
            using (StitchEngine engine = new StitchEngine(ScrollDirection.Horizontal))
            {
                int[] steps = new int[] { 0, 63, 120, 85, 97, 54, 110 };
                int scrollX = 0;

                for (int i = 0; i < steps.Length; i++)
                {
                    scrollX += steps[i];
                    using (Bitmap frame = groundTruthTable.Clone(new Rectangle(scrollX, 0, viewportW, tableH), PixelFormat.Format32bppArgb))
                    {
                        StitchResult res = engine.PushFrame(frame);
                        if (i > 0)
                        {
                            int err = Math.Abs(res.DeltaPixels - steps[i]);
                            Console.WriteLine("  Table Horiz Step {0}: Expected={1}px, Actual={2}px (Err={3}px), StickyHead={4}px, StickyTail={5}px",
                                i, steps[i], res.DeltaPixels, err, res.DetectedStickyHead, res.DetectedStickyTail);
                            if (res.Status != StitchStatus.Stitched || err != 0)
                            {
                                Console.WriteLine("  [FAIL] Table horizontal step had non-zero pixel error!");
                                return false;
                            }
                        }
                    }
                }

                int totalExpectedW = viewportW + scrollX;
                using (Bitmap stitched = engine.RenderStitchedBitmap())
                {
                    if (stitched.Width != totalExpectedW)
                    {
                        Console.WriteLine("  [FAIL] Stitched width {0} != expected {1}", stitched.Width, totalExpectedW);
                        return false;
                    }

                    int mismatchedPixels = CountMismatchedPixels(stitched, groundTruthTable, totalExpectedW, tableH);
                    Console.WriteLine("  Pixel-by-Pixel Ground Truth Comparison: {0} mismatched pixels out of {1}",
                        mismatchedPixels, totalExpectedW * tableH);
                    if (mismatchedPixels != 0)
                    {
                        Console.WriteLine("  [FAIL] Stitched horizontal table has pixel discrepancy / line shift!");
                        return false;
                    }
                }
            }

            Console.WriteLine("  -> [PASS] Sparse Excel Table Horizontal Stitch: 0 Line Shift, 100% Identical to Ground Truth!");
            return true;
        }

        private static Bitmap RenderPureWhiteExcelTable(int width, int height, int rowH, int colW)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (Pen gridPen = new Pen(Color.FromArgb(212, 216, 222), 1f))
            using (Font cellFont = new Font("Consolas", 9f, FontStyle.Regular))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                // 100% uniform white background like real Excel / Feishu sheet
                g.Clear(Color.White);

                for (int y = 0; y < height; y += rowH)
                {
                    g.DrawLine(gridPen, 0, y, width, y);
                }
                for (int x = 0; x < width; x += colW)
                {
                    g.DrawLine(gridPen, x, 0, x, height);
                }

                // Sparse cell text (lots of whitespace inside each cell, only small text in left portion)
                int rows = height / rowH;
                int cols = width / colW;
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        int x = c * colW;
                        int y = r * rowH;
                        string cellVal = (c == 0)
                            ? string.Format("{0}", 1001 + r)
                            : string.Format("C{0}:${1:N2}", c, (r + 1) * 37.5 + (c + 1) * 14.2);
                        g.DrawString(cellVal, cellFont, Brushes.Black, x + 8, y + 7);
                    }
                }
            }
            return bmp;
        }

        private static unsafe int CountMismatchedPixels(Bitmap a, Bitmap b, int w, int h)
        {
            Rectangle r = new Rectangle(0, 0, w, h);
            BitmapData da = a.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData db = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int mismatches = 0;
            try
            {
                byte* pa = (byte*)da.Scan0;
                byte* pb = (byte*)db.Scan0;
                for (int y = 0; y < h; y++)
                {
                    int* rowA = (int*)(pa + y * da.Stride);
                    int* rowB = (int*)(pb + y * db.Stride);
                    for (int x = 0; x < w; x++)
                    {
                        if (rowA[x] != rowB[x]) mismatches++;
                    }
                }
            }
            finally
            {
                a.UnlockBits(da);
                b.UnlockBits(db);
            }
            return mismatches;
        }

        private static Bitmap RenderSyntheticDocument(int width, int height)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font f = new Font("Consolas", 10f, FontStyle.Bold))
            {
                g.Clear(Color.FromArgb(252, 252, 255));
                for (int y = 10; y < height - 24; y += 28)
                {
                    int lineIdx = y / 28;
                    Color rowBg = (lineIdx % 2 == 0) ? Color.White : Color.FromArgb(240, 245, 252);
                    using (SolidBrush b = new SolidBrush(rowBg))
                    {
                        g.FillRectangle(b, 10, y, width - 30, 24);
                    }
                    Color tagColor = Color.FromArgb((lineIdx * 53) % 200, (lineIdx * 97) % 180, (lineIdx * 31) % 210);
                    using (SolidBrush tb = new SolidBrush(tagColor))
                    {
                        g.FillRectangle(tb, 16, y + 3, 36, 18);
                    }
                    g.DrawString(string.Format("Line #{0:D3} - SpanShot Vertical Content Verification Row [{1}]", lineIdx, y * 17),
                        f, Brushes.Black, 60, y + 3);
                }
            }
            return bmp;
        }

        private static Bitmap ExtractVerticalViewportWithChrome(
            Bitmap fullDoc, int vw, int vh, int scrollY, int stickyHeaderH, int stickyFooterH, int totalDocH)
        {
            Bitmap view = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(view))
            using (Font headerFont = new Font("Segoe UI", 10f, FontStyle.Bold))
            {
                int bodyH = vh - stickyHeaderH - stickyFooterH;
                g.DrawImage(fullDoc,
                    new Rectangle(0, stickyHeaderH, vw, bodyH),
                    new Rectangle(0, stickyHeaderH + scrollY, vw, bodyH),
                    GraphicsUnit.Pixel);

                if (stickyHeaderH > 0)
                {
                    g.FillRectangle(Brushes.DarkSlateBlue, 0, 0, vw, stickyHeaderH);
                    g.DrawString("STICKY NAVBAR HEADER (FIXED)", headerFont, Brushes.White, 14, 10);
                }

                if (stickyFooterH > 0)
                {
                    g.FillRectangle(Brushes.DimGray, 0, vh - stickyFooterH, vw, stickyFooterH);
                }

                g.FillRectangle(Brushes.LightGray, vw - 12, stickyHeaderH, 12, bodyH);
                int thumbY = stickyHeaderH + (scrollY * (bodyH - 40)) / Math.Max(1, totalDocH - vh);
                g.FillRectangle(Brushes.DodgerBlue, vw - 11, thumbY, 10, 40);
            }
            return view;
        }

        private static Bitmap RenderSyntheticWideSpreadsheet(int width, int height)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font f = new Font("Consolas", 9.5f, FontStyle.Bold))
            using (Pen gridPen = new Pen(Color.FromArgb(205, 214, 226), 1f))
            {
                g.Clear(Color.White);
                int colW = 110;
                int rowH = 36;
                for (int c = 0; c < width / colW; c++)
                {
                    for (int r = 0; r < height / rowH; r++)
                    {
                        int x = c * colW;
                        int y = r * rowH;
                        Color bg = ((c + r) % 2 == 0) ? Color.White : Color.FromArgb(243, 247, 253);
                        using (SolidBrush b = new SolidBrush(bg))
                        {
                            g.FillRectangle(b, x, y, colW, rowH);
                        }
                        g.DrawRectangle(gridPen, x, y, colW, rowH);

                        Color indicator = Color.FromArgb((c * 67 + r * 29) % 210, (c * 37 + r * 71) % 190, (c * 83) % 220);
                        using (SolidBrush ib = new SolidBrush(indicator))
                        {
                            g.FillRectangle(ib, x + 5, y + 6, 14, 22);
                        }
                        g.DrawString(string.Format("C{0:D2}R{1:D2}", c, r), f, Brushes.DarkSlateGray, x + 24, y + 9);
                    }
                }
            }
            return bmp;
        }

        private static Bitmap ExtractHorizontalViewportWithChrome(
            Bitmap fullSheet, int vw, int vh, int scrollX, int frozenLeftW, int frozenRightW, int totalDocW)
        {
            Bitmap view = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(view))
            {
                int bodyW = vw - frozenLeftW - frozenRightW;
                g.DrawImage(fullSheet,
                    new Rectangle(frozenLeftW, 0, bodyW, vh),
                    new Rectangle(frozenLeftW + scrollX, 0, bodyW, vh),
                    GraphicsUnit.Pixel);

                if (frozenLeftW > 0)
                {
                    g.FillRectangle(Brushes.Teal, 0, 0, frozenLeftW, vh);
                }

                if (frozenRightW > 0)
                {
                    g.FillRectangle(Brushes.SlateGray, vw - frozenRightW, 0, frozenRightW, vh);
                }

                g.FillRectangle(Brushes.LightGray, frozenLeftW, vh - 12, bodyW, 12);
                int thumbX = frozenLeftW + (scrollX * (bodyW - 40)) / Math.Max(1, totalDocW - vw);
                g.FillRectangle(Brushes.MediumSeaGreen, thumbX, vh - 11, 40, 10);
            }
            return view;
        }

        private static bool TestEnterpriseWebTableWithWideFrozenLeftAndStaticTopBottom()
        {
            Console.WriteLine("\n[Test 6] Enterprise Web Table (53% Frozen Left + Repetitive Input Boxes + Hover Noise + Large/Small Steps)");

            int vw = 900;
            int vh = 260;
            int frozenLeftW = 476; // 53% of width!
            int topBarH = 90;      // 35% of height!
            int bottomBarH = 64;   // 25% of height!
            int bodyScrollW = 2200;

            using (Bitmap scrollColsBmp = RenderEnterpriseScrollableColumns(bodyScrollW, vh - topBarH - bottomBarH))
            using (StitchEngine engine = new StitchEngine(ScrollDirection.Horizontal))
            {
                // Includes:
                // - Initial stationary hover frame right after FirstFrame (steps[1] = 0px) before any scroll
                // - Fractional/subpixel steps (28.5px, 35.5px) across 5 identical "[ 请输入 ]" columns (guards against 125%/150% DPI subpixel failure)
                // - Subpixel settling twitch (0.6px) + input-box hover/focus border change (guards against duplicate stitch on smooth-scroll tail)
                // - Large step (182px > 165px colW) across identical "[ 请输入 ]" columns (guards against -165px alias)
                // - Steps across empty-data-cell columns (c=5..8 where only 14px header text moves)
                float[] steps = new float[] { 0f, 0f, 28.5f, 35.5f, 0.6f, 181.4f, 74.5f, 0f, 104.5f, 66f, 84f, 78.5f, 95.5f, 62f };
                float curScrollX = 0f;
                float lastStitchedScrollX = 0f;
                int expectedTotalW = vw;

                for (int i = 0; i < steps.Length; i++)
                {
                    float stepDelta = steps[i];
                    curScrollX += stepDelta;
                    bool hoverRow = (i % 2 == 1);
                    bool focusInputBox = (stepDelta < 2.0f && i > 0);

                    using (Bitmap frame = RenderEnterpriseTableViewport(
                        scrollColsBmp, vw, vh, frozenLeftW, topBarH, bottomBarH, curScrollX, bodyScrollW, hoverRow, focusInputBox))
                    {
                        StitchResult res = engine.PushFrame(frame);
                        if (i == 0)
                        {
                            if (res.Status != StitchStatus.FirstFrame) return false;
                            continue;
                        }

                        if (stepDelta < 2.0f)
                        {
                            Console.WriteLine("  WebTable Hover/SubpixelSettle Step {0} (shift={1:F1}px): Expected=NoMovement, ActualStatus={2}, ActualDelta={3}px",
                                i, stepDelta, res.Status, res.DeltaPixels);
                            if (res.Status != StitchStatus.NoMovement || res.DeltaPixels != 0)
                            {
                                Console.WriteLine("  -> [FAIL] Hover or subpixel settling frame caused false/duplicate stitch!");
                                return false;
                            }
                            continue;
                        }

                        int expectedDelta = (int)Math.Round(curScrollX - lastStitchedScrollX);
                        lastStitchedScrollX = curScrollX;
                        expectedTotalW += res.DeltaPixels;
                        int err = Math.Abs(res.DeltaPixels - expectedDelta);
                        Console.WriteLine("  WebTable Horiz Step {0}: Status={1}, Expected={2}px, Actual={3}px (Err={4}px), FrozenLeft={5}px, Conf={6:F3}",
                            i, res.Status, expectedDelta, res.DeltaPixels, err, res.DetectedStickyHead, res.Confidence);

                        if (res.Status != StitchStatus.Stitched || err > 1)
                        {
                            Console.WriteLine("  -> [FAIL] Enterprise web table step failed!");
                            return false;
                        }
                    }
                }

                using (Bitmap stitched = engine.RenderStitchedBitmap())
                {
                    Console.WriteLine("  Final Stitched WebTable Size: {0} x {1} px (Expected Width: {2} px)",
                        stitched.Width, stitched.Height, expectedTotalW);
                    if (Math.Abs(stitched.Width - expectedTotalW) > 4)
                    {
                        Console.WriteLine("  -> [FAIL] Final stitched width mismatch!");
                        return false;
                    }
                }

                Console.WriteLine("  -> [PASS] Enterprise Web Table Horizontal Stitch Verified!");
                return true;
            }
        }

        private static Bitmap RenderEnterpriseScrollableColumns(int width, int height)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font headerFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (Font cellFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular))
            using (Pen borderPen = new Pen(Color.FromArgb(235, 238, 245), 1f))
            using (Pen inputPen = new Pen(Color.FromArgb(215, 218, 226), 1f))
            {
                g.Clear(Color.White);
                int headerH = 44;
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(248, 248, 249)))
                {
                    g.FillRectangle(hb, 0, 0, width, headerH);
                }
                g.DrawLine(borderPen, 0, 0, width, 0);
                g.DrawLine(borderPen, 0, headerH, width, headerH);
                g.DrawLine(borderPen, 0, height - 1, width, height - 1);

                string[] colTitles = new string[]
                {
                    "本次申报金额 (含税)", "本次申报金额 (不含税)", "本次申报税额", "累计申报金额 (含税)",
                    "累计申报金额 (不含税)", "质保金比例 (%)", "本次核减金额", "累计支付金额",
                    "已开票金额 (含税: ...", "不含税开票额", "增值税税额", "备注"
                };
                int colW = 165;
                for (int c = 0; c < width / colW; c++)
                {
                    int x = c * colW;
                    g.DrawLine(borderPen, x, 0, x, height);
                    string title = colTitles[c % colTitles.Length];
                    g.DrawString(title, headerFont, Brushes.Black, x + 18, 13);

                    if (c <= 4)
                    {
                        // 5 consecutive columns with IDENTICAL "请输入" input boxes!
                        g.DrawRectangle(inputPen, x + 16, headerH + 12, colW - 32, 34);
                        g.DrawString("请输入", cellFont, Brushes.Silver, x + 56, headerH + 20);
                    }
                    else if (c >= 5 && c <= 8)
                    {
                        // Columns in the second half with COMPLETELY EMPTY white data cells (only header text moves!)
                    }
                    else
                    {
                        g.DrawString("0", cellFont, Brushes.DimGray, x + 76, headerH + 22);
                    }
                }
            }
            return bmp;
        }

        private static Bitmap RenderEnterpriseTableViewport(
            Bitmap scrollColsBmp, int vw, int vh, int frozenLeftW, int topBarH, int bottomBarH, float scrollX, int totalScrollW, bool rowHover, bool focusInputBox)
        {
            Bitmap bmp = new Bitmap(vw, vh, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font fBold = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold))
            using (Font fReg = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular))
            using (Pen linePen = new Pen(Color.FromArgb(235, 238, 245), 1f))
            using (Pen btnPen = new Pen(Color.FromArgb(64, 158, 255), 1f))
            {
                g.Clear(Color.White);

                // 1. Static top bar (35% of height: "分包合同结算明细", "+ 添加行", "删除")
                g.DrawString("分包合同结算明细", fReg, Brushes.DodgerBlue, 10, 14);
                g.DrawLine(linePen, 120, 22, vw - 10, 22);
                g.DrawRectangle(btnPen, 10, 42, 74, 30);
                g.DrawString("+ 添加行", fReg, Brushes.DodgerBlue, 18, 49);
                g.DrawRectangle(btnPen, 94, 42, 62, 30);
                g.DrawString("删除", fReg, Brushes.DodgerBlue, 110, 49);

                // 2. Frozen left columns (53% of width: checkbox, 序号, 结算明细编号, 子项编号)
                int bodyH = vh - topBarH - bottomBarH;
                using (SolidBrush hb = new SolidBrush(Color.FromArgb(248, 248, 249)))
                {
                    g.FillRectangle(hb, 10, topBarH, frozenLeftW - 10, 44);
                }
                if (rowHover)
                {
                    using (SolidBrush hoverB = new SolidBrush(Color.FromArgb(245, 247, 250)))
                    {
                        g.FillRectangle(hoverB, 10, topBarH + 45, frozenLeftW - 10, bodyH - 45);
                    }
                }
                g.DrawRectangle(linePen, 10, topBarH, frozenLeftW - 10, bodyH);
                g.DrawString("序号", fBold, Brushes.Black, 100, topBarH + 13);
                g.DrawString("结算明细编号", fBold, Brushes.Black, 200, topBarH + 13);
                g.DrawString("子项编号", fBold, Brushes.Black, 355, topBarH + 13);

                g.DrawString("1", fReg, Brushes.Black, 112, topBarH + 66);
                g.DrawString("10053064820001", fReg, Brushes.SteelBlue, 335, topBarH + 66);

                // Vertical frozen column shadow line at x = frozenLeftW
                using (Pen shadowPen = new Pen(Color.FromArgb(215, 220, 228), 2f))
                {
                    g.DrawLine(shadowPen, frozenLeftW - 1, topBarH, frozenLeftW - 1, vh - 10);
                }

                // 3. Scrollable right columns (47% of width, 40% of height) with subpixel bilinear interpolation support
                int rightW = vw - frozenLeftW - 8;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(scrollColsBmp,
                    new RectangleF(frozenLeftW, topBarH, rightW, bodyH),
                    new RectangleF(scrollX, 0f, rightW, bodyH),
                    GraphicsUnit.Pixel);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                int intScrollX = (int)Math.Round(scrollX);
                if (focusInputBox)
                {
                    // Simulate mouse hovering/focusing an input box inside the scrollable region (changing 133px border color!)
                    int colW = 165;
                    int firstVisibleCol = (intScrollX / colW) + 1;
                    int boxScreenX = frozenLeftW + (firstVisibleCol * colW - intScrollX) + 16;
                    if (boxScreenX >= frozenLeftW && boxScreenX + (colW - 32) < frozenLeftW + rightW)
                    {
                        using (Pen focusPen = new Pen(Color.FromArgb(64, 158, 255), 1f))
                        {
                            g.DrawRectangle(focusPen, boxScreenX, topBarH + 44 + 12, colW - 32, 34);
                        }
                    }
                }
                if (rowHover)
                {
                    for (int y = topBarH + 45; y < topBarH + bodyH; y++)
                    {
                        for (int x = frozenLeftW; x < frozenLeftW + rightW; x++)
                        {
                            Color c = bmp.GetPixel(x, y);
                            if (c.R > 248 && c.G > 248 && c.B > 248)
                            {
                                bmp.SetPixel(x, y, Color.FromArgb(245, 247, 250));
                            }
                        }
                    }
                }

                // 4. Stationary right-edge vertical scrollbar thumb (x = vw - 12 .. vw - 6) + Opposite-moving horizontal scrollbar thumb
                using (SolidBrush vsbBrush = new SolidBrush(Color.FromArgb(194, 195, 196)))
                {
                    g.FillRectangle(vsbBrush, vw - 12, topBarH + 46, 7, bodyH - 48);
                }

                int sbY = topBarH + bodyH;
                int thumbW = 110;
                int thumbX = frozenLeftW + (intScrollX * Math.Max(10, rightW - thumbW)) / Math.Max(1, totalScrollW - rightW);
                using (SolidBrush sbBrush = new SolidBrush(Color.FromArgb(193, 193, 193)))
                {
                    g.FillRectangle(sbBrush, thumbX, sbY, thumbW, 7);
                }

                g.DrawRectangle(linePen, 10, sbY + 8, vw - 18, bottomBarH - 16);
                g.DrawString("合计:", fReg, Brushes.Black, 105, sbY + 24);
            }
            return bmp;
        }

        private static bool TestV120FeaturesAndLocalization()
        {
            Console.WriteLine("\n[Test 7] v1.2.2 Parity (Version + 10-Language L10n + Window Shadow PNG + Ceramic Icon & Transparent Tray)");

            // 1. Version check
            if (!string.Equals(UpdateManager.CurrentVersion, "1.2.2", StringComparison.Ordinal))
            {
                Console.WriteLine("  -> [FAIL] Expected version 1.2.2, got: " + UpdateManager.CurrentVersion);
                return false;
            }
            Console.WriteLine("  Version Check: v" + UpdateManager.CurrentVersion + " OK");

            // 2. 10-language localization & locale code resolution
            AppLanguage savedLang = L10n.Current;
            try
            {
                if (AppLanguageExtensions.AllLanguages.Length != 10)
                {
                    Console.WriteLine("  -> [FAIL] Expected 10 languages!");
                    return false;
                }
                if (AppLanguageExtensions.FromCode("zh-CN") != AppLanguage.ZhHans ||
                    AppLanguageExtensions.FromCode("zh-TW") != AppLanguage.ZhHant ||
                    AppLanguageExtensions.FromCode("zh-HK") != AppLanguage.ZhHant ||
                    AppLanguageExtensions.FromCode("en-US") != AppLanguage.En ||
                    AppLanguageExtensions.FromCode("ja-JP") != AppLanguage.Ja ||
                    AppLanguageExtensions.FromCode("ko-KR") != AppLanguage.Ko ||
                    AppLanguageExtensions.FromCode("fr-FR") != AppLanguage.Fr ||
                    AppLanguageExtensions.FromCode("de-DE") != AppLanguage.De ||
                    AppLanguageExtensions.FromCode("es-ES") != AppLanguage.Es ||
                    AppLanguageExtensions.FromCode("pt-BR") != AppLanguage.Pt ||
                    AppLanguageExtensions.FromCode("ru-RU") != AppLanguage.Ru)
                {
                    Console.WriteLine("  -> [FAIL] Locale code resolution mismatch!");
                    return false;
                }

                for (int i = 0; i < AppLanguageExtensions.AllLanguages.Length; i++)
                {
                    AppLanguage lang = AppLanguageExtensions.AllLanguages[i];
                    L10n.SetLanguage(lang, false);
                    if (string.IsNullOrEmpty(L10n.StartCapture) ||
                        string.IsNullOrEmpty(L10n.SectionCaptureAndSave) ||
                        string.IsNullOrEmpty(L10n.WindowShadowLabel) ||
                        string.IsNullOrEmpty(L10n.WindowShadowHint) ||
                        string.IsNullOrEmpty(L10n.SectionSystemAndBg) ||
                        string.IsNullOrEmpty(L10n.PreviewFinish))
                    {
                        Console.WriteLine("  -> [FAIL] Empty localized string in " + lang.ToCode());
                        return false;
                    }
                }
                Console.WriteLine("  10-Language L10n Matrix: zh-Hans / zh-Hant / en / ja / ko / fr / de / es / pt / ru OK");
            }
            finally
            {
                L10n.SetLanguage(savedLang, false);
            }

            // 3. Window rounded-corner + dual drop shadow transparent PNG rendering (200% DPI scale = 2.0)
            using (Bitmap winSrc = new Bitmap(200, 140, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(winSrc))
                {
                    g.Clear(Color.FromArgb(255, 64, 128, 220));
                }
                using (Bitmap shadowed = ScreenCapturer.RenderWindowWithShadow(winSrc, 2.0f))
                {
                    // Expected padding at 2.0x: L=76, R=76, T=52, B=100 -> 352 x 292
                    if (shadowed.Width != 352 || shadowed.Height != 292)
                    {
                        Console.WriteLine("  -> [FAIL] Shadowed bitmap size mismatch: " + shadowed.Width + "x" + shadowed.Height);
                        return false;
                    }
                    Color cornerAlpha = shadowed.GetPixel(0, 0);
                    Color centerPx = shadowed.GetPixel(176, 122);
                    Color maskedWinCorner = shadowed.GetPixel(76, 52);
                    Color bottomShadowPx = shadowed.GetPixel(176, 216);

                    if (cornerAlpha.A != 0)
                    {
                        Console.WriteLine("  -> [FAIL] Outer PNG corner is not 100% transparent! Alpha=" + cornerAlpha.A);
                        return false;
                    }
                    if (centerPx.A != 255 || Math.Abs(centerPx.R - 64) > 1 || Math.Abs(centerPx.G - 128) > 1 || Math.Abs(centerPx.B - 220) > 1)
                    {
                        Console.WriteLine("  -> [FAIL] Window interior RGB/Alpha altered!");
                        return false;
                    }
                    if (maskedWinCorner.A > 40)
                    {
                        Console.WriteLine("  -> [FAIL] Window corner was not superellipse-masked! Alpha=" + maskedWinCorner.A);
                        return false;
                    }
                    if (bottomShadowPx.A < 5 || bottomShadowPx.A > 130)
                    {
                        Console.WriteLine("  -> [FAIL] Unexpected drop shadow alpha beneath window: Alpha=" + bottomShadowPx.A);
                        return false;
                    }
                    Console.WriteLine("  Window Shadow PNG (2x DPI): Size=352x292, OuterAlpha=0, DropShadowAlpha=" + bottomShadowPx.A + " OK");
                }
            }

            // 4. v1.2.0 Ceramic-White AppIcon & 100% Transparent TrayIcon
            using (Bitmap appBmp = AppIcon.RenderIconBitmap(256))
            using (Bitmap trayBmp = AppIcon.RenderTrayIconBitmap(32, Color.White))
            {
                Color appOuter = appBmp.GetPixel(0, 0);
                Color appCeramicTop = appBmp.GetPixel(128, 30);
                Color appCenterJewel = appBmp.GetPixel(128, 128);

                if (appOuter.A != 0)
                {
                    Console.WriteLine("  -> [FAIL] AppIcon outer corner not transparent! Alpha=" + appOuter.A);
                    return false;
                }
                if (appCeramicTop.A != 255 || appCeramicTop.R < 235 || appCeramicTop.G < 235 || appCeramicTop.B < 235)
                {
                    Console.WriteLine("  -> [FAIL] AppIcon squircle is not ceramic white! RGB=" + appCeramicTop);
                    return false;
                }
                if (appCenterJewel.A != 255 || appCenterJewel.B < appCenterJewel.R + 60)
                {
                    Console.WriteLine("  -> [FAIL] AppIcon center Apple-Blue jewel missing! RGB=" + appCenterJewel);
                    return false;
                }

                Color trayCorner = trayBmp.GetPixel(0, 0);
                Color trayTopGap = trayBmp.GetPixel(16, 4);
                Color trayCenterDot = trayBmp.GetPixel(16, 16);

                if (trayCorner.A != 0 || trayTopGap.A != 0)
                {
                    Console.WriteLine("  -> [FAIL] TrayIcon background is not 100% transparent! CornerA=" + trayCorner.A + ", TopGapA=" + trayTopGap.A);
                    return false;
                }
                if (trayCenterDot.A < 235)
                {
                    Console.WriteLine("  -> [FAIL] TrayIcon center dot missing! Alpha=" + trayCenterDot.A);
                    return false;
                }
                Console.WriteLine("  Ceramic-White AppIcon & Transparent TrayIcon Verified OK");
            }

            Console.WriteLine("  -> [PASS] All v1.2.2 Parity Checks Verified!");
            return true;
        }

        private static unsafe int CountRegionMismatchedPixels(Bitmap a, Bitmap b, int y0, int y1, int x0, int x1)
        {
            int w = Math.Min(a.Width, b.Width);
            int h = Math.Min(a.Height, b.Height);
            int cy0 = Math.Max(0, y0);
            int cy1 = Math.Min(h, y1);
            int cx0 = Math.Max(0, x0);
            int cx1 = Math.Min(w, x1);
            if (cy0 >= cy1 || cx0 >= cx1) return 0;

            BitmapData da = a.LockBits(new Rectangle(0, 0, a.Width, a.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData db = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int mismatches = 0;
            try
            {
                byte* pa = (byte*)da.Scan0;
                byte* pb = (byte*)db.Scan0;
                for (int y = cy0; y < cy1; y++)
                {
                    int* rowA = (int*)(pa + y * da.Stride);
                    int* rowB = (int*)(pb + y * db.Stride);
                    for (int x = cx0; x < cx1; x++)
                    {
                        if (rowA[x] != rowB[x]) mismatches++;
                    }
                }
            }
            finally
            {
                b.UnlockBits(db);
                a.UnlockBits(da);
            }
            return mismatches;
        }

        private static void FillBorderRect(Graphics g, Color color, int x, int y, int w, int h, int thickness)
        {
            using (SolidBrush b = new SolidBrush(color))
            {
                g.FillRectangle(b, x, y, w, thickness);
                g.FillRectangle(b, x, y + h - thickness, w, thickness);
                g.FillRectangle(b, x, y, thickness, h);
                g.FillRectangle(b, x + w - thickness, y, thickness, h);
            }
        }

        /// <summary>
        /// Tests elimination of real-world floating UI overlays at 2x HiDPI across mixed 30fps small &amp; large steps:
        /// - Bottom-center white circular/square "Scroll to Bottom ↓" button with subtle border &amp; drop shadow
        /// - Bottom sticky chat input box with padding &amp; blinking text cursor
        /// - Top-center floating "3 New Msgs" pill
        /// - Mid-screen right-edge floating "AI" FAB (requires true 2D bidirectional clean-frame patching)
        /// - Delayed "Back to Top ↑" floating button appearing only from Frame 3 onward
        /// </summary>
        private static bool TestRetinaFloatingButtonsAndOverlaysElimination()
        {
            Console.WriteLine("\n[Test 8] HiDPI 2x Floating Buttons & Overlays Elimination (Bottom Down/Up FAB + Mid FAB + Top Pill + Sticky Input)");

            int vw = 1000;
            int vh = 800;
            int fullDocH = 3200;

            using (Bitmap cleanDoc = new Bitmap(vw, fullDocH, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(cleanDoc))
                using (Font textFont = new Font("Segoe UI", 22f, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.White);
                    for (int y = 16; y < fullDocH - 56; y += 60)
                    {
                        int idx = y / 60;
                        Color rowBg = (idx % 2 == 0) ? Color.White : Color.FromArgb(246, 249, 254);
                        using (SolidBrush rb = new SolidBrush(rowBg))
                        {
                            g.FillRectangle(rb, 24, y, vw - 64, 52);
                        }
                        Color tagCol = Color.FromArgb((idx * 61 + 40) % 210, (idx * 97 + 30) % 180, (idx * 43 + 50) % 220);
                        using (SolidBrush tb = new SolidBrush(tagCol))
                        {
                            g.FillRectangle(tb, 40, y + 10, 56, 32);
                        }
                        string msg = string.Format("Message #{0:D3} — HiDPI scroll content verification line [offset={1}]", idx, y);
                        using (SolidBrush fg = new SolidBrush(Color.FromArgb(24, 28, 36)))
                        {
                            g.DrawString(msg, textFont, fg, 112, y + 12);
                        }
                    }
                }

                using (StitchEngine engine = new StitchEngine(ScrollDirection.Vertical))
                using (Font pillFont = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fabFont = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font inputFont = new Font("Segoe UI", 18f, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    int[] steps = new int[] { 0, 48, 54, 46, 150, 56, 170, 165, 52, 185, 160, 145, 175, 155 };
                    int scrollY = 0;
                    double totalPushMs = 0.0;
                    Stopwatch sw = new Stopwatch();

                    for (int i = 0; i < steps.Length; i++)
                    {
                        int step = steps[i];
                        scrollY += step;

                        using (Bitmap frame = cleanDoc.Clone(new Rectangle(0, scrollY, vw, vh), PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(frame))
                            {
                                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                                // 1. Top floating pill ("3 New Msgs") at y=[24..64], x=[410..590]
                                using (SolidBrush b = new SolidBrush(Color.FromArgb(0, 122, 255)))
                                    g.FillRectangle(b, 410, 24, 180, 40);
                                g.DrawString("3 New Msgs", pillFont, Brushes.White, 434, 32);

                                // 2. Mid-screen right-edge floating FAB at y=[360..424], x=[892..956]
                                using (SolidBrush b = new SolidBrush(Color.FromArgb(44, 48, 60)))
                                    g.FillRectangle(b, 892, 360, 64, 64);
                                g.DrawString("AI", fabFont, Brushes.White, 910, 378);

                                // 3. Bottom-center white "Scroll to Bottom ↓" button with subtle border & shadow at y=[636..704], x=[466..534]
                                using (SolidBrush sb = new SolidBrush(Color.FromArgb(230, 233, 238)))
                                    g.FillRectangle(sb, 463, 639, 74, 70);
                                g.FillRectangle(Brushes.White, 466, 636, 68, 68);
                                FillBorderRect(g, Color.FromArgb(196, 202, 210), 466, 636, 68, 68, 2);
                                using (SolidBrush ab = new SolidBrush(Color.FromArgb(40, 44, 52)))
                                {
                                    g.FillRectangle(ab, 498, 652, 4, 32);
                                    g.FillRectangle(ab, 488, 674, 24, 4);
                                }

                                // 4. Delayed "Back to Top ↑" floating button appearing only from Frame 3 onward at y=[636..704], x=[880..948]
                                if (i >= 3)
                                {
                                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(245, 246, 250)))
                                        g.FillRectangle(tb, 880, 636, 68, 68);
                                    FillBorderRect(g, Color.FromArgb(160, 168, 180), 880, 636, 68, 68, 2);
                                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(30, 30, 36)))
                                        g.DrawString("TOP", pillFont, fg, 892, 656);
                                }

                                // 5. Bottom sticky chat input bar at y=[720..800] with padding and blinking cursor
                                using (SolidBrush ib = new SolidBrush(Color.FromArgb(248, 249, 251)))
                                    g.FillRectangle(ib, 0, 720, vw, 80);
                                using (SolidBrush db = new SolidBrush(Color.FromArgb(218, 222, 230)))
                                    g.FillRectangle(db, 0, 720, vw, 2);
                                g.FillRectangle(Brushes.White, 24, 734, vw - 160, 48);
                                FillBorderRect(g, Color.FromArgb(206, 210, 218), 24, 734, vw - 160, 48, 2);
                                using (SolidBrush ph = new SolidBrush(Color.FromArgb(150, 156, 166)))
                                    g.DrawString("Type a message...", inputFont, ph, 42, 746);
                                if (i % 2 == 0)
                                {
                                    using (SolidBrush cb = new SolidBrush(Color.FromArgb(0, 122, 255)))
                                        g.FillRectangle(cb, 40, 744, 3, 28);
                                }
                            }

                            sw.Restart();
                            StitchResult res = engine.PushFrame(frame, 2.0);
                            sw.Stop();
                            if (i > 0)
                            {
                                totalPushMs += sw.Elapsed.TotalMilliseconds;
                                int err = Math.Abs(res.DeltaPixels - step);
                                if (res.Status != StitchStatus.Stitched || err > 1)
                                {
                                    Console.WriteLine("  [FAIL] Step {0}: exp={1} got={2} status={3}", i, step, res.DeltaPixels, res.Status);
                                    return false;
                                }
                            }
                        }
                    }

                    int expectedTotalH = vh + scrollY;
                    using (Bitmap stitched = engine.RenderStitchedBitmap())
                    {
                        if (stitched == null || Math.Abs(stitched.Height - expectedTotalH) > 4)
                        {
                            Console.WriteLine("  [FAIL] Stitched height {0} != expected {1}", stitched != null ? stitched.Height : -1, expectedTotalH);
                            return false;
                        }

                        int checkStart = 100;
                        int checkEnd = Math.Min(stitched.Height, expectedTotalH) - 200;
                        int bodyMismatches = CountRegionMismatchedPixels(stitched, cleanDoc, checkStart, checkEnd, 16, vw - 36);
                        int totalChecked = (checkEnd - checkStart) * (vw - 52);
                        double avgMs = totalPushMs / (steps.Length - 1);

                        Console.WriteLine("  Stitched {0}x{1} (avg {2:F2}ms/frame) | Body overlay check [{3}..{4}): {5} mismatched pixels out of {6}",
                            stitched.Width, stitched.Height, avgMs, checkStart, checkEnd, bodyMismatches, totalChecked);

                        if (bodyMismatches != 0)
                        {
                            Console.WriteLine("  -> [FAIL] Floating button or sticky overlay leaked into stitched body!");
                            return false;
                        }
                    }
                }
            }

            Console.WriteLine("  -> [PASS] All Floating Buttons & Overlays Completely Eliminated (0 Ghost Pixels)!");
            return true;
        }

        private static Bitmap BuildEdgeOverlayTestDoc(int vw, int fullH, bool pureWhiteMargin)
        {
            Bitmap doc = new Bitmap(vw, fullH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(doc))
            using (Font textFont = new Font("Segoe UI", 20f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.White);
                for (int y = 16; y < fullH - 56; y += 60)
                {
                    int idx = y / 60;
                    if (!pureWhiteMargin)
                    {
                        Color rowBg = (idx % 2 == 0) ? Color.White : Color.FromArgb(246, 249, 254);
                        using (SolidBrush rb = new SolidBrush(rowBg))
                        {
                            g.FillRectangle(rb, 24, y, vw - 64, 52);
                        }
                    }
                    Color tagCol = Color.FromArgb((idx * 61 + 40) % 210, (idx * 97 + 30) % 180, (idx * 43 + 50) % 220);
                    using (SolidBrush tb = new SolidBrush(tagCol))
                    {
                        g.FillRectangle(tb, 40, y + 10, 52, 32);
                    }
                    string line = string.Format("Item #{0:D3} — Edge overlay verification row [y={1}]", idx, y);
                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(24, 28, 36)))
                    {
                        g.DrawString(line, textFont, fg, 108, y + 12);
                    }
                }
            }
            return doc;
        }

        private static unsafe void ApplyFrostedHeaderBlend(Bitmap bmp, int headerH)
        {
            int w = bmp.Width;
            int h = Math.Min(headerH, bmp.Height);
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)bd.Scan0;
                for (int y = 0; y < h; y++)
                {
                    byte* row = scan0 + y * bd.Stride;
                    for (int x = 0; x < w; x++)
                    {
                        int off = x << 2;
                        row[off] = (byte)((row[off] * 28 + 252 * 72) / 100);
                        row[off + 1] = (byte)((row[off + 1] * 28 + 246 * 72) / 100);
                        row[off + 2] = (byte)((row[off + 2] * 28 + 244 * 72) / 100);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        /// <summary>
        /// Tests three hard real-world edge cases at 2x HiDPI:
        /// (a) 30fps tiny constant 26px steps x 35 frames with an 88px tall bottom ↓ button + pure-white right-margin FAB
        /// (b) Translucent frosted-glass sticky header (alpha=0.72) blended over scrolling content
        /// (c) Static 220px left sidebar preserved intact while right scrolling pane's floating ↓ button is eliminated
        /// </summary>
        private static bool TestEdgeCaseOverlaysFrostedHeaderAndStaticSidebar()
        {
            Console.WriteLine("\n[Test 9] Edge Overlays (30fps Tiny Steps + Pure-White Margin + Frosted Header + Static Left Sidebar)");

            int vw = 1000;
            int vh = 800;
            int fullH = 2600;

            int misA = -1;
            int misB = -1;
            int misCRight = -1;
            int misCSidebar = -1;

            using (Font bold20 = new Font("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font bold24 = new Font("Segoe UI", 24f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font bold18 = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                // (a) 30fps tiny constant 26px steps x 35 frames + 88px tall ↓ button + pure-white margin FAB
                using (Bitmap marginDoc = BuildEdgeOverlayTestDoc(vw, fullH, true))
                using (StitchEngine engA = new StitchEngine(ScrollDirection.Vertical))
                {
                    int syA = 0;
                    for (int i = 0; i <= 35; i++)
                    {
                        int step = (i == 0) ? 0 : 26;
                        syA += step;
                        using (Bitmap f = marginDoc.Clone(new Rectangle(0, syA, vw, vh), PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(f))
                            {
                                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                                g.FillRectangle(Brushes.White, 450, 690, 88, 88);
                                FillBorderRect(g, Color.FromArgb(170, 176, 186), 450, 690, 88, 88, 2);
                                using (SolidBrush ab = new SolidBrush(Color.FromArgb(30, 34, 42)))
                                {
                                    g.FillRectangle(ab, 492, 712, 4, 44);
                                    g.FillRectangle(ab, 478, 742, 32, 4);
                                }
                                using (SolidBrush ub = new SolidBrush(Color.FromArgb(36, 40, 50)))
                                    g.FillRectangle(ub, 860, 690, 68, 68);
                                g.DrawString("UP", bold20, Brushes.White, 876, 710);
                            }
                            StitchResult r = engA.PushFrame(f, 2.0);
                            if (i > 0 && (r.Status != StitchStatus.Stitched || Math.Abs(r.DeltaPixels - step) > 1))
                            {
                                Console.WriteLine("  [FAIL] Case (a) step {0}: status={1} delta={2}", i, r.Status, r.DeltaPixels);
                                return false;
                            }
                        }
                    }
                    using (Bitmap stA = engA.RenderStitchedBitmap())
                    {
                        if (stA == null) return false;
                        misA = CountRegionMismatchedPixels(stA, marginDoc, 40, stA.Height - 130, 16, vw - 36);
                    }
                }

                // (b) Translucent frosted-glass sticky header (alpha=0.72)
                using (Bitmap fullDoc = BuildEdgeOverlayTestDoc(vw, fullH, false))
                {
                    using (StitchEngine engB = new StitchEngine(ScrollDirection.Vertical))
                    {
                        int[] stepsB = new int[] { 0, 110, 145, 95, 160, 130, 140, 120 };
                        int syB = 0;
                        for (int i = 0; i < stepsB.Length; i++)
                        {
                            int step = stepsB[i];
                            syB += step;
                            using (Bitmap f = fullDoc.Clone(new Rectangle(0, syB, vw, vh), PixelFormat.Format32bppArgb))
                            {
                                ApplyFrostedHeaderBlend(f, 88);
                                using (Graphics g = Graphics.FromImage(f))
                                {
                                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                                    using (SolidBrush lb = new SolidBrush(Color.FromArgb(210, 214, 222)))
                                        g.FillRectangle(lb, 0, 86, vw, 2);
                                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(20, 24, 36)))
                                        g.DrawString("Frosted Glass Navigation Bar", bold24, fg, 32, 28);
                                }
                                StitchResult r = engB.PushFrame(f, 2.0);
                                if (i > 0 && (r.Status != StitchStatus.Stitched || Math.Abs(r.DeltaPixels - step) > 1))
                                {
                                    Console.WriteLine("  [FAIL] Case (b) step {0}: status={1} delta={2}", i, r.Status, r.DeltaPixels);
                                    return false;
                                }
                            }
                        }
                        using (Bitmap stB = engB.RenderStitchedBitmap())
                        {
                            if (stB == null) return false;
                            misB = CountRegionMismatchedPixels(stB, fullDoc, 110, stB.Height - 40, 16, vw - 36);
                        }
                    }

                    // (c) Static 220px left sidebar preserved while right pane's floating ↓ button is eliminated
                    int sidebarW = 220;
                    using (Bitmap sidebarRef = new Bitmap(sidebarW, vh, PixelFormat.Format32bppArgb))
                    using (StitchEngine engC = new StitchEngine(ScrollDirection.Vertical))
                    {
                        using (Graphics sg = Graphics.FromImage(sidebarRef))
                        {
                            sg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            sg.Clear(Color.FromArgb(242, 244, 248));
                            for (int k = 0; k < 12; k++)
                            {
                                using (SolidBrush ib = new SolidBrush(Color.FromArgb(230, 234, 242)))
                                    sg.FillRectangle(ib, 16, 20 + k * 62, 188, 42);
                                using (SolidBrush fg = new SolidBrush(Color.FromArgb(40, 46, 60)))
                                    sg.DrawString(string.Format("# channel-{0:D2}", k), bold18, fg, 26, 30 + k * 62);
                            }
                        }

                        int[] stepsC = new int[] { 0, 120, 145, 135, 150, 125, 140 };
                        int syC = 0;
                        for (int i = 0; i < stepsC.Length; i++)
                        {
                            int step = stepsC[i];
                            syC += step;
                            using (Bitmap f = fullDoc.Clone(new Rectangle(0, syC, vw, vh), PixelFormat.Format32bppArgb))
                            {
                                using (Graphics g = Graphics.FromImage(f))
                                {
                                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                                    g.DrawImageUnscaled(sidebarRef, 0, 0);
                                    using (SolidBrush lb = new SolidBrush(Color.FromArgb(205, 210, 220)))
                                        g.FillRectangle(lb, sidebarW - 2, 0, 2, vh);
                                    g.FillRectangle(Brushes.White, 580, 690, 68, 68);
                                    FillBorderRect(g, Color.FromArgb(170, 176, 186), 580, 690, 68, 68, 2);
                                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(30, 34, 42)))
                                        g.DrawString("DN", bold20, fg, 594, 710);
                                }
                                StitchResult r = engC.PushFrame(f, 2.0);
                                if (i > 0 && (r.Status != StitchStatus.Stitched || Math.Abs(r.DeltaPixels - step) > 1))
                                {
                                    Console.WriteLine("  [FAIL] Case (c) step {0}: status={1} delta={2}", i, r.Status, r.DeltaPixels);
                                    return false;
                                }
                            }
                        }
                        using (Bitmap stC = engC.RenderStitchedBitmap())
                        {
                            if (stC == null) return false;
                            misCRight = CountRegionMismatchedPixels(stC, fullDoc, 40, stC.Height - 130, sidebarW + 20, vw - 36);
                            misCSidebar = CountRegionMismatchedPixels(stC, sidebarRef, 20, 400, 16, sidebarW - 20);
                        }
                    }
                }
            }

            Console.WriteLine("  (a) 30fps Tiny Steps + Pure-White Margin mismatches: {0}", misA);
            Console.WriteLine("  (b) Frosted-Glass Sticky Header mismatches: {0}", misB);
            Console.WriteLine("  (c) Right Scrolling mismatches: {0} | Left Sidebar intact mismatches: {1}", misCRight, misCSidebar);

            if (misA != 0 || misB != 0 || misCRight != 0 || misCSidebar != 0)
            {
                Console.WriteLine("  -> [FAIL] Edge overlay or sidebar preservation failed!");
                return false;
            }

            Console.WriteLine("  -> [PASS] Edge Overlays & Static Sidebar Preservation Verified (0 Mismatches)!");
            return true;
        }
    }
}
