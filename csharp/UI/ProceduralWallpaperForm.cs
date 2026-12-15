using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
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
    /// Dual-mode hardware-friendly live shader wallpaper anchored cleanly on DesktopLayer (WorkerW / Progman raised desktop).
    /// Supports both the 10 flagship interactive SkSL Live Shaders (with u_mouse parallax &amp; u_audioEnergy)
    /// and the 6 legacy ambient procedural themes.
    /// Drops strictly to 0% GPU / ~0% CPU when covered by maximized/fullscreen apps, locked, or paused on battery.
    /// </summary>
    public sealed class ProceduralWallpaperForm : Form
    {
        private readonly GlobalAppState _state;
        private readonly LyricsShaderEngine _shaders = new();
        private readonly LiveWallpaperShaders _liveShaders = new();
        private readonly LyricsStudioSettings _shaderCfg = new() { FluidGradientEnabled = true, FluidSpeed = 0.48f, AudioReactiveIntensity = 0.7f };
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private SKSurface _skSurf;
        private int _surfW, _surfH;

        private bool _sessionLocked = false;
        private float _timeAccum = 0.0f;
        private long _lastTickMs = 0;
        private long _lastOcclusionEpoch = -1;
        private long _lastOcclusionCheckMs = 0;
        private bool _cachedOccluded = false;
        private bool _attachedAsWallpaper = false;
        private Rectangle _lastAttachedMon = Rectangle.Empty;

        private float _smoothMouseX = 0.5f;
        private float _smoothMouseY = 0.5f;
        private float _smoothAudio = 0.0f;

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        public ProceduralWallpaperForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false;
            StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);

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
                // Non-layered child surface (BitBlt via _memDc -> Paint) renders reliably
                // inside BOTH Win10/11 23H2 WorkerW AND Win11 24H2+ raised Progman behind desktop icons.
                cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000; // TRANSPARENT | TOOLWINDOW | NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) // WM_NCHITTEST -> HTTRANSPARENT so desktop clicks/icons never hit-block
            {
                m.Result = new IntPtr(-1);
                return;
            }
            if (m.Msg == 0x007E || m.Msg == 0x001A)
            {
                DesktopLayer.Reset();
                _attachedAsWallpaper = false;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            BlitBackBufferToHdc(e?.Graphics);
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                _sessionLocked = false;
                WakeFromPause();
            }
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

        public void WakeFromPause()
        {
            if (IsDisposed || !IsHandleCreated) return;
            _lastOcclusionEpoch = -1;
            _cachedOccluded = false;
            int activeMs = PowerAndDisplayProfile.IsBatteryLowPowerActive(_state) ? 33 : 16;
            if (_timer.Interval != activeMs) _timer.Interval = activeMs;
            if (!_timer.Enabled) _timer.Start();
            try { BeginInvoke(new Action(StepFrame)); } catch { }
        }

        public void SyncState()
        {
            if (IsDisposed) return;
            if (!IsHandleCreated) CreateControl();
            Rectangle mon = TargetBounds();
            if (!_attachedAsWallpaper || mon != _lastAttachedMon)
            {
                Bounds = mon;
                DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: mon);
                _attachedAsWallpaper = true;
                _lastAttachedMon = mon;
            }
            if (!Visible) Show();
            _lastOcclusionEpoch = -1;
            _cachedOccluded = false;
            RenderNow(0.016f);
        }

        public void RenderNow() => RenderNow(0.016f);

        private bool IsOccludedNow()
        {
            if (_sessionLocked || _state.IsFullscreenGameActive) return true;
            if (SHQueryUserNotificationState(out int q) == 0 && (q == 2 || q == 3 || q == 4))
                return true;
            if (!_state.Settings.LiveWallpaperPauseWhenCovered && !_state.Settings.PauseVideoWallpaperWhenCovered)
                return false;

            long curEpoch = SkiaLiquidGlass.SceneEpoch;
            long nowMs = Environment.TickCount64;
            if (curEpoch == _lastOcclusionEpoch && (nowMs - _lastOcclusionCheckMs) < 350)
                return _cachedOccluded;

            _lastOcclusionEpoch = curEpoch;
            _lastOcclusionCheckMs = nowMs;

            Rectangle mon = TargetBounds();
            bool occ = false;
            IntPtr fg = Win32Layered.GetForegroundWindow();
            if (fg != IntPtr.Zero && Win32Layered.IsWindow(fg) && Win32Layered.IsWindowVisible(fg) && !IsIconic(fg))
            {
                Win32Layered.GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid != 0 && fgPid != (uint)Environment.ProcessId && IsZoomed(fg))
                    occ = true;
            }
            if (!occ)
                occ = _state.IsForegroundMaximized || WindowsSystemHooks.IsScreenCoveredByAppWindows(mon);

            _cachedOccluded = occ;
            return occ;
        }

        private void StepFrame()
        {
            if (IsDisposed || !IsHandleCreated) { _timer.Stop(); return; }
            bool hasLiveShader = !string.IsNullOrWhiteSpace(_state.Settings.LiveShaderId);
            int themeId = _state.Settings.ProceduralWallpaperTheme;
            if ((!hasLiveShader && themeId <= 0) || _state.Settings.LiveVideoWallpaperEnabled)
            {
                if (Visible) Hide();
                DesktopLayer.RestoreStaticWallpaper();
                return;
            }

            bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
            int batMode = Math.Clamp(_state.Settings.LiveWallpaperBatteryMode, 0, 2);
            bool batPaused = (batMode == 1 && onBattery) ||
                             (batMode == 2 && _state.Telemetry.BatterySaverOn) ||
                             (onBattery && _state.Settings.PauseEffectsOnBattery);
            bool covered = IsOccludedNow();

            if (covered || batPaused)
            {
                // Drop strictly to 0% GPU: hide shader surface so static poster underneath displays cleanly
                if (Visible)
                {
                    Hide();
                    DesktopLayer.RestoreStaticWallpaper();
                }
                if (_timer.Interval != 650) _timer.Interval = 650;
                return;
            }

            int wantMs = _state.Settings.ReduceMotion
                ? 250
                : (onBattery ? 33 : Math.Clamp((int)MathF.Round(1000.0f / Math.Clamp(_state.CurrentRefreshHz, 60.0f, 144.0f)), 8, 17));
            if (_timer.Interval != wantMs) _timer.Interval = wantMs;

            long nowMs = _clock.ElapsedMilliseconds;
            float dt = _lastTickMs > 0 ? Math.Clamp((nowMs - _lastTickMs) / 1000.0f, 0.005f, 0.08f) : 0.016f;
            _lastTickMs = nowMs;

            float speedMult = hasLiveShader ? Math.Clamp(_state.Settings.LiveShaderSpeed, 0.25f, 2.0f) : 1.0f;
            _timeAccum += _state.Settings.ReduceMotion ? 0.0f : dt * speedMult;

            Rectangle mon = TargetBounds();
            if (!Visible || !_attachedAsWallpaper || mon != _lastAttachedMon)
            {
                Bounds = mon;
                DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: mon);
                _attachedAsWallpaper = true;
                _lastAttachedMon = mon;
                if (!Visible) Show();
            }

            // Spring-smooth cursor coordinates asynchronously (zero WH_MOUSE_LL hooks!)
            if (_state.Settings.LiveWallpaperMouseReactive && hasLiveShader)
            {
                Point cur = Cursor.Position;
                float nx = Math.Clamp((cur.X - mon.Left) / (float)Math.Max(1, mon.Width), 0.0f, 1.0f);
                float ny = Math.Clamp((cur.Y - mon.Top) / (float)Math.Max(1, mon.Height), 0.0f, 1.0f);
                float damp = 1.0f - MathF.Exp(-dt * 10.0f);
                _smoothMouseX += (nx - _smoothMouseX) * damp;
                _smoothMouseY += (ny - _smoothMouseY) * damp;
            }
            else
            {
                _smoothMouseX += (0.5f - _smoothMouseX) * 0.1f;
                _smoothMouseY += (0.5f - _smoothMouseY) * 0.1f;
            }

            // Smoothly sample live WASAPI bass energy while audio plays; decay to 0 cleanly when paused
            if (_state.Settings.LiveWallpaperAudioReactive && _state.Media.IsPlaying)
            {
                float bass = LoopbackAudioAnalyzer.GetSpectrumSnapshot(null);
                if (bass <= 0.01f)
                    bass = 0.18f + 0.14f * MathF.Sin(_timeAccum * 4.2f);
                float aDamp = 1.0f - MathF.Exp(-dt * 12.0f);
                _smoothAudio += (Math.Clamp(bass, 0.0f, 1.2f) - _smoothAudio) * aDamp;
            }
            else
            {
                _smoothAudio *= MathF.Exp(-dt * 8.0f);
                if (_smoothAudio < 0.005f) _smoothAudio = 0.0f;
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

                SKCanvas c = _skSurf.Canvas;
                string shaderId = (_state.Settings.LiveShaderId ?? "").Trim();
                if (!string.IsNullOrEmpty(shaderId))
                {
                    _liveShaders.Render(
                        c, w, h, shaderId,
                        _timeAccum,
                        _smoothMouseX, _smoothMouseY,
                        _smoothAudio,
                        _state.Settings.LiveShaderAccentA,
                        _state.Settings.LiveShaderAccentB,
                        _state.Settings.LiveShaderIntensity);
                }
                else
                {
                    var pal = GetThemePalette(_state.Settings.ProceduralWallpaperTheme);
                    float beat = _state.Media.IsPlaying ? 0.15f * MathF.Sin(_timeAccum * 3.1f) + 0.15f : 0.0f;
                    _shaderCfg.FogParticlesIntensity = pal.Fog;
                    c.Clear(pal.C1);
                    _shaders.DrawBackground(c, w, h, _timeAccum, beat, pal.C1, pal.C2, pal.C3, pal.C4,
                        _shaderCfg, batterySaverActive: false, transparentBase: false);
                }
                c.Flush();

                BlitBackBufferToHdc(null);
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("ProceduralWallpaperForm.RenderNow", ex);
            }
        }

        private void BlitBackBufferToHdc(Graphics g)
        {
            if (_memDc == IntPtr.Zero || _surfW <= 0 || _surfH <= 0 || !IsHandleCreated) return;
            if (g != null)
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    Win32Layered.StretchBlt(hdc, 0, 0, _surfW, _surfH, _memDc, 0, 0, _surfW, _surfH, 0x00CC0020);
                }
                finally { g.ReleaseHdc(hdc); }
                return;
            }
            IntPtr wndDc = Win32Layered.GetDC(Handle);
            if (wndDc == IntPtr.Zero) return;
            try
            {
                Win32Layered.StretchBlt(wndDc, 0, 0, _surfW, _surfH, _memDc, 0, 0, _surfW, _surfH, 0x00CC0020);
            }
            finally { Win32Layered.ReleaseDC(Handle, wndDc); }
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
                DesktopLayer.RestoreStaticWallpaper();
                ReleaseDib();
                _shaders.Dispose();
                _liveShaders.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
