using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    public enum ProceduralWallpaperTheme
    {
        Off = 0,
        AuroraSilk = 1,
        ObsidianMesh = 2,
        CarbonMinimal = 3,
        SunsetGrain = 4,
        DeepOcean = 5,
        AlbumChameleon = 6
    }

    /// <summary>
    /// GPU-light procedural live wallpaper powered by 0.5x offscreen Skia/SkSL shaders.
    /// Automatically pauses to 0 FPS when covered by a maximized/fullscreen window,
    /// when screen locks, or on battery saver, and sits cleanly on the desktop layer.
    /// </summary>
    public sealed class ProceduralWallpaperForm : Form
    {
        private readonly GlobalAppState _state;
        private readonly LyricsShaderEngine _shaders = new();
        private readonly LyricsStudioSettings _shaderCfg = new() { FluidGradientEnabled = true, FluidSpeed = 0.48f, AudioReactiveIntensity = 0.7f };
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly SKPaint _paint = new() { IsAntialias = true };

        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private SKSurface _skSurf;
        private int _surfW, _surfH;

        private bool _sessionLocked = false;
        private float _timeAccum = 0.0f;
        private long _lastTickMs = 0;

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        public ProceduralWallpaperForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false;
            StartPosition = FormStartPosition.Manual;

            Rectangle mon = TargetBounds();
            Bounds = mon;

            SystemEvents.SessionSwitch += OnSessionSwitch;
            _timer.Tick += (_, _) => StepFrame();
            _timer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000 | 0x00000020; // LAYERED | TOOLWINDOW | NOACTIVATE | TRANSPARENT
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _sessionLocked = false;
        }

        private static Rectangle TargetBounds() =>
            Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        public void SetTheme(ProceduralWallpaperTheme theme)
        {
            _state.Settings.ProceduralWallpaperTheme = (int)theme;
        }

        public void EnsureAttached()
        {
            SyncState();
        }

        public void RenderNow() => RenderNow(0.016f);

        public void SyncState()
        {
            if (IsDisposed) return;
            if (!IsHandleCreated) CreateControl();
            Rectangle mon = TargetBounds();
            if (Bounds != mon) Bounds = mon;
            DesktopLayer.Attach(Handle, asWallpaper: false, targetBounds: mon);
            Win32Layered.SetWindowPos(Handle, new IntPtr(1) /* HWND_BOTTOM */, mon.Left, mon.Top, mon.Width, mon.Height, 0x0010 | 0x0040);
            if (!Visible) Show();
            RenderNow(0.016f);
        }

        private void StepFrame()
        {
            if (IsDisposed || !IsHandleCreated) { _timer.Stop(); return; }
            int themeId = _state.Settings.ProceduralWallpaperTheme;
            if (themeId <= 0 || _state.Settings.LiveVideoWallpaperEnabled)
            {
                if (Visible) Hide();
                return;
            }

            bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
            bool covered = _sessionLocked ||
                           _state.IsFullscreenGameActive ||
                           WindowsSystemHooks.IsScreenCoveredByAppWindows(Bounds);
            if (!covered && SHQueryUserNotificationState(out int q) == 0 && (q == 2 || q == 3 || q == 4))
                covered = true;

            if (covered || (onBattery && _state.Settings.PauseEffectsOnBattery))
            {
                if (_timer.Interval != 450) _timer.Interval = 450;
                return;
            }

            int wantMs = _state.Settings.ReduceMotion ? 250 : (onBattery ? 56 : 33);
            if (_timer.Interval != wantMs) _timer.Interval = wantMs;

            long nowMs = _clock.ElapsedMilliseconds;
            float dt = _lastTickMs > 0 ? Math.Clamp((nowMs - _lastTickMs) / 1000.0f, 0.01f, 0.1f) : 0.033f;
            _lastTickMs = nowMs;
            _timeAccum += _state.Settings.ReduceMotion ? 0.0f : dt;

            if (!Visible)
            {
                Show();
                DesktopLayer.Attach(Handle, asWallpaper: false, targetBounds: Bounds);
                Win32Layered.SetWindowPos(Handle, new IntPtr(1), Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height, 0x0010 | 0x0040);
            }
            RenderNow(dt);
        }

        private (SKColor C1, SKColor C2, SKColor C3, SKColor C4, float Fog) GetThemePalette(int id)
        {
            switch ((ProceduralWallpaperTheme)id)
            {
                case ProceduralWallpaperTheme.AuroraSilk:
                    return (new(10, 26, 40), new(18, 86, 102), new(32, 148, 128), new(16, 20, 44), 0.25f);
                case ProceduralWallpaperTheme.ObsidianMesh:
                    return (new(11, 12, 16), new(24, 28, 38), new(48, 56, 76), new(14, 15, 20), 0.12f);
                case ProceduralWallpaperTheme.CarbonMinimal:
                    return (new(8, 9, 12), new(18, 20, 25), new(32, 35, 42), new(10, 11, 14), 0.0f);
                case ProceduralWallpaperTheme.SunsetGrain:
                    return (new(34, 18, 26), new(118, 42, 48), new(198, 108, 64), new(22, 14, 24), 0.20f);
                case ProceduralWallpaperTheme.DeepOcean:
                    return (new(8, 20, 38), new(16, 56, 94), new(34, 110, 146), new(10, 26, 48), 0.18f);
                case ProceduralWallpaperTheme.AlbumChameleon:
                    if (_state.Media.HasSession)
                    {
                        Color d = _state.Media.DominantColor;
                        Color s = _state.Media.SecondaryColor;
                        return (
                            new(d.R, d.G, d.B),
                            new(s.R, s.G, s.B),
                            new((byte)(d.R * 0.45f), (byte)(d.G * 0.45f), (byte)(d.B * 0.45f)),
                            new((byte)(s.R * 0.35f), (byte)(s.G * 0.35f), (byte)(s.B * 0.35f)),
                            0.22f);
                    }
                    return (new(16, 24, 42), new(54, 40, 86), new(28, 72, 98), new(14, 16, 26), 0.18f);
                default:
                    return (new(10, 12, 16), new(20, 24, 34), new(34, 40, 56), new(12, 13, 18), 0.0f);
            }
        }

        private void RenderNow(float dt)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                int w = Math.Clamp(Width, 320, 3840);
                int h = Math.Clamp(Height, 200, 2160);
                if (!EnsureSurface(w, h) || _skSurf == null) return;

                var pal = GetThemePalette(_state.Settings.ProceduralWallpaperTheme);
                float beat = _state.Media.IsPlaying ? 0.15f * MathF.Sin(_timeAccum * 3.1f) + 0.15f : 0.0f;
                _shaderCfg.FogParticlesIntensity = pal.Fog;
                SKCanvas c = _skSurf.Canvas;
                c.Clear(pal.C1);
                _shaders.DrawBackground(c, w, h, _timeAccum, beat, pal.C1, pal.C2, pal.C3, pal.C4,
                    _shaderCfg, batterySaverActive: false, transparentBase: false);
                c.Flush();

                IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return;
                try
                {
                    var size = new Win32Layered.SIZE { cx = w, cy = h };
                    var src = new Win32Layered.POINT { x = 0, y = 0 };
                    var dst = new Win32Layered.POINT { x = Left, y = Top };
                    var blend = new Win32Layered.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                    Win32Layered.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, _memDc, ref src, 0, ref blend, 2);
                }
                finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDc); }
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("ProceduralWallpaperForm.RenderNow", ex);
            }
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
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                _timer.Stop();
                _timer.Dispose();
                if (IsHandleCreated && Win32Layered.IsWindow(Handle)) DesktopLayer.Detach(Handle);
                ReleaseDib();
                _paint.Dispose();
                _shaders.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
