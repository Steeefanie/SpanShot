using System;
using System.Runtime.InteropServices;

namespace SpanShot
{
    internal static class NativeMethods
    {
        public const uint WDA_NONE = 0x00000000;
        public const uint WDA_MONITOR = 0x00000001;
        public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int WS_POPUP = unchecked((int)0x80000000);
        public const int WS_CHILD = 0x40000000;
        public const int WS_DISABLED = 0x08000000;
        public const int WS_CAPTION = 0x00C00000;
        public const int WS_THICKFRAME = 0x00040000;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint GW_OWNER = 4;
        public const int NULLREGION = 1;

        public const int WM_SETTINGCHANGE = 0x001A;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSCOMMAND = 0x0112;
        public const int SC_MINIMIZE = 0xF020;
        public const int WM_HOTKEY = 0x0312;
        public const uint WM_MOUSEWHEEL = 0x020A;
        public const uint WM_MOUSEHWHEEL = 0x020E;
        public const int MK_SHIFT = 0x0004;
        public const int WH_KEYBOARD_LL = 13;

        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;
        public const uint VK_A = 0x41;

        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const int DWMWA_CLOAKED = 14;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_DEFAULT = 0;
        public const int DWMWCP_DONOTROUND = 1;
        public const int DWMWCP_ROUND = 2;
        public const int DWMWCP_ROUNDSMALL = 3;
        public const uint PW_RENDERFULLCONTENT = 0x00000002;
        public const int ULW_ALPHA = 0x00000002;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;

        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;

        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint MOUSEEVENTF_HWHEEL = 0x01000;

        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const ushort VK_SHIFT = 0x10;
        public const ushort VK_CONTROL = 0x11;
        public const ushort VK_MENU = 0x12;
        public const ushort VK_ESCAPE = 0x1B;
        public const ushort VK_SPACE = 0x20;
        public const ushort VK_RIGHT = 0x27;
        public const ushort VK_DOWN = 0x28;
        public const ushort VK_LWIN = 0x5B;
        public const ushort VK_RWIN = 0x5C;

        public const int SRCCOPY = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public int mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("shcore.dll")]
        public static extern int SetProcessDpiAwareness(int value);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        public static extern int GetWindowRgnBox(IntPtr hWnd, out RECT lprc);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct RTL_OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
            public short[] szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [DllImport("ntdll.dll")]
        private static extern int RtlGetVersion(ref RTL_OSVERSIONINFOEX versionInfo);

        private static int _cachedOsBuild = -1;
        public static int OsBuildNumber
        {
            get
            {
                if (_cachedOsBuild < 0)
                {
                    try
                    {
                        RTL_OSVERSIONINFOEX os = new RTL_OSVERSIONINFOEX();
                        os.dwOSVersionInfoSize = Marshal.SizeOf(typeof(RTL_OSVERSIONINFOEX));
                        if (RtlGetVersion(ref os) == 0 && os.dwBuildNumber > 0)
                        {
                            _cachedOsBuild = os.dwBuildNumber;
                            return _cachedOsBuild;
                        }
                    }
                    catch { }
                    _cachedOsBuild = Environment.OSVersion.Version.Build;
                }
                return _cachedOsBuild;
            }
        }

        public static bool IsWindows11OrGreater
        {
            get { return OsBuildNumber >= 22000; }
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint LWA_ALPHA = 0x00000002;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDesktopWindow();

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(
            IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
            IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        public static void EnableHighDpiAwareness()
        {
            try
            {
                // PROCESS_PER_MONITOR_DPI_AWARE = 2
                SetProcessDpiAwareness(2);
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        public static bool TryExcludeWindowFromCapture(IntPtr hWnd)
        {
            try
            {
                return SetWindowDisplayAffinity(hWnd, WDA_EXCLUDEFROMCAPTURE);
            }
            catch
            {
                return false;
            }
        }

        public static void MakeWindowClickThrough(IntPtr hWnd)
        {
            int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            SetWindowLong(hWnd, GWL_EXSTYLE, exStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            SetLayeredWindowAttributes(hWnd, 0, 255, LWA_ALPHA);
        }

        public static void EnsureTopMost(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            try
            {
                SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            catch { }
        }

        public static System.Collections.Generic.List<DetectedWindowInfo> GetVisibleWindows(IntPtr ignoreHwnd)
        {
            var list = new System.Collections.Generic.List<DetectedWindowInfo>();
            int zOrder = 0;
            System.Text.StringBuilder clsBuf = new System.Text.StringBuilder(128);
            bool isWin11 = IsWindows11OrGreater;

            EnumWindows((hWnd, lParam) =>
            {
                if (hWnd == ignoreHwnd || !IsWindowVisible(hWnd) || IsIconic(hWnd))
                    return true;

                int cloaked = 0;
                try
                {
                    if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                        return true;
                }
                catch { }

                int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                // Skip click-through shadow/overlay/HUD windows (WeChatShadowWnd, Electron/CEF shadows, IME overlays)
                if ((exStyle & WS_EX_TRANSPARENT) != 0)
                    return true;

                // Skip invisible or near-zero alpha layered windows (e.g. Opacity == 0 background forms)
                if ((exStyle & WS_EX_LAYERED) != 0)
                {
                    uint crKey;
                    byte bAlpha;
                    uint lwaFlags;
                    try
                    {
                        if (GetLayeredWindowAttributes(hWnd, out crKey, out bAlpha, out lwaFlags))
                        {
                            if ((lwaFlags & LWA_ALPHA) != 0 && bAlpha < 15)
                                return true;
                        }
                    }
                    catch { }
                }

                clsBuf.Length = 0;
                GetClassName(hWnd, clsBuf, clsBuf.Capacity);
                string cls = clsBuf.ToString();
                if (IsIgnoredDesktopOrGhostClass(cls))
                    return true;

                // Skip empty UWP ApplicationFrameWindow shells that have no visible CoreWindow child
                if (string.Equals(cls, "ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                {
                    IntPtr coreChild = FindWindowEx(hWnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                    if (coreChild == IntPtr.Zero || !IsWindowVisible(coreChild))
                        return true;
                }

                RECT rgnBox;
                try
                {
                    if (GetWindowRgnBox(hWnd, out rgnBox) == NULLREGION)
                        return true;
                }
                catch { }

                RECT rawRect;
                if (!GetWindowRect(hWnd, out rawRect))
                    return true;

                System.Drawing.Rectangle rawBounds = new System.Drawing.Rectangle(
                    rawRect.Left, rawRect.Top,
                    rawRect.Right - rawRect.Left,
                    rawRect.Bottom - rawRect.Top);
                if (rawBounds.Width < 50 || rawBounds.Height < 36)
                    return true;

                System.Drawing.Rectangle extBounds = rawBounds;
                try
                {
                    RECT extRect;
                    if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out extRect, Marshal.SizeOf(typeof(RECT))) == 0)
                    {
                        int ew = extRect.Right - extRect.Left;
                        int eh = extRect.Bottom - extRect.Top;
                        if (ew >= 50 && eh >= 36)
                        {
                            extBounds = new System.Drawing.Rectangle(extRect.Left, extRect.Top, ew, eh);
                        }
                    }
                }
                catch { }

                int style = GetWindowLong(hWnd, GWL_STYLE);
                bool isZoomed = IsZoomed(hWnd);

                float winDpiScale = UiTheme.DpiScale;
                try
                {
                    uint winDpi = GetDpiForWindow(hWnd);
                    if (winDpi >= 72 && winDpi <= 576)
                    {
                        winDpiScale = winDpi / 96.0f;
                    }
                }
                catch { }

                bool isShellBar = string.Equals(cls, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase);

                System.Windows.Forms.Screen hostScreen = System.Windows.Forms.Screen.FromRectangle(extBounds);
                System.Drawing.Rectangle scrBounds = hostScreen.Bounds;
                System.Drawing.Rectangle workBounds = hostScreen.WorkingArea;
                bool isFullscreen = extBounds.Left <= scrBounds.Left + 1 &&
                                    extBounds.Top <= scrBounds.Top + 1 &&
                                    extBounds.Right >= scrBounds.Right - 1 &&
                                    extBounds.Bottom >= scrBounds.Bottom - 1;
                bool isAeroSnapped = !isZoomed && !isFullscreen &&
                                     extBounds.Top <= workBounds.Top + 1 &&
                                     extBounds.Bottom >= workBounds.Bottom - 1 &&
                                     (extBounds.Left <= workBounds.Left + 1 || extBounds.Right >= workBounds.Right - 1);

                float cornerRadiusPx = ComputeNativeCornerRadiusPx(
                    hWnd, isWin11, isShellBar, isZoomed, isFullscreen, isAeroSnapped, style, exStyle, winDpiScale);

                uint pid = 0;
                GetWindowThreadProcessId(hWnd, out pid);
                IntPtr ownerHwnd = GetWindow(hWnd, GW_OWNER);

                list.Add(new DetectedWindowInfo
                {
                    Hwnd = hWnd,
                    OwnerHwnd = ownerHwnd,
                    ProcessId = pid,
                    Bounds = extBounds,
                    RawWindowRect = rawBounds,
                    ZIndex = zOrder++,
                    DpiScale = winDpiScale,
                    CornerRadiusPx = cornerRadiusPx,
                    IsMaximized = isZoomed,
                    SupportsWindowShadow = !isShellBar && !isZoomed && !isFullscreen
                });
                return true;
            }, IntPtr.Zero);

            return list;
        }

        private static bool IsIgnoredDesktopOrGhostClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return string.Equals(cls, "Progman", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "WorkerW", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "SysShadow", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "DummyDWMListenerWindow", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "EdgeUiInputTopWndClass", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "EdgeUiInputWndClass", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "CiceroUIWndFrame", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "IME", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cls, "XamlExplorerHostIslandWindow", StringComparison.OrdinalIgnoreCase);
        }

        private static float ComputeNativeCornerRadiusPx(
            IntPtr hWnd,
            bool isWin11,
            bool isShellBar,
            bool isZoomed,
            bool isFullscreen,
            bool isAeroSnapped,
            int style,
            int exStyle,
            float winDpiScale)
        {
            if (!isWin11 || isShellBar || isZoomed || isFullscreen || isAeroSnapped)
                return 0f;

            int cornerPref = DWMWCP_DEFAULT;
            try
            {
                int queried;
                if (DwmGetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, out queried, sizeof(int)) == 0)
                {
                    cornerPref = queried;
                }
            }
            catch { }

            if (cornerPref == DWMWCP_DONOTROUND) return 0f;
            if (cornerPref == DWMWCP_ROUNDSMALL) return 4.0f * winDpiScale;
            if (cornerPref == DWMWCP_ROUND) return 8.0f * winDpiScale;

            // DWMWCP_DEFAULT on Windows 11:
            bool isPureFramelessPopup = (style & WS_POPUP) != 0 &&
                                        (style & WS_THICKFRAME) == 0 &&
                                        (style & WS_CAPTION) == 0;
            if (isPureFramelessPopup)
            {
                return (exStyle & WS_EX_TOOLWINDOW) != 0 ? (4.0f * winDpiScale) : 0f;
            }
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (style & WS_THICKFRAME) == 0)
            {
                return 4.0f * winDpiScale;
            }
            return 8.0f * winDpiScale;
        }

        public static System.Collections.Generic.List<System.Drawing.Rectangle> GetVisibleWindowRectangles(IntPtr ignoreHwnd)
        {
            var infos = GetVisibleWindows(ignoreHwnd);
            var list = new System.Collections.Generic.List<System.Drawing.Rectangle>(infos.Count);
            for (int i = 0; i < infos.Count; i++)
            {
                list.Add(infos[i].Bounds);
            }
            return list;
        }

        public static void FocusWindowAtPoint(int screenX, int screenY)
        {
            try
            {
                POINT pt = new POINT { X = screenX, Y = screenY };
                IntPtr targetHwnd = WindowFromPoint(pt);
                if (targetHwnd != IntPtr.Zero)
                {
                    SetForegroundWindow(targetHwnd);
                }
            }
            catch { }
        }

        private static IntPtr MakeWheelWParam(int delta, int keyFlags)
        {
            int high = (short)delta;
            int low = keyFlags & 0xFFFF;
            return new IntPtr((high << 16) | low);
        }

        private static IntPtr MakePointLParam(int screenX, int screenY)
        {
            return new IntPtr(((screenY & 0xFFFF) << 16) | (screenX & 0xFFFF));
        }

        public static void SendVerticalWheel(int screenX, int screenY, int wheelDelta, bool cursorInsideTarget)
        {
            if (cursorInsideTarget)
            {
                INPUT[] inputs = new INPUT[1];
                inputs[0].type = INPUT_MOUSE;
                inputs[0].U.mi.dwFlags = MOUSEEVENTF_WHEEL;
                inputs[0].U.mi.mouseData = wheelDelta;
                SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
            }
            else
            {
                POINT pt = new POINT { X = screenX, Y = screenY };
                IntPtr targetHwnd = WindowFromPoint(pt);
                if (targetHwnd != IntPtr.Zero)
                {
                    PostMessage(targetHwnd, WM_MOUSEWHEEL, MakeWheelWParam(wheelDelta, 0), MakePointLParam(screenX, screenY));
                }
            }
        }

        public static void SendHorizontalScroll(int screenX, int screenY, int amount, HorizontalScrollMethod method, bool cursorInsideTarget)
        {
            int cb = Marshal.SizeOf(typeof(INPUT));
            POINT pt = new POINT { X = screenX, Y = screenY };
            IntPtr targetHwnd = WindowFromPoint(pt);

            if (method == HorizontalScrollMethod.PlainWheel)
            {
                if (cursorInsideTarget)
                {
                    INPUT[] inputs = new INPUT[1];
                    inputs[0].type = INPUT_MOUSE;
                    inputs[0].U.mi.dwFlags = MOUSEEVENTF_WHEEL;
                    inputs[0].U.mi.mouseData = -amount;
                    SendInput(1, inputs, cb);
                }
                else if (targetHwnd != IntPtr.Zero)
                {
                    PostMessage(targetHwnd, WM_MOUSEWHEEL, MakeWheelWParam(-amount, 0), MakePointLParam(screenX, screenY));
                }
            }
            else if (method == HorizontalScrollMethod.NativeHWheel)
            {
                if (cursorInsideTarget)
                {
                    INPUT[] inputs = new INPUT[1];
                    inputs[0].type = INPUT_MOUSE;
                    inputs[0].U.mi.dwFlags = MOUSEEVENTF_HWHEEL;
                    inputs[0].U.mi.mouseData = amount;
                    SendInput(1, inputs, cb);
                }
                else if (targetHwnd != IntPtr.Zero)
                {
                    PostMessage(targetHwnd, WM_MOUSEHWHEEL, MakeWheelWParam(amount, 0), MakePointLParam(screenX, screenY));
                }
            }
            else if (method == HorizontalScrollMethod.ShiftWheel)
            {
                if (cursorInsideTarget)
                {
                    INPUT[] down = new INPUT[1];
                    down[0].type = INPUT_KEYBOARD;
                    down[0].U.ki.wVk = VK_SHIFT;
                    SendInput(1, down, cb);

                    System.Threading.Thread.Sleep(8);

                    INPUT[] wheel = new INPUT[1];
                    wheel[0].type = INPUT_MOUSE;
                    wheel[0].U.mi.dwFlags = MOUSEEVENTF_WHEEL;
                    wheel[0].U.mi.mouseData = -amount;
                    SendInput(1, wheel, cb);

                    System.Threading.Thread.Sleep(8);

                    INPUT[] up = new INPUT[1];
                    up[0].type = INPUT_KEYBOARD;
                    up[0].U.ki.wVk = VK_SHIFT;
                    up[0].U.ki.dwFlags = KEYEVENTF_KEYUP;
                    SendInput(1, up, cb);
                }
                else if (targetHwnd != IntPtr.Zero)
                {
                    PostMessage(targetHwnd, WM_MOUSEWHEEL, MakeWheelWParam(-amount, MK_SHIFT), MakePointLParam(screenX, screenY));
                }
            }
            else if (method == HorizontalScrollMethod.RightArrowKey)
            {
                FocusWindowAtPoint(screenX, screenY);
                INPUT[] inputs = new INPUT[2];
                inputs[0].type = INPUT_KEYBOARD;
                inputs[0].U.ki.wVk = VK_RIGHT;
                inputs[1].type = INPUT_KEYBOARD;
                inputs[1].U.ki.wVk = VK_RIGHT;
                inputs[1].U.ki.dwFlags = KEYEVENTF_KEYUP;
                SendInput(2, inputs, cb);
            }
        }
    }

    internal sealed class DetectedWindowInfo
    {
        public IntPtr Hwnd;
        public IntPtr OwnerHwnd;
        public uint ProcessId;
        public System.Drawing.Rectangle Bounds;
        public System.Drawing.Rectangle RawWindowRect;
        public int ZIndex;
        public float DpiScale;
        public float CornerRadiusPx;
        public bool IsMaximized;
        public bool SupportsWindowShadow;
    }

    public enum HorizontalScrollMethod
    {
        PlainWheel = 0,
        NativeHWheel = 1,
        ShiftWheel = 2,
        RightArrowKey = 3
    }
}
