using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace SpanShot
{
    /// <summary>
    /// Always-on-top floating Pin window (like Snipaste).
    /// Supports left-drag to move, mouse wheel to scale (20% - 300%), double-click or right-click to close/copy.
    /// When pinning a rounded window capture with transparent drop shadow, renders via Win32 UpdateLayeredWindow
    /// so per-pixel alpha shadow floats seamlessly above the desktop without any opaque rectangular frame.
    /// </summary>
    public sealed class PinWindowForm : Form
    {
        private readonly Bitmap _pinnedBitmap;
        private readonly bool _hasTransparentCorners;
        private double _scale = 1.0;
        private bool _dragging;
        private Point _dragStart;

        public PinWindowForm(Bitmap sourceBitmap, Point? initialLocation = null)
        {
            _pinnedBitmap = (Bitmap)sourceBitmap.Clone();
            _hasTransparentCorners = UiTheme.HasTransparentCorners(_pinnedBitmap);

            AutoScaleMode = AutoScaleMode.None;
            Icon = AppIcon.GetWindowIcon();
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = initialLocation.HasValue ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
            if (initialLocation.HasValue)
            {
                int borderPad = _hasTransparentCorners ? 0 : 2;
                Location = new Point(initialLocation.Value.X - borderPad, initialLocation.Value.Y - borderPad);
            }
            ShowInTaskbar = false;
            DoubleBuffered = !_hasTransparentCorners;
            BackColor = Color.FromArgb(24, 28, 38);

            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            if (!initialLocation.HasValue && (_pinnedBitmap.Width > screen.Width * 0.7 || _pinnedBitmap.Height > screen.Height * 0.7))
            {
                _scale = Math.Min(
                    (screen.Width * 0.7) / _pinnedBitmap.Width,
                    (screen.Height * 0.7) / _pinnedBitmap.Height);
            }

            UpdateScaledSize();

            ContextMenu menu = new ContextMenu();
            menu.MenuItems.Add(L10n.PinCopyImage, (s, e) => UiTheme.CopyBitmapToClipboard(_pinnedBitmap));
            menu.MenuItems.Add(L10n.PinResetSize, (s, e) => { _scale = 1.0; UpdateScaledSize(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add(L10n.PinClose, (s, e) => Close());
            ContextMenu = menu;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOPMOST;
                if (_hasTransparentCorners)
                {
                    cp.ExStyle |= NativeMethods.WS_EX_LAYERED;
                }
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            NativeMethods.EnsureTopMost(Handle);
            if (_hasTransparentCorners)
            {
                RefreshLayeredBitmap();
            }
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (_hasTransparentCorners && IsHandleCreated)
            {
                RefreshLayeredBitmap();
            }
        }

        private void UpdateScaledSize()
        {
            int pad = _hasTransparentCorners ? 0 : 4;
            int w = Math.Max(60, (int)Math.Round(_pinnedBitmap.Width * _scale)) + pad;
            int h = Math.Max(40, (int)Math.Round(_pinnedBitmap.Height * _scale)) + pad;
            Size = new Size(w, h);
            if (_hasTransparentCorners)
            {
                if (IsHandleCreated) RefreshLayeredBitmap();
            }
            else
            {
                Invalidate();
            }
        }

        private void RefreshLayeredBitmap()
        {
            if (!IsHandleCreated || IsDisposed || Width <= 0 || Height <= 0) return;

            using (Bitmap scaled = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(scaled))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(_pinnedBitmap, new Rectangle(0, 0, Width, Height));
                }

                IntPtr screenDc = NativeMethods.GetWindowDC(IntPtr.Zero);
                IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr oldBitmap = IntPtr.Zero;

                try
                {
                    hBitmap = scaled.GetHbitmap(Color.FromArgb(0));
                    oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                    NativeMethods.SIZE size = new NativeMethods.SIZE { cx = Width, cy = Height };
                    NativeMethods.POINT pointSrc = new NativeMethods.POINT { X = 0, Y = 0 };
                    NativeMethods.POINT topPos = new NativeMethods.POINT { X = Left, Y = Top };
                    NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION
                    {
                        BlendOp = NativeMethods.AC_SRC_OVER,
                        BlendFlags = 0,
                        SourceConstantAlpha = 255,
                        AlphaFormat = NativeMethods.AC_SRC_ALPHA
                    };

                    NativeMethods.UpdateLayeredWindow(
                        Handle,
                        screenDc,
                        ref topPos,
                        ref size,
                        memDc,
                        ref pointSrc,
                        0,
                        ref blend,
                        NativeMethods.ULW_ALPHA);
                }
                finally
                {
                    if (oldBitmap != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBitmap);
                    if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
                    if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
                    if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            double factor = e.Delta > 0 ? 1.12 : 0.89;
            _scale = Math.Max(0.2, Math.Min(3.0, _scale * factor));
            UpdateScaledSize();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStart = e.Location;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left)
            {
                Close();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
            else if (e.Control && e.KeyCode == Keys.C)
            {
                UiTheme.CopyBitmapToClipboard(_pinnedBitmap);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_hasTransparentCorners) return;

            Graphics g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_pinnedBitmap, new Rectangle(2, 2, Width - 4, Height - 4));

            using (Pen borderPen = new Pen(UiTheme.WeChatGreen, 2f))
            {
                g.DrawRectangle(borderPen, 1, 1, Width - 2, Height - 2);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _pinnedBitmap != null)
            {
                _pinnedBitmap.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
