using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SpanShot
{
    internal static class AppIcon
    {
        private static Icon _windowIcon;
        private static Icon _trayIcon;
        private static bool? _trayIconWasLightTaskbar;
        private static Bitmap _headerLogo;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon GetWindowIcon()
        {
            if (_windowIcon == null)
            {
                int sz = 32;
                try
                {
                    sz = Math.Max(32, Math.Min(64, SystemInformation.IconSize.Width));
                }
                catch { sz = 32; }
                _windowIcon = CreateSingleSizeIconFromBitmap(RenderIconBitmap(sz));
            }
            return _windowIcon;
        }

        public static Icon GetTrayIcon()
        {
            bool lightTaskbar = IsSystemTaskbarLight();
            if (_trayIcon == null || !_trayIconWasLightTaskbar.HasValue || _trayIconWasLightTaskbar.Value != lightTaskbar)
            {
                Icon oldIcon = _trayIcon;
                int sz = 16;
                try
                {
                    sz = Math.Max(16, Math.Min(64, SystemInformation.SmallIconSize.Width));
                }
                catch { sz = 16; }

                Color strokeColor = lightTaskbar
                    ? Color.FromArgb(255, 28, 32, 40)
                    : Color.FromArgb(255, 255, 255, 255);

                using (Bitmap trayBmp = RenderTrayIconBitmap(sz, strokeColor))
                {
                    _trayIcon = CreateSingleSizeIconFromBitmap(trayBmp);
                }
                _trayIconWasLightTaskbar = lightTaskbar;

                if (oldIcon != null)
                {
                    try { oldIcon.Dispose(); } catch { }
                }
            }
            return _trayIcon;
        }

        public static bool IsSystemTaskbarLight()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object sysVal = key.GetValue("SystemUsesLightTheme");
                        if (sysVal != null)
                        {
                            return Convert.ToInt32(sysVal) != 0;
                        }
                        object appVal = key.GetValue("AppsUseLightTheme");
                        if (appVal != null)
                        {
                            return Convert.ToInt32(appVal) != 0;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        public static Bitmap GetHeaderBitmap(int pixelSize)
        {
            pixelSize = Math.Max(16, pixelSize);
            if (_headerLogo == null || _headerLogo.Width != pixelSize)
            {
                if (_headerLogo != null) _headerLogo.Dispose();
                _headerLogo = RenderIconBitmap(pixelSize, false);
            }
            return _headerLogo;
        }

        public static Icon CreateSingleSizeIcon(int size)
        {
            using (Bitmap bmp = RenderIconBitmap(size))
            {
                return CreateSingleSizeIconFromBitmap(bmp);
            }
        }

        private static Icon CreateSingleSizeIconFromBitmap(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                WriteIcoWithBitmaps(ms, new Bitmap[] { bmp }, false);
                ms.Position = 0;
                return new Icon(ms);
            }
        }

        public static void SaveMultiSizeIco(string filePath)
        {
            int[] sizes = new int[] { 16, 20, 24, 32, 48, 256 };
            Bitmap[] bitmaps = new Bitmap[sizes.Length];
            try
            {
                for (int i = 0; i < sizes.Length; i++)
                {
                    bitmaps[i] = RenderIconBitmap(sizes[i]);
                }

                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    WriteIcoWithBitmaps(fs, bitmaps, true);
                }
            }
            finally
            {
                for (int i = 0; i < bitmaps.Length; i++)
                {
                    if (bitmaps[i] != null) bitmaps[i].Dispose();
                }
            }
        }

        /// <summary>
        /// Apple's exact 3-Bezier continuous corner curve (superellipse squircle).
        /// Shared by AppIcon, ScreenCapturer (window shadow mask), and RegionSelectorForm.
        /// </summary>
        public static GraphicsPath CreateContinuousRoundedRectPath(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float minSide = Math.Min(rect.Width, rect.Height);
            float r = Math.Min(radius, minSide * 0.5f);
            if (r <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }

            float d0 = Math.Min(minSide * 0.5f, 1.52866483f * r);
            float c1 = 1.08849296f * r;
            float c2 = 0.86840694f * r;
            float p1x = 0.63149379f * r;
            float p1y = 0.07491139f * r;
            float c3x = 0.37282383f * r;
            float c3y = 0.16905956f * r;

            float left = rect.Left;
            float right = rect.Right;
            float top = rect.Top;
            float bottom = rect.Bottom;

            PointF cur = new PointF(left + d0, top);

            // Top edge -> Top-Right corner
            PointF trStart = new PointF(right - d0, top);
            if (Math.Abs(trStart.X - cur.X) > 0.01f) path.AddLine(cur, trStart);
            PointF trP1 = new PointF(right - p1x, top + p1y);
            PointF trP2 = new PointF(right - p1y, top + p1x);
            PointF trEnd = new PointF(right, top + d0);
            path.AddBezier(trStart, new PointF(right - c1, top), new PointF(right - c2, top), trP1);
            path.AddBezier(trP1, new PointF(right - c3x, top + c3y), new PointF(right - c3y, top + c3x), trP2);
            path.AddBezier(trP2, new PointF(right, top + c2), new PointF(right, top + c1), trEnd);

            // Right edge -> Bottom-Right corner
            PointF brStart = new PointF(right, bottom - d0);
            if (Math.Abs(brStart.Y - trEnd.Y) > 0.01f) path.AddLine(trEnd, brStart);
            PointF brP1 = new PointF(right - p1y, bottom - p1x);
            PointF brP2 = new PointF(right - p1x, bottom - p1y);
            PointF brEnd = new PointF(right - d0, bottom);
            path.AddBezier(brStart, new PointF(right, bottom - c1), new PointF(right, bottom - c2), brP1);
            path.AddBezier(brP1, new PointF(right - c3y, bottom - c3x), new PointF(right - c3x, bottom - c3y), brP2);
            path.AddBezier(brP2, new PointF(right - c2, bottom), new PointF(right - c1, bottom), brEnd);

            // Bottom edge -> Bottom-Left corner
            PointF blStart = new PointF(left + d0, bottom);
            if (Math.Abs(blStart.X - brEnd.X) > 0.01f) path.AddLine(brEnd, blStart);
            PointF blP1 = new PointF(left + p1x, bottom - p1y);
            PointF blP2 = new PointF(left + p1y, bottom - p1x);
            PointF blEnd = new PointF(left, bottom - d0);
            path.AddBezier(blStart, new PointF(left + c1, bottom), new PointF(left + c2, bottom), blP1);
            path.AddBezier(blP1, new PointF(left + c3x, bottom - c3y), new PointF(left + c3y, bottom - c3x), blP2);
            path.AddBezier(blP2, new PointF(left, bottom - c2), new PointF(left, bottom - c1), blEnd);

            // Left edge -> Top-Left corner
            PointF tlStart = new PointF(left, top + d0);
            if (Math.Abs(tlStart.Y - blEnd.Y) > 0.01f) path.AddLine(blEnd, tlStart);
            PointF tlP1 = new PointF(left + p1y, top + p1x);
            PointF tlP2 = new PointF(left + p1x, top + p1y);
            PointF tlEnd = new PointF(left + d0, top);
            path.AddBezier(tlStart, new PointF(left, top + c1), new PointF(left, top + c2), tlP1);
            path.AddBezier(tlP1, new PointF(left + c3y, top + c3x), new PointF(left + c3x, top + c3y), tlP2);
            path.AddBezier(tlP2, new PointF(left + c2, top), new PointF(left + c1, top), tlEnd);

            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Renders the 100% transparent-background monochrome tray icon (4 corner brackets + center dot).
        /// </summary>
        public static Bitmap RenderTrayIconBitmap(int size, Color strokeColor)
        {
            int targetPx = Math.Max(16, size);
            int renderPx = targetPx < 64 ? targetPx * 4 : targetPx;

            using (Bitmap hiRes = new Bitmap(renderPx, renderPx, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(hiRes))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;

                    float s = renderPx / 100f;
                    float cMargin = 17.5f;
                    float cRadius = 10.0f;
                    float cArm = 21.0f;
                    float cStroke = 7.6f * s;

                    using (Pen pen = new Pen(strokeColor, cStroke)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round,
                        LineJoin = LineJoin.Round
                    })
                    {
                        DrawCornerBracket(g, pen, 0f, 0f, s, cMargin, cMargin, 1f, 1f, cArm, cRadius);
                        DrawCornerBracket(g, pen, 0f, 0f, s, 100f - cMargin, cMargin, -1f, 1f, cArm, cRadius);
                        DrawCornerBracket(g, pen, 0f, 0f, s, cMargin, 100f - cMargin, 1f, -1f, cArm, cRadius);
                        DrawCornerBracket(g, pen, 0f, 0f, s, 100f - cMargin, 100f - cMargin, -1f, -1f, cArm, cRadius);
                    }

                    float dotR = 7.2f * s;
                    using (SolidBrush brush = new SolidBrush(strokeColor))
                    {
                        g.FillEllipse(brush, 50f * s - dotR, 50f * s - dotR, dotR * 2f, dotR * 2f);
                    }
                }

                if (renderPx == targetPx)
                {
                    return (Bitmap)hiRes.Clone();
                }

                Bitmap target = new Bitmap(targetPx, targetPx, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(target))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(hiRes, new Rectangle(0, 0, targetPx, targetPx));
                }
                return target;
            }
        }

        /// <summary>
        /// Renders the v1.2.0 SpanShot application icon:
        /// Ceramic-white superellipse squircle + ice-blue selection card + Space-Titanium corner brackets + Apple-Blue optical center jewel.
        /// </summary>
        public static Bitmap RenderIconBitmap(int size, bool useSystemGridMargin = true)
        {
            int targetPx = Math.Max(16, size);
            int renderSize = targetPx < 64 ? targetPx * 4 : targetPx;
            using (Bitmap hiRes = RenderCore(renderSize, targetPx <= 24, useSystemGridMargin))
            {
                if (renderSize == targetPx)
                {
                    return (Bitmap)hiRes.Clone();
                }

                Bitmap target = new Bitmap(targetPx, targetPx, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(target))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(hiRes, new Rectangle(0, 0, targetPx, targetPx));
                }
                return target;
            }
        }

        private static Bitmap RenderCore(int size, bool compactTrayMode, bool useSystemGridMargin)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                // Use slightly tighter outer grid padding on Windows (5.8%) so desktop/taskbar icons match native Win11 scale while preserving ambient drop shadow
                float pad = useSystemGridMargin
                    ? (size * (compactTrayMode ? 0.035f : 0.062f))
                    : (size * 0.02f);
                float badgeSide = size - pad * 2f;
                float radius = badgeSide * 0.262f;
                RectangleF badgeRect = new RectangleF(pad, pad, badgeSide, badgeSide);
                float bs = badgeSide / 100f;
                float ox = badgeRect.X;
                float oy = badgeRect.Y;

                using (GraphicsPath badgePath = CreateContinuousRoundedRectPath(badgeRect, radius))
                {
                    // 0. Ambient drop shadow under ceramic squircle
                    if (useSystemGridMargin && size >= 64)
                    {
                        DrawSoftShadowLayer(
                            g, size, size,
                            delegate(Graphics sg)
                            {
                                using (SolidBrush mb = new SolidBrush(Color.White))
                                {
                                    sg.FillPath(mb, badgePath);
                                }
                            },
                            size * (9.0f / 1024f),
                            size * (22.0f / 1024f),
                            Color.FromArgb(46, 12, 18, 32));
                    }

                    // 1. Ceramic White continuous squircle base (#FFFFFF -> #FAFBFD -> #F1F4F9)
                    GraphicsState stBase = g.Save();
                    g.SetClip(badgePath, CombineMode.Intersect);
                    using (LinearGradientBrush bgBrush = new LinearGradientBrush(
                        new PointF(badgeRect.X, badgeRect.Top - 1f),
                        new PointF(badgeRect.X, badgeRect.Bottom + 1f),
                        Color.FromArgb(255, 255, 255, 255),
                        Color.FromArgb(255, 241, 244, 249)))
                    {
                        ColorBlend blend = new ColorBlend(3);
                        blend.Colors = new Color[]
                        {
                            Color.FromArgb(255, 255, 255, 255), // #FFFFFF Crisp top ceramic highlight
                            Color.FromArgb(255, 250, 251, 253), // #FAFBFD Alabaster mid
                            Color.FromArgb(255, 241, 244, 249)  // #F1F4F9 Subtle cool porcelain base
                        };
                        blend.Positions = new float[] { 0f, 0.65f, 1f };
                        bgBrush.InterpolationColors = blend;
                        g.FillRectangle(bgBrush, badgeRect.X - 2f, badgeRect.Y - 2f, badgeRect.Width + 4f, badgeRect.Height + 4f);
                    }

                    // Flush hairline border clipped inside badgePath
                    using (Pen borderPen = new Pen(Color.FromArgb(28, 15, 23, 42), Math.Max(1f, 1.6f * bs)))
                    {
                        g.DrawPath(borderPen, badgePath);
                    }
                    g.Restore(stBase);
                }

                // 2. Midground Depth Layer: Translucent Ice-Blue Selection Card (22.5 .. 77.5)
                float cMargin = compactTrayMode ? 21.0f : 22.5f;
                float cRadius = 7.5f;
                float cardSide = (100f - cMargin * 2f) * bs;
                RectangleF cardRect = new RectangleF(ox + cMargin * bs, oy + cMargin * bs, cardSide, cardSide);

                using (GraphicsPath cardPath = CreateRoundedRectPathF(cardRect, cRadius * bs))
                {
                    DrawSoftShadowLayer(
                        g, size, size,
                        delegate(Graphics sg)
                        {
                            using (SolidBrush mb = new SolidBrush(Color.White))
                            {
                                sg.FillPath(mb, cardPath);
                            }
                        },
                        2.5f * bs,
                        6.5f * bs,
                        Color.FromArgb(31, 0, 82, 204));

                    GraphicsState stCard = g.Save();
                    g.SetClip(cardPath, CombineMode.Intersect);
                    using (LinearGradientBrush cardGrad = new LinearGradientBrush(
                        new PointF(cardRect.Left - 1f, cardRect.Top - 1f),
                        new PointF(cardRect.Right + 1f, cardRect.Bottom + 1f),
                        Color.FromArgb(255, 243, 248, 255),
                        Color.FromArgb(255, 221, 236, 255)))
                    {
                        g.FillRectangle(cardGrad, cardRect.X - 2f, cardRect.Y - 2f, cardRect.Width + 4f, cardRect.Height + 4f);
                    }
                    using (Pen cardBorder = new Pen(Color.FromArgb(64, 0, 122, 255), Math.Max(1f, 2.2f * bs)))
                    {
                        g.DrawPath(cardBorder, cardPath);
                    }
                    g.Restore(stCard);
                }

                // 3. Foreground Primary Motif: Space-Black / Dark-Titanium Corner Brackets astride card corners
                float cArm = compactTrayMode ? 17.5f : 17.0f;
                float cStroke = (compactTrayMode ? 6.8f : 6.2f) * bs;

                DrawSoftShadowLayer(
                    g, size, size,
                    delegate(Graphics sg)
                    {
                        using (Pen maskPen = new Pen(Color.White, cStroke)
                        {
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round,
                            LineJoin = LineJoin.Round
                        })
                        {
                            DrawAllFourBrackets(sg, maskPen, ox, oy, bs, cMargin, cArm, cRadius);
                        }
                    },
                    2.6f * bs,
                    5.0f * bs,
                    Color.FromArgb(66, 12, 18, 32));

                float tiTop = oy + (cMargin - 3.5f) * bs;
                float tiBot = oy + (100f - cMargin + 3.5f) * bs;
                using (LinearGradientBrush tiGrad = new LinearGradientBrush(
                    new PointF(ox + 50f * bs, tiTop - 2f),
                    new PointF(ox + 50f * bs, tiBot + 2f),
                    Color.FromArgb(255, 60, 66, 80),
                    Color.FromArgb(255, 17, 20, 26)))
                {
                    ColorBlend tiBlend = new ColorBlend(3);
                    tiBlend.Colors = new Color[]
                    {
                        Color.FromArgb(255, 60, 66, 80), // #3C4250 Gunmetal top highlight
                        Color.FromArgb(255, 31, 35, 44), // #1F232C Anodized carbon mid
                        Color.FromArgb(255, 17, 20, 26)  // #11141A Deep obsidian base
                    };
                    tiBlend.Positions = new float[] { 0f, 0.5f, 1f };
                    tiGrad.InterpolationColors = tiBlend;

                    using (Pen tiPen = new Pen(tiGrad, cStroke)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round,
                        LineJoin = LineJoin.Round
                    })
                    {
                        DrawAllFourBrackets(g, tiPen, ox, oy, bs, cMargin, cArm, cRadius);
                    }
                }

                // 4. Focal Point Accent: Luminous Apple-Blue Optical Jewel at Center (50, 50)
                PointF centerPt = new PointF(ox + 50f * bs, oy + 50f * bs);
                float outerRingR = (compactTrayMode ? 9.0f : 8.5f) * bs;
                float dotR = (compactTrayMode ? 6.5f : 6.0f) * bs;
                RectangleF collarRect = new RectangleF(
                    centerPt.X - outerRingR,
                    centerPt.Y - outerRingR,
                    outerRingR * 2f,
                    outerRingR * 2f);

                DrawSoftShadowLayer(
                    g, size, size,
                    delegate(Graphics sg)
                    {
                        using (SolidBrush mb = new SolidBrush(Color.White))
                        {
                            sg.FillEllipse(mb, collarRect);
                        }
                    },
                    2.4f * bs,
                    5.5f * bs,
                    Color.FromArgb(87, 0, 108, 255));

                using (SolidBrush whiteBrush = new SolidBrush(Color.White))
                {
                    g.FillEllipse(whiteBrush, collarRect);
                }

                RectangleF dotRect = new RectangleF(centerPt.X - dotR, centerPt.Y - dotR, dotR * 2f, dotR * 2f);
                using (GraphicsPath dotPath = new GraphicsPath())
                {
                    dotPath.AddEllipse(dotRect);
                    GraphicsState stDot = g.Save();
                    g.SetClip(dotPath, CombineMode.Intersect);
                    using (LinearGradientBrush blueGrad = new LinearGradientBrush(
                        new PointF(centerPt.X, dotRect.Top - 1f),
                        new PointF(centerPt.X, dotRect.Bottom + 1f),
                        Color.FromArgb(255, 58, 170, 255),
                        Color.FromArgb(255, 0, 81, 204)))
                    {
                        ColorBlend blueBlend = new ColorBlend(3);
                        blueBlend.Colors = new Color[]
                        {
                            Color.FromArgb(255, 58, 170, 255), // #3AAAFF Top highlight
                            Color.FromArgb(255, 0, 122, 255),  // #007AFF Apple Blue
                            Color.FromArgb(255, 0, 81, 204)    // #0051CC Deep sapphire
                        };
                        blueBlend.Positions = new float[] { 0f, 0.55f, 1f };
                        blueGrad.InterpolationColors = blueBlend;
                        g.FillRectangle(blueGrad, dotRect.X - 2f, dotRect.Y - 2f, dotRect.Width + 4f, dotRect.Height + 4f);
                    }
                    g.Restore(stDot);
                }

                // Subtle optical lens specular highlight dot at top-left of the blue jewel
                float specR = 1.45f * bs;
                using (SolidBrush specBrush = new SolidBrush(Color.FromArgb(173, 255, 255, 255)))
                {
                    g.FillEllipse(
                        specBrush,
                        centerPt.X - 2.1f * bs - specR,
                        centerPt.Y - 2.1f * bs - specR,
                        specR * 2f,
                        specR * 2f);
                }
            }
            return bmp;
        }

        private static void DrawAllFourBrackets(
            Graphics g, Pen pen, float ox, float oy, float s,
            float cMargin, float cArm, float cRadius)
        {
            DrawCornerBracket(g, pen, ox, oy, s, cMargin, cMargin, 1f, 1f, cArm, cRadius);
            DrawCornerBracket(g, pen, ox, oy, s, 100f - cMargin, cMargin, -1f, 1f, cArm, cRadius);
            DrawCornerBracket(g, pen, ox, oy, s, cMargin, 100f - cMargin, 1f, -1f, cArm, cRadius);
            DrawCornerBracket(g, pen, ox, oy, s, 100f - cMargin, 100f - cMargin, -1f, -1f, cArm, cRadius);
        }

        private static void DrawCornerBracket(
            Graphics g, Pen pen, float ox, float oy, float s,
            float cx, float cy, float dirX, float dirY, float arm, float cornerR)
        {
            const float kappa = 0.55228475f;
            using (GraphicsPath p = new GraphicsPath())
            {
                PointF p1 = new PointF(ox + (cx + dirX * arm) * s, oy + cy * s);
                PointF pCorner1 = new PointF(ox + (cx + dirX * cornerR) * s, oy + cy * s);
                PointF pVert = new PointF(ox + cx * s, oy + cy * s);
                PointF pCorner2 = new PointF(ox + cx * s, oy + (cy + dirY * cornerR) * s);
                PointF p2 = new PointF(ox + cx * s, oy + (cy + dirY * arm) * s);

                PointF ctrl1 = new PointF(
                    pCorner1.X + (pVert.X - pCorner1.X) * kappa,
                    pCorner1.Y + (pVert.Y - pCorner1.Y) * kappa);
                PointF ctrl2 = new PointF(
                    pCorner2.X + (pVert.X - pCorner2.X) * kappa,
                    pCorner2.Y + (pVert.Y - pCorner2.Y) * kappa);

                p.AddLine(p1, pCorner1);
                p.AddBezier(pCorner1, ctrl1, ctrl2, pCorner2);
                p.AddLine(pCorner2, p2);
                g.DrawPath(pen, p);
            }
        }

        private static void DrawSoftShadowLayer(
            Graphics destG,
            int canvasW,
            int canvasH,
            Action<Graphics> drawWhiteMask,
            float offsetY,
            float blurRadius,
            Color shadowColor)
        {
            using (Bitmap shadowBmp = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb))
            {
                using (Graphics sg = Graphics.FromImage(shadowBmp))
                {
                    sg.Clear(Color.Transparent);
                    sg.SmoothingMode = SmoothingMode.HighQuality;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.TranslateTransform(0f, offsetY);
                    drawWhiteMask(sg);
                }

                BlurAndTintAlphaMask(shadowBmp, blurRadius * 0.5f, shadowColor);
                destG.DrawImageUnscaled(shadowBmp, 0, 0);
            }
        }

        /// <summary>
        /// Fast 3-pass separable sliding-window box blur approximating a true 2D Gaussian blur (sigma = blurRadius * 0.5)
        /// on the alpha channel of <paramref name="bmp"/>, then tints every pixel to <paramref name="tintColor"/>.
        /// Shared with ScreenCapturer for window drop shadows.
        /// </summary>
        internal static unsafe void BlurAndTintAlphaMask(Bitmap bmp, float sigma, Color tintColor)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            if (w <= 0 || h <= 0) return;

            int boxR = Math.Max(0, (int)Math.Round(sigma * 1.15f));
            BitmapData bd = bmp.LockBits(
                new Rectangle(0, 0, w, h),
                ImageLockMode.ReadWrite,
                PixelFormat.Format32bppArgb);

            try
            {
                byte* scan0 = (byte*)bd.Scan0;
                int stride = bd.Stride;
                byte[] alphaA = new byte[w * h];
                byte[] alphaB = new byte[w * h];

                for (int y = 0; y < h; y++)
                {
                    byte* row = scan0 + y * stride;
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        alphaA[rowOff + x] = row[x * 4 + 3];
                    }
                }

                if (boxR >= 1)
                {
                    for (int pass = 0; pass < 3; pass++)
                    {
                        BoxBlurHorizontal(alphaA, alphaB, w, h, boxR);
                        BoxBlurVertical(alphaB, alphaA, w, h, boxR);
                    }
                }

                byte r = tintColor.R;
                byte g = tintColor.G;
                byte b = tintColor.B;
                int maxAlpha = tintColor.A;

                for (int y = 0; y < h; y++)
                {
                    byte* row = scan0 + y * stride;
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int a = (alphaA[rowOff + x] * maxAlpha + 127) / 255;
                        if (a <= 0)
                        {
                            row[x * 4 + 0] = 0;
                            row[x * 4 + 1] = 0;
                            row[x * 4 + 2] = 0;
                            row[x * 4 + 3] = 0;
                        }
                        else
                        {
                            row[x * 4 + 0] = b;
                            row[x * 4 + 1] = g;
                            row[x * 4 + 2] = r;
                            row[x * 4 + 3] = (byte)(a > 255 ? 255 : a);
                        }
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        private static void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int r)
        {
            int diam = r * 2 + 1;
            for (int y = 0; y < h; y++)
            {
                int rowOff = y * w;
                int sum = src[rowOff] * (r + 1);
                for (int ix = 1; ix <= r; ix++)
                {
                    sum += src[rowOff + (ix < w ? ix : w - 1)];
                }

                for (int x = 0; x < w; x++)
                {
                    dst[rowOff + x] = (byte)((sum + (diam >> 1)) / diam);
                    int removeIdx = x - r;
                    int addIdx = x + r + 1;
                    byte removeVal = src[rowOff + (removeIdx < 0 ? 0 : removeIdx)];
                    byte addVal = src[rowOff + (addIdx >= w ? w - 1 : addIdx)];
                    sum += addVal - removeVal;
                }
            }
        }

        private static void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int r)
        {
            int diam = r * 2 + 1;
            for (int x = 0; x < w; x++)
            {
                int sum = src[x] * (r + 1);
                for (int iy = 1; iy <= r; iy++)
                {
                    sum += src[(iy < h ? iy : h - 1) * w + x];
                }

                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = (byte)((sum + (diam >> 1)) / diam);
                    int removeIdx = y - r;
                    int addIdx = y + r + 1;
                    byte removeVal = src[(removeIdx < 0 ? 0 : removeIdx) * w + x];
                    byte addVal = src[(addIdx >= h ? h - 1 : addIdx) * w + x];
                    sum += addVal - removeVal;
                }
            }
        }

        private static GraphicsPath CreateRoundedRectPathF(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (d <= 0f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Writes a standard multi-frame Windows .ico stream:
        /// - Sizes &lt; 256 are written as 32-bpp ARGB DIBs for 100% Win32 &amp; .NET System.Drawing.Icon compatibility.
        /// - Size &gt;= 256 is written as PNG per Windows Vista+ icon specification.
        /// </summary>
        private static void WriteIcoWithBitmaps(Stream output, Bitmap[] bitmaps, bool allowPngForLarge)
        {
            int count = bitmaps.Length;
            byte[][] payloads = new byte[count][];

            for (int i = 0; i < count; i++)
            {
                Bitmap bmp = bitmaps[i];
                if (allowPngForLarge && (bmp.Width >= 256 || bmp.Height >= 256))
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Png);
                        payloads[i] = ms.ToArray();
                    }
                }
                else
                {
                    payloads[i] = Build32BppIconDib(bmp);
                }
            }

            BinaryWriter bw = new BinaryWriter(output);
            // ICONDIR header (6 bytes)
            bw.Write((ushort)0);     // idReserved
            bw.Write((ushort)1);     // idType = 1 (Icon)
            bw.Write((ushort)count); // idCount

            int dataOffset = 6 + count * 16;
            for (int i = 0; i < count; i++)
            {
                Bitmap bmp = bitmaps[i];
                byte wByte = bmp.Width >= 256 ? (byte)0 : (byte)bmp.Width;
                byte hByte = bmp.Height >= 256 ? (byte)0 : (byte)bmp.Height;

                bw.Write(wByte);                       // bWidth
                bw.Write(hByte);                       // bHeight
                bw.Write((byte)0);                     // bColorCount
                bw.Write((byte)0);                     // bReserved
                bw.Write((ushort)1);                   // wPlanes
                bw.Write((ushort)32);                  // wBitCount
                bw.Write((uint)payloads[i].Length);    // dwBytesInRes
                bw.Write((uint)dataOffset);            // dwImageOffset

                dataOffset += payloads[i].Length;
            }

            for (int i = 0; i < count; i++)
            {
                bw.Write(payloads[i]);
            }
            bw.Flush();
        }

        private static byte[] Build32BppIconDib(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int xorRowBytes = w * 4;
            int andRowBytes = ((w + 31) / 32) * 4;
            int totalImageBytes = xorRowBytes * h + andRowBytes * h;

            using (MemoryStream ms = new MemoryStream(40 + totalImageBytes))
            {
                BinaryWriter bw = new BinaryWriter(ms);
                // BITMAPINFOHEADER (40 bytes)
                bw.Write((uint)40);              // biSize
                bw.Write((int)w);                // biWidth
                bw.Write((int)(h * 2));          // biHeight (doubled for XOR + AND masks)
                bw.Write((ushort)1);             // biPlanes
                bw.Write((ushort)32);            // biBitCount
                bw.Write((uint)0);               // biCompression = BI_RGB
                bw.Write((uint)totalImageBytes); // biSizeImage
                bw.Write((int)0);                // biXPelsPerMeter
                bw.Write((int)0);                // biYPelsPerMeter
                bw.Write((uint)0);               // biClrUsed
                bw.Write((uint)0);               // biClrImportant

                BitmapData bd = bmp.LockBits(
                    new Rectangle(0, 0, w, h),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);

                try
                {
                    byte[] srcRow = new byte[xorRowBytes];
                    byte[] andMask = new byte[andRowBytes * h];

                    // Bottom-up scanlines (y = h - 1 down to 0)
                    for (int outRow = 0; outRow < h; outRow++)
                    {
                        int srcY = h - 1 - outRow;
                        IntPtr rowPtr = new IntPtr(bd.Scan0.ToInt64() + (long)srcY * bd.Stride);
                        Marshal.Copy(rowPtr, srcRow, 0, xorRowBytes);
                        bw.Write(srcRow, 0, xorRowBytes);

                        int andRowOffset = outRow * andRowBytes;
                        for (int x = 0; x < w; x++)
                        {
                            byte alpha = srcRow[x * 4 + 3];
                            if (alpha == 0)
                            {
                                andMask[andRowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                            }
                        }
                    }

                    bw.Write(andMask, 0, andMask.Length);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }

                bw.Flush();
                return ms.ToArray();
            }
        }
    }
}
