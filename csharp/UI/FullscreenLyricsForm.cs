using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    /// <summary>
    /// High-framerate SkiaSharp + SkSL Fullscreen Creative Lyrics Studio.
    /// Features 0.5x downscaled SkSL fluid mesh & fog/particles shaders,
    /// Retro CRT / Kinetic Pop / Editorial / Apple Liquid Glass presets,
    /// WASAPI loopback audio-reactive spectrum & beat pulse, and automatic
    /// GPU/CPU pause when media is paused, locked, or in a fullscreen game.
    /// </summary>
    public sealed class FullscreenLyricsForm : Form
    {
        private static FullscreenLyricsForm _instance;
        public static bool IsOpen => _instance != null && !_instance.IsDisposed && _instance.Visible;

        private readonly GlobalAppState _state;
        private readonly LyricsStudioRenderer _studio = new();
        private readonly LyricsRenderHitRegions _hits = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer _timer;

        private double _lastFrameSec = 0.0;
        private int _monitorIdx = 0;
        private bool _sessionLocked = false;
        private Point _hoverPt = new(-9999, -9999);

        // Persistent zero-allocation DIBSection + SkiaSharp surface (direct BitBlt SRCCOPY)
        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private SKSurface _mainSurf;
        private int _frameW, _frameH;

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        public static void Toggle(GlobalAppState state)
        {
            if (IsOpen)
            {
                try { _instance.Close(); } catch { }
                _instance = null;
                return;
            }
            Open(state);
        }

        public static void Open(GlobalAppState state)
        {
            if (state == null) return;
            try
            {
                if (_instance != null && !_instance.IsDisposed)
                {
                    _instance.Show();
                    _instance.Activate();
                    return;
                }
                var form = new FullscreenLyricsForm(state);
                _instance = form;
                form.Show();
                form.Activate();
            }
            catch { }
        }

        internal static FullscreenLyricsForm CreateForSnapshot(GlobalAppState state) => new(state, headLess: true);

        private FullscreenLyricsForm(GlobalAppState state, bool headLess = false)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = !headLess;
            TopMost = !headLess;
            StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            DoubleBuffered = false;
            BackColor = Color.FromArgb(255, 9, 10, 16);
            KeyPreview = true;
            Text = "meniq Lyrics Studio";

            Screen[] screens = Screen.AllScreens;
            Screen cur = Screen.FromPoint(Cursor.Position);
            _monitorIdx = Math.Max(0, Array.FindIndex(screens, s => s.DeviceName == cur.DeviceName));
            if (!headLess) ApplyMonitorBounds();

            SystemEvents.SessionSwitch += OnSessionSwitch;

            if (headLess)
            {
                _timer = new System.Windows.Forms.Timer { Interval = 1000 };
                return;
            }

            Win32Layered.BeginHighResolutionTimer();
            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += (_, _) => TickStudioFrame();
            _timer.Start();
            WindowsSystemHooks.RequestUiWake();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _sessionLocked = false;
        }

        private void ApplyMonitorBounds()
        {
            Screen[] screens = Screen.AllScreens;
            if (screens.Length == 0) return;
            _monitorIdx = ((_monitorIdx % screens.Length) + screens.Length) % screens.Length;
            Rectangle b = screens[_monitorIdx].Bounds;
            SetBounds(b.X, b.Y, b.Width, b.Height, BoundsSpecified.All);
        }

        private void TickStudioFrame()
        {
            if (IsDisposed || !Visible)
            {
                LoopbackAudioAnalyzer.SetDemanded(false);
                return;
            }

            var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
            bool batterySaver = (cfg.BatterySaverMode && onBattery) || PowerAndDisplayProfile.IsWindowsBatterySaverActive();

            bool fullscreenGame = false;
            if (cfg.PauseInFullscreenGames)
            {
                fullscreenGame = _state.IsFullscreenGameActive;
                if (!fullscreenGame && SHQueryUserNotificationState(out int q) == 0 && (q == 2 || q == 3 || q == 4))
                {
                    IntPtr fg = Win32Layered.GetForegroundWindow();
                    if (fg != IntPtr.Zero && fg != Handle)
                        fullscreenGame = true;
                }
            }

            if (_sessionLocked || fullscreenGame)
            {
                LoopbackAudioAnalyzer.SetDemanded(false);
                if (_timer.Interval != 250) _timer.Interval = 250;
                return;
            }

            bool isPlaying = _state.Media.HasSession && _state.Media.IsPlaying;
            bool wantAudio = isPlaying && !batterySaver && (cfg.ShowAudioSpectrum || cfg.AudioReactiveIntensity > 0.02f);
            LoopbackAudioAnalyzer.SetDemanded(wantAudio);

            int maxFps = onBattery ? Math.Clamp(cfg.MaxFpsBattery, 15, 30) : Math.Clamp(cfg.MaxFpsAC, 24, 240);
            int targetMs = isPlaying ? Math.Max(4, 1000 / maxFps) : 120; // drop to ~8Hz when paused for 0% GPU burn
            if (_timer.Interval != targetMs) _timer.Interval = targetMs;

            double nowSec = _clock.Elapsed.TotalSeconds;
            float dt = Math.Clamp((float)(nowSec - _lastFrameSec), 0.002f, 0.033f);
            _lastFrameSec = nowSec;

            RenderAndPresent();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.Space) { WindowsSystemHooks.MediaTogglePlayPause(_state); e.Handled = true; }
            else if (e.KeyCode == Keys.Left) { WindowsSystemHooks.MediaPreviousTrack(_state); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { WindowsSystemHooks.MediaNextTrack(_state); e.Handled = true; }
            else if (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract) { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, -50); e.Handled = true; }
            else if (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add) { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, +50); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _hoverPt = e.Location;
            _studio.UpdatePointerTilt(_hoverPt, ClientSize.Width, ClientSize.Height, 9.5f);
            bool hand = _hits.CloseRect.Contains(e.Location) || _hits.SwitchMonitorRect.Contains(e.Location) ||
                        _hits.FloatToggleRect.Contains(e.Location) || _hits.OffsetMinusRect.Contains(e.Location) ||
                        _hits.OffsetPlusRect.Contains(e.Location) || _hits.PrevRect.Contains(e.Location) ||
                        _hits.PlayRect.Contains(e.Location) || _hits.NextRect.Contains(e.Location) ||
                        _hits.ScrubRect.Contains(e.Location);
            if (!hand)
            {
                for (int i = 0; i < _hits.LyricLines.Count; ++i)
                    if (_hits.LyricLines[i].Rect.Contains(e.Location)) { hand = true; break; }
            }
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverPt = new Point(-9999, -9999);
            _studio.UpdatePointerTilt(_hoverPt, ClientSize.Width, ClientSize.Height, 9.5f);
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_hits.CloseRect.Contains(e.Location)) { Close(); return; }
            if (_hits.FloatToggleRect.Contains(e.Location))
            {
                _state.Settings.LyricsStudio.FloatingEnabled = true;
                ConfigManager.SaveAtomic(_state);
                LyricsWindowManager.SyncAll(_state);
                Close();
                return;
            }
            if (_hits.SwitchMonitorRect.Contains(e.Location) && Screen.AllScreens.Length > 1)
            {
                _monitorIdx++;
                ApplyMonitorBounds();
                RenderAndPresent();
                return;
            }
            if (_hits.OffsetMinusRect.Contains(e.Location)) { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, -50); RenderAndPresent(); return; }
            if (_hits.OffsetPlusRect.Contains(e.Location)) { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, +50); RenderAndPresent(); return; }
            if (_hits.PrevRect.Contains(e.Location)) { WindowsSystemHooks.MediaPreviousTrack(_state); return; }
            if (_hits.PlayRect.Contains(e.Location)) { WindowsSystemHooks.MediaTogglePlayPause(_state); return; }
            if (_hits.NextRect.Contains(e.Location)) { WindowsSystemHooks.MediaNextTrack(_state); return; }
            if (_hits.ScrubRect.Contains(e.Location) && _state.Media.DurationSec > 0.1)
            {
                double norm = Math.Clamp((e.X - _hits.ScrubRect.X) / Math.Max(1.0, _hits.ScrubRect.Width), 0.0, 1.0);
                WindowsSystemHooks.SeekMediaPosition(_state, norm * _state.Media.DurationSec);
                return;
            }
            for (int i = 0; i < _hits.LyricLines.Count; ++i)
            {
                if (_hits.LyricLines[i].Rect.Contains(e.Location))
                {
                    WindowsSystemHooks.SeekMediaPosition(_state, _hits.LyricLines[i].SeekSec);
                    return;
                }
            }
            base.OnMouseDown(e);
        }

        private void ReleaseDib()
        {
            _mainSurf?.Dispose();
            _mainSurf = null;
            if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero)
            {
                Win32Layered.SelectObject(_memDc, _oldBmp);
                _oldBmp = IntPtr.Zero;
            }
            if (_hBmp != IntPtr.Zero)
            {
                Win32Layered.DeleteObject(_hBmp);
                _hBmp = IntPtr.Zero;
            }
            if (_memDc != IntPtr.Zero)
            {
                Win32Layered.DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            _dibBits = IntPtr.Zero;
            _frameW = 0;
            _frameH = 0;
        }

        private bool EnsureBuffers(int w, int h)
        {
            if (_mainSurf != null && _frameW == w && _frameH == h) return true;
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
                _mainSurf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), _dibBits, w * 4);
                _frameW = w;
                _frameH = h;
                return _mainSurf != null;
            }
            finally
            {
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        internal bool SaveSnapshotPng(string path, int w = 1280, int h = 720, float timeSec = 3.6f)
        {
            if (!EnsureBuffers(w, h)) return false;
            var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            _studio.RenderFrame(_mainSurf.Canvas, w, h, 0.016f, timeSec, _state,
                cfg.FullscreenLayout, isFullscreen: true, transparentCanvas: false, showToolbarChrome: true,
                _hoverPt, Screen.AllScreens.Length, 0, batterySaverActive: false, _hits, useSampleIfIdle: true);
            using SKImage snap = _mainSurf.Snapshot();
            using SKData data = snap.Encode(SKEncodedImageFormat.Png, 100);
            if (data == null) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            using var fs = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
            data.SaveTo(fs);
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            RenderAndPresent(e.Graphics);
        }

        private void RenderAndPresent(Graphics paintG = null)
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            int iw = Math.Max(1, ClientSize.Width);
            int ih = Math.Max(1, ClientSize.Height);
            if (!EnsureBuffers(iw, ih)) return;

            var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            float t = _state.Settings.ReduceMotion ? 0.0f : (float)_clock.Elapsed.TotalSeconds;
            bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
            bool batterySaver = (cfg.BatterySaverMode && onBattery) || PowerAndDisplayProfile.IsWindowsBatterySaverActive();
            float dt = Math.Clamp((float)(_clock.Elapsed.TotalSeconds - _lastFrameSec), 0.008f, 0.05f);

            _studio.RenderFrame(_mainSurf.Canvas, iw, ih, dt, t, _state,
                cfg.FullscreenLayout, isFullscreen: true, transparentCanvas: false, showToolbarChrome: true,
                _hoverPt, Screen.AllScreens.Length, _monitorIdx, batterySaver, _hits, useSampleIfIdle: false);

            if (paintG != null)
            {
                IntPtr dstDc = paintG.GetHdc();
                try { BitBlt(dstDc, 0, 0, iw, ih, _memDc, 0, 0, 0x00CC0020); }
                finally { paintG.ReleaseHdc(dstDc); }
            }
            else
            {
                IntPtr dstDc = Win32Layered.GetDC(Handle);
                if (dstDc != IntPtr.Zero)
                {
                    try { BitBlt(dstDc, 0, 0, iw, ih, _memDc, 0, 0, 0x00CC0020); }
                    finally { Win32Layered.ReleaseDC(Handle, dstDc); }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                LoopbackAudioAnalyzer.SetDemanded(false);
                _timer?.Stop();
                _timer?.Dispose();
                Win32Layered.EndHighResolutionTimer();
                ReleaseDib();
                _studio.Dispose();
                if (_instance == this) _instance = null;
                WindowsSystemHooks.RequestUiWake();
            }
            base.Dispose(disposing);
        }
    }
}
