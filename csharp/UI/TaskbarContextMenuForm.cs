using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using SkiaSharp;

namespace OpenPixel.UI
{
    internal sealed class TaskbarMenuItemSpec
    {
        public string Label = "";
        public string Icon = "";
        public bool IsSeparator;
        public bool IsHeader;
        public bool IsDanger;
        public bool Checked;
        public Action OnClick;
        public RectangleF Bounds;
    }

    /// <summary>
    /// Fast SkiaSharp Liquid Glass floating right-click menu anchored above the custom taskbar.
    /// Zero WinForms chrome clutter, crisp DPI-aware typography, outside-click & Esc dismissal.
    /// </summary>
    internal sealed class TaskbarContextMenuForm : Form
    {
        private const float RowH = 30.0f;
        private const float HeaderH = 26.0f;
        private const float SepH = 9.0f;
        private const float PadX = 8.0f;
        private const float PadY = 7.0f;

        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);

        private readonly GlobalAppState _state;
        private readonly List<TaskbarMenuItemSpec> _items = new();
        private float _scale = 1.0f;
        private int _hoverIdx = -1;
        private bool _closingOrDismissed;
        private Action _onDismissed;

        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private SKSurface _skSurf;
        private int _surfW, _surfH;

        private readonly SkiaLiquidGlass _glass = new();
        private Bitmap _glassBmp;
        private Graphics _glassG;
        private SKImage _glassImg;
        private Rectangle _glassBounds = Rectangle.Empty;
        private long _glassEpoch = -1;
        private SurfaceTheme _glassTheme = (SurfaceTheme)(-1);
        private float _glassBlur = -1.0f;

        private readonly SKPaint _fillPaint = new() { IsAntialias = true };
        private readonly SKPaint _strokePaint = new() { IsAntialias = true, IsStroke = true };
        private readonly SKPathBuilder _pathBuilder = new();
        private static readonly SKTypeface TfReg = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
        private static readonly SKTypeface TfBold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        private readonly SKFont _fontReg = new(TfReg, 12.2f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        private readonly SKFont _fontBold = new(TfBold, 11.4f) { Edging = SKFontEdging.Antialias, Subpixel = true };

        public TaskbarContextMenuForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080; // WS_EX_LAYERED | WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public void ShowMenu(List<TaskbarMenuItemSpec> items, int anchorScreenX, int anchorBottomY, float scale, Action onDismissed = null)
        {
            _items.Clear();
            if (items != null) _items.AddRange(items);
            _hoverIdx = -1;
            _closingOrDismissed = false;
            _scale = Math.Clamp(scale, 0.8f, 2.5f);
            _onDismissed = onDismissed;

            float maxTextW = 148.0f;
            float totalH = PadY * 2.0f;
            foreach (var it in _items)
            {
                if (it.IsSeparator) { totalH += SepH; continue; }
                float tw = (it.IsHeader ? _fontBold : _fontReg).MeasureText(it.Label ?? "");
                if (tw > maxTextW) maxTextW = tw;
                it.Bounds = RectangleF.Empty;
                totalH += it.IsHeader ? HeaderH : RowH;
            }

            float logicalW = Math.Clamp(MathF.Ceiling(maxTextW) + 56.0f, 196.0f, 320.0f);
            float y = PadY;
            foreach (var it in _items)
            {
                if (it.IsSeparator)
                {
                    it.Bounds = new RectangleF(PadX + 6.0f, y + SepH * 0.5f, logicalW - (PadX + 6.0f) * 2.0f, 1.0f);
                    y += SepH;
                }
                else if (it.IsHeader)
                {
                    it.Bounds = new RectangleF(PadX, y, logicalW - PadX * 2.0f, HeaderH);
                    y += HeaderH;
                }
                else
                {
                    it.Bounds = new RectangleF(PadX, y, logicalW - PadX * 2.0f, RowH);
                    y += RowH;
                }
            }

            int physW = Math.Max(140, (int)MathF.Ceiling(logicalW * _scale));
            int physH = Math.Max(40, (int)MathF.Ceiling(totalH * _scale));

            Rectangle mon = Screen.FromPoint(new Point(anchorScreenX, anchorBottomY)).Bounds;
            int px = Math.Clamp(anchorScreenX - physW / 2, mon.Left + 6, Math.Max(mon.Left + 6, mon.Right - physW - 6));
            int py = Math.Clamp(anchorBottomY - physH - 4, mon.Top + 6, Math.Max(mon.Top + 6, mon.Bottom - physH - 6));
            Bounds = new Rectangle(px, py, physW, physH);

            RenderNow();
            if (!Visible) Show();
            Win32Layered.SetWindowPos(Handle, new IntPtr(-1), px, py, physW, physH, 0x0040); // SWP_SHOWWINDOW
            if (!Win32Layered.SetForegroundWindow(Handle))
            {
                IntPtr fg = Win32Layered.GetForegroundWindow();
                uint fgTid = fg != IntPtr.Zero ? Win32Layered.GetWindowThreadProcessId(fg, out _) : 0;
                uint curTid = GetCurrentThreadId();
                bool attached = fgTid != 0 && fgTid != curTid && AttachThreadInput(curTid, fgTid, true);
                try { BringWindowToTop(Handle); Win32Layered.SetForegroundWindow(Handle); }
                finally { if (attached) AttachThreadInput(curTid, fgTid, false); }
            }
            Activate();
            Focus();
        }

        public void DismissMenu()
        {
            if (_closingOrDismissed) return;
            _closingOrDismissed = true;
            _hoverIdx = -1;
            if (Visible) Hide();
            Action cb = _onDismissed;
            _onDismissed = null;
            cb?.Invoke();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            DismissMenu();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DismissMenu();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                int dir = e.KeyCode == Keys.Down ? 1 : -1;
                if (_items.Count > 0)
                {
                    int idx = _hoverIdx;
                    for (int step = 0; step < _items.Count; ++step)
                    {
                        idx = ((idx + dir) % _items.Count + _items.Count) % _items.Count;
                        if (!_items[idx].IsSeparator && !_items[idx].IsHeader)
                        {
                            _hoverIdx = idx;
                            RenderNow();
                            break;
                        }
                    }
                }
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter && _hoverIdx >= 0 && _hoverIdx < _items.Count)
            {
                ActivateItem(_items[_hoverIdx]);
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float lx = e.X / _scale;
            float ly = e.Y / _scale;
            int next = -1;
            for (int i = 0; i < _items.Count; ++i)
            {
                var it = _items[i];
                if (!it.IsSeparator && !it.IsHeader && it.Bounds.Contains(lx, ly))
                {
                    next = i;
                    break;
                }
            }
            if (next != _hoverIdx)
            {
                _hoverIdx = next;
                Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
                RenderNow();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIdx != -1)
            {
                _hoverIdx = -1;
                Cursor = Cursors.Default;
                RenderNow();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            float lx = e.X / _scale;
            float ly = e.Y / _scale;
            for (int i = 0; i < _items.Count; ++i)
            {
                var it = _items[i];
                if (!it.IsSeparator && !it.IsHeader && it.Bounds.Contains(lx, ly))
                {
                    ActivateItem(it);
                    return;
                }
            }
        }

        private void ActivateItem(TaskbarMenuItemSpec item)
        {
            Action act = item?.OnClick;
            DismissMenu();
            if (act != null)
            {
                try { act(); } catch { }
            }
        }

        private void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            int w = Math.Max(40, Width);
            int h = Math.Max(20, Height);
            if (!EnsureSurface(w, h)) return;

            SKCanvas canvas = _skSurf.Canvas;
            canvas.Save();
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(_scale, _scale);

            float lw = w / _scale;
            float lh = h / _scale;
            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            bool light = theme.IsLight;

            var cardRect = new SKRect(1.0f, 1.0f, lw - 1.0f, lh - 1.0f);
            float radius = 12.0f;

            // Live behind-window Liquid Glass backdrop (cached per menu open / SceneEpoch for 0ms hover cost)
            bool drewGlass = false;
            if (!_state.Settings.DrawWithProcessor && theme.IsGlass)
            {
                SKImage glassImg = EnsureGlassBackdrop(w, h, lw, lh, radius, _state.Settings.Theme, _state.Settings.GlassBlurRadius);
                if (glassImg != null)
                {
                    canvas.Save();
                    using var rr = new SKRoundRect(cardRect, radius, radius);
                    canvas.ClipRoundRect(rr, SKClipOperation.Intersect, true);
                    canvas.DrawImage(glassImg, new SKRect(0, 0, lw, lh), new SKSamplingOptions(SKFilterMode.Linear));
                    _fillPaint.Color = light
                        ? new SKColor(244, 246, 250, 156)
                        : (_state.Settings.Theme == SurfaceTheme.CandyGlass ? new SKColor(34, 16, 36, 146) : new SKColor(14, 15, 21, 148));
                    canvas.DrawRoundRect(cardRect, radius, radius, _fillPaint);
                    canvas.Restore();
                    drewGlass = true;
                }
            }
            if (!drewGlass)
            {
                _fillPaint.Color = light
                    ? new SKColor(244, 246, 250, 242)
                    : (_state.Settings.Theme == SurfaceTheme.CandyGlass ? new SKColor(34, 17, 37, 240) : new SKColor(20, 21, 28, 242));
                canvas.DrawRoundRect(cardRect, radius, radius, _fillPaint);
            }

            _strokePaint.StrokeWidth = 1.0f;
            _strokePaint.Color = light ? new SKColor(0, 0, 0, 34) : new SKColor(255, 255, 255, drewGlass ? (byte)54 : (byte)42);
            canvas.DrawRoundRect(cardRect, radius, radius, _strokePaint);

            SKColor ink = light ? new SKColor(20, 22, 28, 255) : new SKColor(244, 245, 250, 255);
            SKColor muted = light ? new SKColor(85, 92, 108, 220) : new SKColor(176, 182, 198, 220);

            for (int i = 0; i < _items.Count; ++i)
            {
                var it = _items[i];
                if (it.IsSeparator)
                {
                    _fillPaint.Color = light ? new SKColor(0, 0, 0, 20) : new SKColor(255, 255, 255, 22);
                    canvas.DrawRect(it.Bounds.Left, it.Bounds.Top, it.Bounds.Width, 1.0f, _fillPaint);
                    continue;
                }

                if (it.IsHeader)
                {
                    var fm = _fontBold.Metrics;
                    float ty = it.Bounds.Y + it.Bounds.Height * 0.5f - (fm.Ascent + fm.Descent) * 0.5f;
                    _fillPaint.Color = muted;
                    canvas.DrawText(Ellipsize(it.Label, _fontBold, it.Bounds.Width - 16.0f),
                        it.Bounds.X + 10.0f, ty, SKTextAlign.Left, _fontBold, _fillPaint);
                    continue;
                }

                bool hovered = (i == _hoverIdx);
                if (hovered)
                {
                    _fillPaint.Color = it.IsDanger
                        ? new SKColor(228, 56, 68, 195)
                        : (light ? new SKColor(0, 0, 0, 22) : new SKColor(255, 255, 255, 28));
                    canvas.DrawRoundRect(new SKRect(it.Bounds.Left, it.Bounds.Top, it.Bounds.Right, it.Bounds.Bottom), 7.0f, 7.0f, _fillPaint);
                }

                SKColor rowCol = (it.IsDanger && !hovered)
                    ? new SKColor(255, 102, 98, 255)
                    : (hovered && it.IsDanger ? SKColors.White : ink);

                DrawGlyph(canvas, it.Icon, it.Checked, it.Bounds.X + 17.0f, it.Bounds.Y + it.Bounds.Height * 0.5f, rowCol);

                var regFm = _fontReg.Metrics;
                float textY = it.Bounds.Y + it.Bounds.Height * 0.5f - (regFm.Ascent + regFm.Descent) * 0.5f;
                _fillPaint.Color = rowCol;
                canvas.DrawText(Ellipsize(it.Label, _fontReg, it.Bounds.Width - 40.0f),
                    it.Bounds.X + 32.0f, textY, SKTextAlign.Left, _fontReg, _fillPaint);
            }

            canvas.Restore();
            canvas.Flush();

            PresentLayered(w, h);
        }

        private void DrawGlyph(SKCanvas c, string icon, bool isChecked, float cx, float cy, SKColor col)
        {
            _strokePaint.Color = col;
            _strokePaint.StrokeWidth = 1.35f;
            _strokePaint.StrokeCap = SKStrokeCap.Round;
            _strokePaint.StrokeJoin = SKStrokeJoin.Round;

            if (isChecked || icon == "check")
            {
                _pathBuilder.Reset();
                _pathBuilder.MoveTo(cx - 4.2f, cy + 0.4f);
                _pathBuilder.LineTo(cx - 1.2f, cy + 3.4f);
                _pathBuilder.LineTo(cx + 4.4f, cy - 3.2f);
                using SKPath p = _pathBuilder.Detach();
                c.DrawPath(p, _strokePaint);
                return;
            }

            switch (icon)
            {
                case "pin":
                    c.DrawLine(cx - 3.0f, cy - 4.0f, cx + 3.0f, cy - 4.0f, _strokePaint);
                    c.DrawLine(cx - 2.2f, cy - 4.0f, cx - 3.2f, cy + 1.0f, _strokePaint);
                    c.DrawLine(cx + 2.2f, cy - 4.0f, cx + 3.2f, cy + 1.0f, _strokePaint);
                    c.DrawLine(cx - 4.2f, cy + 1.0f, cx + 4.2f, cy + 1.0f, _strokePaint);
                    c.DrawLine(cx, cy + 1.0f, cx, cy + 5.2f, _strokePaint);
                    break;
                case "unpin":
                    c.DrawLine(cx - 4.0f, cy - 4.0f, cx + 4.0f, cy + 4.0f, _strokePaint);
                    c.DrawLine(cx - 3.0f, cy + 1.2f, cx + 3.0f, cy + 1.2f, _strokePaint);
                    c.DrawLine(cx, cy + 1.2f, cx, cy + 4.8f, _strokePaint);
                    break;
                case "new-window":
                    c.DrawRoundRect(new SKRect(cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f), 1.8f, 1.8f, _strokePaint);
                    c.DrawLine(cx - 2.2f, cy, cx + 2.2f, cy, _strokePaint);
                    c.DrawLine(cx, cy - 2.2f, cx, cy + 2.2f, _strokePaint);
                    break;
                case "admin":
                    _pathBuilder.Reset();
                    _pathBuilder.MoveTo(cx, cy - 5.2f);
                    _pathBuilder.LineTo(cx + 4.5f, cy - 3.2f);
                    _pathBuilder.LineTo(cx + 4.2f, cy + 1.2f);
                    _pathBuilder.LineTo(cx, cy + 5.2f);
                    _pathBuilder.LineTo(cx - 4.2f, cy + 1.2f);
                    _pathBuilder.LineTo(cx - 4.5f, cy - 3.2f);
                    _pathBuilder.Close();
                    using (SKPath sp = _pathBuilder.Detach()) c.DrawPath(sp, _strokePaint);
                    break;
                case "folder":
                    _pathBuilder.Reset();
                    _pathBuilder.MoveTo(cx - 5.0f, cy - 3.5f);
                    _pathBuilder.LineTo(cx - 1.2f, cy - 3.5f);
                    _pathBuilder.LineTo(cx, cy - 2.0f);
                    _pathBuilder.LineTo(cx + 5.0f, cy - 2.0f);
                    _pathBuilder.LineTo(cx + 5.0f, cy + 4.0f);
                    _pathBuilder.LineTo(cx - 5.0f, cy + 4.0f);
                    _pathBuilder.Close();
                    using (SKPath fp = _pathBuilder.Detach()) c.DrawPath(fp, _strokePaint);
                    break;
                case "close":
                    c.DrawLine(cx - 3.6f, cy - 3.6f, cx + 3.6f, cy + 3.6f, _strokePaint);
                    c.DrawLine(cx + 3.6f, cy - 3.6f, cx - 3.6f, cy + 3.6f, _strokePaint);
                    break;
                case "desktop":
                    c.DrawRoundRect(new SKRect(cx - 5.0f, cy - 4.0f, cx + 5.0f, cy + 3.5f), 1.4f, 1.4f, _strokePaint);
                    c.DrawLine(cx - 2.2f, cy + 5.2f, cx + 2.2f, cy + 5.2f, _strokePaint);
                    break;
                case "settings":
                    c.DrawCircle(cx, cy, 3.8f, _strokePaint);
                    c.DrawCircle(cx, cy, 1.2f, _strokePaint);
                    break;
                default:
                    c.DrawLine(cx - 2.5f, cy - 3.8f, cx + 3.8f, cy, _strokePaint);
                    c.DrawLine(cx + 3.8f, cy, cx - 2.5f, cy + 3.8f, _strokePaint);
                    break;
            }
        }

        private static string Ellipsize(string s, SKFont font, float maxW)
        {
            if (string.IsNullOrEmpty(s) || font.MeasureText(s) <= maxW) return s ?? "";
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (font.MeasureText(s.Substring(0, mid) + "\u2026") <= maxW) lo = mid;
                else hi = mid - 1;
            }
            return lo <= 0 ? "\u2026" : s.Substring(0, lo) + "\u2026";
        }

        private bool EnsureSurface(int w, int h)
        {
            if (_skSurf != null && _surfW == w && _surfH == h) return true;
            ReleaseDib();
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            try
            {
                _memDc = Win32Layered.CreateCompatibleDC(screenDc);
                var bi = new Win32Layered.BITMAPINFO
                {
                    bmiHeader = new Win32Layered.BITMAPINFOHEADER
                    {
                        biSize = Marshal.SizeOf<Win32Layered.BITMAPINFOHEADER>(),
                        biWidth = w,
                        biHeight = -h,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };
                _hBmp = Win32Layered.CreateDIBSection(_memDc, ref bi, 0, out _dibBits, IntPtr.Zero, 0);
                if (_hBmp == IntPtr.Zero || _dibBits == IntPtr.Zero) { ReleaseDib(); return false; }
                _oldBmp = Win32Layered.SelectObject(_memDc, _hBmp);
                _skSurf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), _dibBits, w * 4);
                _surfW = w;
                _surfH = h;
                return _skSurf != null;
            }
            finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDc); }
        }

        private void PresentLayered(int w, int h)
        {
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            try
            {
                var size = new Win32Layered.SIZE { cx = w, cy = h };
                var srcPt = new Win32Layered.POINT { x = 0, y = 0 };
                var dstPt = new Win32Layered.POINT { x = Left, y = Top };
                var blend = new Win32Layered.BLENDFUNCTION
                {
                    BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1
                };
                Win32Layered.UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, 2);
            }
            finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDc); }
        }

        private SKImage EnsureGlassBackdrop(int physW, int physH, float lw, float lh, float radiusDip, SurfaceTheme theme, float blurPx)
        {
            long curEpoch = SkiaLiquidGlass.SceneEpoch;
            if (_glassImg != null &&
                _glassBmp != null &&
                _glassBmp.Width == physW &&
                _glassBmp.Height == physH &&
                _glassBounds == Bounds &&
                _glassEpoch == curEpoch &&
                _glassTheme == theme &&
                MathF.Abs(_glassBlur - blurPx) < 0.5f)
            {
                return _glassImg;
            }

            try
            {
                if (_glassBmp == null || _glassBmp.Width != physW || _glassBmp.Height != physH)
                {
                    _glassG?.Dispose();
                    _glassBmp?.Dispose();
                    _glassBmp = new Bitmap(physW, physH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    _glassG = Graphics.FromImage(_glassBmp);
                }
                _glassG.ResetTransform();
                _glassG.ScaleTransform(_scale, _scale);
                _glassG.Clear(Color.Transparent);

                bool ok = _glass.Render(
                    _glassG, Bounds, 0, 0, lw, lh,
                    Math.Clamp(blurPx, 8.0f, 36.0f), theme,
                    cornerRadiusPx: radiusDip * _scale,
                    cornerSheen: 0.7f,
                    reuseWithoutCaptureMs: 250.0f);
                if (!ok) return null;

                var bd = _glassBmp.LockBits(new Rectangle(0, 0, physW, physH), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try
                {
                    using var pix = new SKPixmap(new SKImageInfo(physW, physH, SKColorType.Bgra8888, SKAlphaType.Premul), bd.Scan0, bd.Stride);
                    _glassImg?.Dispose();
                    _glassImg = SKImage.FromPixelCopy(pix);
                }
                finally
                {
                    _glassBmp.UnlockBits(bd);
                }
                _glassBounds = Bounds;
                _glassEpoch = curEpoch;
                _glassTheme = theme;
                _glassBlur = blurPx;
                return _glassImg;
            }
            catch { return null; }
        }

        private void ReleaseDib()
        {
            _skSurf?.Dispose(); _skSurf = null;
            if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero) { Win32Layered.SelectObject(_memDc, _oldBmp); _oldBmp = IntPtr.Zero; }
            if (_hBmp != IntPtr.Zero) { Win32Layered.DeleteObject(_hBmp); _hBmp = IntPtr.Zero; }
            if (_memDc != IntPtr.Zero) { Win32Layered.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            _dibBits = IntPtr.Zero; _surfW = 0; _surfH = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseDib();
                _glassImg?.Dispose(); _glassImg = null;
                _glassG?.Dispose(); _glassG = null;
                _glassBmp?.Dispose(); _glassBmp = null;
                _glass.Dispose();
                _fillPaint.Dispose();
                _strokePaint.Dispose();
                _pathBuilder.Dispose();
                _fontReg.Dispose();
                _fontBold.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
