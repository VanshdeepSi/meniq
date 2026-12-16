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
    public static class LyricsWindowManager
    {
        private static FloatingLyricsForm _floatingForm;
        private static FloatingLyricsForm _desktopForm;
        private static readonly object SyncGate = new();

        public static bool IsFloatingOpen => _floatingForm != null && !_floatingForm.IsDisposed && _floatingForm.Visible;
        public static bool IsDesktopOpen => _desktopForm != null && !_desktopForm.IsDisposed && _desktopForm.Visible;

        public static void SyncAll(GlobalAppState state)
        {
            if (state == null) return;
            lock (SyncGate)
            {
                try
                {
                    var cfg = state.Settings?.LyricsStudio ?? new LyricsStudioSettings();

                    if (cfg.FloatingEnabled)
                    {
                        if (_floatingForm == null || _floatingForm.IsDisposed)
                            _floatingForm = new FloatingLyricsForm(state, desktopLayerMode: false);
                        _floatingForm.SyncModeState();
                    }
                    else if (_floatingForm != null)
                    {
                        var oldF = _floatingForm;
                        _floatingForm = null;
                        try { oldF.Close(); oldF.Dispose(); } catch (Exception ex) { ConfigManager.LogCrash("LyricsWindowManager.CloseFloating", ex); }
                    }

                    if (cfg.DesktopLayerLyricsEnabled)
                    {
                        if (_desktopForm == null || _desktopForm.IsDisposed)
                            _desktopForm = new FloatingLyricsForm(state, desktopLayerMode: true);
                        _desktopForm.SyncModeState();
                    }
                    else if (_desktopForm != null)
                    {
                        var oldD = _desktopForm;
                        _desktopForm = null;
                        try { oldD.Close(); oldD.Dispose(); } catch (Exception ex) { ConfigManager.LogCrash("LyricsWindowManager.CloseDesktop", ex); }
                    }
                }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("LyricsWindowManager.SyncAll", ex);
                }
            }
        }

        public static void NotifyDesktopRevealed(GlobalAppState state)
        {
            lock (SyncGate)
            {
                try { _desktopForm?.WakeFromReveal(); } catch { }
                try { _floatingForm?.WakeFromReveal(); } catch { }
            }
        }

        public static void CloseAll()
        {
            lock (SyncGate)
            {
                LoopbackAudioAnalyzer.SetDemanded(false);
                if (_floatingForm != null)
                {
                    var f = _floatingForm;
                    _floatingForm = null;
                    try { f.Close(); f.Dispose(); } catch { }
                }
                if (_desktopForm != null)
                {
                    var d = _desktopForm;
                    _desktopForm = null;
                    try { d.Close(); d.Dispose(); } catch { }
                }
            }
        }
    }

    // ========================================================================
    // Floating Transparent Lyrics Canvas & Desktop WorkerW Wallpaper Layer
    //   - Floating mode: draggable, corner-resizable, click-through toggle
    //     (WS_EX_TRANSPARENT), position lock, auto-hide when paused,
    //     zero GPU/CPU while paused/locked/fullscreen game is focused.
    //   - Desktop layer mode: Progman/WorkerW hosted behind desktop icons
    //     via DesktopLayer.Attach(), click-through, survives Win+D.
    // ========================================================================
    public sealed class FloatingLyricsForm : Form
    {
        private readonly GlobalAppState _state;
        private readonly bool _desktopLayer;
        private readonly LyricsStudioRenderer _studio = new();
        private readonly LyricsRenderHitRegions _hits = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer _timer;
        private readonly SKPaint _resizeGripPaint = new() { Color = new SKColor(255, 255, 255, 130), StrokeWidth = 1.6f, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        private readonly object _frameLock = new();
        private volatile bool _syncingMode = false;
        private volatile bool _formDisposed = false;

        private IntPtr _memDc = IntPtr.Zero;
        private IntPtr _hBmp = IntPtr.Zero;
        private IntPtr _oldBmp = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private SKSurface _skSurf;
        private int _surfW, _surfH;

        private double _lastFrameSec = 0.0;
        private long _pausedSinceTicks = 0;
        private bool _sessionLocked = false;
        private bool _pointerInside = false;
        private Point _hoverPt = new(-9999, -9999);

        private bool _dragging = false;
        private bool _resizing = false;
        private Point _dragStartScreen;
        private Rectangle _dragStartBounds;

        private const int GWL_HWNDPARENT = -8;
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOPMOST = 0x00000008L;
        private const long WS_EX_LAYERED = 0x00080000L;
        private const long WS_EX_TRANSPARENT = 0x00000020L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_NOACTIVATE = 0x08000000L;
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_BOTTOM = new(1);

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        public FloatingLyricsForm(GlobalAppState state, bool desktopLayerMode, bool headLess = false)
        {
            _state = state;
            _desktopLayer = desktopLayerMode;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            var cfgInit = state?.Settings?.LyricsStudio;
            TopMost = !desktopLayerMode && !headLess && cfgInit?.WindowLayerMode == LyricsWindowLayerMode.AlwaysOnTop;
            StartPosition = FormStartPosition.Manual;

            if (!headLess)
            {
                Rectangle initRect = ComputeInitialBounds();
                Bounds = initRect;
            }

            SystemEvents.SessionSwitch += OnSessionSwitch;

            if (headLess)
            {
                _timer = new System.Windows.Forms.Timer { Interval = 1000 };
                return;
            }

            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += (_, _) => TickFrame();
            _timer.Start();
        }

        internal void WakeFromReveal()
        {
            if (_formDisposed || IsDisposed || !IsHandleCreated) return;
            if (_timer.Interval != 16) _timer.Interval = 16;
            try { BeginInvoke(new Action(TickFrame)); } catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= (int)(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                if (_desktopLayer || (_state?.Settings?.LyricsStudio?.FloatingClickThrough == true))
                    cp.ExStyle |= (int)WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) _sessionLocked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) _sessionLocked = false;
        }

        private Rectangle ComputeInitialBounds()
        {
            Rectangle mon = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? mon;
            int taskbarClearance = _state.Settings.BottomTaskbarEnabled ? Math.Max(78, mon.Bottom - wa.Bottom) : Math.Max(14, mon.Bottom - wa.Bottom);
            int safeBottom = Math.Min(wa.Bottom - 8, mon.Bottom - taskbarClearance);

            if (_desktopLayer)
            {
                int dw = Math.Clamp((int)(wa.Width * 0.56f), 560, 1120);
                int dh = 240;
                return new Rectangle(wa.Left + (wa.Width - dw) / 2, Math.Max(mon.Top + 16, safeBottom - dh - 18), dw, dh);
            }

            var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            bool isStrip = cfg.FloatingLayout == LyricsLayoutTemplate.CompactStrip;
            int fw = isStrip
                ? Math.Clamp(cfg.FloatingW, 420, Math.Max(460, mon.Width - 64))
                : Math.Clamp(cfg.FloatingW, 280, Math.Max(320, mon.Width - 24));
            int fh = isStrip
                ? Math.Clamp(Math.Min(cfg.FloatingH, 128), 86, 148)
                : Math.Clamp(cfg.FloatingH, 96, Math.Max(140, mon.Height - 24));
            int fx = cfg.FloatingX >= 0 ? Math.Clamp(cfg.FloatingX, mon.Left + 8, mon.Right - fw - 8) : mon.Left + (mon.Width - fw) / 2;
            int fy = cfg.FloatingY >= 0
                ? Math.Clamp(cfg.FloatingY, mon.Top + 8, Math.Max(mon.Top + 8, safeBottom - fh))
                : Math.Max(mon.Top + 8, safeBottom - fh - 12);
            return new Rectangle(fx, fy, fw, fh);
        }

        public void SyncModeState()
        {
            if (_formDisposed || IsDisposed) return;
            _syncingMode = true;
            bool resumeTimer = false;
            try
            {
                if (_timer != null && _timer.Enabled)
                {
                    _timer.Stop();
                    resumeTimer = true;
                }

                lock (_frameLock)
                {
                    if (_formDisposed || IsDisposed) return;
                    if (!IsHandleCreated) CreateControl();
                    if (!IsHandleCreated || !Win32Layered.IsWindow(Handle)) return;

                    var cfg = _state?.Settings?.LyricsStudio ?? new LyricsStudioSettings();
                    bool clickThrough = _desktopLayer || cfg.FloatingClickThrough;
                    long ex = Win32Layered.GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
                    long targetEx = clickThrough ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
                    if (targetEx != ex)
                        Win32Layered.SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(targetEx));

                    Rectangle targetBounds = ComputeInitialBounds();
                    LyricsWindowLayerMode layerMode = _desktopLayer ? LyricsWindowLayerMode.WallpaperLayer : cfg.WindowLayerMode;
                    if (_desktopLayer || layerMode == LyricsWindowLayerMode.WallpaperLayer)
                    {
                        TopMost = false;
                        if (Bounds != targetBounds) Bounds = targetBounds;
                        bool attached = DesktopLayer.Attach(Handle, asWallpaper: false, targetBounds: targetBounds);
                        if (!attached)
                        {
                            // Win11 24H2 fallback: strictly DesktopBehindApps, NEVER TopMost!
                            PinStrictlyBehindApps();
                        }
                    }
                    else if (layerMode == LyricsWindowLayerMode.AlwaysOnTop)
                    {
                        if (Bounds != targetBounds && !_dragging && !_resizing)
                            Bounds = targetBounds;
                        if (Win32Layered.GetParent(Handle) != IntPtr.Zero)
                            DesktopLayer.Detach(Handle);
                        Win32Layered.SetWindowLongPtr(Handle, GWL_HWNDPARENT, IntPtr.Zero);
                        TopMost = true;
                    }
                    else
                    {
                        if (Bounds != targetBounds && !_dragging && !_resizing)
                            Bounds = targetBounds;
                        if (Win32Layered.GetParent(Handle) != IntPtr.Zero)
                            DesktopLayer.Detach(Handle);
                        PinStrictlyBehindApps();
                    }

                    if (!Visible) Show();
                    if (!_desktopLayer && layerMode == LyricsWindowLayerMode.DesktopBehindApps)
                    {
                        Win32Layered.SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    }
                    RenderNowLocked();
                }
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("FloatingLyricsForm.SyncModeState", ex);
            }
            finally
            {
                _syncingMode = false;
                if (resumeTimer && _timer != null && !_formDisposed && !IsDisposed)
                    _timer.Start();
            }
        }

        private void TickFrame()
        {
            if (IsDisposed) { _timer.Stop(); return; }

            var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            bool playing = _state.Media.HasSession && _state.Media.IsPlaying;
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

            bool desktopOccluded = (_desktopLayer || cfg.WindowLayerMode != LyricsWindowLayerMode.AlwaysOnTop) &&
                                   WindowsSystemHooks.IsDesktopOccludedCached(_state);
            bool noSyncedLyrics = !_state.Media.LyricsFetching &&
                                  (_state.Media.Lyrics == null || _state.Media.Lyrics.Count == 0);
            bool hideEmptyOverlay = noSyncedLyrics && (_desktopLayer || cfg.FloatingLayout == LyricsLayoutTemplate.LyricsOnly);

            // Track paused duration for auto-hide
            if (playing)
            {
                _pausedSinceTicks = 0;
            }
            else if (_pausedSinceTicks == 0)
            {
                _pausedSinceTicks = Stopwatch.GetTimestamp();
            }

            bool hiddenByPause = cfg.HideWhenPaused && !playing && _pausedSinceTicks > 0 &&
                Stopwatch.GetElapsedTime(_pausedSinceTicks).TotalSeconds >= Math.Clamp(cfg.HidePausedDelaySec, 0.5f, 60.0f);

            if (_sessionLocked || fullscreenGame || desktopOccluded || hiddenByPause || hideEmptyOverlay || (!playing && !_state.Media.HasSession))
            {
                if (Visible) Hide();
                if (!FullscreenLyricsForm.IsOpen) LoopbackAudioAnalyzer.SetDemanded(false);
                int pauseMs = (desktopOccluded || _sessionLocked) ? 600 : 250;
                if (_timer.Interval != pauseMs) _timer.Interval = pauseMs;
                return;
            }

            if (!Visible)
            {
                if (_desktopLayer) DesktopLayer.Attach(Handle, asWallpaper: false);
                Show();
            }

            bool wantAudio = playing && !batterySaver && !_desktopLayer && !desktopOccluded &&
                             (cfg.ShowAudioSpectrum || cfg.AudioReactiveIntensity > 0.02f);
            if (!FullscreenLyricsForm.IsOpen) LoopbackAudioAnalyzer.SetDemanded(wantAudio);

            int maxFps = onBattery ? Math.Clamp(cfg.MaxFpsBattery, 15, 30) : Math.Clamp(cfg.MaxFpsAC, 24, 240);
            int targetMs = playing ? Math.Max(4, 1000 / maxFps) : 140;
            if (_timer.Interval != targetMs) _timer.Interval = targetMs;

            RenderNow();
        }

        private void ReleaseDib()
        {
            _skSurf?.Dispose();
            _skSurf = null;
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
            _surfW = 0;
            _surfH = 0;
        }

        private bool EnsureSurface(int w, int h)
        {
            if (w <= 4 || h <= 4 || w > 3840 || h > 2160) return false;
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
            finally
            {
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public void RenderNow()
        {
            if (_formDisposed || _syncingMode || IsDisposed || !IsHandleCreated || !Visible) return;
            lock (_frameLock)
            {
                if (_formDisposed || _syncingMode || IsDisposed || !IsHandleCreated || !Visible) return;
                RenderNowLocked();
            }
        }

        private void RenderNowLocked()
        {
            try
            {
                if (_formDisposed || IsDisposed || !IsHandleCreated || !Win32Layered.IsWindow(Handle) || !Visible) return;
                int w = Math.Max(40, Width);
                int h = Math.Max(40, Height);
                if (!EnsureSurface(w, h) || _skSurf == null) return;

                var cfg = _state.Settings.LyricsStudio ?? new LyricsStudioSettings();
                float nowSec = _state.Settings.ReduceMotion ? 0.0f : (float)_clock.Elapsed.TotalSeconds;
                float dt = Math.Clamp((float)(_clock.Elapsed.TotalSeconds - _lastFrameSec), 0.008f, 0.033f);
                _lastFrameSec = _clock.Elapsed.TotalSeconds;
                bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
                bool batterySaver = (cfg.BatterySaverMode && onBattery) || PowerAndDisplayProfile.IsWindowsBatterySaverActive();

                bool showChrome = !_desktopLayer && !cfg.FloatingClickThrough && (_pointerInside || _dragging || _resizing);
                LyricsLayoutTemplate layout = _desktopLayer ? LyricsLayoutTemplate.LyricsOnly : cfg.FloatingLayout;

                _studio.RenderFrame(_skSurf.Canvas, w, h, dt, nowSec, _state,
                    layout, isFullscreen: false, transparentCanvas: true, showToolbarChrome: showChrome,
                    _hoverPt, 1, 0, batterySaver, _hits, useSampleIfIdle: false);

                // Resize handle hint bottom-right when editable & hovered
                if (showChrome && !cfg.FloatingLocked)
                {
                    _skSurf.Canvas.DrawLine(w - 14, h - 6, w - 6, h - 14, _resizeGripPaint);
                    _skSurf.Canvas.DrawLine(w - 9, h - 6, w - 6, h - 9, _resizeGripPaint);
                    _skSurf.Canvas.Flush();
                }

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
                finally
                {
                    Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("FloatingLyricsForm.RenderNowLocked", ex);
            }
        }

        internal static bool SaveTestSnapshotPng(GlobalAppState state, string path, int w = 520, int h = 210)
        {
            using var form = new FloatingLyricsForm(state, desktopLayerMode: false, headLess: true);
            if (!form.EnsureSurface(w, h)) return false;
            var cfg = state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            form._studio.RenderFrame(form._skSurf.Canvas, w, h, 0.016f, 3.6f, state,
                cfg.FloatingLayout, isFullscreen: false, transparentCanvas: true, showToolbarChrome: true,
                new Point(w / 2, h / 2), 1, 0, batterySaverActive: false, form._hits, useSampleIfIdle: true);
            using SKImage snap = form._skSurf.Snapshot();
            using SKData data = snap.Encode(SKEncodedImageFormat.Png, 100);
            if (data == null) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            using var fs = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
            data.SaveTo(fs);
            return true;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _pointerInside = true;
            RenderNow();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _pointerInside = false;
            _hoverPt = new Point(-9999, -9999);
            _studio.UpdatePointerTilt(_hoverPt, Width, Height, 7.0f);
            if (!_dragging && !_resizing) RenderNow();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_desktopLayer || e.Button != MouseButtons.Left) return;
            var cfg = _state.Settings.LyricsStudio;

            if (_hits.CloseRect.Contains(e.Location))
            {
                cfg.FloatingEnabled = false;
                ConfigManager.SaveAtomic(_state);
                LyricsWindowManager.SyncAll(_state);
                return;
            }
            if (_hits.FloatToggleRect.Contains(e.Location))
            {
                FullscreenLyricsForm.Open(_state);
                return;
            }
            if (_hits.ClickThroughRect.Contains(e.Location))
            {
                cfg.FloatingClickThrough = !cfg.FloatingClickThrough;
                ConfigManager.SaveAtomic(_state);
                SyncModeState();
                return;
            }
            if (_hits.LockRect.Contains(e.Location))
            {
                cfg.FloatingLocked = !cfg.FloatingLocked;
                ConfigManager.SaveAtomic(_state);
                RenderNow();
                return;
            }
            if (_hits.OffsetMinusRect.Contains(e.Location)) { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, -100); RenderNow(); return; }
            if (_hits.OffsetPlusRect.Contains(e.Location)) { WindowsSystemHooks.NudgeTrackLyricsOffset(_state, +100); RenderNow(); return; }

            if (!cfg.FloatingLocked && e.X >= Width - 22 && e.Y >= Height - 22)
            {
                _resizing = true;
                _dragStartScreen = Cursor.Position;
                _dragStartBounds = Bounds;
                Capture = true;
                return;
            }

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

            if (!cfg.FloatingLocked)
            {
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragStartBounds = Bounds;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_desktopLayer) return;

            Point cur = Cursor.Position;
            if (_dragging)
            {
                int nx = _dragStartBounds.X + (cur.X - _dragStartScreen.X);
                int ny = _dragStartBounds.Y + (cur.Y - _dragStartScreen.Y);
                Location = new Point(nx, ny);
                _state.Settings.LyricsStudio.FloatingX = nx;
                _state.Settings.LyricsStudio.FloatingY = ny;
                RenderNow();
                return;
            }
            if (_resizing)
            {
                int nw = Math.Clamp(_dragStartBounds.Width + (cur.X - _dragStartScreen.X), 280, 1400);
                int nh = Math.Clamp(_dragStartBounds.Height + (cur.Y - _dragStartScreen.Y), 96, 860);
                Size = new Size(nw, nh);
                _state.Settings.LyricsStudio.FloatingW = nw;
                _state.Settings.LyricsStudio.FloatingH = nh;
                RenderNow();
                return;
            }

            _hoverPt = e.Location;
            _studio.UpdatePointerTilt(_hoverPt, Width, Height, 7.0f);
            bool resizeCorner = !_state.Settings.LyricsStudio.FloatingLocked && e.X >= Width - 22 && e.Y >= Height - 22;
            bool hand = _hits.CloseRect.Contains(e.Location) || _hits.FloatToggleRect.Contains(e.Location) ||
                        _hits.ClickThroughRect.Contains(e.Location) || _hits.LockRect.Contains(e.Location) ||
                        _hits.OffsetMinusRect.Contains(e.Location) || _hits.OffsetPlusRect.Contains(e.Location) ||
                        _hits.ScrubRect.Contains(e.Location);
            Cursor = resizeCorner ? Cursors.SizeNWSE : (hand ? Cursors.Hand : Cursors.Default);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging || _resizing)
            {
                _dragging = false;
                _resizing = false;
                Capture = false;
                ConfigManager.SaveAtomic(_state);
            }
        }

        private void PinStrictlyBehindApps()
        {
            TopMost = false;
            long ex = Win32Layered.GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOPMOST) != 0)
            {
                Win32Layered.SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex & ~WS_EX_TOPMOST));
            }
            if (Win32Layered.GetWindowLongPtr(Handle, GWL_HWNDPARENT) != IntPtr.Zero)
            {
                Win32Layered.SetWindowLongPtr(Handle, GWL_HWNDPARENT, IntPtr.Zero);
            }
            Win32Layered.SetWindowPos(Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_WINDOWPOSCHANGING && !_desktopLayer &&
                (_state?.Settings?.LyricsStudio?.WindowLayerMode ?? LyricsWindowLayerMode.DesktopBehindApps) == LyricsWindowLayerMode.DesktopBehindApps)
            {
                try
                {
                    var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
                    if ((wp.flags & SWP_NOZORDER) == 0 && wp.hwndInsertAfter != HWND_BOTTOM)
                    {
                        wp.hwndInsertAfter = HWND_BOTTOM;
                        Marshal.StructureToPtr(wp, m.LParam, false);
                    }
                }
                catch { }
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _formDisposed = true;
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                if (!FullscreenLyricsForm.IsOpen && !LyricsWindowManager.IsFloatingOpen)
                    LoopbackAudioAnalyzer.SetDemanded(false);
                _timer?.Stop();
                _timer?.Dispose();
                lock (_frameLock)
                {
                    if (_desktopLayer && IsHandleCreated && Win32Layered.IsWindow(Handle))
                        DesktopLayer.Detach(Handle);
                    ReleaseDib();
                    _resizeGripPaint.Dispose();
                    _studio.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
