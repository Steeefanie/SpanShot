using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SpanShot
{
    public enum CaptureActionMode
    {
        None = 0,
        NormalCopyCompleted = 1,
        NormalPinCompleted = 2,
        NormalSaveCompleted = 3,
        VerticalScroll = 4,
        HorizontalScroll = 5
    }

    public sealed class RegionSelectorForm : Form
    {
        private enum ResizeHitZone
        {
            None = 0,
            Interior,
            TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left
        }

        private enum InlineAnnotateTool
        {
            None = 0,
            Rectangle = 1,
            Arrow = 2,
            Pen = 3
        }

        private sealed class AnnotationItem
        {
            public InlineAnnotateTool Tool;
            public Color Color;
            public int ThicknessIndex;
            public Point StartPt;
            public Point EndPt;
            public List<Point> PenPoints;
        }

        private readonly Bitmap _desktopSnapshot;
        private readonly Rectangle _virtualBounds;
        private readonly CaptureActionMode _presetMode;
        private readonly bool _windowShadowCapture;
        private readonly List<DetectedWindowInfo> _detectedWindows;

        private Point _dragStart;
        private Rectangle _selectionRect;
        private Rectangle _hoverWindowRect;
        private DetectedWindowInfo _hoverWindowInfo;
        private DetectedWindowInfo _selectedWindowInfo;
        private Bitmap _selectedWindowBitmap;
        private Rectangle _resizeInitialRect;
        private ResizeHitZone _activeDragZone = ResizeHitZone.None;
        private bool _isSelecting;
        private bool _hasSelection;

        private InlineAnnotateTool _activeTool = InlineAnnotateTool.None;
        private int _selectedColorIndex = 0;      // Default Red (#FF3B30)
        private int _selectedThicknessIndex = 1;  // 0=Thin, 1=Medium, 2=Thick
        private readonly List<AnnotationItem> _annotations = new List<AnnotationItem>();
        private AnnotationItem _currentDrawingItem;

        private Rectangle _toolbarBounds;
        private Rectangle _btnRectTool;
        private Rectangle _btnArrowTool;
        private Rectangle _btnPenTool;
        private Rectangle _btnVerticalScroll;
        private Rectangle _btnHorizontalScroll;
        private Rectangle _btnUndoTool;
        private Rectangle _btnPin;
        private Rectangle _btnSave;
        private Rectangle _btnCancel;
        private Rectangle _btnCopyFinish;

        // WeChat secondary sub-bar (thickness + color swatches)
        private Rectangle _subBarBounds;
        private readonly Rectangle[] _thicknessRects = new Rectangle[3];
        private readonly Rectangle[] _colorSwatchRects = new Rectangle[5];

        private Point _mousePos;
        private Font _toolbarFont;
        private Font _badgeFont;
        private Font _tooltipFont;

        // Low-level keyboard hook so RegionSelectorForm handles shortcuts without stealing foreground focus
        private IntPtr _kbHookHandle = IntPtr.Zero;
        private NativeMethods.LowLevelKeyboardProc _kbHookProc;
        private Timer _escFallbackTimer;
        private bool _escFallbackWasDown;

        public Rectangle SelectedPhysicalRect
        {
            get
            {
                return new Rectangle(
                    _selectionRect.X + _virtualBounds.X,
                    _selectionRect.Y + _virtualBounds.Y,
                    _selectionRect.Width,
                    _selectionRect.Height);
            }
        }

        private bool IsWindowShadowSelectionActive
        {
            get
            {
                return _windowShadowCapture &&
                       _presetMode == CaptureActionMode.None &&
                       _selectedWindowInfo != null &&
                       _selectedWindowInfo.SupportsWindowShadow;
            }
        }

        private bool IsHoverWindowShadowActive
        {
            get
            {
                return _windowShadowCapture &&
                       _presetMode == CaptureActionMode.None &&
                       _hoverWindowInfo != null &&
                       _hoverWindowInfo.SupportsWindowShadow;
            }
        }

        public CaptureActionMode ChosenAction { get; private set; }
        public Bitmap AnnotatedRegionBitmap { get; private set; }
        public bool CapturedWithWindowShadow { get; private set; }

        public RegionSelectorForm(
            CaptureActionMode presetMode = CaptureActionMode.None,
            IntPtr ignoreHwnd = default(IntPtr),
            bool windowShadowCapture = true)
        {
            UiTheme.RefreshSystemTheme();
            _presetMode = presetMode;
            _windowShadowCapture = windowShadowCapture;
            _virtualBounds = SystemInformation.VirtualScreen;
            _detectedWindows = NativeMethods.GetVisibleWindows(ignoreHwnd);
            _desktopSnapshot = ScreenCapturer.CaptureRegion(_virtualBounds);

            _toolbarFont = UiTheme.FontPx(13, false);
            _badgeFont = UiTheme.FontPx(12, false);
            _tooltipFont = UiTheme.FontPx(12, false);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = _virtualBounds;
            // Do NOT set TopMost = true here: WinForms TopMost activates the form even with WS_EX_NOACTIVATE.
            // WS_EX_TOPMOST | WS_EX_NOACTIVATE in CreateParams + EnsureTopMost(SWP_NOACTIVATE) keeps focus untouched.
            DoubleBuffered = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            Cursor = Cursors.Cross;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            _escFallbackWasDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
            _escFallbackTimer = new Timer { Interval = 45 };
            _escFallbackTimer.Tick += OnEscFallbackTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;
            }
            base.WndProc(ref m);
        }

        private void InstallKeyboardHook()
        {
            if (_kbHookHandle != IntPtr.Zero) return;
            _kbHookProc = OnLowLevelKeyboardProc;
            IntPtr hMod = NativeMethods.GetModuleHandle(null);
            _kbHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _kbHookProc, hMod, 0);
        }

        private void UninstallKeyboardHook()
        {
            if (_kbHookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_kbHookHandle);
                _kbHookHandle = IntPtr.Zero;
            }
            _kbHookProc = null;
        }

        private static bool IsModifierOrSystemPassThroughKey(int vk)
        {
            // Pure modifier / lock keys
            if (vk == 0x10 || vk == 0x11 || vk == 0x12 ||
                vk == 0x14 || vk == 0x90 || vk == 0x91 ||
                vk == 0x5B || vk == 0x5C ||
                (vk >= 0xA0 && vk <= 0xA5))
            {
                return true;
            }
            // PrintScreen and browser/media/volume hardware keys
            if (vk == 0x2C || (vk >= 0xA6 && vk <= 0xB7))
            {
                return true;
            }
            return false;
        }

        private IntPtr OnLowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !IsDisposed && Visible)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN)
                {
                    int vk = Marshal.ReadInt32(lParam);
                    if (!IsModifierOrSystemPassThroughKey(vk))
                    {
                        bool alt = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
                        bool win = ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_LWIN) & 0x8000) != 0) ||
                                   ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_RWIN) & 0x8000) != 0);
                        if (!alt && !win)
                        {
                            bool ctrl = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
                            bool shift = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
                            Keys keyCode = (Keys)vk;
                            if (keyCode == Keys.Escape)
                            {
                                _escFallbackWasDown = true;
                            }
                            try
                            {
                                BeginInvoke(new Action(() =>
                                {
                                    if (!IsDisposed && Visible)
                                    {
                                        HandleSelectorKeyDown(keyCode, ctrl, shift);
                                    }
                                }));
                            }
                            catch { }
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_kbHookHandle, nCode, wParam, lParam);
        }

        private void OnEscFallbackTick(object sender, EventArgs e)
        {
            if (IsDisposed || !Visible) return;
            bool down = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
            if (down && !_escFallbackWasDown)
            {
                _escFallbackWasDown = true;
                HandleSelectorKeyDown(Keys.Escape, false, false);
            }
            else if (!down)
            {
                _escFallbackWasDown = false;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            NativeMethods.EnsureTopMost(Handle);
            InstallKeyboardHook();
            if (_escFallbackTimer != null) _escFallbackTimer.Start();
            _mousePos = PointToClient(Cursor.Position);
            UpdateHoveredWindow(_mousePos);
            Invalidate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_escFallbackTimer != null) _escFallbackTimer.Stop();
            UninstallKeyboardHook();
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            HandleSelectorKeyDown(e.KeyCode, e.Control, e.Shift);
        }

        private void HandleSelectorKeyDown(Keys keyCode, bool control, bool shift)
        {
            if (keyCode == Keys.Escape)
            {
                if (_hasSelection)
                {
                    _hasSelection = false;
                    _selectionRect = Rectangle.Empty;
                    ClearSelectedWindow();
                    _activeTool = InlineAnnotateTool.None;
                    _annotations.Clear();
                    _activeDragZone = ResizeHitZone.None;
                    UpdateHoveredWindow(_mousePos);
                    Invalidate();
                }
                else
                {
                    ChosenAction = CaptureActionMode.None;
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                return;
            }

            if (_hasSelection && _selectionRect.Width >= 20 && _selectionRect.Height >= 20)
            {
                if (control && keyCode == Keys.Z)
                {
                    if (_annotations.Count > 0)
                    {
                        _annotations.RemoveAt(_annotations.Count - 1);
                        Invalidate();
                    }
                }
                else if (keyCode == Keys.Enter || keyCode == Keys.Space || (control && keyCode == Keys.C))
                {
                    FinishNormalWithAction(CaptureActionMode.NormalCopyCompleted);
                }
                else if (!control && keyCode == Keys.V)
                {
                    ConfirmScrollAction(CaptureActionMode.VerticalScroll);
                }
                else if (!control && keyCode == Keys.H)
                {
                    ConfirmScrollAction(CaptureActionMode.HorizontalScroll);
                }
                else if (!control && keyCode == Keys.P)
                {
                    FinishNormalWithAction(CaptureActionMode.NormalPinCompleted);
                }
                else if (control && keyCode == Keys.S)
                {
                    FinishNormalWithAction(CaptureActionMode.NormalSaveCompleted);
                }
                else if (_activeTool == InlineAnnotateTool.None &&
                         (keyCode == Keys.Up || keyCode == Keys.Down || keyCode == Keys.Left || keyCode == Keys.Right))
                {
                    // Manual nudge/resize cancels window-shadow lock and switches to sharp rectangular selection
                    ClearSelectedWindow();
                    int dx = keyCode == Keys.Left ? -1 : (keyCode == Keys.Right ? 1 : 0);
                    int dy = keyCode == Keys.Up ? -1 : (keyCode == Keys.Down ? 1 : 0);
                    if (shift)
                    {
                        _selectionRect.Width = Math.Max(24, Math.Min(Width - _selectionRect.X, _selectionRect.Width + dx));
                        _selectionRect.Height = Math.Max(24, Math.Min(Height - _selectionRect.Y, _selectionRect.Height + dy));
                    }
                    else
                    {
                        _selectionRect.X = Math.Max(0, Math.Min(Width - _selectionRect.Width, _selectionRect.X + dx));
                        _selectionRect.Y = Math.Max(0, Math.Min(Height - _selectionRect.Height, _selectionRect.Y + dy));
                    }
                    UpdateToolbarLayout();
                    Invalidate();
                }
            }
        }

        private void ConfirmScrollAction(CaptureActionMode scrollMode)
        {
            CapturedWithWindowShadow = false;
            ChosenAction = scrollMode;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void FinishNormalWithAction(CaptureActionMode mode)
        {
            AnnotatedRegionBitmap = RenderSelectedRegionWithAnnotations();
            ChosenAction = mode;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void ClearSelectedWindow()
        {
            _selectedWindowInfo = null;
            if (_selectedWindowBitmap != null)
            {
                _selectedWindowBitmap.Dispose();
                _selectedWindowBitmap = null;
            }
        }

        private Bitmap RenderSelectedRegionWithAnnotations()
        {
            Bitmap baseBmp = null;

            if (IsWindowShadowSelectionActive)
            {
                Bitmap isolated = null;
                if (_selectedWindowBitmap != null)
                {
                    isolated = (Bitmap)_selectedWindowBitmap.Clone();
                }
                else
                {
                    isolated = ScreenCapturer.TryCaptureWindowNative(_selectedWindowInfo, _detectedWindows);
                }

                if (isolated != null)
                {
                    if (isolated.Width == _selectionRect.Width && isolated.Height == _selectionRect.Height)
                    {
                        baseBmp = isolated;
                    }
                    else
                    {
                        baseBmp = new Bitmap(_selectionRect.Width, _selectionRect.Height, PixelFormat.Format32bppArgb);
                        using (Graphics sg = Graphics.FromImage(baseBmp))
                        {
                            sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            sg.DrawImage(isolated, new Rectangle(0, 0, _selectionRect.Width, _selectionRect.Height));
                        }
                        isolated.Dispose();
                    }
                }
            }

            if (baseBmp == null)
            {
                baseBmp = new Bitmap(_selectionRect.Width, _selectionRect.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(baseBmp))
                {
                    g.DrawImage(
                        _desktopSnapshot,
                        new Rectangle(0, 0, _selectionRect.Width, _selectionRect.Height),
                        _selectionRect,
                        GraphicsUnit.Pixel);
                }
            }

            if (_annotations.Count > 0)
            {
                using (Graphics g = Graphics.FromImage(baseBmp))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.TranslateTransform(-_selectionRect.X, -_selectionRect.Y);
                    for (int i = 0; i < _annotations.Count; i++)
                    {
                        DrawSingleAnnotation(g, _annotations[i]);
                    }
                }
            }

            if (IsWindowShadowSelectionActive)
            {
                CapturedWithWindowShadow = true;
                float winScale = (_selectedWindowInfo != null && _selectedWindowInfo.DpiScale > 0.5f)
                    ? _selectedWindowInfo.DpiScale
                    : UiTheme.DpiScale;
                float cornerR = (_selectedWindowInfo != null) ? _selectedWindowInfo.CornerRadiusPx : -1f;
                try
                {
                    return ScreenCapturer.RenderWindowWithShadow(baseBmp, winScale, cornerR);
                }
                finally
                {
                    baseBmp.Dispose();
                }
            }

            CapturedWithWindowShadow = false;
            return baseBmp;
        }

        private static bool IsPointInsideRoundedBounds(Rectangle r, Point pt, float radiusPx)
        {
            if (!r.Contains(pt)) return false;
            if (radiusPx < 1.5f) return true;

            float rad = Math.Min(radiusPx, Math.Min(r.Width, r.Height) * 0.5f);
            float cx = -1f;
            float cy = -1f;

            if (pt.X < r.Left + rad && pt.Y < r.Top + rad)
            {
                cx = r.Left + rad;
                cy = r.Top + rad;
            }
            else if (pt.X > r.Right - rad && pt.Y < r.Top + rad)
            {
                cx = r.Right - rad;
                cy = r.Top + rad;
            }
            else if (pt.X < r.Left + rad && pt.Y > r.Bottom - rad)
            {
                cx = r.Left + rad;
                cy = r.Bottom - rad;
            }
            else if (pt.X > r.Right - rad && pt.Y > r.Bottom - rad)
            {
                cx = r.Right - rad;
                cy = r.Bottom - rad;
            }

            if (cx < 0f) return true;
            float dx = pt.X - cx;
            float dy = pt.Y - cy;
            return (dx * dx + dy * dy) <= (rad + 0.5f) * (rad + 0.5f);
        }

        private void UpdateHoveredWindow(Point localPt)
        {
            Point screenPt = new Point(localPt.X + _virtualBounds.X, localPt.Y + _virtualBounds.Y);
            Rectangle viewBounds = new Rectangle(0, 0, Width, Height);

            for (int i = 0; i < _detectedWindows.Count; i++)
            {
                DetectedWindowInfo info = _detectedWindows[i];
                Rectangle wr = info.Bounds;
                if (IsPointInsideRoundedBounds(wr, screenPt, info.CornerRadiusPx))
                {
                    Rectangle localRect = new Rectangle(
                        wr.X - _virtualBounds.X,
                        wr.Y - _virtualBounds.Y,
                        wr.Width,
                        wr.Height);
                    localRect.Intersect(viewBounds);
                    if (localRect.Width >= 50 && localRect.Height >= 36)
                    {
                        _hoverWindowRect = localRect;
                        _hoverWindowInfo = info;
                        return;
                    }
                }
            }

            _hoverWindowRect = Rectangle.Empty;
            _hoverWindowInfo = null;
        }

        private ResizeHitZone HitTestSelection(Point pt)
        {
            if (!_hasSelection || _selectionRect.Width <= 0 || _selectionRect.Height <= 0)
                return ResizeHitZone.None;

            int tol = UiTheme.S(7);
            Rectangle r = _selectionRect;

            bool nearLeft = Math.Abs(pt.X - r.Left) <= tol && pt.Y >= r.Top - tol && pt.Y <= r.Bottom + tol;
            bool nearRight = Math.Abs(pt.X - r.Right) <= tol && pt.Y >= r.Top - tol && pt.Y <= r.Bottom + tol;
            bool nearTop = Math.Abs(pt.Y - r.Top) <= tol && pt.X >= r.Left - tol && pt.X <= r.Right + tol;
            bool nearBottom = Math.Abs(pt.Y - r.Bottom) <= tol && pt.X >= r.Left - tol && pt.X <= r.Right + tol;

            if (nearLeft && nearTop) return ResizeHitZone.TopLeft;
            if (nearRight && nearTop) return ResizeHitZone.TopRight;
            if (nearRight && nearBottom) return ResizeHitZone.BottomRight;
            if (nearLeft && nearBottom) return ResizeHitZone.BottomLeft;
            if (nearTop) return ResizeHitZone.Top;
            if (nearBottom) return ResizeHitZone.Bottom;
            if (nearLeft) return ResizeHitZone.Left;
            if (nearRight) return ResizeHitZone.Right;

            if (r.Contains(pt)) return ResizeHitZone.Interior;
            return ResizeHitZone.None;
        }

        private Cursor GetCursorForHitZone(ResizeHitZone zone)
        {
            switch (zone)
            {
                case ResizeHitZone.TopLeft:
                case ResizeHitZone.BottomRight:
                    return Cursors.SizeNWSE;
                case ResizeHitZone.TopRight:
                case ResizeHitZone.BottomLeft:
                    return Cursors.SizeNESW;
                case ResizeHitZone.Top:
                case ResizeHitZone.Bottom:
                    return Cursors.SizeNS;
                case ResizeHitZone.Left:
                case ResizeHitZone.Right:
                    return Cursors.SizeWE;
                case ResizeHitZone.Interior:
                    return _activeTool != InlineAnnotateTool.None ? Cursors.Cross : Cursors.SizeAll;
                default:
                    return Cursors.Cross;
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && _hasSelection && _selectionRect.Contains(e.Location))
            {
                FinishNormalWithAction(CaptureActionMode.NormalCopyCompleted);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button == MouseButtons.Right)
            {
                if (_hasSelection)
                {
                    _hasSelection = false;
                    _selectionRect = Rectangle.Empty;
                    ClearSelectedWindow();
                    _activeTool = InlineAnnotateTool.None;
                    _annotations.Clear();
                    _activeDragZone = ResizeHitZone.None;
                    Cursor = Cursors.Cross;
                    UpdateHoveredWindow(e.Location);
                    Invalidate();
                }
                else
                {
                    ChosenAction = CaptureActionMode.None;
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (_hasSelection)
            {
                // Sub-bar clicks (when annotation tool is active)
                if (_activeTool != InlineAnnotateTool.None && _subBarBounds.Contains(e.Location))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (_thicknessRects[i].Contains(e.Location))
                        {
                            _selectedThicknessIndex = i;
                            Invalidate();
                            return;
                        }
                    }
                    for (int i = 0; i < _colorSwatchRects.Length; i++)
                    {
                        if (_colorSwatchRects[i].Contains(e.Location))
                        {
                            _selectedColorIndex = i;
                            Invalidate();
                            return;
                        }
                    }
                    return;
                }

                if (_btnRectTool.Contains(e.Location))
                {
                    _activeTool = _activeTool == InlineAnnotateTool.Rectangle ? InlineAnnotateTool.None : InlineAnnotateTool.Rectangle;
                    UpdateToolbarLayout();
                    Invalidate();
                    return;
                }
                if (_btnArrowTool.Contains(e.Location))
                {
                    _activeTool = _activeTool == InlineAnnotateTool.Arrow ? InlineAnnotateTool.None : InlineAnnotateTool.Arrow;
                    UpdateToolbarLayout();
                    Invalidate();
                    return;
                }
                if (_btnPenTool.Contains(e.Location))
                {
                    _activeTool = _activeTool == InlineAnnotateTool.Pen ? InlineAnnotateTool.None : InlineAnnotateTool.Pen;
                    UpdateToolbarLayout();
                    Invalidate();
                    return;
                }
                if (_btnVerticalScroll.Contains(e.Location))
                {
                    ConfirmScrollAction(CaptureActionMode.VerticalScroll);
                    return;
                }
                if (_btnHorizontalScroll.Contains(e.Location))
                {
                    ConfirmScrollAction(CaptureActionMode.HorizontalScroll);
                    return;
                }
                if (_btnUndoTool.Contains(e.Location))
                {
                    if (_annotations.Count > 0) _annotations.RemoveAt(_annotations.Count - 1);
                    Invalidate();
                    return;
                }
                if (_btnPin.Contains(e.Location))
                {
                    FinishNormalWithAction(CaptureActionMode.NormalPinCompleted);
                    return;
                }
                if (_btnSave.Contains(e.Location))
                {
                    FinishNormalWithAction(CaptureActionMode.NormalSaveCompleted);
                    return;
                }
                if (_btnCancel.Contains(e.Location))
                {
                    ChosenAction = CaptureActionMode.None;
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }
                if (_btnCopyFinish.Contains(e.Location))
                {
                    FinishNormalWithAction(CaptureActionMode.NormalCopyCompleted);
                    return;
                }

                if (_activeTool != InlineAnnotateTool.None && _selectionRect.Contains(e.Location))
                {
                    _currentDrawingItem = new AnnotationItem
                    {
                        Tool = _activeTool,
                        Color = UiTheme.AnnotColors[_selectedColorIndex],
                        ThicknessIndex = _selectedThicknessIndex,
                        StartPt = e.Location,
                        EndPt = e.Location,
                        PenPoints = _activeTool == InlineAnnotateTool.Pen ? new List<Point> { e.Location } : null
                    };
                    return;
                }

                ResizeHitZone hit = HitTestSelection(e.Location);
                if (hit != ResizeHitZone.None && _annotations.Count == 0)
                {
                    _activeDragZone = hit;
                    _dragStart = e.Location;
                    _resizeInitialRect = _selectionRect;
                    return;
                }
                if (_selectionRect.Contains(e.Location))
                {
                    return;
                }
            }

            UpdateHoveredWindow(e.Location);
            _isSelecting = true;
            _hasSelection = false;
            ClearSelectedWindow();
            _activeTool = InlineAnnotateTool.None;
            _annotations.Clear();
            _activeDragZone = ResizeHitZone.None;
            _dragStart = e.Location;
            _selectionRect = new Rectangle(e.Location, Size.Empty);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mousePos = e.Location;

            if (_currentDrawingItem != null)
            {
                int cx = Math.Max(_selectionRect.Left, Math.Min(_selectionRect.Right, e.X));
                int cy = Math.Max(_selectionRect.Top, Math.Min(_selectionRect.Bottom, e.Y));
                Point clamped = new Point(cx, cy);
                _currentDrawingItem.EndPt = clamped;
                if (_currentDrawingItem.Tool == InlineAnnotateTool.Pen && _currentDrawingItem.PenPoints != null)
                {
                    List<Point> pts = _currentDrawingItem.PenPoints;
                    if (pts.Count == 0 || Math.Abs(pts[pts.Count - 1].X - clamped.X) + Math.Abs(pts[pts.Count - 1].Y - clamped.Y) >= 2)
                    {
                        pts.Add(clamped);
                    }
                }
                Invalidate();
            }
            else if (_isSelecting)
            {
                int x = Math.Min(_dragStart.X, e.X);
                int y = Math.Min(_dragStart.Y, e.Y);
                int w = Math.Abs(e.X - _dragStart.X);
                int h = Math.Abs(e.Y - _dragStart.Y);
                _selectionRect = new Rectangle(x, y, w, h);
                Invalidate();
            }
            else if (_activeDragZone != ResizeHitZone.None)
            {
                if (Math.Abs(e.X - _dragStart.X) > 1 || Math.Abs(e.Y - _dragStart.Y) > 1)
                {
                    ApplyResizeOrMove(e.Location);
                    UpdateToolbarLayout();
                    Invalidate();
                }
            }
            else if (_hasSelection)
            {
                if (_toolbarBounds.Contains(e.Location) || (_activeTool != InlineAnnotateTool.None && _subBarBounds.Contains(e.Location)))
                {
                    Cursor = Cursors.Hand;
                }
                else
                {
                    Cursor = GetCursorForHitZone(HitTestSelection(e.Location));
                }
                Invalidate();
            }
            else
            {
                UpdateHoveredWindow(e.Location);
                Invalidate();
            }
        }

        private void ApplyResizeOrMove(Point pt)
        {
            // Dragging selection or handles turns a window-shadow selection into a custom rectangular crop
            ClearSelectedWindow();

            int dx = pt.X - _dragStart.X;
            int dy = pt.Y - _dragStart.Y;
            Rectangle r = _resizeInitialRect;

            if (_activeDragZone == ResizeHitZone.Interior)
            {
                int nx = Math.Max(0, Math.Min(Width - r.Width, r.X + dx));
                int ny = Math.Max(0, Math.Min(Height - r.Height, r.Y + dy));
                _selectionRect = new Rectangle(nx, ny, r.Width, r.Height);
                return;
            }

            int left = r.Left;
            int top = r.Top;
            int right = r.Right;
            int bottom = r.Bottom;

            if (_activeDragZone == ResizeHitZone.TopLeft || _activeDragZone == ResizeHitZone.Left || _activeDragZone == ResizeHitZone.BottomLeft)
                left = Math.Max(0, Math.Min(right - 30, left + dx));

            if (_activeDragZone == ResizeHitZone.TopRight || _activeDragZone == ResizeHitZone.Right || _activeDragZone == ResizeHitZone.BottomRight)
                right = Math.Min(Width, Math.Max(left + 30, right + dx));

            if (_activeDragZone == ResizeHitZone.TopLeft || _activeDragZone == ResizeHitZone.Top || _activeDragZone == ResizeHitZone.TopRight)
                top = Math.Max(0, Math.Min(bottom - 30, top + dy));

            if (_activeDragZone == ResizeHitZone.BottomLeft || _activeDragZone == ResizeHitZone.Bottom || _activeDragZone == ResizeHitZone.BottomRight)
                bottom = Math.Min(Height, Math.Max(top + 30, bottom + dy));

            _selectionRect = Rectangle.FromLTRB(left, top, right, bottom);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;

            if (_currentDrawingItem != null)
            {
                AnnotationItem item = _currentDrawingItem;
                _currentDrawingItem = null;
                bool valid = item.Tool == InlineAnnotateTool.Pen
                    ? (item.PenPoints != null && item.PenPoints.Count >= 2)
                    : (Math.Abs(item.EndPt.X - item.StartPt.X) > 3 || Math.Abs(item.EndPt.Y - item.StartPt.Y) > 3);
                if (valid)
                {
                    _annotations.Add(item);
                }
                Invalidate();
                return;
            }

            if (_isSelecting)
            {
                _isSelecting = false;
                if (_selectionRect.Width >= 12 && _selectionRect.Height >= 12)
                {
                    ClearSelectedWindow();
                    _hasSelection = true;
                }
                else if (_hoverWindowRect.Width >= 50 && _hoverWindowRect.Height >= 36)
                {
                    _selectionRect = _hoverWindowRect;
                    ClearSelectedWindow();
                    _selectedWindowInfo = _hoverWindowInfo;
                    _hasSelection = true;

                    if (IsWindowShadowSelectionActive)
                    {
                        _selectedWindowBitmap = ScreenCapturer.TryCaptureWindowNative(_selectedWindowInfo, _detectedWindows);
                    }
                }

                if (_hasSelection)
                {
                    if (_presetMode == CaptureActionMode.VerticalScroll || _presetMode == CaptureActionMode.HorizontalScroll)
                    {
                        ConfirmScrollAction(_presetMode);
                        return;
                    }
                    UpdateToolbarLayout();
                }
                else
                {
                    _selectionRect = Rectangle.Empty;
                    ClearSelectedWindow();
                }
                Invalidate();
            }
            else if (_activeDragZone != ResizeHitZone.None)
            {
                _activeDragZone = ResizeHitZone.None;
                UpdateToolbarLayout();
                Invalidate();
            }
        }

        private void UpdateToolbarLayout()
        {
            int barH = UiTheme.S(38);
            int pad = UiTheme.S(5);
            int btnH = barH - pad * 2;
            int iconW = UiTheme.S(32);
            int finishW = UiTheme.S(38);
            int gap = UiTheme.S(2);
            int divGap = UiTheme.S(11);

            int vScrollW = UiTheme.S(76);
            int hScrollW = UiTheme.S(76);
            try
            {
                using (Graphics g = CreateGraphics())
                {
                    int vw = (int)Math.Ceiling(g.MeasureString(L10n.ToolbarVerticalScrollBtn, _toolbarFont).Width) + UiTheme.S(16);
                    int hw = (int)Math.Ceiling(g.MeasureString(L10n.ToolbarHorizontalScrollBtn, _toolbarFont).Width) + UiTheme.S(16);
                    vScrollW = Math.Max(vScrollW, vw);
                    hScrollW = Math.Max(hScrollW, hw);
                }
            }
            catch { }

            int barWidth = pad * 2
                         + iconW * 3 + gap * 2 + divGap
                         + vScrollW + hScrollW + gap + divGap
                         + iconW * 4 + finishW + gap * 4;

            int x = _selectionRect.Right - barWidth;
            if (x < 8) x = _selectionRect.Left;
            if (x + barWidth > Width - 8) x = Math.Max(8, Width - barWidth - 8);

            int totalNeededH = barH + (_activeTool != InlineAnnotateTool.None ? UiTheme.S(42) : 0);
            int y = _selectionRect.Bottom + UiTheme.S(6);
            bool placedAbove = false;
            if (y + totalNeededH > Height - 8)
            {
                y = _selectionRect.Top - barH - UiTheme.S(6);
                placedAbove = true;
                if (y < 8)
                {
                    y = _selectionRect.Bottom - barH - UiTheme.S(6);
                    placedAbove = false;
                }
            }

            _toolbarBounds = new Rectangle(x, y, barWidth, barH);

            int curX = x + pad;
            int btnY = y + pad;

            _btnRectTool = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + gap;
            _btnArrowTool = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + gap;
            _btnPenTool = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + divGap;

            _btnVerticalScroll = new Rectangle(curX, btnY, vScrollW, btnH); curX += vScrollW + gap;
            _btnHorizontalScroll = new Rectangle(curX, btnY, hScrollW, btnH); curX += hScrollW + divGap;

            _btnUndoTool = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + gap;
            _btnPin = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + gap;
            _btnSave = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + gap;
            _btnCancel = new Rectangle(curX, btnY, iconW, btnH); curX += iconW + gap;
            _btnCopyFinish = new Rectangle(curX, btnY, finishW, btnH);

            // Secondary Sub-bar for thickness & color swatches (WeChat style)
            int subW = UiTheme.S(232);
            int subH = UiTheme.S(34);
            int subX = _toolbarBounds.Left;
            int subY = placedAbove
                ? (_toolbarBounds.Top - subH - UiTheme.S(5))
                : (_toolbarBounds.Bottom + UiTheme.S(5));
            if (subY < 6) subY = _toolbarBounds.Bottom + UiTheme.S(5);

            _subBarBounds = new Rectangle(subX, subY, subW, subH);

            int sx = subX + UiTheme.S(8);
            int sy = subY + (subH - UiTheme.S(24)) / 2;
            for (int i = 0; i < 3; i++)
            {
                _thicknessRects[i] = new Rectangle(sx, sy, UiTheme.S(24), UiTheme.S(24));
                sx += UiTheme.S(26);
            }
            sx += UiTheme.S(10);
            for (int i = 0; i < _colorSwatchRects.Length; i++)
            {
                _colorSwatchRects[i] = new Rectangle(sx, sy + UiTheme.S(2), UiTheme.S(20), UiTheme.S(20));
                sx += UiTheme.S(26);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            g.DrawImageUnscaled(_desktopSnapshot, 0, 0);

            float hoverCornerR = (_hoverWindowInfo != null) ? _hoverWindowInfo.CornerRadiusPx : 0f;
            float selCornerR = (_selectedWindowInfo != null) ? _selectedWindowInfo.CornerRadiusPx : 0f;

            // If user clicked a partially occluded window, render its clean unoccluded native surface inside _selectionRect
            if (IsWindowShadowSelectionActive && _selectedWindowBitmap != null && _selectionRect.Width > 0 && _selectionRect.Height > 0)
            {
                GraphicsState stIso = g.Save();
                using (GraphicsPath isoClip = ScreenCapturer.CreateNativeWindowCornerPath(_selectionRect, selCornerR))
                {
                    g.SetClip(isoClip, CombineMode.Intersect);
                    g.DrawImage(_selectedWindowBitmap, _selectionRect);
                }
                g.Restore(stIso);
            }

            if (_selectionRect.Width > 0 && _selectionRect.Height > 0)
            {
                using (SolidBrush dimBrush = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                using (Region dimRegion = new Region(new Rectangle(0, 0, Width, Height)))
                {
                    if (IsWindowShadowSelectionActive && selCornerR >= 1f)
                    {
                        using (GraphicsPath roundSel = ScreenCapturer.CreateNativeWindowCornerPath(_selectionRect, selCornerR))
                        {
                            dimRegion.Exclude(roundSel);
                        }
                    }
                    else
                    {
                        dimRegion.Exclude(_selectionRect);
                    }
                    g.FillRegion(dimBrush, dimRegion);
                }
            }
            else
            {
                using (SolidBrush dimBrush = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                {
                    if (_hoverWindowRect.Width > 0 && _hoverWindowRect.Height > 0)
                    {
                        using (Region dimRegion = new Region(new Rectangle(0, 0, Width, Height)))
                        {
                            if (IsHoverWindowShadowActive && hoverCornerR >= 1f)
                            {
                                using (GraphicsPath roundHover = ScreenCapturer.CreateNativeWindowCornerPath(_hoverWindowRect, hoverCornerR))
                                {
                                    dimRegion.Exclude(roundHover);
                                }
                            }
                            else
                            {
                                dimRegion.Exclude(_hoverWindowRect);
                            }
                            g.FillRegion(dimBrush, dimRegion);
                        }
                    }
                    else
                    {
                        g.FillRectangle(dimBrush, 0, 0, Width, Height);
                    }
                }
            }

            // Window hover frame (Apple UI Blue #007AFF, hugging exact native DWM corner radius)
            if (!_hasSelection && !_isSelecting && _hoverWindowRect.Width > 8 && _hoverWindowRect.Height > 8)
            {
                if (IsHoverWindowShadowActive && hoverCornerR >= 1f)
                {
                    using (GraphicsPath roundHover = ScreenCapturer.CreateNativeWindowCornerPath(_hoverWindowRect, hoverCornerR))
                    {
                        GraphicsState stHov = g.Save();
                        g.SetClip(roundHover, CombineMode.Intersect);
                        using (Pen hoverPen = new Pen(UiTheme.WeChatGreen, Math.Max(4f, 5f * UiTheme.DpiScale)))
                        {
                            g.DrawPath(hoverPen, roundHover);
                        }
                        g.Restore(stHov);
                    }
                }
                else
                {
                    Rectangle insetHover = new Rectangle(
                        _hoverWindowRect.X + 2,
                        _hoverWindowRect.Y + 2,
                        _hoverWindowRect.Width - 4,
                        _hoverWindowRect.Height - 4);
                    using (Pen hoverPen = new Pen(UiTheme.WeChatGreen, Math.Max(3f, UiTheme.S(3))))
                    {
                        g.DrawRectangle(hoverPen, insetHover);
                    }
                }
            }

            if (!_hasSelection && !_isSelecting)
            {
                string prompt = _presetMode == CaptureActionMode.VerticalScroll
                    ? L10n.PromptVerticalScroll
                    : (_presetMode == CaptureActionMode.HorizontalScroll
                        ? L10n.PromptHorizontalScroll
                        : L10n.PromptNormalCapture);
                SizeF psz = g.MeasureString(prompt, _toolbarFont);
                int pw = (int)Math.Ceiling(psz.Width) + UiTheme.S(28);
                int ph = UiTheme.S(34);
                Rectangle activeScr = Screen.FromPoint(Cursor.Position).Bounds;
                int px = (activeScr.Left - _virtualBounds.Left) + (activeScr.Width - pw) / 2;
                int py = (activeScr.Top - _virtualBounds.Top) + UiTheme.S(26);
                Rectangle promptRect = new Rectangle(px, py, pw, ph);
                using (SolidBrush pbg = new SolidBrush(UiTheme.ToolbarBg))
                using (SolidBrush pfg = new SolidBrush(UiTheme.TextPrimary))
                using (Pen pborder = new Pen(UiTheme.WeChatGreen, 1.5f))
                using (StringFormat psf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    UiTheme.FillRoundedRect(g, pbg, promptRect, UiTheme.S(8));
                    UiTheme.DrawRoundedRect(g, pborder, promptRect, UiTheme.S(8));
                    g.DrawString(prompt, _toolbarFont, pfg, promptRect, psf);
                }
            }

            if (_selectionRect.Width > 0 && _selectionRect.Height > 0)
            {
                GraphicsState stAnn = g.Save();
                if (IsWindowShadowSelectionActive && selCornerR >= 1f)
                {
                    using (GraphicsPath clipPath = ScreenCapturer.CreateNativeWindowCornerPath(_selectionRect, selCornerR))
                    {
                        g.SetClip(clipPath, CombineMode.Intersect);
                    }
                }
                else
                {
                    g.SetClip(_selectionRect, CombineMode.Intersect);
                }
                for (int i = 0; i < _annotations.Count; i++)
                {
                    DrawSingleAnnotation(g, _annotations[i]);
                }
                if (_currentDrawingItem != null)
                {
                    DrawSingleAnnotation(g, _currentDrawingItem);
                }
                g.Restore(stAnn);

                if (IsWindowShadowSelectionActive && selCornerR >= 1f)
                {
                    using (GraphicsPath selPath = ScreenCapturer.CreateNativeWindowCornerPath(_selectionRect, selCornerR))
                    {
                        GraphicsState stSel = g.Save();
                        g.SetClip(selPath, CombineMode.Intersect);
                        using (Pen borderPen = new Pen(UiTheme.WeChatGreen, Math.Max(3f, 3.0f * UiTheme.DpiScale)))
                        {
                            g.DrawPath(borderPen, selPath);
                        }
                        g.Restore(stSel);
                    }
                }
                else
                {
                    using (Pen borderPen = new Pen(UiTheme.WeChatGreen, Math.Max(1.5f, 1.5f * UiTheme.DpiScale)))
                    {
                        g.DrawRectangle(borderPen, _selectionRect);
                    }
                }

                if (_annotations.Count == 0 && _activeTool == InlineAnnotateTool.None)
                {
                    int midX = _selectionRect.Left + _selectionRect.Width / 2;
                    int midY = _selectionRect.Top + _selectionRect.Height / 2;
                    DrawWeChatSquareHandle(g, _selectionRect.Left, _selectionRect.Top);
                    DrawWeChatSquareHandle(g, midX, _selectionRect.Top);
                    DrawWeChatSquareHandle(g, _selectionRect.Right, _selectionRect.Top);
                    DrawWeChatSquareHandle(g, _selectionRect.Right, midY);
                    DrawWeChatSquareHandle(g, _selectionRect.Right, _selectionRect.Bottom);
                    DrawWeChatSquareHandle(g, midX, _selectionRect.Bottom);
                    DrawWeChatSquareHandle(g, _selectionRect.Left, _selectionRect.Bottom);
                    DrawWeChatSquareHandle(g, _selectionRect.Left, midY);
                }

                // Top-left W x H tag (shows rounded shadow indicator when window-shadow mode is active)
                string sizeText = IsWindowShadowSelectionActive
                    ? L10n.SizeBadgeWithWindowShadow(_selectionRect.Width, _selectionRect.Height)
                    : string.Format("{0} × {1} px", _selectionRect.Width, _selectionRect.Height);
                SizeF textSize = g.MeasureString(sizeText, _badgeFont);
                int bw = (int)Math.Ceiling(textSize.Width) + UiTheme.S(12);
                int bh = (int)Math.Ceiling(textSize.Height) + UiTheme.S(6);
                int bx = Math.Max(6, Math.Min(Width - bw - 6, _selectionRect.Left));
                int by = _selectionRect.Top - bh - UiTheme.S(4);
                if (by < 6) by = _selectionRect.Top + UiTheme.S(4);

                Rectangle badgeRect = new Rectangle(bx, by, bw, bh);
                using (SolidBrush badgeBg = new SolidBrush(Color.FromArgb(225, 36, 36, 36)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    UiTheme.FillRoundedRect(g, badgeBg, badgeRect, UiTheme.S(4));
                    g.DrawString(sizeText, _badgeFont, Brushes.White, badgeRect, sf);
                }
            }

            if (_hasSelection && !_isSelecting && _activeDragZone == ResizeHitZone.None)
            {
                DrawWeChatToolbar(g);
                if (_activeTool != InlineAnnotateTool.None)
                {
                    DrawWeChatSubBar(g);
                }
            }
        }

        private void DrawWeChatToolbar(Graphics g)
        {
            using (SolidBrush bgBrush = new SolidBrush(UiTheme.ToolbarBg))
            using (Pen borderPen = new Pen(UiTheme.ToolbarBorder, 1f))
            using (Pen divPen = new Pen(UiTheme.DividerColor, 1f))
            {
                UiTheme.FillRoundedRect(g, bgBrush, _toolbarBounds, UiTheme.S(6));
                UiTheme.DrawRoundedRect(g, borderPen, _toolbarBounds, UiTheme.S(6));

                // Annotation icon buttons
                Color iconFg = UiTheme.TextPrimary;
                DrawIconBtnBg(g, _btnRectTool, _activeTool == InlineAnnotateTool.Rectangle, _btnRectTool.Contains(_mousePos));
                UiTheme.DrawIconRect(g, _btnRectTool, _activeTool == InlineAnnotateTool.Rectangle ? UiTheme.WeChatGreen : iconFg);

                DrawIconBtnBg(g, _btnArrowTool, _activeTool == InlineAnnotateTool.Arrow, _btnArrowTool.Contains(_mousePos));
                UiTheme.DrawIconArrow(g, _btnArrowTool, _activeTool == InlineAnnotateTool.Arrow ? UiTheme.WeChatGreen : iconFg);

                DrawIconBtnBg(g, _btnPenTool, _activeTool == InlineAnnotateTool.Pen, _btnPenTool.Contains(_mousePos));
                UiTheme.DrawIconPen(g, _btnPenTool, _activeTool == InlineAnnotateTool.Pen ? UiTheme.WeChatGreen : iconFg);

                int div1X = _btnPenTool.Right + UiTheme.S(5);
                g.DrawLine(divPen, div1X, _toolbarBounds.Top + UiTheme.S(9), div1X, _toolbarBounds.Bottom - UiTheme.S(9));

                // Long Screenshot buttons (Vertical & Horizontal)
                UiTheme.DrawPillButton(g, _btnVerticalScroll, L10n.ToolbarVerticalScrollBtn,
                    _btnVerticalScroll.Contains(_mousePos) ? UiTheme.ToolbarHover : Color.Transparent,
                    false, false, 4, _toolbarFont, iconFg);

                UiTheme.DrawPillButton(g, _btnHorizontalScroll, L10n.ToolbarHorizontalScrollBtn,
                    _btnHorizontalScroll.Contains(_mousePos) ? UiTheme.ToolbarHover : Color.Transparent,
                    false, false, 4, _toolbarFont, iconFg);

                int div2X = _btnHorizontalScroll.Right + UiTheme.S(5);
                g.DrawLine(divPen, div2X, _toolbarBounds.Top + UiTheme.S(9), div2X, _toolbarBounds.Bottom - UiTheme.S(9));

                // Undo, Pin, Save, Cancel, Check
                bool canUndo = _annotations.Count > 0;
                DrawIconBtnBg(g, _btnUndoTool, false, canUndo && _btnUndoTool.Contains(_mousePos));
                UiTheme.DrawIconUndo(g, _btnUndoTool, canUndo ? iconFg : UiTheme.TextSecondary);

                DrawIconBtnBg(g, _btnPin, false, _btnPin.Contains(_mousePos));
                UiTheme.DrawIconPin(g, _btnPin, iconFg);

                DrawIconBtnBg(g, _btnSave, false, _btnSave.Contains(_mousePos));
                UiTheme.DrawIconSave(g, _btnSave, iconFg);

                DrawIconBtnBg(g, _btnCancel, false, _btnCancel.Contains(_mousePos));
                UiTheme.DrawIconClose(g, _btnCancel, _btnCancel.Contains(_mousePos) ? UiTheme.AccentRed : UiTheme.TextSecondary);

                DrawIconBtnBg(g, _btnCopyFinish, false, _btnCopyFinish.Contains(_mousePos));
                UiTheme.DrawIconCheck(g, _btnCopyFinish, UiTheme.WeChatGreen);
            }

            // Draw hover tooltip for buttons
            string tip = null;
            Rectangle tipTarget = Rectangle.Empty;
            if (_btnRectTool.Contains(_mousePos)) { tip = L10n.TipRectTool; tipTarget = _btnRectTool; }
            else if (_btnArrowTool.Contains(_mousePos)) { tip = L10n.TipArrowTool; tipTarget = _btnArrowTool; }
            else if (_btnPenTool.Contains(_mousePos)) { tip = L10n.TipPenTool; tipTarget = _btnPenTool; }
            else if (_btnVerticalScroll.Contains(_mousePos)) { tip = L10n.TipVerticalScroll; tipTarget = _btnVerticalScroll; }
            else if (_btnHorizontalScroll.Contains(_mousePos)) { tip = L10n.TipHorizontalScroll; tipTarget = _btnHorizontalScroll; }
            else if (_btnUndoTool.Contains(_mousePos)) { tip = L10n.TipUndo; tipTarget = _btnUndoTool; }
            else if (_btnPin.Contains(_mousePos)) { tip = L10n.TipPin; tipTarget = _btnPin; }
            else if (_btnSave.Contains(_mousePos)) { tip = L10n.TipSave; tipTarget = _btnSave; }
            else if (_btnCancel.Contains(_mousePos)) { tip = L10n.TipCancel; tipTarget = _btnCancel; }
            else if (_btnCopyFinish.Contains(_mousePos)) { tip = L10n.TipFinish; tipTarget = _btnCopyFinish; }

            if (tip != null)
            {
                SizeF tsz = g.MeasureString(tip, _tooltipFont);
                int tw = (int)Math.Ceiling(tsz.Width) + UiTheme.S(14);
                int th = UiTheme.S(24);
                int tx = Math.Max(6, Math.Min(Width - tw - 6, tipTarget.Left + (tipTarget.Width - tw) / 2));
                int ty = _toolbarBounds.Top - th - UiTheme.S(4);
                if (ty < 4) ty = _toolbarBounds.Bottom + UiTheme.S(4);
                Rectangle tipRect = new Rectangle(tx, ty, tw, th);
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(235, 32, 32, 32)))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                {
                    UiTheme.FillRoundedRect(g, tb, tipRect, UiTheme.S(4));
                    g.DrawString(tip, _tooltipFont, Brushes.White, tipRect, sf);
                }
            }
        }

        private void DrawWeChatSubBar(Graphics g)
        {
            using (SolidBrush bgBrush = new SolidBrush(UiTheme.ToolbarBg))
            using (Pen borderPen = new Pen(UiTheme.ToolbarBorder, 1f))
            using (Pen divPen = new Pen(UiTheme.DividerColor, 1f))
            {
                UiTheme.FillRoundedRect(g, bgBrush, _subBarBounds, UiTheme.S(4));
                UiTheme.DrawRoundedRect(g, borderPen, _subBarBounds, UiTheme.S(4));

                int[] dotRadii = new int[] { UiTheme.S(4), UiTheme.S(7), UiTheme.S(10) };
                for (int i = 0; i < 3; i++)
                {
                    Rectangle r = _thicknessRects[i];
                    int d = dotRadii[i];
                    Color c = (_selectedThicknessIndex == i) ? UiTheme.WeChatGreen : Color.FromArgb(165, 165, 165);
                    using (SolidBrush b = new SolidBrush(c))
                    {
                        g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                    }
                }

                int divX = _thicknessRects[2].Right + UiTheme.S(6);
                g.DrawLine(divPen, divX, _subBarBounds.Top + UiTheme.S(8), divX, _subBarBounds.Bottom - UiTheme.S(8));

                for (int i = 0; i < _colorSwatchRects.Length; i++)
                {
                    Rectangle sr = _colorSwatchRects[i];
                    using (SolidBrush sb = new SolidBrush(UiTheme.AnnotColors[i]))
                    using (Pen swatchOutline = new Pen(UiTheme.BorderSubtle, 1f))
                    {
                        UiTheme.FillRoundedRect(g, sb, sr, UiTheme.S(2));
                        UiTheme.DrawRoundedRect(g, swatchOutline, sr, UiTheme.S(2));
                    }
                    if (_selectedColorIndex == i)
                    {
                        Rectangle outer = new Rectangle(sr.X - UiTheme.S(2), sr.Y - UiTheme.S(2), sr.Width + UiTheme.S(4), sr.Height + UiTheme.S(4));
                        using (Pen sp = new Pen(UiTheme.TextPrimary, Math.Max(1.5f, 1.5f * UiTheme.DpiScale)))
                        {
                            UiTheme.DrawRoundedRect(g, sp, outer, UiTheme.S(3));
                        }
                    }
                }
            }
        }

        private static void DrawIconBtnBg(Graphics g, Rectangle rect, bool active, bool hovered)
        {
            if (!active && !hovered) return;
            Color fill = active
                ? (UiTheme.IsDarkMode ? Color.FromArgb(62, 62, 66) : Color.FromArgb(224, 236, 255))
                : UiTheme.ToolbarHover;
            using (SolidBrush b = new SolidBrush(fill))
            {
                UiTheme.FillRoundedRect(g, b, rect, UiTheme.S(4));
            }
        }

        private static void DrawSingleAnnotation(Graphics g, AnnotationItem item)
        {
            int[] strokeWidths = new int[] { UiTheme.S(2), UiTheme.S(4), UiTheme.S(6) };
            int strokeW = strokeWidths[Math.Max(0, Math.Min(2, item.ThicknessIndex))];

            if (item.Tool == InlineAnnotateTool.Rectangle)
            {
                Rectangle box = Rectangle.FromLTRB(
                    Math.Min(item.StartPt.X, item.EndPt.X),
                    Math.Min(item.StartPt.Y, item.EndPt.Y),
                    Math.Max(item.StartPt.X, item.EndPt.X),
                    Math.Max(item.StartPt.Y, item.EndPt.Y));
                if (box.Width > 2 && box.Height > 2)
                {
                    using (Pen p = new Pen(item.Color, strokeW))
                    {
                        g.DrawRectangle(p, box);
                    }
                }
            }
            else if (item.Tool == InlineAnnotateTool.Arrow)
            {
                UiTheme.DrawAnnotationArrow(g, item.StartPt, item.EndPt, item.Color, strokeW);
            }
            else if (item.Tool == InlineAnnotateTool.Pen && item.PenPoints != null && item.PenPoints.Count >= 2)
            {
                using (Pen p = new Pen(item.Color, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(p, item.PenPoints.ToArray());
                }
            }
        }

        private static void DrawWeChatSquareHandle(Graphics g, int x, int y)
        {
            int sz = UiTheme.S(6);
            Rectangle r = new Rectangle(x - sz / 2, y - sz / 2, sz, sz);
            using (SolidBrush b = new SolidBrush(UiTheme.WeChatGreen))
            {
                g.FillRectangle(b, r);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UninstallKeyboardHook();
                if (_escFallbackTimer != null) _escFallbackTimer.Dispose();
                if (_desktopSnapshot != null) _desktopSnapshot.Dispose();
                if (_selectedWindowBitmap != null) _selectedWindowBitmap.Dispose();
                if (_toolbarFont != null) _toolbarFont.Dispose();
                if (_badgeFont != null) _badgeFont.Dispose();
                if (_tooltipFont != null) _tooltipFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
