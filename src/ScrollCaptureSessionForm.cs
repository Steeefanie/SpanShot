using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

namespace SpanShot
{
    public enum ScrollSessionExitAction
    {
        Cancelled = 0,
        CopyDirectly = 1,
        PinDirectly = 2,
        SaveDirectly = 3,
        OpenEditor = 4
    }

    internal sealed class HollowBorderOverlay : Form
    {
        private readonly int _borderThickness;
        private readonly Color _borderColor;

        public HollowBorderOverlay(Rectangle targetRect)
        {
            _borderThickness = Math.Max(3, UiTheme.S(3));
            _borderColor = UiTheme.WeChatGreen;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(
                targetRect.X - _borderThickness,
                targetRect.Y - _borderThickness,
                targetRect.Width + _borderThickness * 2,
                targetRect.Height + _borderThickness * 2);
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = _borderColor;

            Region outer = new Region(new Rectangle(0, 0, Width, Height));
            outer.Exclude(new Rectangle(_borderThickness, _borderThickness, targetRect.Width, targetRect.Height));
            Region = outer;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT;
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.MakeWindowClickThrough(Handle);
            NativeMethods.EnsureTopMost(Handle);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(_borderColor))
            {
                e.Graphics.FillRectangle(b, 0, 0, Width, Height);
            }
        }
    }

    public sealed class ScrollCaptureSessionForm : Form
    {
        private enum HoverZone
        {
            None = 0,
            Header = 1,
            AutoToggle = 2,
            Cancel = 3,
            Finish = 4
        }

        private readonly Rectangle _captureRect;
        private readonly ScrollDirection _direction;
        private readonly StitchEngine _engine;
        private readonly HollowBorderOverlay _borderOverlay;
        private readonly System.Windows.Forms.Timer _uiTimer;
        private readonly int _previewBoxW;
        private readonly int _previewBoxH;
        private double _captureDpiScale = 1.0;

        // Background capture & stitching worker state
        private Thread _workerThread;
        private readonly AutoResetEvent _workerWakeEvent = new AutoResetEvent(false);
        private volatile bool _stopWorker;
        private volatile bool _draggingPanel;
        private volatile int _latestFrameCount;
        private int _stitchedSinceLastPulse;
        private int _maxLengthReachedFlag;
        private int _uiUpdateQueued;
        private bool _completing;

        private readonly object _previewLock = new object();
        private Bitmap _pendingPreviewBitmap;
        private string _pendingDimensionText;

        // Auto-scroll state (UI thread only)
        private bool _autoScrolling;
        private int _uiTickCounter;
        private int _autoScrollTickCounter;
        private int _autoScrollPulsesSent;
        private int _noMoveAutoCount;
        private bool _escWasDown;

        private HorizontalScrollMethod _horizMethod = HorizontalScrollMethod.PlainWheel;
        private const int AutoScrollWheelAmount = 120;
        private const int UiTimerIntervalMs = 30;
        private const int AutoScrollPulseTicks = 5;    // ~150ms per auto-scroll pulse; worker captures continuously at ~40Hz in between
        private const int TopMostCheckTicks = 25;      // ~750ms instead of hammering SetWindowPos every 50ms
        private const int WorkerActivePeriodMs = 24;   // ~40 FPS live preview during active scrolling
        private const int WorkerIdlePeriodMs = 30;     // ~33 Hz ultra-low-CPU idle polling (~0.15ms static check)

        private Point _dragPanelStart;
        private HoverZone _hoverZone = HoverZone.None;

        private string _dimensionText = "";
        private Bitmap _latestPreviewBitmap;

        private Rectangle _headerDragRect;
        private Rectangle _previewCanvasRect;
        private Rectangle _btnAutoToggleRect;
        private Rectangle _btnCancelRect;
        private Rectangle _btnFinishRect;

        private Font _titleFont;
        private Font _dimFont;
        private Font _btnFont;

        public Bitmap FinalStitchedBitmap { get; private set; }
        public ScrollSessionExitAction ExitAction { get; private set; }

        public ScrollCaptureSessionForm(Rectangle physicalCaptureRect, ScrollDirection direction)
        {
            UiTheme.RefreshSystemTheme();
            _captureRect = physicalCaptureRect;
            _direction = direction;
            _engine = new StitchEngine(direction);
            _borderOverlay = new HollowBorderOverlay(_captureRect);

            _titleFont = UiTheme.FontPx(13, true);
            _dimFont = UiTheme.FontPx(12, false);
            _btnFont = UiTheme.FontPx(12, false);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(UiTheme.S(210), UiTheme.S(250));
            // Do NOT set TopMost = true: WinForms TopMost activates the window and steals focus from the capture target.
            ShowInTaskbar = false;
            BackColor = UiTheme.ToolbarBg;
            ForeColor = UiTheme.TextPrimary;
            KeyPreview = true;
            DoubleBuffered = true;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            ComputeLayoutRects();
            _previewBoxW = Math.Max(24, _previewCanvasRect.Width - 6);
            _previewBoxH = Math.Max(24, _previewCanvasRect.Height - 6);
            PositionPanelNearCaptureRect();

            _dimensionText = string.Format("{0} × {1}", _captureRect.Width, _captureRect.Height);
            _escWasDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;

            _uiTimer = new System.Windows.Forms.Timer { Interval = UiTimerIntervalMs };
            _uiTimer.Tick += OnUiTimerTick;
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

        private void ComputeLayoutRects()
        {
            int pad = UiTheme.S(8);
            int innerW = Width - pad * 2;

            _headerDragRect = new Rectangle(0, 0, Width, UiTheme.S(32));
            _previewCanvasRect = new Rectangle(pad, UiTheme.S(34), innerW, Height - UiTheme.S(34) - UiTheme.S(42));

            int barY = Height - UiTheme.S(34);
            int btnH = UiTheme.S(26);
            int gap = UiTheme.S(5);
            int cancelW = UiTheme.S(30);
            int finishW = UiTheme.S(58);
            int autoW = innerW - cancelW - finishW - gap * 2;

            int curX = pad;
            _btnAutoToggleRect = new Rectangle(curX, barY, autoW, btnH); curX += autoW + gap;
            _btnCancelRect = new Rectangle(curX, barY, cancelW, btnH); curX += cancelW + gap;
            _btnFinishRect = new Rectangle(curX, barY, finishW, btnH);
        }

        private void PositionPanelNearCaptureRect()
        {
            Rectangle screen = Screen.FromRectangle(_captureRect).WorkingArea;
            int gap = UiTheme.S(10);

            int clampedY = Math.Max(screen.Top + 6, Math.Min(screen.Bottom - Height - 6, _captureRect.Bottom - Height));
            int clampedX = Math.Max(screen.Left + 6, Math.Min(screen.Right - Width - 6, _captureRect.Right - Width));

            if (_captureRect.Bottom + gap + Height <= screen.Bottom)
            {
                Location = new Point(clampedX, _captureRect.Bottom + gap);
                return;
            }
            if (_captureRect.Right + gap + Width <= screen.Right)
            {
                Location = new Point(_captureRect.Right + gap, clampedY);
                return;
            }
            if (_captureRect.Left - gap - Width >= screen.Left)
            {
                Location = new Point(_captureRect.Left - gap - Width, clampedY);
                return;
            }
            if (_captureRect.Top - gap - Height >= screen.Top)
            {
                Location = new Point(clampedX, _captureRect.Top - gap - Height);
                return;
            }

            Location = new Point(
                Math.Min(screen.Right - Width - 12, _captureRect.Right - Width - 12),
                Math.Min(screen.Bottom - Height - 12, _captureRect.Bottom - Height - 12));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.TryExcludeWindowFromCapture(Handle);
            NativeMethods.EnsureTopMost(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _borderOverlay.Show();
            NativeMethods.EnsureTopMost(_borderOverlay.Handle);
            NativeMethods.EnsureTopMost(Handle);

            _captureDpiScale = Math.Max(1.0, UiTheme.DpiScale);
            try
            {
                if (_borderOverlay != null && _borderOverlay.IsHandleCreated)
                {
                    uint winDpi = NativeMethods.GetDpiForWindow(_borderOverlay.Handle);
                    if (winDpi >= 72 && winDpi <= 576)
                    {
                        _captureDpiScale = Math.Max(1.0, winDpi / 96.0);
                    }
                }
            }
            catch { }

            StartCaptureWorker();
            _uiTimer.Start();
        }

        private void StartCaptureWorker()
        {
            if (_workerThread != null) return;
            _stopWorker = false;
            _workerThread = new Thread(CaptureWorkerLoop)
            {
                IsBackground = true,
                Name = "SpanShot.ScrollCaptureWorker"
            };
            _workerThread.Start();
        }

        private void StopCaptureWorkerAndWait()
        {
            _stopWorker = true;
            try { _workerWakeEvent.Set(); } catch { }
            Thread t = _workerThread;
            _workerThread = null;
            if (t != null && t.IsAlive)
            {
                try { t.Join(1500); } catch { }
            }
        }

        private void CaptureWorkerLoop()
        {
            Bitmap capCurr = null;
            Bitmap capPrev = null;
            bool hasPrevRaw = false;
            Stopwatch frameSw = new Stopwatch();

            try
            {
                capCurr = new Bitmap(_captureRect.Width, _captureRect.Height, PixelFormat.Format32bppArgb);
                capPrev = new Bitmap(_captureRect.Width, _captureRect.Height, PixelFormat.Format32bppArgb);

                while (!_stopWorker)
                {
                    if (_draggingPanel)
                    {
                        _workerWakeEvent.WaitOne(20);
                        continue;
                    }

                    frameSw.Restart();
                    bool didStitchWork = false;

                    try
                    {
                        ScreenCapturer.CaptureRegionInto(_captureRect, capCurr);

                        // Fast exact 64-bit word check (~0.15ms): skip completely unchanged frames with zero allocations
                        if (!hasPrevRaw || !ScreenCapturer.AreBitmapsIdentical(capCurr, capPrev))
                        {
                            didStitchWork = true;
                            StitchResult res = _engine.PushFrame(capCurr, _captureDpiScale);

                            // Swap reusable capture buffers so capPrev always holds the most recently processed raw frame
                            Bitmap tmp = capPrev;
                            capPrev = capCurr;
                            capCurr = tmp;
                            hasPrevRaw = true;

                            if (res.Status == StitchStatus.FirstFrame || res.Status == StitchStatus.Stitched)
                            {
                                _latestFrameCount = res.FrameCount;
                                if (res.Status == StitchStatus.Stitched)
                                {
                                    Interlocked.Exchange(ref _stitchedSinceLastPulse, 1);
                                }

                                int totalW = _direction == ScrollDirection.Vertical ? _engine.CrossDimension : res.TotalLength;
                                int totalH = _direction == ScrollDirection.Vertical ? res.TotalLength : _engine.CrossDimension;
                                string dimText = string.Format("{0} × {1}", totalW, totalH);

                                Bitmap thumb = _engine.RenderPreviewThumbnail(_previewBoxW, _previewBoxH);
                                PublishPreviewUpdate(thumb, dimText);
                            }
                            else if (res.Status == StitchStatus.MaxLengthReached)
                            {
                                Interlocked.Exchange(ref _maxLengthReachedFlag, 1);
                                QueueUiPreviewApply();
                            }
                        }
                    }
                    catch
                    {
                        // Swallow transient GDI/desktop-switch errors and keep worker alive
                    }

                    if (_stopWorker) break;

                    int targetPeriod = didStitchWork ? WorkerActivePeriodMs : WorkerIdlePeriodMs;
                    int elapsedMs = (int)frameSw.ElapsedMilliseconds;
                    int remainingMs = targetPeriod - elapsedMs;
                    if (remainingMs > 1)
                    {
                        _workerWakeEvent.WaitOne(remainingMs);
                    }
                }
            }
            finally
            {
                if (capCurr != null) capCurr.Dispose();
                if (capPrev != null) capPrev.Dispose();
            }
        }

        private void PublishPreviewUpdate(Bitmap thumb, string dimText)
        {
            lock (_previewLock)
            {
                if (thumb != null)
                {
                    if (_pendingPreviewBitmap != null)
                    {
                        _pendingPreviewBitmap.Dispose();
                    }
                    _pendingPreviewBitmap = thumb;
                }
                if (dimText != null)
                {
                    _pendingDimensionText = dimText;
                }
            }
            QueueUiPreviewApply();
        }

        private void QueueUiPreviewApply()
        {
            if (_stopWorker || IsDisposed || !IsHandleCreated) return;
            if (Interlocked.Exchange(ref _uiUpdateQueued, 1) == 0)
            {
                try
                {
                    BeginInvoke(new Action(ApplyPendingPreviewOnUiThread));
                }
                catch
                {
                    Interlocked.Exchange(ref _uiUpdateQueued, 0);
                }
            }
        }

        private void ApplyPendingPreviewOnUiThread()
        {
            // Clear coalescing flag BEFORE draining pending state so concurrent updates are never lost
            Interlocked.Exchange(ref _uiUpdateQueued, 0);

            Bitmap newThumb = null;
            string newDim = null;
            lock (_previewLock)
            {
                newThumb = _pendingPreviewBitmap;
                _pendingPreviewBitmap = null;
                newDim = _pendingDimensionText;
                _pendingDimensionText = null;
            }

            if (IsDisposed || _completing)
            {
                if (newThumb != null) newThumb.Dispose();
                return;
            }

            bool needRepaint = false;
            if (newThumb != null)
            {
                Bitmap old = _latestPreviewBitmap;
                _latestPreviewBitmap = newThumb;
                if (old != null) old.Dispose();
                needRepaint = true;
            }
            if (newDim != null && !string.Equals(_dimensionText, newDim, StringComparison.Ordinal))
            {
                _dimensionText = newDim;
                needRepaint = true;
            }
            if (Interlocked.Exchange(ref _maxLengthReachedFlag, 0) != 0)
            {
                if (_autoScrolling)
                {
                    _autoScrolling = false;
                }
                needRepaint = true;
            }

            if (needRepaint)
            {
                Invalidate();
            }
        }

        private void GetScrollTargetPoint(out int targetX, out int targetY)
        {
            if (_direction == ScrollDirection.Horizontal)
            {
                // Target the right-middle scrollable body (75% X, 58% Y) to avoid frozen left columns and top/bottom bars
                targetX = _captureRect.Left + (_captureRect.Width * 3) / 4;
                targetY = _captureRect.Top + (_captureRect.Height * 58) / 100;
            }
            else
            {
                targetX = _captureRect.Left + _captureRect.Width / 2;
                targetY = _captureRect.Top + (_captureRect.Height * 55) / 100;
            }
        }

        private void EnsureSessionWindowsTopMost()
        {
            if (_borderOverlay != null && !_borderOverlay.IsDisposed)
            {
                NativeMethods.EnsureTopMost(_borderOverlay.Handle);
            }
            NativeMethods.EnsureTopMost(Handle);
        }

        private HoverZone HitTestHoverZone(Point pt)
        {
            if (_btnAutoToggleRect.Contains(pt)) return HoverZone.AutoToggle;
            if (_btnCancelRect.Contains(pt)) return HoverZone.Cancel;
            if (_btnFinishRect.Contains(pt)) return HoverZone.Finish;
            if (_headerDragRect.Contains(pt)) return HoverZone.Header;
            return HoverZone.None;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            Point pt = e.Location;

            if (_headerDragRect.Contains(pt))
            {
                _draggingPanel = true;
                _dragPanelStart = pt;
                return;
            }
            if (_btnAutoToggleRect.Contains(pt))
            {
                ToggleAutoScroll();
                return;
            }
            if (_btnCancelRect.Contains(pt))
            {
                CompleteWithAction(ScrollSessionExitAction.Cancelled);
                return;
            }
            if (_btnFinishRect.Contains(pt))
            {
                CompleteWithAction(ScrollSessionExitAction.OpenEditor);
                return;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_draggingPanel)
            {
                Location = new Point(Left + e.X - _dragPanelStart.X, Top + e.Y - _dragPanelStart.Y);
                return;
            }

            HoverZone zone = HitTestHoverZone(e.Location);
            if (zone != _hoverZone)
            {
                _hoverZone = zone;
                bool overClickable = (zone == HoverZone.AutoToggle || zone == HoverZone.Cancel || zone == HoverZone.Finish);
                Cursor = overClickable ? Cursors.Hand : (zone == HoverZone.Header ? Cursors.SizeAll : Cursors.Default);
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverZone != HoverZone.None)
            {
                _hoverZone = HoverZone.None;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_draggingPanel)
            {
                _draggingPanel = false;
                try { _workerWakeEvent.Set(); } catch { }
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_draggingPanel)
            {
                _draggingPanel = false;
                try { _workerWakeEvent.Set(); } catch { }
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                CompleteWithAction(ScrollSessionExitAction.OpenEditor);
            }
        }

        private void ToggleAutoScroll()
        {
            _autoScrolling = !_autoScrolling;
            _autoScrollTickCounter = 0;
            _autoScrollPulsesSent = 0;
            _noMoveAutoCount = 0;
            Interlocked.Exchange(ref _stitchedSinceLastPulse, 0);
            if (_autoScrolling)
            {
                int tx, ty;
                GetScrollTargetPoint(out tx, out ty);
                Point cur = Cursor.Position;
                if (!_captureRect.Contains(cur) || Bounds.Contains(cur))
                {
                    NativeMethods.SetCursorPos(tx, ty);
                }
                EnsureSessionWindowsTopMost();
                try { _workerWakeEvent.Set(); } catch { }
            }
            Invalidate();
        }

        private void OnUiTimerTick(object sender, EventArgs e)
        {
            if (_completing) return;

            _uiTickCounter++;
            if (_uiTickCounter % TopMostCheckTicks == 0)
            {
                if (_borderOverlay != null && !_borderOverlay.IsDisposed)
                {
                    NativeMethods.EnsureTopMost(_borderOverlay.Handle);
                }
                NativeMethods.EnsureTopMost(Handle);
            }

            bool escDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_ESCAPE) & 0x8000) != 0;
            if (escDown && !_escWasDown)
            {
                _escWasDown = true;
                if (_autoScrolling)
                {
                    ToggleAutoScroll();
                    return;
                }
                else if (_latestFrameCount > 1)
                {
                    CompleteWithAction(ScrollSessionExitAction.OpenEditor);
                    return;
                }
                else
                {
                    CompleteWithAction(ScrollSessionExitAction.Cancelled);
                    return;
                }
            }
            _escWasDown = escDown;

            if (_autoScrolling && !_draggingPanel)
            {
                _autoScrollTickCounter++;
                if (_autoScrollTickCounter % AutoScrollPulseTicks == 1)
                {
                    // Evaluate whether the previous pulse produced any stitched movement
                    if (_autoScrollPulsesSent > 0)
                    {
                        bool movedSinceLast = Interlocked.Exchange(ref _stitchedSinceLastPulse, 0) != 0;
                        if (movedSinceLast)
                        {
                            _noMoveAutoCount = 0;
                        }
                        else
                        {
                            _noMoveAutoCount++;
                            if (_direction == ScrollDirection.Horizontal)
                            {
                                if (_noMoveAutoCount == 2 || _noMoveAutoCount == 4 || _noMoveAutoCount == 6)
                                {
                                    _horizMethod = (HorizontalScrollMethod)(((int)_horizMethod + 1) % 4);
                                }
                                else if (_noMoveAutoCount >= 10)
                                {
                                    _autoScrolling = false;
                                    Invalidate();
                                    return;
                                }
                            }
                            else if (_noMoveAutoCount >= 8)
                            {
                                _autoScrolling = false;
                                Invalidate();
                                return;
                            }
                        }
                    }

                    int targetX, targetY;
                    GetScrollTargetPoint(out targetX, out targetY);
                    Point curPos = Cursor.Position;
                    bool cursorInsideTarget = _captureRect.Contains(curPos) && !Bounds.Contains(curPos);
                    int scrollX = cursorInsideTarget ? curPos.X : targetX;
                    int scrollY = cursorInsideTarget ? curPos.Y : targetY;

                    if (_direction == ScrollDirection.Vertical)
                    {
                        NativeMethods.SendVerticalWheel(scrollX, scrollY, -AutoScrollWheelAmount, cursorInsideTarget);
                    }
                    else
                    {
                        NativeMethods.SendHorizontalScroll(scrollX, scrollY, AutoScrollWheelAmount, _horizMethod, cursorInsideTarget);
                    }

                    _autoScrollPulsesSent++;
                    try { _workerWakeEvent.Set(); } catch { }
                }
            }
        }

        private void CompleteWithAction(ScrollSessionExitAction action)
        {
            if (_completing) return;
            _completing = true;

            _uiTimer.Stop();
            StopCaptureWorkerAndWait();
            _borderOverlay.Hide();
            ExitAction = action;
            if (action != ScrollSessionExitAction.Cancelled)
            {
                if (_engine.FrameCount == 0)
                {
                    try
                    {
                        using (Bitmap fallback = ScreenCapturer.CaptureRegion(_captureRect))
                        {
                            _engine.PushFrame(fallback, _captureDpiScale);
                        }
                    }
                    catch { }
                }
                FinalStitchedBitmap = _engine.RenderStitchedBitmap();
                DialogResult = FinalStitchedBitmap != null ? DialogResult.OK : DialogResult.Cancel;
            }
            else
            {
                FinalStitchedBitmap = null;
                DialogResult = DialogResult.Cancel;
            }
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _uiTimer.Stop();
            StopCaptureWorkerAndWait();
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Rectangle cardRect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (SolidBrush bg = new SolidBrush(UiTheme.ToolbarBg))
            using (Pen border = new Pen(UiTheme.WeChatGreen, Math.Max(1.5f, 1.5f * UiTheme.DpiScale)))
            {
                g.FillRectangle(bg, cardRect);
                g.DrawRectangle(border, cardRect);
            }

            int pad = UiTheme.S(8);
            string title = _direction == ScrollDirection.Vertical ? L10n.TitleVerticalScroll : L10n.TitleHorizontalScroll;
            using (StringFormat sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            using (StringFormat sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush titleBrush = new SolidBrush(UiTheme.TextPrimary))
            using (SolidBrush subBrush = new SolidBrush(UiTheme.TextSecondary))
            {
                int dimW = (int)Math.Ceiling(g.MeasureString(_dimensionText, _dimFont).Width) + UiTheme.S(6);
                Rectangle titleRect = new Rectangle(pad, 0, Math.Max(UiTheme.S(60), Width - pad * 2 - dimW), UiTheme.S(32));
                Rectangle dimRect = new Rectangle(pad, 0, Width - pad * 2, UiTheme.S(32));
                g.DrawString(title, _titleFont, titleBrush, titleRect, sfLeft);
                g.DrawString(_dimensionText, _dimFont, subBrush, dimRect, sfRight);
            }

            using (SolidBrush canvasBg = new SolidBrush(UiTheme.CanvasBg))
            using (Pen canvasBorder = new Pen(UiTheme.BorderSubtle, 1f))
            {
                UiTheme.FillRoundedRect(g, canvasBg, _previewCanvasRect, UiTheme.S(4));
                UiTheme.DrawRoundedRect(g, canvasBorder, _previewCanvasRect, UiTheme.S(4));

                if (_latestPreviewBitmap != null)
                {
                    int px = _previewCanvasRect.X + (_previewCanvasRect.Width - _latestPreviewBitmap.Width) / 2;
                    int py = _previewCanvasRect.Y + (_previewCanvasRect.Height - _latestPreviewBitmap.Height) / 2;
                    g.DrawImageUnscaled(_latestPreviewBitmap, px, py);
                }
            }

            UiTheme.DrawPillButton(g, _btnAutoToggleRect,
                _autoScrolling ? L10n.BtnPauseScroll : L10n.BtnAutoScroll,
                _autoScrolling ? UiTheme.AccentOrange : UiTheme.BgPill,
                _hoverZone == HoverZone.AutoToggle, false, 3, _btnFont,
                _autoScrolling ? Color.Black : UiTheme.TextPrimary);

            if (_hoverZone == HoverZone.Cancel)
            {
                using (SolidBrush b = new SolidBrush(UiTheme.ToolbarHover))
                {
                    UiTheme.FillRoundedRect(g, b, _btnCancelRect, UiTheme.S(3));
                }
            }
            UiTheme.DrawIconClose(g, _btnCancelRect, _hoverZone == HoverZone.Cancel ? UiTheme.AccentRed : UiTheme.TextSecondary);

            UiTheme.DrawPillButton(g, _btnFinishRect, L10n.BtnDone,
                UiTheme.WeChatGreen, _hoverZone == HoverZone.Finish, false, 3, _btnFont, Color.White);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_uiTimer != null) _uiTimer.Dispose();
                StopCaptureWorkerAndWait();
                lock (_previewLock)
                {
                    if (_pendingPreviewBitmap != null)
                    {
                        _pendingPreviewBitmap.Dispose();
                        _pendingPreviewBitmap = null;
                    }
                }
                if (_workerWakeEvent != null) _workerWakeEvent.Dispose();
                if (_borderOverlay != null) _borderOverlay.Dispose();
                if (_engine != null) _engine.Dispose();
                if (_latestPreviewBitmap != null) _latestPreviewBitmap.Dispose();
                if (_titleFont != null) _titleFont.Dispose();
                if (_dimFont != null) _dimFont.Dispose();
                if (_btnFont != null) _btnFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
