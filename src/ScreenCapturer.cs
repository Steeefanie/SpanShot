using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace SpanShot
{
    public static class ScreenCapturer
    {
        public const int ShadowPadLeftPt = 38;
        public const int ShadowPadRightPt = 38;
        public const int ShadowPadTopPt = 26;
        public const int ShadowPadBottomPt = 50;

        /// <summary>
        /// Windows 11 native DWM standard top-level window corner radius (8 DIP).
        /// </summary>
        public const float WindowCornerRadiusPt = 8.0f;

        /// <summary>
        /// Captures a specific physical rectangle from the virtual desktop screen.
        /// Uses GDI BitBlt directly into a 32bpp Bitmap for low overhead (~2-5ms).
        /// </summary>
        public static Bitmap CaptureRegion(Rectangle physicalRect)
        {
            if (physicalRect.Width <= 0 || physicalRect.Height <= 0)
                throw new ArgumentException("Capture rectangle dimensions must be positive.");

            Bitmap bmp = new Bitmap(physicalRect.Width, physicalRect.Height, PixelFormat.Format32bppArgb);
            CaptureRegionInto(physicalRect, bmp);
            return bmp;
        }

        /// <summary>
        /// Captures a specific physical rectangle into an existing 32bpp Bitmap of matching dimensions,
        /// avoiding repeated multi-megabyte unmanaged GDI+ allocations during high-frequency scroll capture.
        /// </summary>
        public static void CaptureRegionInto(Rectangle physicalRect, Bitmap target)
        {
            if (physicalRect.Width <= 0 || physicalRect.Height <= 0)
                throw new ArgumentException("Capture rectangle dimensions must be positive.");
            if (target == null)
                throw new ArgumentNullException("target");
            if (target.Width != physicalRect.Width || target.Height != physicalRect.Height)
                throw new ArgumentException("Target bitmap dimensions must match capture rectangle.");

            using (Graphics g = Graphics.FromImage(target))
            {
                IntPtr hdcDest = g.GetHdc();
                IntPtr desktopHwnd = NativeMethods.GetDesktopWindow();
                IntPtr hdcSrc = NativeMethods.GetWindowDC(desktopHwnd);
                try
                {
                    NativeMethods.BitBlt(
                        hdcDest, 0, 0, physicalRect.Width, physicalRect.Height,
                        hdcSrc, physicalRect.X, physicalRect.Y,
                        NativeMethods.SRCCOPY);
                }
                finally
                {
                    NativeMethods.ReleaseDC(desktopHwnd, hdcSrc);
                    g.ReleaseHdc(hdcDest);
                }
            }
        }

        /// <summary>
        /// Exact 64-bit word comparison between two same-sized 32bpp bitmaps with immediate early exit.
        /// Lets the scroll worker skip completely static frames in ~0.15ms with zero heap allocations.
        /// </summary>
        public static unsafe bool AreBitmapsIdentical(Bitmap a, Bitmap b)
        {
            if (a == null || b == null) return false;
            int w = a.Width;
            int h = a.Height;
            if (w != b.Width || h != b.Height) return false;

            Rectangle rect = new Rectangle(0, 0, w, h);
            BitmapData da = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData db = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* pa = (byte*)da.Scan0;
                byte* pb = (byte*)db.Scan0;
                int strideA = da.Stride;
                int strideB = db.Stride;
                int qwords = w >> 1;
                bool hasOdd = (w & 1) != 0;

                for (int y = 0; y < h; y++)
                {
                    ulong* rowA = (ulong*)(pa + y * strideA);
                    ulong* rowB = (ulong*)(pb + y * strideB);
                    for (int q = 0; q < qwords; q++)
                    {
                        if (rowA[q] != rowB[q]) return false;
                    }
                    if (hasOdd)
                    {
                        if (((uint*)rowA)[w - 1] != ((uint*)rowB)[w - 1]) return false;
                    }
                }
                return true;
            }
            finally
            {
                b.UnlockBits(db);
                a.UnlockBits(da);
            }
        }

        internal static bool HasVisibleOwnedPopup(
            DetectedWindowInfo target,
            List<DetectedWindowInfo> allWindows)
        {
            if (target == null || allWindows == null || target.Hwnd == IntPtr.Zero) return false;
            for (int i = 0; i < allWindows.Count; i++)
            {
                DetectedWindowInfo other = allWindows[i];
                if (other == null || other.ZIndex >= target.ZIndex) continue;
                if (other.OwnerHwnd == target.Hwnd && other.Bounds.IntersectsWith(target.Bounds))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool IsWindowOccludedByUnrelatedWindow(
            DetectedWindowInfo target,
            List<DetectedWindowInfo> allWindows)
        {
            if (target == null || allWindows == null) return false;
            for (int i = 0; i < allWindows.Count; i++)
            {
                DetectedWindowInfo other = allWindows[i];
                if (other == null || other.ZIndex >= target.ZIndex) continue;
                if (other.OwnerHwnd != IntPtr.Zero && other.OwnerHwnd == target.Hwnd) continue;
                if (other.Bounds.IntersectsWith(target.Bounds))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Captures an isolated, pixel-accurate window surface using Windows 11 native DWM hardware capture
        /// (Windows.Graphics.Capture, zero wallpaper bleed + native DWM corner alpha + zero occlusion),
        /// falling back to PrintWindow(PW_RENDERFULLCONTENT) when needed.
        /// Returns null if desktop snapshot crop should be used instead (e.g. owned popup menu open).
        /// </summary>
        internal static Bitmap TryCaptureWindowNative(
            DetectedWindowInfo winInfo,
            List<DetectedWindowInfo> allWindows)
        {
            if (winInfo == null || winInfo.Hwnd == IntPtr.Zero) return null;

            bool occluded = IsWindowOccludedByUnrelatedWindow(winInfo, allWindows);
            bool hasOwnedPopup = HasVisibleOwnedPopup(winInfo, allWindows);

            // If the target window has a visible owned popup/dropdown and is unoccluded, preserve the popup via desktop snapshot
            if (hasOwnedPopup && !occluded)
            {
                return null;
            }

            // 1. Primary native path on Windows 11: DWM hardware GraphicsCaptureItem (pure window visual + native corner alpha)
            if (NativeMethods.IsWindows11OrGreater)
            {
                Bitmap wgcBmp = WgcWindowCapturer.TryCaptureWindow(winInfo);
                if (wgcBmp != null)
                {
                    return wgcBmp;
                }
            }

            // 2. Fallback when occluded (or on Windows 10 when overlapped): PrintWindow(PW_RENDERFULLCONTENT)
            if (occluded)
            {
                return TryCaptureIsolatedWindow(winInfo);
            }

            return null;
        }

        internal static Bitmap TryCaptureIsolatedWindow(DetectedWindowInfo winInfo)
        {
            if (winInfo == null || winInfo.Hwnd == IntPtr.Zero) return null;
            Rectangle raw = winInfo.RawWindowRect;
            Rectangle ext = winInfo.Bounds;
            if (raw.Width <= 0 || raw.Height <= 0 || ext.Width <= 0 || ext.Height <= 0) return null;

            try
            {
                using (Bitmap fullBmp = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb))
                {
                    bool ok = false;
                    using (Graphics g = Graphics.FromImage(fullBmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            ok = NativeMethods.PrintWindow(winInfo.Hwnd, hdc, NativeMethods.PW_RENDERFULLCONTENT);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }

                    if (!ok) return null;

                    int cropX = Math.Max(0, ext.X - raw.X);
                    int cropY = Math.Max(0, ext.Y - raw.Y);
                    int cropW = Math.Min(ext.Width, raw.Width - cropX);
                    int cropH = Math.Min(ext.Height, raw.Height - cropY);
                    if (cropW <= 0 || cropH <= 0) return null;

                    Bitmap cropped = new Bitmap(cropW, cropH, PixelFormat.Format32bppArgb);
                    using (Graphics cg = Graphics.FromImage(cropped))
                    {
                        cg.DrawImage(
                            fullBmp,
                            new Rectangle(0, 0, cropW, cropH),
                            new Rectangle(cropX, cropY, cropW, cropH),
                            GraphicsUnit.Pixel);
                    }

                    if (!HasNonBlackContent(cropped))
                    {
                        cropped.Dispose();
                        return null;
                    }

                    EnsureOpaqueAlpha(cropped);
                    return cropped;
                }
            }
            catch
            {
                return null;
            }
        }

        internal static unsafe bool HasNonBlackContent(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            if (w <= 0 || h <= 0) return false;

            BitmapData bd = bmp.LockBits(
                new Rectangle(0, 0, w, h),
                ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)bd.Scan0;
                int stride = bd.Stride;
                int stepY = Math.Max(1, h / 16);
                int stepX = Math.Max(1, w / 16);
                int nonBlackSamples = 0;

                for (int y = stepY / 2; y < h; y += stepY)
                {
                    byte* row = scan0 + y * stride;
                    for (int x = stepX / 2; x < w; x += stepX)
                    {
                        int b = row[x * 4 + 0];
                        int g = row[x * 4 + 1];
                        int r = row[x * 4 + 2];
                        int a = row[x * 4 + 3];
                        if (a > 16 && (r + g + b > 12))
                        {
                            nonBlackSamples++;
                            if (nonBlackSamples >= 3) return true;
                        }
                    }
                }
                return false;
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        private static unsafe void EnsureOpaqueAlpha(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            BitmapData bd = bmp.LockBits(
                new Rectangle(0, 0, w, h),
                ImageLockMode.ReadWrite,
                PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)bd.Scan0;
                int stride = bd.Stride;
                for (int y = 0; y < h; y++)
                {
                    byte* row = scan0 + y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        row[x * 4 + 3] = 255;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        /// <summary>
        /// Creates a precision circular-arc rounded rectangle path matching Windows 11 DWM corner geometry.
        /// </summary>
        public static GraphicsPath CreateNativeWindowCornerPath(RectangleF rect, float radiusPx)
        {
            GraphicsPath path = new GraphicsPath();
            if (rect.Width <= 0f || rect.Height <= 0f) return path;

            float maxR = Math.Min(rect.Width, rect.Height) * 0.5f;
            float r = Math.Min(Math.Max(0f, radiusPx), maxR);
            if (r < 0.75f)
            {
                path.AddRectangle(rect);
                return path;
            }

            float d = r * 2.0f;
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Masks the captured window to its exact Windows native DWM corner radius (8 DIP standard, 4 DIP small, or 0 sharp)
        /// and composites a dual-layer soft DWM drop shadow on a 100% transparent PNG canvas.
        /// </summary>
        public static Bitmap RenderWindowWithShadow(Bitmap windowBitmap, float dpiScale, float explicitCornerRadiusPx = -1f)
        {
            if (windowBitmap == null) throw new ArgumentNullException("windowBitmap");
            float scale = Math.Max(1.0f, dpiScale);

            int w = windowBitmap.Width;
            int h = windowBitmap.Height;
            int padL = (int)Math.Round(ShadowPadLeftPt * scale);
            int padR = (int)Math.Round(ShadowPadRightPt * scale);
            int padT = (int)Math.Round(ShadowPadTopPt * scale);
            int padB = (int)Math.Round(ShadowPadBottomPt * scale);

            int outW = w + padL + padR;
            int outH = h + padT + padB;
            float baseRadius = (explicitCornerRadiusPx >= 0f) ? explicitCornerRadiusPx : (WindowCornerRadiusPt * scale);
            float cornerRadius = Math.Min(baseRadius, Math.Min(w, h) * 0.25f);
            bool alreadyHasNativeAlphaCorners = UiTheme.HasTransparentCorners(windowBitmap);

            Bitmap outBmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            RectangleF winRect = new RectangleF(padL, padT, w, h);
            RectangleF shadowCastRect = new RectangleF(padL + 0.5f, padT + 0.5f, Math.Max(1f, w - 1f), Math.Max(1f, h - 1f));

            using (Graphics g = Graphics.FromImage(outBmp))
            using (GraphicsPath winPath = CreateNativeWindowCornerPath(winRect, cornerRadius))
            using (GraphicsPath shadowPath = CreateNativeWindowCornerPath(shadowCastRect, Math.Max(0f, cornerRadius - 0.5f)))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                // 1. Primary DWM ambient drop shadow: offsetY = +12pt, blur = 26pt (sigma = 13pt), alpha = 35% (89/255)
                using (Bitmap ambientBmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb))
                {
                    using (Graphics sg = Graphics.FromImage(ambientBmp))
                    using (SolidBrush whiteBrush = new SolidBrush(Color.White))
                    {
                        sg.Clear(Color.Transparent);
                        sg.SmoothingMode = SmoothingMode.HighQuality;
                        sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        sg.TranslateTransform(0f, 12.0f * scale);
                        sg.FillPath(whiteBrush, shadowPath);
                    }
                    AppIcon.BlurAndTintAlphaMask(ambientBmp, 13.0f * scale, Color.FromArgb(89, 0, 0, 0));
                    g.DrawImageUnscaled(ambientBmp, 0, 0);
                }

                // 2. Tight DWM contact rim shadow: offsetY = +2pt, blur = 5pt (sigma = 2.5pt), alpha = 17% (43/255)
                using (Bitmap contactBmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb))
                {
                    using (Graphics sg = Graphics.FromImage(contactBmp))
                    using (SolidBrush whiteBrush = new SolidBrush(Color.White))
                    {
                        sg.Clear(Color.Transparent);
                        sg.SmoothingMode = SmoothingMode.HighQuality;
                        sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        sg.TranslateTransform(0f, 2.0f * scale);
                        sg.FillPath(whiteBrush, shadowPath);
                    }
                    AppIcon.BlurAndTintAlphaMask(contactBmp, 2.5f * scale, Color.FromArgb(43, 0, 0, 0));
                    g.DrawImageUnscaled(contactBmp, 0, 0);
                }

                // 3. Clear interior shadow bleed inside winPath, then composite window surface
                GraphicsState stClear = g.Save();
                g.SetClip(winPath, CombineMode.Replace);
                g.CompositingMode = CompositingMode.SourceCopy;
                using (SolidBrush transBrush = new SolidBrush(Color.Transparent))
                {
                    g.FillRectangle(transBrush, padL - 2, padT - 2, w + 4, h + 4);
                }
                g.Restore(stClear);

                using (Bitmap maskedWin = ApplyNativeCornerMask(windowBitmap, cornerRadius))
                {
                    g.DrawImageUnscaled(maskedWin, padL, padT);
                }

                // 4. Subtle outer hairline border when source did not already carry DWM's hardware border alpha
                if (!alreadyHasNativeAlphaCorners)
                {
                    GraphicsState stRim = g.Save();
                    g.SetClip(winPath, CombineMode.Exclude);
                    using (Pen rimPen = new Pen(Color.FromArgb(28, 0, 0, 0), Math.Max(1.5f, 1.8f * scale)))
                    {
                        rimPen.LineJoin = LineJoin.Round;
                        g.DrawPath(rimPen, winPath);
                    }
                    g.Restore(stRim);
                }
            }

            return outBmp;
        }

        private static unsafe Bitmap ApplyNativeCornerMask(Bitmap src, float cornerRadiusPx)
        {
            int w = src.Width;
            int h = src.Height;
            Bitmap result = new Bitmap(w, h, PixelFormat.Format32bppArgb);

            BitmapData srcBd = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData resBd = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* sBase = (byte*)srcBd.Scan0;
                byte* dBase = (byte*)resBd.Scan0;
                int copyBytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    byte* sRow = sBase + y * srcBd.Stride;
                    byte* dRow = dBase + y * resBd.Stride;
                    for (int i = 0; i < copyBytes; i++)
                    {
                        dRow[i] = sRow[i];
                    }
                }
            }
            finally
            {
                result.UnlockBits(resBd);
                src.UnlockBits(srcBd);
            }

            if (cornerRadiusPx < 0.75f)
            {
                return result;
            }

            using (Bitmap maskBmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (Graphics mg = Graphics.FromImage(maskBmp))
                using (GraphicsPath localPath = CreateNativeWindowCornerPath(new RectangleF(0f, 0f, w, h), cornerRadiusPx))
                using (SolidBrush wb = new SolidBrush(Color.White))
                {
                    mg.Clear(Color.Transparent);
                    mg.SmoothingMode = SmoothingMode.HighQuality;
                    mg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    mg.FillPath(wb, localPath);
                }

                BitmapData rBd = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                BitmapData mBd = maskBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte* resScan = (byte*)rBd.Scan0;
                    byte* maskScan = (byte*)mBd.Scan0;
                    for (int y = 0; y < h; y++)
                    {
                        byte* rRow = resScan + y * rBd.Stride;
                        byte* mRow = maskScan + y * mBd.Stride;
                        for (int x = 0; x < w; x++)
                        {
                            byte maskA = mRow[x * 4 + 3];
                            byte curA = rRow[x * 4 + 3];
                            byte finalA = curA < maskA ? curA : maskA;
                            if (finalA == 0)
                            {
                                rRow[x * 4 + 0] = 0;
                                rRow[x * 4 + 1] = 0;
                                rRow[x * 4 + 2] = 0;
                                rRow[x * 4 + 3] = 0;
                            }
                            else
                            {
                                rRow[x * 4 + 3] = finalA;
                            }
                        }
                    }
                }
                finally
                {
                    maskBmp.UnlockBits(mBd);
                    result.UnlockBits(rBd);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Zero-dependency COM/WinRT interop wrapper around Windows.Graphics.Capture (Windows 11+).
    /// Captures the exact DWM hardware-composited visual of an HWND with native rounded-corner alpha,
    /// native 1px DWM border, zero desktop wallpaper bleed, zero occlusion, and zero border flash.
    /// </summary>
    internal static unsafe class WgcWindowCapturer
    {
        private static bool _roInitCalled;

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoInitialize(int initType);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, uint length, out IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll", PreserveSig = true)]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("d3d11.dll", PreserveSig = true)]
        private static extern int D3D11CreateDevice(
            IntPtr pAdapter,
            int DriverType,
            IntPtr Software,
            uint Flags,
            IntPtr pFeatureLevels,
            uint FeatureLevels,
            uint SDKVersion,
            out IntPtr ppDevice,
            out int pFeatureLevel,
            out IntPtr ppImmediateContext);

        [DllImport("d3d11.dll", PreserveSig = true)]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        [StructLayout(LayoutKind.Sequential)]
        private struct SizeInt32
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_TEXTURE2D_DESC
        {
            public uint Width;
            public uint Height;
            public uint MipLevels;
            public uint ArraySize;
            public uint Format;
            public uint SampleDescCount;
            public uint SampleDescQuality;
            public uint Usage;
            public uint BindFlags;
            public uint CPUAccessFlags;
            public uint MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_MAPPED_SUBRESOURCE
        {
            public IntPtr pData;
            public uint RowPitch;
            public uint DepthPitch;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateForWindowDel(IntPtr thisPtr, IntPtr window, ref Guid riid, out IntPtr result);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetSizeDel(IntPtr thisPtr, out SizeInt32 size);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FramePoolCreateFreeThreadedDel(IntPtr thisPtr, IntPtr device, int pixelFormat, int numberOfBuffers, SizeInt32 size, out IntPtr result);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int TryGetNextFrameDel(IntPtr thisPtr, out IntPtr frame);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateCaptureSessionDel(IntPtr thisPtr, IntPtr item, out IntPtr session);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int StartCaptureDel(IntPtr thisPtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PutBoolPropDel(IntPtr thisPtr, byte value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CloseDel(IntPtr thisPtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetSurfaceDel(IntPtr thisPtr, out IntPtr surface);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetContentSizeDel(IntPtr thisPtr, out SizeInt32 size);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDxgiInterfaceDel(IntPtr thisPtr, ref Guid iid, out IntPtr p);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTexture2DDel(IntPtr thisPtr, ref D3D11_TEXTURE2D_DESC pDesc, IntPtr pInitialData, out IntPtr ppTexture2D);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void GetTexDescDel(IntPtr thisPtr, out D3D11_TEXTURE2D_DESC pDesc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MapDel(IntPtr thisPtr, IntPtr pResource, uint Subresource, int MapType, uint MapFlags, out D3D11_MAPPED_SUBRESOURCE pMappedResource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UnmapDel(IntPtr thisPtr, IntPtr pResource, uint Subresource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CopyResourceDel(IntPtr thisPtr, IntPtr pDstResource, IntPtr pSrcResource);

        private static T VSlot<T>(IntPtr comPtr, int slot) where T : class
        {
            IntPtr vtbl = *(IntPtr*)comPtr;
            IntPtr fn = *((IntPtr*)vtbl + slot);
            return Marshal.GetDelegateForFunctionPointer(fn, typeof(T)) as T;
        }

        private static void SafeCloseAndRelease(ref IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return;
            try
            {
                Guid iidClosable = new Guid("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
                IntPtr closable;
                if (Marshal.QueryInterface(ptr, ref iidClosable, out closable) == 0 && closable != IntPtr.Zero)
                {
                    try { VSlot<CloseDel>(closable, 6)(closable); } catch { }
                    Marshal.Release(closable);
                }
            }
            catch { }
            try { Marshal.Release(ptr); } catch { }
            ptr = IntPtr.Zero;
        }

        public static Bitmap TryCaptureWindow(DetectedWindowInfo winInfo)
        {
            if (winInfo == null || winInfo.Hwnd == IntPtr.Zero) return null;

            IntPtr d3dDevice = IntPtr.Zero;
            IntPtr d3dContext = IntPtr.Zero;
            IntPtr dxgiDevice = IntPtr.Zero;
            IntPtr winrtDevice = IntPtr.Zero;
            IntPtr interopFac = IntPtr.Zero;
            IntPtr captureItem = IntPtr.Zero;
            IntPtr poolFac = IntPtr.Zero;
            IntPtr framePool = IntPtr.Zero;
            IntPtr session = IntPtr.Zero;
            IntPtr frame = IntPtr.Zero;
            IntPtr surface = IntPtr.Zero;
            IntPtr srcTex = IntPtr.Zero;
            IntPtr stagingTex = IntPtr.Zero;

            try
            {
                if (!_roInitCalled)
                {
                    try { RoInitialize(1); } catch { }
                    _roInitCalled = true;
                }

                int fl;
                // D3D_DRIVER_TYPE_HARDWARE = 1, D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20, D3D11_SDK_VERSION = 7
                int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20u, IntPtr.Zero, 0, 7, out d3dDevice, out fl, out d3dContext);
                if (hr != 0 || d3dDevice == IntPtr.Zero) return null;

                Guid iidDxgiDevice = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                hr = Marshal.QueryInterface(d3dDevice, ref iidDxgiDevice, out dxgiDevice);
                if (hr != 0 || dxgiDevice == IntPtr.Zero) return null;

                hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out winrtDevice);
                if (hr != 0 || winrtDevice == IntPtr.Zero) return null;

                string itemCls = "Windows.Graphics.Capture.GraphicsCaptureItem";
                IntPtr hsItem;
                hr = WindowsCreateString(itemCls, (uint)itemCls.Length, out hsItem);
                if (hr != 0) return null;
                Guid iidItemInterop = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
                hr = RoGetActivationFactory(hsItem, ref iidItemInterop, out interopFac);
                WindowsDeleteString(hsItem);
                if (hr != 0 || interopFac == IntPtr.Zero) return null;

                Guid iidCaptureItem = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
                hr = VSlot<CreateForWindowDel>(interopFac, 3)(interopFac, winInfo.Hwnd, ref iidCaptureItem, out captureItem);
                if (hr != 0 || captureItem == IntPtr.Zero) return null;

                SizeInt32 itemSize;
                hr = VSlot<GetSizeDel>(captureItem, 7)(captureItem, out itemSize);
                if (hr != 0 || itemSize.Width <= 0 || itemSize.Height <= 0) return null;

                string poolCls = "Windows.Graphics.Capture.Direct3D11CaptureFramePool";
                IntPtr hsPool;
                hr = WindowsCreateString(poolCls, (uint)poolCls.Length, out hsPool);
                if (hr != 0) return null;
                Guid iidPoolStatics2 = new Guid("589B103F-6BBC-5DF5-A991-02E28B3B66D5");
                hr = RoGetActivationFactory(hsPool, ref iidPoolStatics2, out poolFac);
                WindowsDeleteString(hsPool);
                if (hr != 0 || poolFac == IntPtr.Zero) return null;

                // DirectXPixelFormat.B8G8R8A8UIntNormalized = 87
                hr = VSlot<FramePoolCreateFreeThreadedDel>(poolFac, 6)(poolFac, winrtDevice, 87, 1, itemSize, out framePool);
                if (hr != 0 || framePool == IntPtr.Zero) return null;

                hr = VSlot<CreateCaptureSessionDel>(framePool, 10)(framePool, captureItem, out session);
                if (hr != 0 || session == IntPtr.Zero) return null;

                // Suppress mouse cursor (IGraphicsCaptureSession2)
                Guid iidSess2 = new Guid("2C39AE40-7D2E-5044-804E-8B6799D4CF9E");
                IntPtr sess2;
                if (Marshal.QueryInterface(session, ref iidSess2, out sess2) == 0 && sess2 != IntPtr.Zero)
                {
                    try { VSlot<PutBoolPropDel>(sess2, 7)(sess2, 0); } catch { }
                    Marshal.Release(sess2);
                }

                // Require borderless capture support (IGraphicsCaptureSession3 on Win11) so we never flash a yellow border
                Guid iidSess3 = new Guid("F2CDD966-22AE-5EA1-9596-3A289344C3BE");
                IntPtr sess3;
                if (Marshal.QueryInterface(session, ref iidSess3, out sess3) != 0 || sess3 == IntPtr.Zero)
                {
                    return null;
                }
                int borderHr = VSlot<PutBoolPropDel>(sess3, 7)(sess3, 0);
                Marshal.Release(sess3);
                if (borderHr != 0) return null;

                hr = VSlot<StartCaptureDel>(session, 6)(session);
                if (hr != 0) return null;

                TryGetNextFrameDel tryGet = VSlot<TryGetNextFrameDel>(framePool, 7);
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 180)
                {
                    if (tryGet(framePool, out frame) == 0 && frame != IntPtr.Zero)
                        break;
                    Thread.Sleep(2);
                }
                if (frame == IntPtr.Zero) return null;

                SizeInt32 contentSize;
                VSlot<GetContentSizeDel>(frame, 8)(frame, out contentSize);

                hr = VSlot<GetSurfaceDel>(frame, 6)(frame, out surface);
                if (hr != 0 || surface == IntPtr.Zero) return null;

                Guid iidDxgiAccess = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
                IntPtr dxgiAccess;
                hr = Marshal.QueryInterface(surface, ref iidDxgiAccess, out dxgiAccess);
                if (hr != 0 || dxgiAccess == IntPtr.Zero) return null;

                Guid iidTex2D = new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
                hr = VSlot<GetDxgiInterfaceDel>(dxgiAccess, 3)(dxgiAccess, ref iidTex2D, out srcTex);
                Marshal.Release(dxgiAccess);
                if (hr != 0 || srcTex == IntPtr.Zero) return null;

                D3D11_TEXTURE2D_DESC desc;
                VSlot<GetTexDescDel>(srcTex, 10)(srcTex, out desc);
                int fullW = Math.Min((int)desc.Width, contentSize.Width > 0 ? contentSize.Width : (int)desc.Width);
                int fullH = Math.Min((int)desc.Height, contentSize.Height > 0 ? contentSize.Height : (int)desc.Height);
                if (fullW <= 0 || fullH <= 0) return null;

                D3D11_TEXTURE2D_DESC stageDesc = desc;
                stageDesc.MipLevels = 1;
                stageDesc.ArraySize = 1;
                stageDesc.SampleDescCount = 1;
                stageDesc.SampleDescQuality = 0;
                stageDesc.Usage = 3; // D3D11_USAGE_STAGING
                stageDesc.BindFlags = 0;
                stageDesc.CPUAccessFlags = 0x20000u; // D3D11_CPU_ACCESS_READ
                stageDesc.MiscFlags = 0;

                hr = VSlot<CreateTexture2DDel>(d3dDevice, 5)(d3dDevice, ref stageDesc, IntPtr.Zero, out stagingTex);
                if (hr != 0 || stagingTex == IntPtr.Zero) return null;

                VSlot<CopyResourceDel>(d3dContext, 47)(d3dContext, stagingTex, srcTex);

                D3D11_MAPPED_SUBRESOURCE mapped;
                hr = VSlot<MapDel>(d3dContext, 14)(d3dContext, stagingTex, 0, 1, 0, out mapped);
                if (hr != 0 || mapped.pData == IntPtr.Zero) return null;

                Bitmap rawBmp = null;
                try
                {
                    // If WGC captured RawWindowRect instead of ExtendedFrameBounds, crop to ExtendedFrameBounds
                    int srcOffX = 0;
                    int srcOffY = 0;
                    int outW = fullW;
                    int outH = fullH;
                    Rectangle ext = winInfo.Bounds;
                    Rectangle raw = winInfo.RawWindowRect;
                    if (Math.Abs(fullW - ext.Width) > 2 || Math.Abs(fullH - ext.Height) > 2)
                    {
                        if (Math.Abs(fullW - raw.Width) <= 2 && Math.Abs(fullH - raw.Height) <= 2)
                        {
                            srcOffX = Math.Max(0, ext.X - raw.X);
                            srcOffY = Math.Max(0, ext.Y - raw.Y);
                            outW = Math.Min(ext.Width, fullW - srcOffX);
                            outH = Math.Min(ext.Height, fullH - srcOffY);
                        }
                    }
                    if (outW <= 0 || outH <= 0) return null;

                    rawBmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
                    BitmapData bd = rawBmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        byte* srcBase = (byte*)mapped.pData;
                        byte* dstBase = (byte*)bd.Scan0;
                        for (int y = 0; y < outH; y++)
                        {
                            byte* sRow = srcBase + (y + srcOffY) * mapped.RowPitch + srcOffX * 4;
                            byte* dRow = dstBase + y * bd.Stride;
                            for (int x = 0; x < outW; x++)
                            {
                                // Unpremultiply DWM BGRA pixels into straight-alpha GDI+ ARGB
                                byte b = sRow[x * 4 + 0];
                                byte g = sRow[x * 4 + 1];
                                byte r = sRow[x * 4 + 2];
                                byte a = sRow[x * 4 + 3];
                                if (a == 0)
                                {
                                    dRow[x * 4 + 0] = 0;
                                    dRow[x * 4 + 1] = 0;
                                    dRow[x * 4 + 2] = 0;
                                    dRow[x * 4 + 3] = 0;
                                }
                                else if (a == 255)
                                {
                                    dRow[x * 4 + 0] = b;
                                    dRow[x * 4 + 1] = g;
                                    dRow[x * 4 + 2] = r;
                                    dRow[x * 4 + 3] = 255;
                                }
                                else
                                {
                                    dRow[x * 4 + 0] = (byte)Math.Min(255, (b * 255 + a / 2) / a);
                                    dRow[x * 4 + 1] = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                                    dRow[x * 4 + 2] = (byte)Math.Min(255, (r * 255 + a / 2) / a);
                                    dRow[x * 4 + 3] = a;
                                }
                            }
                        }
                    }
                    finally
                    {
                        rawBmp.UnlockBits(bd);
                    }
                }
                finally
                {
                    VSlot<UnmapDel>(d3dContext, 15)(d3dContext, stagingTex, 0);
                }

                if (rawBmp != null && !ScreenCapturer.HasNonBlackContent(rawBmp))
                {
                    rawBmp.Dispose();
                    return null;
                }
                return rawBmp;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (stagingTex != IntPtr.Zero) { try { Marshal.Release(stagingTex); } catch { } }
                if (srcTex != IntPtr.Zero) { try { Marshal.Release(srcTex); } catch { } }
                SafeCloseAndRelease(ref surface);
                SafeCloseAndRelease(ref frame);
                SafeCloseAndRelease(ref session);
                SafeCloseAndRelease(ref framePool);
                if (poolFac != IntPtr.Zero) { try { Marshal.Release(poolFac); } catch { } }
                if (captureItem != IntPtr.Zero) { try { Marshal.Release(captureItem); } catch { } }
                if (interopFac != IntPtr.Zero) { try { Marshal.Release(interopFac); } catch { } }
                SafeCloseAndRelease(ref winrtDevice);
                if (dxgiDevice != IntPtr.Zero) { try { Marshal.Release(dxgiDevice); } catch { } }
                if (d3dContext != IntPtr.Zero) { try { Marshal.Release(d3dContext); } catch { } }
                if (d3dDevice != IntPtr.Zero) { try { Marshal.Release(d3dDevice); } catch { } }
            }
        }
    }
}
