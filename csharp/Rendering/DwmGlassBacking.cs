using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OpenPixel.Rendering
{
    /// <summary>
    /// Zero-CPU hardware Windows DWM Acrylic glass backing window.
    /// Paired 1 Z-order slot behind an UpdateLayeredWindow Skia/GDI+ foreground overlay
    /// so Windows DWM blurs live moving windows, browser tabs, and wallpapers underneath at
    /// native 60-240Hz GPU speed with zero BitBlt readbacks or frozen wallpaper ghosts.
    /// </summary>
    internal sealed class DwmGlassBackingForm : Form
    {
        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_DISABLED = 0;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOREDRAW = 0x0008;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_HIDEWINDOW = 0x0080;

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttribData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttribData data);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr BeginDeferWindowPos(int nNumWindows);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

        private Rectangle _lastBounds = Rectangle.Empty;
        private long _lastShapeSig = long.MinValue;
        private uint _lastAbgr = 0;
        private bool _accentApplied = false;
        private bool _lastExcluded = false;
        private Graphics _rgnMeasureGfx;

        public DwmGlassBackingForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080 | 0x08000000 | 0x00000020; // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Pure black RGB(0,0,0) lets Windows DWM Acrylic render without alpha contamination
            e.Graphics.Clear(Color.Black);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
        }

        public static uint PackAbgr(byte a, byte r, byte g, byte b)
            => ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;

        public void SyncBehindRounded(
            IntPtr foregroundHwnd,
            Rectangle screenRect,
            float cornerRadiusPx,
            uint abgrTint,
            bool excludeFromCapture,
            long shapeSig = 0)
        {
            if (IsDisposed || foregroundHwnd == IntPtr.Zero || screenRect.Width < 4 || screenRect.Height < 4)
            {
                HideBacking();
                return;
            }

            if (!IsHandleCreated) CreateHandle();
            if (excludeFromCapture != _lastExcluded)
            {
                _lastExcluded = excludeFromCapture;
                Win32Layered.SetWindowDisplayAffinity(
                    Handle,
                    excludeFromCapture ? Win32Layered.WDA_EXCLUDEFROMCAPTURE : Win32Layered.WDA_NONE);
            }

            if (!_accentApplied || _lastAbgr != abgrTint)
            {
                ApplyAccent(ACCENT_ENABLE_ACRYLICBLURBEHIND, abgrTint);
                _lastAbgr = abgrTint;
                _accentApplied = true;
            }

            long effSig = shapeSig != 0
                ? shapeSig
                : (((long)screenRect.Width << 32) ^ ((long)screenRect.Height << 16) ^ (long)Math.Clamp((int)MathF.Round(cornerRadiusPx * 4.0f), 0, 4095));

            bool sizeChanged = screenRect.Width != _lastBounds.Width || screenRect.Height != _lastBounds.Height;
            if (sizeChanged || effSig != _lastShapeSig)
            {
                int rad = Math.Clamp((int)MathF.Round(cornerRadiusPx * 2.0f), 2, Math.Min(screenRect.Width, screenRect.Height));
                IntPtr hrgn = CreateRoundRectRgn(0, 0, screenRect.Width + 1, screenRect.Height + 1, rad, rad);
                if (hrgn != IntPtr.Zero)
                {
                    if (SetWindowRgn(Handle, hrgn, true) == 0)
                        DeleteObject(hrgn);
                }
                _lastShapeSig = effSig;
            }

            if (!Visible || _lastBounds != screenRect)
            {
                uint flags = SWP_NOACTIVATE | (Visible ? 0u : SWP_SHOWWINDOW);
                Win32Layered.SetWindowPos(Handle, foregroundHwnd,
                    screenRect.Left, screenRect.Top, screenRect.Width, screenRect.Height, flags);
                if (!Visible) Visible = true;
                _lastBounds = screenRect;
            }
            else
            {
                // Keep strictly 1 Z-order slot underneath the foreground overlay without moving
                Win32Layered.SetWindowPos(Handle, foregroundHwnd, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOREDRAW);
            }
        }

        /// <summary>
        /// Atomically moves both the foreground Settings/overlay window and its DWM acrylic backing
        /// in the exact same DWM frame via DeferWindowPos so dragging never leaves a dark ghost trail.
        /// </summary>
        public void SyncPositionAtomic(IntPtr foregroundHwnd, int x, int y, int w, int h)
        {
            if (foregroundHwnd == IntPtr.Zero) return;
            const uint SWP_NOZORDER = 0x0004;
            if (!IsDisposed && IsHandleCreated && Visible)
            {
                IntPtr hdwp = BeginDeferWindowPos(2);
                if (hdwp != IntPtr.Zero)
                {
                    hdwp = DeferWindowPos(hdwp, foregroundHwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
                    if (hdwp != IntPtr.Zero)
                        hdwp = DeferWindowPos(hdwp, Handle, foregroundHwnd, x, y, w, h, SWP_NOACTIVATE | SWP_NOREDRAW);
                    if (hdwp != IntPtr.Zero)
                        EndDeferWindowPos(hdwp);
                    _lastBounds = new Rectangle(x, y, w, h);
                    return;
                }
                Win32Layered.SetWindowPos(foregroundHwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
                Win32Layered.SetWindowPos(Handle, foregroundHwnd, x, y, w, h, SWP_NOACTIVATE | SWP_NOREDRAW);
                _lastBounds = new Rectangle(x, y, w, h);
            }
            else
            {
                Win32Layered.SetWindowPos(foregroundHwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
            }
        }

        public void SyncBehindPositionOnly(IntPtr foregroundHwnd, Rectangle screenRect)
        {
            if (IsDisposed || !IsHandleCreated || !Visible || foregroundHwnd == IntPtr.Zero) return;
            if (_lastBounds == screenRect) return;
            Win32Layered.SetWindowPos(Handle, foregroundHwnd, screenRect.Left, screenRect.Top, screenRect.Width, screenRect.Height, SWP_NOACTIVATE | SWP_NOREDRAW);
            _lastBounds = screenRect;
        }

        public void SyncBehindPath(
            IntPtr foregroundHwnd,
            Rectangle screenRect,
            GraphicsPath localPath,
            uint abgrTint,
            bool excludeFromCapture,
            long shapeSig)
        {
            if (IsDisposed || foregroundHwnd == IntPtr.Zero || screenRect.Width < 4 || screenRect.Height < 4 || localPath == null)
            {
                HideBacking();
                return;
            }

            if (!IsHandleCreated) CreateHandle();
            if (excludeFromCapture != _lastExcluded)
            {
                _lastExcluded = excludeFromCapture;
                Win32Layered.SetWindowDisplayAffinity(
                    Handle,
                    excludeFromCapture ? Win32Layered.WDA_EXCLUDEFROMCAPTURE : Win32Layered.WDA_NONE);
            }

            if (!_accentApplied || _lastAbgr != abgrTint)
            {
                ApplyAccent(ACCENT_ENABLE_ACRYLICBLURBEHIND, abgrTint);
                _lastAbgr = abgrTint;
                _accentApplied = true;
            }

            bool sizeChanged = screenRect.Width != _lastBounds.Width || screenRect.Height != _lastBounds.Height;
            if (sizeChanged || shapeSig != _lastShapeSig)
            {
                _rgnMeasureGfx ??= Graphics.FromHwnd(IntPtr.Zero);
                using var rgn = new Region(localPath);
                IntPtr hrgn = rgn.GetHrgn(_rgnMeasureGfx);
                if (hrgn != IntPtr.Zero)
                {
                    if (SetWindowRgn(Handle, hrgn, true) == 0)
                        DeleteObject(hrgn);
                }
                _lastShapeSig = shapeSig;
            }

            if (!Visible || _lastBounds != screenRect)
            {
                uint flags = SWP_NOACTIVATE | (Visible ? 0u : SWP_SHOWWINDOW);
                Win32Layered.SetWindowPos(Handle, foregroundHwnd,
                    screenRect.Left, screenRect.Top, screenRect.Width, screenRect.Height, flags);
                if (!Visible) Visible = true;
                _lastBounds = screenRect;
            }
            else
            {
                Win32Layered.SetWindowPos(Handle, foregroundHwnd, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOREDRAW);
            }
        }

        public void SyncPositionOnly(IntPtr foregroundHwnd, int x, int y)
        {
            if (IsDisposed || !Visible || !IsHandleCreated || foregroundHwnd == IntPtr.Zero) return;
            Win32Layered.SetWindowPos(Handle, foregroundHwnd, x, y, 0, 0,
                SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOREDRAW);
            _lastBounds = new Rectangle(x, y, _lastBounds.Width, _lastBounds.Height);
        }

        public void HideBacking()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (Visible)
            {
                Win32Layered.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW);
                Visible = false;
            }
        }

        private void ApplyAccent(int state, uint abgr)
        {
            // Ensure Windows 11 DWM rounds native Acrylic corners cleanly and enables DWMSBT_TRANSIENTWINDOW
            try
            {
                int cornerPref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref cornerPref, sizeof(int));
                int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
                DwmSetWindowAttribute(Handle, 34 /* DWMWA_BORDER_COLOR */, ref noBorder, sizeof(int));
                if (Environment.OSVersion.Version.Build >= 22621)
                {
                    int backdrop = state == ACCENT_DISABLED ? 0 : 3; // DWMSBT_TRANSIENTWINDOW (Acrylic)
                    DwmSetWindowAttribute(Handle, 38 /* DWMWA_SYSTEMBACKDROP_TYPE */, ref backdrop, sizeof(int));
                }
            }
            catch { }
            var policy = new AccentPolicy
            {
                AccentState = state,
                AccentFlags = 2,
                GradientColor = abgr,
                AnimationId = 0
            };
            int sz = Marshal.SizeOf<AccentPolicy>();
            IntPtr ptr = Marshal.AllocHGlobal(sz);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttribData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = sz
                };
                SetWindowCompositionAttribute(Handle, ref data);
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    if (IsHandleCreated)
                        ApplyAccent(ACCENT_DISABLED, 0);
                }
                catch { }
                _rgnMeasureGfx?.Dispose();
                _rgnMeasureGfx = null;
            }
            base.Dispose(disposing);
        }
    }
}
