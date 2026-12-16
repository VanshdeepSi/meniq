using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;

namespace OpenPixel.UI
{
    // ========================================================================
    // Desktop widget surface.
    //
    // One window per widget, parented to the desktop layer (WorkerW) so it
    // stays under normal windows and survives Show Desktop. Each WidgetType has
    // its own renderer - no shared "PC stats" fallback - and the interactive
    // ones register hit regions instead of guessing from mouse coordinates.
    // ========================================================================
    public sealed class DesktopWidgetForm : Form
    {
        private readonly GlobalAppState _state;
        private readonly LiquidGlassRenderer _renderer;
        private readonly bool _ownsRenderer = true;
        private readonly System.Windows.Forms.Timer _analogSweepTimer;
        private readonly float[] _netHist = new float[24];
        private int _quoteIndex = Math.Abs(DateTime.Today.DayOfYear);
        private static readonly string[] CuratedQuotes =
        {
            "Simplicity is the ultimate sophistication.",
            "Focus on the signal, ignore the noise.",
            "Small daily progress builds extraordinary results.",
            "Make it work, make it right, make it fast.",
            "Stay hungry. Stay foolish.",
            "Design is not just what it looks like — it is how it works.",
            "Your attention is your most valuable currency.",
            "Ship clean, iterate fast, keep raising the bar."
        };
        private readonly bool _previewOnly;
        public WidgetType WidgetType { get; }
        public int StyleMode { get; set; } = 0; // 0 glass, 1 dark, 2 light, 3 text only
        public Color CustomAccent { get; set; } = Color.FromArgb(255, 239, 237, 232);
        // 0 = follow Settings global widget color; non-zero = per-widget color set via right-click "Choose colour..."
        public int CustomColorArgb { get; set; } = 0;
        public int OpacityPercent { get; set; } = 100;
        public float GlassBlurOverride { get; set; } = -1.0f;
        public float CornerRadiusDip { get; set; } = 22.0f;
        public int ScalePercent { get; private set; } = 100;
        public string InstanceId { get; set; } = "";
        public string Archetype { get; set; } = "";
        public string CustomFontFamily { get; set; } = "";
        public string CustomAlign { get; set; } = "left";
        public string CustomLabel { get; set; } = "";
        public string CustomAccentHex { get; set; } = "";
        public string SizeClass { get; set; } = "medium";
        public List<int> StackTypes { get; set; } = new();
        public int ActiveStackIndex { get; set; } = 0;
        public int ExplicitBaseWidth { get; set; } = 0;
        public int ExplicitBaseHeight { get; set; } = 0;

        private float _stackAnimOffset = 0.0f;
        private System.Windows.Forms.Timer _stackAnimTimer;

        public void ApplyArchetypeMetadata(WidgetPinRecord rec)
        {
            if (rec == null) return;
            if (!string.IsNullOrWhiteSpace(rec.InstanceId)) InstanceId = rec.InstanceId;
            else if (string.IsNullOrWhiteSpace(InstanceId)) InstanceId = Guid.NewGuid().ToString("N").Substring(0, 8);
            Archetype = rec.Archetype ?? "";
            CustomFontFamily = rec.FontFamily ?? "";
            CustomAlign = string.IsNullOrWhiteSpace(rec.Align) ? "left" : rec.Align.Trim().ToLowerInvariant();
            CustomLabel = rec.Label ?? "";
            CustomAccentHex = rec.AccentHex ?? "";
            SizeClass = string.IsNullOrWhiteSpace(rec.SizeClass) ? "medium" : rec.SizeClass.Trim().ToLowerInvariant();
            if (rec.StackTypes != null && rec.StackTypes.Count > 0)
            {
                StackTypes = new List<int>(rec.StackTypes);
                ActiveStackIndex = Math.Clamp(rec.ActiveStackIndex, 0, Math.Max(0, StackTypes.Count - 1));
            }
            else if (WidgetType == WidgetType.IosSmartStack && StackTypes.Count == 0)
            {
                StackTypes = new List<int>(_state?.Settings?.DefaultSmartStackTypes ?? new List<int> { 26, 27, 28, 29 });
                ActiveStackIndex = 0;
            }

            Rectangle wa = Screen.FromPoint(new Point(rec.X, rec.Y)).WorkingArea;
            if (wa.Width <= 0) wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

            if (rec.NormW > 0.01)
                ExplicitBaseWidth = Math.Clamp((int)Math.Round(rec.NormW * wa.Width), 116, Math.Min(920, wa.Width - 20));
            else if ((int)WidgetType >= 24)
                ExplicitBaseWidth = SizeClass == "small" ? 176 : (SizeClass == "large" ? 364 : DefaultArchetypeWidth(Archetype) > 0 ? DefaultArchetypeWidth(Archetype) : 364);
            else
                ExplicitBaseWidth = DefaultArchetypeWidth(Archetype);

            if (rec.NormH > 0.01)
                ExplicitBaseHeight = Math.Clamp((int)Math.Round(rec.NormH * wa.Height), 52, Math.Min(640, wa.Height - 20));
            else if ((int)WidgetType >= 24)
                ExplicitBaseHeight = SizeClass == "large" ? 364 : (DefaultArchetypeHeight(Archetype) > 0 ? DefaultArchetypeHeight(Archetype) : 176);
            else
                ExplicitBaseHeight = DefaultArchetypeHeight(Archetype);
        }

        private static int DefaultArchetypeWidth(string arch) => (arch ?? "").Trim().ToLowerInvariant() switch
        {
            "giant-hero-serif" => 440,
            "vertical-stacked-neon" => 152,
            "split-poster-condensed" => 310,
            "orbital-ring-minimal" => 260,
            "pitwall-telemetry-hud" => 316,
            "broadcast-scoreboard" => 296,
            "bottom-left-editorial" => 340,
            "minimal-bar-clock" => 380,
            "astronomy-moon" => 250,
            "matchday-badge" => 240,
            "accent-stripe" => 240,
            "ios-battery-rings" => 176,
            "ios-activity-rings" => 176,
            "ios-calendar-countdown" => 176,
            "ios-photos-memory" => 176,
            "ios-smart-stack" => 364,
            "ios-weather-sky" => 364,
            "ios-world-clock" => 364,
            "ios-now-playing" => 364,
            _ => 0
        };

        private static int DefaultArchetypeHeight(string arch) => (arch ?? "").Trim().ToLowerInvariant() switch
        {
            "giant-hero-serif" => 154,
            "vertical-stacked-neon" => 248,
            "split-poster-condensed" => 156,
            "orbital-ring-minimal" => 148,
            "pitwall-telemetry-hud" => 136,
            "broadcast-scoreboard" => 116,
            "bottom-left-editorial" => 148,
            "minimal-bar-clock" => 70,
            "astronomy-moon" => 104,
            "matchday-badge" => 96,
            "accent-stripe" => 96,
            "ios-battery-rings" or "ios-smart-stack" or "ios-weather-sky" or "ios-activity-rings"
                or "ios-calendar-countdown" or "ios-world-clock" or "ios-photos-memory" or "ios-now-playing" => 176,
            _ => 0
        };

        private bool _isDragging;
        private bool _isResizing;
        private bool _pointerInside;
        private Point _resizeStartCursor;
        private int _resizeStartScale;
        private float _hoverX = -9999.0f;
        private float _hoverY = -9999.0f;
        private int _dragOffsetX;
        private int _dragOffsetY;
        private int _screenX;
        private int _screenY;
        private bool _layerAttached;
        private int _layerOriginX;
        private int _layerOriginY;

        private Bitmap _photo;
        private string _photoPath = "";
        private long _photoScanMs;
        private List<string> _photoFiles = new();
        private int _photoIndex;

        private static readonly object BatterySync = new();
        private static List<BatteryReading> _batteries = new();
        private static long _batteryScanMs;
        private static bool _batteryScanInFlight;

        private readonly float[] _sparkCpu = new float[TelemetryHistory.Capacity];
        private readonly float[] _sparkGpu = new float[TelemetryHistory.Capacity];
        private readonly float[] _sparkRam = new float[TelemetryHistory.Capacity];
        private readonly float[] _sparkDown = new float[TelemetryHistory.Capacity];
        private readonly float[] _sparkUp = new float[TelemetryHistory.Capacity];

        private sealed class BatteryReading
        {
            public string Name = "Battery";
            public int Percent;
            public bool Charging;
            public bool HasPercent;
        }

        public DesktopWidgetForm(GlobalAppState state, WidgetType type, int x, int y,
            bool previewOnly = false, LiquidGlassRenderer previewTarget = null)
        {
            _state = state;
            _previewOnly = previewOnly;
            WidgetType = type;
            // Settings previews share the Settings surface directly: no hidden
            // renderer and no per-frame swap. The host owns that renderer.
            if (previewOnly && previewTarget != null)
            {
                _renderer = previewTarget;
                _ownsRenderer = false;
            }
            else
            {
                _renderer = new LiquidGlassRenderer();
            }
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            _screenX = x;
            _screenY = y;
            Bounds = new Rectangle(x, y, BaseWidth(type), BaseHeight(type));
            if (type == WidgetType.DayClock || type == WidgetType.AnalogClock || type == WidgetType.PlainWeather || type == WidgetType.MinimalClock)
                StyleMode = 3; // Float directly on wallpaper with zero box/clutter
            CustomAccent = Color.FromArgb(_state.Settings.DayClockAccentColorArgb);
            if (!previewOnly) UpdateStockWidget();
            if (!previewOnly && (type == WidgetType.AnalogClock || type == WidgetType.VinylPlayer ||
                type == WidgetType.IosWorldClock || type == WidgetType.IosNowPlaying || type == WidgetType.IosSmartStack))
            {
                bool isAudioEqualizer = type == WidgetType.IosNowPlaying || type == WidgetType.VinylPlayer;
                bool isClockSweep = type == WidgetType.AnalogClock || type == WidgetType.IosWorldClock || type == WidgetType.IosSmartStack;
                _analogSweepTimer = new System.Windows.Forms.Timer { Interval = 65 };
                _analogSweepTimer.Tick += (_, _) =>
                {
                    if (IsDisposed || !Visible) return;
                    if (WindowsSystemHooks.IsDesktopOccludedCached(_state))
                    {
                        if (_analogSweepTimer.Interval != 600) _analogSweepTimer.Interval = 600;
                        return;
                    }
                    bool onBat = PowerAndDisplayProfile.IsBatteryLowPowerActive(_state);
                    int targetInt = onBat ? 1000 : 65;
                    if (_analogSweepTimer.Interval != targetInt) _analogSweepTimer.Interval = targetInt;

                    if (type == WidgetType.IosSmartStack)
                    {
                        int activeInner = (StackTypes.Count > 0 && ActiveStackIndex >= 0 && ActiveStackIndex < StackTypes.Count) ? StackTypes[ActiveStackIndex] : 26;
                        bool innerNeedsTick = activeInner == (int)WidgetType.IosWorldClock || (activeInner == (int)WidgetType.IosNowPlaying && _state.Media.IsPlaying);
                        if (!innerNeedsTick) return;
                    }
                    else if (isAudioEqualizer && !_state.Media.IsPlaying)
                    {
                        return;
                    }
                    else if (isClockSweep && onBat && DateTime.UtcNow.Millisecond < 900 && _analogSweepTimer.Interval < 500)
                    {
                        return;
                    }
                    RenderNow();
                };
                _analogSweepTimer.Start();
            }
        }

        private static int BaseWidth(WidgetType t) => t switch
        {
            WidgetType.DayClock => 560,
            WidgetType.AnalogClock => 200,
            WidgetType.Calendar => 282,
            WidgetType.TodoList => 248,
            WidgetType.Photos => 264,
            WidgetType.PcStats => 282,
            WidgetType.StockPrices => 250,
            WidgetType.NowPlaying => 324,
            WidgetType.FlipClock => 264,
            WidgetType.NetSpeed => 246,
            WidgetType.Countdown => 236,
            WidgetType.DailyQuote => 286,
            WidgetType.OnlineFriends => 296,
            WidgetType.MinimalClock => 260,
            WidgetType.VinylPlayer => 292,
            WidgetType.AlbumCard => 196,
            WidgetType.LyricsCard => 272,
            WidgetType.Batteries => 244,
            WidgetType.FocusTimer => 282,
            WidgetType.CustomTile => 228,
            WidgetType.Clock => 214,
            WidgetType.WorldClock => 224,
            WidgetType.IosBatteryRings => 176,
            WidgetType.IosSmartStack => 364,
            WidgetType.IosWeatherSky => 364,
            WidgetType.IosActivityRings => 176,
            WidgetType.IosCalendarCountdown => 176,
            WidgetType.IosWorldClock => 364,
            WidgetType.IosPhotosMemory => 176,
            WidgetType.IosNowPlaying => 364,
            _ => 214
        };

        private static int BaseHeight(WidgetType t) => t switch
        {
            WidgetType.DayClock => 240,
            WidgetType.AnalogClock => 200,
            WidgetType.Calendar => 113,
            WidgetType.TodoList => 178,
            WidgetType.Photos => 178,
            WidgetType.PcStats => 148,
            WidgetType.StockPrices => 152,
            WidgetType.NowPlaying => 112,
            WidgetType.FlipClock => 118,
            WidgetType.NetSpeed => 116,
            WidgetType.Countdown => 112,
            WidgetType.DailyQuote => 114,
            WidgetType.OnlineFriends => 196,
            WidgetType.MinimalClock => 116,
            WidgetType.VinylPlayer => 116,
            WidgetType.AlbumCard => 196,
            WidgetType.LyricsCard => 312,
            WidgetType.Batteries => 148,
            WidgetType.FocusTimer => 113,
            WidgetType.CustomTile => 122,
            WidgetType.Clock => 116,
            WidgetType.WorldClock => 122,
            WidgetType.IosBatteryRings or WidgetType.IosSmartStack or WidgetType.IosWeatherSky
                or WidgetType.IosActivityRings or WidgetType.IosCalendarCountdown or WidgetType.IosWorldClock
                or WidgetType.IosPhotosMemory or WidgetType.IosNowPlaying => 176,
            _ => 122
        };

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // LAYERED | TOOLWINDOW | NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_previewOnly) return;
            WindowsSystemHooks.RegisterOwnedWindow(Handle);
            TryAttachToDesktopLayer();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (!_previewOnly) WindowsSystemHooks.UnregisterOwnedWindow(Handle);
            base.OnHandleDestroyed(e);
        }

        // WinForms re-applies its own window style after OnHandleCreated, which
        // resets the child parenting. Re-attach once the form is fully shown and
        // schedule an automatic glass settle repaint so blur/glass loads immediately
        // without requiring the user to hover over the widget.
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            AttachAndRender();
            var settle = new System.Windows.Forms.Timer { Interval = 95 };
            int passes = 0;
            settle.Tick += (_, _) =>
            {
                if (IsDisposed || !IsHandleCreated) { settle.Stop(); settle.Dispose(); return; }
                RenderNow();
                if (++passes >= 2) { settle.Stop(); settle.Dispose(); }
            };
            settle.Start();
        }

        private string _lastRefreshKey = "";

        public void ForceRenderNow()
        {
            _lastRefreshKey = "";
            RenderNow();
        }

        public int ScreenX => _screenX;
        public int ScreenY => _screenY;

        public void MoveAndScale(int x, int y, int scalePercent)
        {
            _screenX = x;
            _screenY = y;
            if (scalePercent >= 50 && scalePercent <= 200 && scalePercent != ScalePercent)
                ApplyScale(scalePercent, keepTopLeft: true);
            else
                PositionWindow();
            ForceRenderNow();
        }

        // The 1 Hz tick used to repaint every widget (and re-capture the glass)
        // even when nothing visible changed. Widgets that only show minutes are
        // repainted once a minute; live gauges and media widgets update every second.
        public void RefreshIfStale()
        {
            if (!_previewOnly && WindowsSystemHooks.IsDesktopOccludedCached(_state)) return;
            string minute = DateTime.Now.ToString("yyyyMMddHHmm");
            var st = _state.Settings;
            string look = $"{(int)st.Theme}:{(int)st.CardBackground}:{(int)st.GlassBlurRadius}:{st.FontIndex}:{st.AccentColorArgb}:{st.DayClockAccentColorArgb}:{st.TextScale:0.00}:{st.WeatherTempC}:{st.WeatherCondition}:{st.WeatherCity}";
            string mediaKey = $"{_state.Media.HasSession}:{_state.Media.IsPlaying}:{_state.Media.Title}:{(int)_state.Media.PositionSec}";
            string key = WidgetType switch
            {
                WidgetType.FocusTimer or WidgetType.PcStats or WidgetType.Batteries
                    => minute + ":" + DateTime.Now.Second + ":" + look,
                WidgetType.NowPlaying or WidgetType.DayClock
                    => minute + ":" + look + ":" + mediaKey,
                _ => minute + ":" + look
            };
            if (key == _lastRefreshKey) return;
            _lastRefreshKey = key;
            RenderNow();
        }

        public void AttachAndRender()
        {
            if (IsDisposed || !IsHandleCreated) return;
            TryAttachToDesktopLayer();
            PositionWindow();
            RenderNow();
        }

        // WorkerW can move to (0,0) on every shell build we target; if it does
        // not, staying top-level at HWND_BOTTOM is safer than mis-parenting and
        // jumping the widget across the screen.
        private void TryAttachToDesktopLayer()
        {
            if (IsDisposed || !IsHandleCreated) return;
            _layerOriginX = 0;
            _layerOriginY = 0;
            _layerAttached = DesktopLayer.Attach(Handle, asWallpaper: false);
            PositionWindow();
        }

        // _screenX/_screenY are authoritative. WinForms raises LocationChanged while
        // it re-parents/resets styles during Show, and copying those transient values
        // poisoned the position (widgets ended up off-screen). Dragging updates the
        // screen coordinates explicitly instead.

        public void MoveToDisplay(int displayIndex)
        {
            Screen[] screens = Screen.AllScreens;
            if (screens.Length == 0) return;
            int idx = Math.Clamp(displayIndex, 0, screens.Length - 1);
            Rectangle work = screens[idx].WorkingArea;
            _screenX = work.Left + Math.Max(16, (work.Width - Width) / 2);
            _screenY = work.Top + Math.Max(24, (work.Height - Height) / 3);
            PositionWindow();
            RenderNow();
            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
            ConfigManager.SaveAtomic(_state);
        }

        public void ApplyScale(int percent, bool keepTopLeft = false)
        {
            ScalePercent = Math.Clamp(percent, 60, 200);
            float k = ScalePercent / 100.0f;
            int cx = _screenX + Width / 2;
            int cy = _screenY + Height / 2;
            int baseW = ExplicitBaseWidth > 0 ? ExplicitBaseWidth : BaseWidth(WidgetType);
            int baseH = ExplicitBaseHeight > 0 ? ExplicitBaseHeight : BaseHeight(WidgetType);
            int w = Math.Max(110, (int)MathF.Round(baseW * k));
            int h = Math.Max(48, (int)MathF.Round(baseH * k));
            Width = w;
            Height = h;
            if (!keepTopLeft)
            {
                _screenX = cx - w / 2;
                _screenY = cy - h / 2;
            }
            PositionWindow();
            RenderNow();
            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
        }

        private void PositionWindow()
        {
            if (_previewOnly || IsDisposed || !IsHandleCreated) return;
            Point at = PresentPoint();
            Win32Layered.SetWindowPos(Handle, new IntPtr(1), at.X, at.Y, Width, Height, 0x0010 | 0x0001);
        }

        // A layered child of WorkerW positions itself in the parent's client area,
        // not in screen coordinates. Using screen coordinates here drew every
        // attached widget off its intended spot (or off-screen entirely).
        private Point PresentPoint()
        {
            return new Point(_screenX, _screenY);
        }

        public bool SavePreview(string path) => _renderer.SaveSurfacePng(path);

        // Draws the real desktop-widget content (the same routines RenderNow uses)
        // into another renderer, scaled into a selection-card preview rectangle.
        // One instance can draw every widget type, so Settings keeps a single
        // guarded preview renderer instead of one hidden form per card.
        //
        // Any exception is contained here and reported as false: a broken widget
        // preview must never abort the Settings frame.
        public bool DrawPreviewTo(WidgetType type, RectangleF dest, string archetype = "", string sizeClass = "medium")
        {
            if (IsDisposed || _renderer?.G == null || dest.Width <= 4 || dest.Height <= 4) return false;

            Archetype = archetype ?? "";
            SizeClass = string.IsNullOrWhiteSpace(sizeClass) ? "medium" : sizeClass;
            int aw = DefaultArchetypeWidth(Archetype);
            int ah = DefaultArchetypeHeight(Archetype);
            int baseW = aw > 0 ? aw : ((int)type >= 24 ? (SizeClass == "small" ? 176 : 364) : BaseWidth(type));
            int baseH = ah > 0 ? ah : ((int)type >= 24 ? (SizeClass == "large" ? 364 : 176) : BaseHeight(type));
            if (Width != baseW || Height != baseH)
            {
                Width = baseW;
                Height = baseH;
            }

            Graphics g = null;
            GraphicsState saved = null;
            try
            {
                g = _renderer.G;
                saved = g.Save();

                float k = Math.Min(dest.Width / baseW, dest.Height / baseH);
                float drawW = baseW * k, drawH = baseH * k;
                float dx = dest.X + (dest.Width - drawW) * 0.5f;
                float dy = dest.Y + (dest.Height - drawH) * 0.5f;

                // The selection cards are always dark, so a light app theme would draw
                // dark ink on a dark card. Preview against the shared dark widget palette.
                ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
                if (theme.IsLight) theme = ThemeSpec.Get(SurfaceTheme.Black);

                Color pickerCol = Color.FromArgb(_state.Settings.DayClockAccentColorArgb);
                bool hasCustomWidgetColor = pickerCol.A >= 30 && pickerCol.ToArgb() != Color.White.ToArgb();
                Color ink = hasCustomWidgetColor || type == WidgetType.DayClock ? pickerCol : theme.TextPrimary;
                Color muted = theme.TextMuted;
                Color faint = theme.TextFaint;
                Color accent = hasCustomWidgetColor
                    ? pickerCol
                    : (_state.Settings.AccentColorArgb != 0 ? Color.FromArgb(_state.Settings.AccentColorArgb) : theme.Accent);

                g.TranslateTransform(dx, dy);
                g.ScaleTransform(k, k);

                var card = new RectangleF(1, 1, baseW - 2, baseH - 2);
                using GraphicsPath clip = RoundedPath(card, 18.0f);
                // Intersect, never replace: the Settings scroll viewport clip must
                // survive so a scrolled card cannot paint above the widget pane.
                g.SetClip(clip, CombineMode.Intersect);

                // The pinned widget's dark glass card, at the same proportions as the
                // window the user sees on the desktop.
                _renderer.FillRoundedRect(card, 18.0f, Color.FromArgb(246, 17, 17, 20));
                using (var sheen = new LinearGradientBrush(
                    new RectangleF(card.X, card.Y, card.Width, card.Height * 0.55f),
                    Color.FromArgb(24, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90.0f))
                {
                    g.FillRectangle(sheen, card);
                }
                using (var rim = new Pen(Color.FromArgb(60, 255, 255, 255), 1.3f))
                    g.DrawPath(rim, clip);

                DateTime now = DateTime.Now;
                switch (type)
                {
                    case WidgetType.DayClock:
                        if (!string.IsNullOrWhiteSpace(Archetype)) DrawArchetypeClock(now, ink, muted, accent);
                        else DrawDayClock(now, ink, muted, faint);
                        break;
                    case WidgetType.AnalogClock: DrawAnalogClock(now, ink, muted, accent); break;
                    case WidgetType.Clock: DrawClock(now, ink, muted); break;
                    case WidgetType.WorldClock: DrawWorldClock(now, ink, muted); break;
                    case WidgetType.MinimalWeather:
                    case WidgetType.PlainWeather: DrawWeather(now, ink, muted); break;
                    case WidgetType.Calendar: DrawCalendar(now, ink, muted, faint, accent); break;
                    case WidgetType.TodoList: DrawTodo(ink, muted, faint, accent); break;
                    case WidgetType.Photos: DrawPhotos(ink, muted, accent); break;
                    case WidgetType.Batteries: DrawBatteries(ink, muted, faint, accent); break;
                    case WidgetType.FocusTimer: DrawFocusTimer(ink, muted, accent); break;
                    case WidgetType.PcStats: DrawPcStats(ink, muted, faint); break;
                    case WidgetType.StockPrices: DrawStocks(ink, muted, faint, accent); break;
                    case WidgetType.NowPlaying: DrawNowPlaying(ink, muted, accent); break;
                    case WidgetType.MinimalClock:
                        if (!string.IsNullOrWhiteSpace(Archetype)) DrawArchetypeClock(now, ink, muted, accent);
                        else DrawMinimalClock(now, ink, muted);
                        break;
                    case WidgetType.VinylPlayer: DrawVinylPlayer(ink, muted, accent); break;
                    case WidgetType.AlbumCard: DrawAlbumCard(ink, muted, accent); break;
                    case WidgetType.LyricsCard: DrawLyricsCard(ink, muted, accent); break;
                    case WidgetType.FlipClock: DrawFlipClock(now, ink, muted, accent); break;
                    case WidgetType.NetSpeed: DrawNetSpeed(ink, muted, accent); break;
                    case WidgetType.Countdown: DrawCountdown(now, ink, muted, accent); break;
                    case WidgetType.DailyQuote: DrawDailyQuote(ink, muted, accent); break;
                    case WidgetType.OnlineFriends: DrawOnlineFriends(ink, muted, faint, accent); break;
                    case WidgetType.CustomTile: DrawCustomTile(ink, muted, faint, accent); break;
                    case WidgetType.IosBatteryRings: DrawIosBatteryRings(card, ink, muted, faint, accent); break;
                    case WidgetType.IosSmartStack: DrawIosSmartStack(card, now, ink, muted, faint, accent); break;
                    case WidgetType.IosWeatherSky: DrawIosWeatherSky(card, now, ink, muted, accent); break;
                    case WidgetType.IosActivityRings: DrawIosActivityRings(card, ink, muted, accent); break;
                    case WidgetType.IosCalendarCountdown: DrawIosCalendarCountdown(card, now, ink, muted, accent); break;
                    case WidgetType.IosWorldClock: DrawIosWorldClock(card, now, ink, muted, accent); break;
                    case WidgetType.IosPhotosMemory: DrawIosPhotosMemory(card, ink, muted, accent); break;
                    case WidgetType.IosNowPlaying: DrawIosNowPlaying(card, ink, muted, accent); break;
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (saved != null && g != null)
                {
                    try { g.Restore(saved); } catch { }
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        protected override void WndProc(ref Message m)
        {
            try
            {
                const int WM_WINDOWPOSCHANGING = 0x0046;
                const int WM_DISPLAYCHANGE = 0x007E;
                const int WM_SETTINGCHANGE = 0x001A;
                if (m.Msg == WM_WINDOWPOSCHANGING && !_isDragging && m.LParam != IntPtr.Zero)
                {
                    var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
                    wp.hwndInsertAfter = new IntPtr(1); // HWND_BOTTOM: stay under active windows
                    wp.flags &= ~0x0004u; // Clear SWP_NOZORDER so bottom placement holds
                    Marshal.StructureToPtr(wp, m.LParam, false);
                }
                if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_SETTINGCHANGE)
                {
                    // A monitor change, wallpaper change, or Explorer restart invalidates the layer
                    // host and cached wallpaper glass; invalidate cache, re-host, and repaint.
                    DesktopLayer.Reset();
                    _layerAttached = false;
                    SkiaLiquidGlass.InvalidateWallpaperCache();
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) return;
                        TryAttachToDesktopLayer();
                        PositionWindow();
                        AuxiliaryWindows.SyncWallpaperChangeIfNeeded(_state, force: true);
                        ForceRenderNow();

                        // Second pass 350ms later in case Windows finishes writing TranscodedWallpaper asynchronously
                        var settle = new System.Windows.Forms.Timer { Interval = 350 };
                        settle.Tick += (_, _) =>
                        {
                            settle.Stop();
                            settle.Dispose();
                            if (IsDisposed || !IsHandleCreated) return;
                            SkiaLiquidGlass.InvalidateWallpaperCache();
                            ForceRenderNow();
                        };
                        settle.Start();
                    }));
                }
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("DesktopWidgetForm.WndProc", ex);
            }
            base.WndProc(ref m);
        }

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            // Desktop widgets sample the wallpaper directly via RenderWidgetGlass, so they never need
            // WDA_EXCLUDEFROMCAPTURE and stay visible in Snipping Tool (unless HideFromScreenshots is on).
            Win32Layered.SetWindowDisplayAffinity(
                Handle,
                _state.Settings.HideFromScreenshots ? Win32Layered.WDA_EXCLUDEFROMCAPTURE : Win32Layered.WDA_NONE);
            PositionWindow();

            try
            {
                if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
                _renderer.ClearHitRegions();

                ThemeSpec globalTheme = ThemeSpec.Get(_state.Settings.Theme);
                var box = new RectangleF(2, 2, Width - 4, Height - 4);
                bool noBackground = StyleMode == 3;
                bool isLightSurface = StyleMode == 2 || (StyleMode == 0 && globalTheme.IsLight);
                bool useGlass = StyleMode == 0 && !isLightSurface;
                bool drewGlass = false;
                if (noBackground)
                {
                    // Tighten the invisible 1/255 alpha hit-box on DayClock to match only visible rows
                    // so empty space below it doesn't block clicks on overlapping widgets underneath!
                    RectangleF hitBox = box;
                    if (WidgetType == WidgetType.DayClock && string.IsNullOrWhiteSpace(Archetype))
                    {
                        var ds = _state.Settings;
                        float dk = ScalePercent / 100.0f;
                        float usedH = 26.0f * dk;
                        if (ds.DayClockShowWeekday) usedH += 68.0f * dk;
                        if (ds.DayClockShowDate) usedH += 30.0f * dk;
                        if (ds.DayClockShowTime) usedH += 28.0f * dk;
                        if (ds.DayClockShowNowPlaying && _state.Media.HasSession) usedH += 94.0f * dk;
                        if (ds.DayClockShowWeather || ds.DayClockShowRecycleBin) usedH = box.Height;
                        hitBox = new RectangleF(box.X, box.Y, box.Width, Math.Clamp(usedH, 48.0f * dk, box.Height));
                    }
                    _renderer.FillRoundedRect(hitBox, 18.0f, Color.FromArgb(1, 0, 0, 0));
                    if (_state.WidgetsEditMode && _pointerInside && !_state.Settings.LockDesktopWidgets)
                    {
                        _renderer.FillRoundedRect(hitBox, 18.0f, Color.FromArgb(14, 255, 255, 255));
                        _renderer.DrawRoundedRect(hitBox, 18.0f, Color.FromArgb(150, globalTheme.Accent.R, globalTheme.Accent.G, globalTheme.Accent.B), 1.5f);
                    }
                }
                else
                {
                    float cardR = Math.Clamp(CornerRadiusDip, 4.0f, 36.0f);
                    float effBlur = GlassBlurOverride >= 0.0f ? Math.Clamp(GlassBlurOverride, 0.0f, 40.0f) : _state.Settings.GlassBlurRadius;
                    using GraphicsPath clipPath = RoundedPath(box, cardR);
                    GraphicsState prevClipState = _renderer.G.Save();
                    _renderer.G.SetClip(clipPath, CombineMode.Replace);
                    if ((WidgetType == WidgetType.NowPlaying || WidgetType == WidgetType.IosNowPlaying) && StyleMode == 0 &&
                        _state.Settings.CardBackground == CardBackgroundMode.AlbumColours && _state.Media.HasSession)
                    {
                        float tSec = (float)(Environment.TickCount64 / 1000.0);
                        _renderer.RenderAlbumBackdrop(_state.Media, 2, 2, Width - 4, Height - 4, 0.96f, tSec, expandedRibbed: true);
                        drewGlass = true;
                    }
                    else if (useGlass)
                    {
                        drewGlass = _renderer.RenderWidgetGlassBackdrop(
                            new Rectangle(_screenX, _screenY, Width, Height),
                            2, 2, Width - 4, Height - 4, effBlur,
                            cornerSheen: 0.85f);
                        if (drewGlass && !isLightSurface)
                        {
                            _renderer.ApplyAdaptiveGlassLegibilityScrim(box, cardR, _state.Settings.Theme, minAlpha: 28, maxAlpha: 168);
                        }
                    }
                    if (!drewGlass)
                    {
                        Color bg = StyleMode == 2 ? Color.FromArgb(245, 247, 247, 245)
                                 : StyleMode == 1 ? Color.FromArgb(242, 11, 11, 12)
                                 : globalTheme.Fill;
                        _renderer.FillRoundedRect(box, cardR, bg);
                    }
                    _renderer.G.Restore(prevClipState);
                    // Crisp diagonal glass rim shine matching OpenPixel widgets
                    Color rimTop = isLightSurface ? Color.FromArgb(56, 12, 12, 14) : Color.FromArgb(useGlass ? 92 : 64, 255, 255, 255);
                    Color rimBot = isLightSurface ? Color.FromArgb(20, 12, 12, 14) : Color.FromArgb(useGlass ? 32 : 20, 255, 255, 255);
                    using var rimGrad = new LinearGradientBrush(box, rimTop, rimBot, 45.0f);
                    using var rimPen = new Pen(rimGrad, 1.15f);
                    _renderer.G.DrawPath(rimPen, clipPath);
                }

                bool hasPerWidgetColor = CustomColorArgb != 0;
                Color pickerCol = hasPerWidgetColor
                    ? Color.FromArgb(CustomColorArgb)
                    : Color.FromArgb(_state.Settings.DayClockAccentColorArgb);
                bool hasCustomWidgetColor = hasPerWidgetColor || (pickerCol.A >= 30 && pickerCol.ToArgb() != Color.White.ToArgb());
                Color ink = isLightSurface
                    ? Color.FromArgb(255, 12, 12, 14)
                    : (hasCustomWidgetColor || WidgetType == WidgetType.DayClock ? pickerCol : globalTheme.TextPrimary);

                // Contrast guard: on dark/glass card widgets (like Calendar, Stats, Todo), never let
                // a global black DayClock color make text invisible against a black/dark background!
                if (!isLightSurface && !noBackground && !hasPerWidgetColor)
                {
                    float inkLum = (0.2126f * ink.R + 0.7152f * ink.G + 0.0722f * ink.B) / 255.0f;
                    if (inkLum < 0.22f)
                        ink = globalTheme.TextPrimary;
                }

                Color muted = isLightSurface ? Color.FromArgb(255, 82, 82, 88) : globalTheme.TextMuted;
                Color faint = isLightSurface ? Color.FromArgb(255, 128, 128, 134) : globalTheme.TextFaint;
                Color accent = hasCustomWidgetColor
                    ? pickerCol
                    : (_state.Settings.AccentColorArgb != 0 ? Color.FromArgb(_state.Settings.AccentColorArgb) : globalTheme.Accent);
                if (!isLightSurface && !noBackground && !hasPerWidgetColor)
                {
                    float accLum = (0.2126f * accent.R + 0.7152f * accent.G + 0.0722f * accent.B) / 255.0f;
                    if (accLum < 0.22f)
                        accent = globalTheme.Accent;
                }
                if (StyleMode == 2 && !hasCustomWidgetColor) accent = ThemeSpec.AdaptiveInkForBackground(ink);

                DateTime now = DateTime.Now;
                switch (WidgetType)
                {
                    case WidgetType.DayClock:
                        if (!string.IsNullOrWhiteSpace(Archetype)) DrawArchetypeClock(now, ink, muted, accent);
                        else DrawDayClock(now, ink, muted, faint);
                        break;
                    case WidgetType.AnalogClock: DrawAnalogClock(now, ink, muted, accent); break;
                    case WidgetType.Clock: DrawClock(now, ink, muted); break;
                    case WidgetType.WorldClock: DrawWorldClock(now, ink, muted); break;
                    case WidgetType.MinimalWeather:
                    case WidgetType.PlainWeather: DrawWeather(now, ink, muted); break;
                    case WidgetType.Calendar: DrawCalendar(now, ink, muted, faint, accent); break;
                    case WidgetType.TodoList: DrawTodo(ink, muted, faint, accent); break;
                    case WidgetType.Photos: DrawPhotos(ink, muted, accent); break;
                    case WidgetType.Batteries: DrawBatteries(ink, muted, faint, accent); break;
                    case WidgetType.FocusTimer: DrawFocusTimer(ink, muted, accent); break;
                    case WidgetType.PcStats: DrawPcStats(ink, muted, faint); break;
                    case WidgetType.StockPrices: DrawStocks(ink, muted, faint, accent); break;
                    case WidgetType.NowPlaying: DrawNowPlaying(ink, muted, accent); break;
                    case WidgetType.MinimalClock:
                        if (!string.IsNullOrWhiteSpace(Archetype)) DrawArchetypeClock(now, ink, muted, accent);
                        else DrawMinimalClock(now, ink, muted);
                        break;
                    case WidgetType.VinylPlayer: DrawVinylPlayer(ink, muted, accent); break;
                    case WidgetType.AlbumCard: DrawAlbumCard(ink, muted, accent); break;
                    case WidgetType.LyricsCard: DrawLyricsCard(ink, muted, accent); break;
                    case WidgetType.FlipClock: DrawFlipClock(now, ink, muted, accent); break;
                    case WidgetType.NetSpeed: DrawNetSpeed(ink, muted, accent); break;
                    case WidgetType.Countdown: DrawCountdown(now, ink, muted, accent); break;
                    case WidgetType.DailyQuote: DrawDailyQuote(ink, muted, accent); break;
                    case WidgetType.OnlineFriends: DrawOnlineFriends(ink, muted, faint, accent); break;
                    case WidgetType.CustomTile: DrawCustomTile(ink, muted, faint, accent); break;
                    case WidgetType.IosBatteryRings: DrawIosBatteryRings(box, ink, muted, faint, accent); break;
                    case WidgetType.IosSmartStack: DrawIosSmartStack(box, now, ink, muted, faint, accent); break;
                    case WidgetType.IosWeatherSky: DrawIosWeatherSky(box, now, ink, muted, accent); break;
                    case WidgetType.IosActivityRings: DrawIosActivityRings(box, ink, muted, accent); break;
                    case WidgetType.IosCalendarCountdown: DrawIosCalendarCountdown(box, now, ink, muted, accent); break;
                    case WidgetType.IosWorldClock: DrawIosWorldClock(box, now, ink, muted, accent); break;
                    case WidgetType.IosPhotosMemory: DrawIosPhotosMemory(box, ink, muted, accent); break;
                    case WidgetType.IosNowPlaying: DrawIosNowPlaying(box, ink, muted, accent); break;
                    default: DrawPcStats(ink, muted, faint); break;
                }

                // Interactive resize & drag affordances appear strictly when Edit Layout mode is ON
                if (_state.WidgetsEditMode && _pointerInside && !_state.Settings.LockDesktopWidgets && WidgetType != WidgetType.MinimalClock)
                {
                    // Crisp accent focus ring + mini widget name pill so overlapping widgets are never ambiguous
                    if (!noBackground)
                    {
                        _renderer.DrawRoundedRect(box, Math.Clamp(CornerRadiusDip, 4.0f, 36.0f), Color.FromArgb(160, accent.R, accent.G, accent.B), 1.6f);
                    }
                    string tag = WidgetType switch
                    {
                        WidgetType.DayClock => "Custom Day",
                        WidgetType.NowPlaying => "Now Playing",
                        WidgetType.AnalogClock => "Analog Clock",
                        WidgetType.FlipClock => "Flip Clock",
                        WidgetType.NetSpeed => "Net Speed",
                        WidgetType.DailyQuote => "Daily Quote",
                        WidgetType.OnlineFriends => "Online Friends",
                        WidgetType.MinimalClock => "Minimal Clock",
                        WidgetType.VinylPlayer => "Vinyl Player",
                        WidgetType.AlbumCard => "Album Cover",
                        WidgetType.LyricsCard => "Live Lyrics",
                        WidgetType.IosBatteryRings => "iOS Batteries",
                        WidgetType.IosSmartStack => "Smart Stack",
                        WidgetType.IosWeatherSky => "Weather Sky",
                        WidgetType.IosActivityRings => "Activity Rings",
                        WidgetType.IosCalendarCountdown => "Calendar",
                        WidgetType.IosWorldClock => "World Clock",
                        WidgetType.IosPhotosMemory => "Photos Memory",
                        WidgetType.IosNowPlaying => "StandBy Music",
                        _ => WidgetType.ToString()
                    };
                    var tagR = new RectangleF(8.0f, 6.0f, Math.Clamp(tag.Length * 6.0f + 14.0f, 54.0f, 108.0f), 17.0f);
                    _renderer.FillRoundedRect(tagR, 8.5f, Color.FromArgb(175, 16, 16, 22));
                    _renderer.DrawTextStr(tag, tagR, 8.2f, true, Color.White, hAlign: StringAlignment.Center);

                    // Top center grab pill
                    var grabPill = new RectangleF((Width - 36.0f) * 0.5f, 5.0f, 36.0f, 3.5f);
                    _renderer.FillRoundedRect(grabPill, 2.0f, Color.FromArgb(135, ink.R, ink.G, ink.B));

                    // Top-right quick resize (-) / (+) pills
                    var minusR = new RectangleF(Width - 52.0f, 6.0f, 20.0f, 20.0f);
                    var plusR = new RectangleF(Width - 28.0f, 6.0f, 20.0f, 20.0f);
                    _renderer.FillRoundedRect(minusR, 10.0f, Color.FromArgb(150, 18, 18, 22));
                    _renderer.FillRoundedRect(plusR, 10.0f, Color.FromArgb(150, 18, 18, 22));
                    _renderer.DrawTextStr("\u2212", minusR, 11.0f, true, Color.White, hAlign: StringAlignment.Center);
                    _renderer.DrawTextStr("+", plusR, 11.0f, true, Color.White, hAlign: StringAlignment.Center);
                    _renderer.AddHitRegion("dw-sz-minus", minusR, () =>
                    {
                        ApplyScale(Math.Clamp(ScalePercent - 15, 60, 200));
                        if (WidgetType == WidgetType.DayClock && string.IsNullOrWhiteSpace(Archetype)) _state.Settings.DayClockScalePercent = ScalePercent;
                        AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
                        ConfigManager.SaveAtomic(_state);
                    });
                    _renderer.AddHitRegion("dw-sz-plus", plusR, () =>
                    {
                        ApplyScale(Math.Clamp(ScalePercent + 15, 60, 200));
                        if (WidgetType == WidgetType.DayClock && string.IsNullOrWhiteSpace(Archetype)) _state.Settings.DayClockScalePercent = ScalePercent;
                        AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
                        ConfigManager.SaveAtomic(_state);
                    });

                    // Bottom-right corner resize grip (32x32 drag hit area)
                    float rx = Width - 20.0f;
                    float ry = Height - 20.0f;
                    Color gripCol = _isResizing ? accent : Color.FromArgb(190, ink.R, ink.G, ink.B);
                    _renderer.DrawLine(rx + 4, ry + 14, rx + 14, ry + 4, gripCol, 1.8f);
                    _renderer.DrawLine(rx + 9, ry + 14, rx + 14, ry + 9, gripCol, 1.8f);
                }

                byte layerAlpha = (byte)Math.Clamp((noBackground ? 255 : 246) * Math.Clamp(OpacityPercent, 35, 100) / 100, 50, 255);
                _renderer.EndLayeredFrame(Handle, PresentPoint(), layerAlpha);
            }
            catch
            {
                // A bad frame must never take down the desktop: black pill, not a crash.
                try
                {
                    if (_renderer.BeginLayeredFrame(Width, Height, 1.0f))
                    {
                        _renderer.FillRoundedRect(new RectangleF(2, 2, Width - 4, Height - 4), 18, Color.FromArgb(255, 11, 11, 12));
                        _renderer.EndLayeredFrame(Handle, PresentPoint(), 246);
                    }
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------
        // Day Clock
        // ------------------------------------------------------------------
        // Native C# port of Mond Desktop Clock v5.1 (zero Windhawk dependency):
        // Crisp geometric weekday stencil with drop shadow, formatted date & time
        // rows with tabular digits and drop shadows, plus optional media/weather/recycle bin.
        private void DrawDayClock(DateTime now, Color ink, Color muted, Color faint)
        {
            float k = ScalePercent / 100.0f;
            float pad = 26.0f * k;
            float innerW = Math.Max(120.0f, Width - pad * 2.0f);
            float y = 12.0f * k;
            float shadowOff = 2.0f * k;
            Color shadowCol = Color.FromArgb(145, 0, 0, 0);
            var s = _state.Settings;

            if (s.DayClockShowWeekday)
            {
                string weekday = now.ToString("dddd", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant();
                float tracking = Math.Clamp(s.DayClockLetterSpacing, 4, 28) * k * 1.10f;
                float cap = 54.0f * k;
                // Measure exact SkiaSharp Anurati width and shrink proportionally so wide days like WEDNESDAY never clip
                float measured = UiFonts.MeasureSkiaTrackedTextWidth(useAnurati: true, cap, weekday, tracking);
                if (measured > innerW && measured > 1.0f)
                {
                    float fit = innerW / measured;
                    cap = Math.Max(14.0f * k, cap * fit);
                    tracking = Math.Max(1.0f * k, tracking * fit);
                }
                // Render weekday in the real uploaded Anurati-Regular.otf font via SkiaSharp
                UiFonts.DrawSkiaTrackedText(_renderer.G, useAnurati: true, cap, weekday, Width * 0.5f + shadowOff, y + shadowOff, tracking, shadowCol);
                UiFonts.DrawSkiaTrackedText(_renderer.G, useAnurati: true, cap, weekday, Width * 0.5f, y, tracking, ink);
                y += cap + 14.0f * k;
            }

            float smallShadow = 1.2f * k;
            if (s.DayClockShowDate)
            {
                string dateStr = now.ToString("dd MMMM, yyyy.", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant();
                float datePx = 19.0f * k;
                float dateTrack = 2.2f * k;
                float measuredDate = UiFonts.MeasureSkiaTrackedTextWidth(useAnurati: false, datePx, dateStr, dateTrack);
                if (measuredDate > innerW && measuredDate > 1.0f)
                {
                    float fit = innerW / measuredDate;
                    datePx = Math.Max(10.0f * k, datePx * fit);
                    dateTrack = Math.Max(0.5f * k, dateTrack * fit);
                }
                UiFonts.DrawSkiaTrackedText(_renderer.G, useAnurati: false, datePx, dateStr, Width * 0.5f + smallShadow, y + smallShadow, dateTrack, shadowCol);
                UiFonts.DrawSkiaTrackedText(_renderer.G, useAnurati: false, datePx, dateStr, Width * 0.5f, y, dateTrack, ink);
                y += 28.0f * k;
            }

            if (s.DayClockShowTime)
            {
                string timeText = s.Use24HourClock
                    ? now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                    : now.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
                string dashTime = s.DayClockShowDashes ? $"- {timeText} -" : timeText;
                float timePx = 18.0f * k;
                UiFonts.DrawSkiaTrackedText(_renderer.G, useAnurati: false, timePx, dashTime, Width * 0.5f + smallShadow, y + smallShadow, 1.8f * k, shadowCol);
                UiFonts.DrawSkiaTrackedText(_renderer.G, useAnurati: false, timePx, dashTime, Width * 0.5f, y, 1.8f * k, ink);
                y += 26.0f * k;
            }

            if (s.DayClockShowNowPlaying && !AuxiliaryWindows.HasActiveMediaWidget())
            {
                Color accentCol = Color.FromArgb(s.DayClockAccentColorArgb);
                if (accentCol.A < 30) accentCol = Color.FromArgb(255, 232, 138, 42); // warm Mond amber default
                var m = _state.Media;
                if (m.HasSession)
                {
                    y += 8.0f * k;
                    float barY = y + 8.0f * k;
                    float timeW = 46.0f * k;
                    float trackL = pad + timeW + 6.0f * k;
                    float trackR = Width - pad - timeW - 6.0f * k;
                    float trackW = Math.Max(40.0f * k, trackR - trackL);
                    float prog = m.DurationSec > 0.1 ? Math.Clamp((float)(m.PositionSec / m.DurationSec), 0.0f, 1.0f) : 0.0f;

                    _renderer.DrawTextStr(IslandTabsRenderer.FormatTimeSec(m.PositionSec),
                        new RectangleF(pad, barY - 8.0f * k, timeW, 16.0f * k), 8.5f * k, true, ink, mono: true, hAlign: StringAlignment.Far);
                    _renderer.DrawTextStr("-" + IslandTabsRenderer.FormatTimeSec(Math.Max(0.0, m.DurationSec - m.PositionSec)),
                        new RectangleF(trackR + 6.0f * k, barY - 8.0f * k, timeW, 16.0f * k), 8.5f * k, true, muted, mono: true, hAlign: StringAlignment.Near);

                    _renderer.DrawLine(trackL, barY, trackR, barY, Color.FromArgb(75, ink.R, ink.G, ink.B), 1.4f * k);
                    float knobX = trackL + trackW * prog;
                    _renderer.DrawLine(trackL, barY, knobX, barY, ink, 1.8f * k);
                    _renderer.FillCircle(knobX, barY, 5.5f * k, Color.FromArgb(65, ink.R, ink.G, ink.B));
                    _renderer.FillCircle(knobX, barY, 2.8f * k, ink);
                    if (m.DurationSec > 0.1)
                    {
                        _renderer.AddHitRegion("dc-seek", new RectangleF(trackL, barY - 10.0f * k, trackW, 20.0f * k), null, normX =>
                        {
                            WindowsSystemHooks.SeekMediaPosition(_state, normX * m.DurationSec);
                            ForceRenderNow();
                        });
                    }
                    y += 22.0f * k;

                    // Crisp, high-legibility song title & artist with subtle dark drop-shadow over any wallpaper
                    string titleLine = string.IsNullOrWhiteSpace(m.Title) ? "Now Playing" : m.Title;
                    string artistLine = m.Artist ?? "";
                    Color songShadowCol = Color.FromArgb(165, 0, 0, 0);
                    var titleBox = new RectangleF(pad, y, innerW, 20.0f * k);
                    _renderer.DrawTextStr(titleLine, new RectangleF(titleBox.X + 1, titleBox.Y + 1, titleBox.Width, titleBox.Height), 13.5f * k, true, songShadowCol, hAlign: StringAlignment.Center);
                    _renderer.DrawTextStr(titleLine, titleBox, 13.5f * k, true, ink, hAlign: StringAlignment.Center);
                    y += 19.0f * k;
                    if (!string.IsNullOrWhiteSpace(artistLine))
                    {
                        var artistBox = new RectangleF(pad, y, innerW, 18.0f * k);
                        _renderer.DrawTextStr(artistLine, new RectangleF(artistBox.X + 1, artistBox.Y + 1, artistBox.Width, artistBox.Height), 11.5f * k, false, songShadowCol, hAlign: StringAlignment.Center);
                        _renderer.DrawTextStr(artistLine, artistBox, 11.5f * k, false, Color.FromArgb(230, ink.R, ink.G, ink.B), hAlign: StringAlignment.Center);
                        y += 19.0f * k;
                    }
                    else
                    {
                        y += 10.0f * k;
                    }

                    // Outlined Mond-style transport controls in customizable DayClock accent color
                    float midX = Width * 0.5f;
                    float btnY = y + 4.0f * k;
                    _renderer.DrawLucideIcon("skip-back", midX - 28.0f * k, btnY, 13.0f * k, accentCol, 1.4f * k);
                    _renderer.DrawLucideIcon(m.IsPlaying ? "pause" : "play", midX, btnY, 14.0f * k, accentCol, 1.5f * k);
                    _renderer.DrawLucideIcon("skip-forward", midX + 28.0f * k, btnY, 13.0f * k, accentCol, 1.4f * k);
                    _renderer.AddHitRegion("dc-prev", new RectangleF(midX - 40.0f * k, btnY - 12.0f * k, 24.0f * k, 24.0f * k),
                        () => { WindowsSystemHooks.MediaPreviousTrack(_state); ForceRenderNow(); });
                    _renderer.AddHitRegion("dc-play", new RectangleF(midX - 13.0f * k, btnY - 12.0f * k, 26.0f * k, 24.0f * k),
                        () => { WindowsSystemHooks.MediaTogglePlayPause(_state); ForceRenderNow(); });
                    _renderer.AddHitRegion("dc-next", new RectangleF(midX + 16.0f * k, btnY - 12.0f * k, 24.0f * k, 24.0f * k),
                        () => { WindowsSystemHooks.MediaNextTrack(_state); ForceRenderNow(); });
                    y += 28.0f * k;
                }
            }

            // Bottom Mond row: Weather (left) + Recycle Bin (right), both individually toggleable
            if (s.DayClockShowWeather || s.DayClockShowRecycleBin)
            {
                Color accentCol = Color.FromArgb(s.DayClockAccentColorArgb);
                if (accentCol.A < 30) accentCol = Color.FromArgb(255, 232, 138, 42);
                float botY = Math.Max(y + 10.0f * k, Height - 58.0f * k);

                if (s.DayClockShowWeather)
                {
                    float sunCx = pad + 26.0f * k;
                    float sunCy = botY + 22.0f * k;
                    _renderer.FillCircle(sunCx, sunCy, 17.5f * k, Color.FromArgb(255, 255, 210, 20));
                    // Crisp soft white cloud overlapping bottom-left of sun
                    _renderer.FillCircle(sunCx - 11.0f * k, sunCy + 11.0f * k, 7.5f * k, Color.FromArgb(245, 250, 250, 252));
                    _renderer.FillCircle(sunCx - 4.0f * k, sunCy + 9.0f * k, 8.5f * k, Color.FromArgb(245, 250, 250, 252));
                    _renderer.FillCircle(sunCx + 3.0f * k, sunCy + 12.0f * k, 6.5f * k, Color.FromArgb(245, 250, 250, 252));

                    string city = string.IsNullOrWhiteSpace(s.WeatherCity) ? "LOCAL" : s.WeatherCity.ToUpperInvariant();
                    string cond = string.IsNullOrWhiteSpace(s.WeatherCondition) ? "FAIR" : s.WeatherCondition.ToUpperInvariant();
                    int tempF = (int)Math.Round(s.WeatherTempC * 9.0 / 5.0 + 32.0);
                    _renderer.DrawTextStr(city, new RectangleF(sunCx + 24.0f * k, botY + 8.0f * k, 150.0f * k, 18.0f * k),
                        11.5f * k, true, ink, hAlign: StringAlignment.Near);
                    var moon = DesktopTemplateService.ComputeMoonPhase(now.ToUniversalTime());
                    _renderer.DrawTextStr($"{cond} {tempF}°F \u00B7 {moon.Glyph} {moon.IlluminationPercent}%", new RectangleF(sunCx + 24.0f * k, botY + 25.0f * k, 182.0f * k, 16.0f * k),
                        9.0f * k, false, muted, hAlign: StringAlignment.Near);
                }

                if (s.DayClockShowRecycleBin)
                {
                    var (binItems, binBytes) = QueryRecycleBinStats();
                    string filesStr = binItems >= 1000 ? $"FILES {binItems / 1000.0:0.#}K" : $"FILES {binItems}";
                    string sizeStr = binBytes >= 1024L * 1024L * 1024L
                        ? $"SIZE {binBytes / (1024.0 * 1024.0 * 1024.0):0.#} GB"
                        : $"SIZE {Math.Max(0, binBytes / (1024.0 * 1024.0)):0.#} MB";
                    float binIconX = Width - pad - 18.0f * k;
                    float binTextR = binIconX - 18.0f * k;
                    _renderer.DrawTextStr("RECYCLE BIN", new RectangleF(binTextR - 140.0f * k, botY + 2.0f * k, 140.0f * k, 15.0f * k),
                        10.0f * k, true, ink, hAlign: StringAlignment.Far);
                    _renderer.DrawTextStr(filesStr, new RectangleF(binTextR - 140.0f * k, botY + 17.0f * k, 140.0f * k, 13.0f * k),
                        8.5f * k, false, muted, hAlign: StringAlignment.Far);
                    _renderer.DrawTextStr(sizeStr, new RectangleF(binTextR - 140.0f * k, botY + 30.0f * k, 140.0f * k, 13.0f * k),
                        8.5f * k, false, muted, hAlign: StringAlignment.Far);
                    _renderer.DrawLucideIcon("trash", binIconX, botY + 22.0f * k, 22.0f * k, accentCol, 1.8f * k);
                    _renderer.AddHitRegion("dc-bin", new RectangleF(binTextR - 120.0f * k, botY, 156.0f * k, 46.0f * k), () =>
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); }
                        catch { }
                    });
                }
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBinW(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        private static (long Items, long Bytes) QueryRecycleBinStats()
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                if (SHQueryRecycleBinW(null, ref info) == 0)
                    return (Math.Max(0, info.i64NumItems), Math.Max(0, info.i64Size));
            }
            catch { }
            return (0, 0);
        }

        // ------------------------------------------------------------------
        // Clocks
        // ------------------------------------------------------------------
        private void DrawAnalogClock(DateTime now, Color ink, Color muted, Color accent)
        {
            float cx = Width * 0.5f;
            float cy = Height * 0.5f;
            float r = Math.Min(Width, Height) * 0.40f;
            float k = ScalePercent / 100.0f;

            _renderer.DrawCircle(cx, cy, r, Color.FromArgb(70, ink.R, ink.G, ink.B), 1.4f * k);
            for (int i = 0; i < 12; ++i)
            {
                double a = i * Math.PI / 6.0 - Math.PI / 2.0;
                float inner = i % 3 == 0 ? r * 0.80f : r * 0.87f;
                _renderer.DrawLine(
                    cx + (float)Math.Cos(a) * inner, cy + (float)Math.Sin(a) * inner,
                    cx + (float)Math.Cos(a) * r * 0.94f, cy + (float)Math.Sin(a) * r * 0.94f,
                    i % 3 == 0 ? ink : muted, i % 3 == 0 ? 2.0f * k : 1.0f * k);
            }

            double hourAngle = ((now.Hour % 12) + now.Minute / 60.0) * Math.PI / 6.0 - Math.PI / 2.0;
            double minuteAngle = (now.Minute + (now.Second + now.Millisecond / 1000.0) / 60.0) * Math.PI / 30.0 - Math.PI / 2.0;
            double secondAngle = (now.Second + now.Millisecond / 1000.0) * Math.PI / 30.0 - Math.PI / 2.0;

            _renderer.DrawLine(cx, cy,
                cx + (float)Math.Cos(hourAngle) * r * 0.50f,
                cy + (float)Math.Sin(hourAngle) * r * 0.50f, ink, 4.0f * k);
            _renderer.DrawLine(cx, cy,
                cx + (float)Math.Cos(minuteAngle) * r * 0.72f,
                cy + (float)Math.Sin(minuteAngle) * r * 0.72f, ink, 2.6f * k);
            // Smooth sweeping second hand with counterweight tail
            Color secCol = Color.FromArgb(255, 255, 69, 58);
            _renderer.DrawLine(
                cx - (float)Math.Cos(secondAngle) * r * 0.18f,
                cy - (float)Math.Sin(secondAngle) * r * 0.18f,
                cx + (float)Math.Cos(secondAngle) * r * 0.82f,
                cy + (float)Math.Sin(secondAngle) * r * 0.82f, secCol, 1.4f * k);
            _renderer.FillCircle(cx, cy, 3.6f * k, secCol);
            _renderer.FillCircle(cx, cy, 1.6f * k, ink);

            _renderer.DrawTextStr(now.ToString("tt"), new RectangleF(cx - r, cy + r * 0.22f, r * 2, 18), 9.0f * k, true, muted, hAlign: StringAlignment.Center);
        }

        private void DrawClock(DateTime now, Color ink, Color muted)
        {
            float k = ScalePercent / 100.0f;
            string t = _state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm tt");
            _renderer.DrawTextStr(t, new RectangleF(18, 14, Width - 36, 46), 30.0f * k, true, ink, mono: true);
            _renderer.DrawTextStr(now.ToString("dddd, d MMMM"), new RectangleF(18, 62, Width - 36, 24), 11.0f * k, false, muted);
        }

        private void DrawWorldClock(DateTime now, Color ink, Color muted)
        {
            // Exact match to OpenPixel glass Clock widget: "2:54 PM | SAT" over "🌐 London   10:54 PM +8h"
            float k = ScalePercent / 100.0f;
            float pad = 18.0f * k;
            Color roseAccent = Color.FromArgb(255, 232, 120, 152);
            string localTime = _state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm");
            _renderer.DrawTextStr(localTime, new RectangleF(pad, 14.0f * k, 118.0f * k, 40.0f * k), 28.0f * k, true, ink);
            if (!_state.Settings.Use24HourClock)
                _renderer.DrawTextStr(now.ToString("tt").ToUpperInvariant(), new RectangleF(pad + 96.0f * k, 26.0f * k, 36.0f * k, 20.0f * k), 11.5f * k, false, muted);
            _renderer.DrawTextStr(now.ToString("ddd").ToUpperInvariant(), new RectangleF(Width - pad - 56.0f * k, 16.0f * k, 56.0f * k, 20.0f * k), 12.0f * k, true, roseAccent, hAlign: StringAlignment.Far);

            float botY = Height - 34.0f * k;
            _renderer.DrawLucideIcon("globe", pad + 8.0f * k, botY + 9.0f * k, 13.5f * k, muted, 1.5f);
            string city = string.IsNullOrWhiteSpace(_state.Settings.WorldClockCity) ? "London" : _state.Settings.WorldClockCity;
            DateTime world = DateTime.UtcNow.AddHours(_state.Settings.WorldClockOffsetHours);
            string remote = _state.Settings.Use24HourClock ? world.ToString("HH:mm") : world.ToString("h:mm tt");
            int diffH = (int)Math.Round((world - now).TotalHours);
            string offsetStr = diffH >= 0 ? $"+{diffH}h" : $"{diffH}h";
            _renderer.DrawTextStr(city, new RectangleF(pad + 22.0f * k, botY, 96.0f * k, 20.0f * k), 12.0f * k, false, ink);
            _renderer.DrawTextStr(remote, new RectangleF(Width - pad - 108.0f * k, botY, 72.0f * k, 20.0f * k), 11.8f * k, true, ink, hAlign: StringAlignment.Far);
            _renderer.DrawTextStr(offsetStr, new RectangleF(Width - pad - 34.0f * k, botY, 34.0f * k, 20.0f * k), 11.2f * k, false, muted, hAlign: StringAlignment.Far);
        }

        private void DrawWeather(DateTime now, Color ink, Color muted)
        {
            // Real live weather from WeatherService (auto-located + Open-Meteo)
            WeatherService.EnsureFresh(_state);
            float k = ScalePercent / 100.0f;
            float pad = 18.0f * k;
            string cond = string.IsNullOrWhiteSpace(_state.Settings.WeatherCondition) ? "Fair" : _state.Settings.WeatherCondition;
            string wIcon = WeatherService.IconForCondition(cond);
            _renderer.DrawTextStr($"{_state.Settings.WeatherTempC}\u00B0", new RectangleF(pad, 10.0f * k, 120.0f * k, 46.0f * k), 30.0f * k, true, ink);
            _renderer.DrawLucideIcon(wIcon, Width - pad - 20.0f * k, 32.0f * k, 24.0f * k, ink, 1.7f);
            float divY = Height - 40.0f * k;
            _renderer.DrawLine(pad, divY, Width - pad, divY, Color.FromArgb(36, 255, 255, 255), 1.0f);
            _renderer.DrawTextStr(cond, new RectangleF(pad, divY + 8.0f * k, 118.0f * k, 20.0f * k), 12.0f * k, false, muted);
            _renderer.DrawTextStr($"H {_state.Settings.WeatherHighC}\u00B0  L {_state.Settings.WeatherLowC}\u00B0", new RectangleF(Width - pad - 110.0f * k, divY + 8.0f * k, 110.0f * k, 20.0f * k), 11.8f * k, false, muted, hAlign: StringAlignment.Far);
        }

        private void DrawCalendar(DateTime now, Color ink, Color muted, Color faint, Color accent)
        {
            // Exact match to OpenPixel glass Today widget: "28 SAT/NOV" + "Week 48" + 7-day strip with vertical rose today pill
            float k = ScalePercent / 100.0f;
            float padX = 16.0f * k;
            float innerW = Width - padX * 2.0f;
            int week = System.Globalization.ISOWeek.GetWeekOfYear(now);
            Color roseAccent = Color.FromArgb(255, 232, 120, 152);
            Color rosePill = Color.FromArgb(165, 162, 74, 102);

            _renderer.DrawTextStr(now.Day.ToString(), new RectangleF(padX, 8.0f * k, 58.0f * k, 40.0f * k), 28.0f * k, true, ink);
            _renderer.DrawTextStr(now.ToString("ddd").ToUpperInvariant(), new RectangleF(padX + 54.0f * k, 12.0f * k, 56.0f * k, 18.0f * k), 11.5f * k, true, roseAccent);
            _renderer.DrawTextStr(now.ToString("MMM").ToUpperInvariant(), new RectangleF(padX + 54.0f * k, 28.0f * k, 56.0f * k, 18.0f * k), 11.5f * k, false, muted);
            _renderer.DrawTextStr($"Week {week}", new RectangleF(padX + innerW - 88.0f * k, 14.0f * k, 88.0f * k, 20.0f * k), 11.5f * k, false, muted, hAlign: StringAlignment.Far);

            string[] headers = { "S", "M", "T", "W", "T", "F", "S" };
            int todayDow = (int)now.DayOfWeek;
            DateTime sunday = now.AddDays(-todayDow);
            float cellW = innerW / 7.0f;
            float stripTop = 54.0f * k;
            float pillH = 48.0f * k;

            for (int i = 0; i < 7; ++i)
            {
                float x = padX + i * cellW;
                bool isToday = i == todayDow;
                if (isToday)
                {
                    var capRect = new RectangleF(x + 2.0f * k, stripTop, cellW - 4.0f * k, pillH);
                    _renderer.FillRoundedRect(capRect, 12.0f * k, rosePill);
                }
                _renderer.DrawTextStr(headers[i], new RectangleF(x, stripTop + 3.0f * k, cellW, 18.0f * k), 11.0f * k, isToday, isToday ? Color.White : muted, hAlign: StringAlignment.Center);
                _renderer.DrawTextStr(sunday.AddDays(i).Day.ToString(), new RectangleF(x, stripTop + 23.0f * k, cellW, 20.0f * k), 12.0f * k, isToday, isToday ? Color.White : muted, mono: true, hAlign: StringAlignment.Center);
            }
        }

        // ------------------------------------------------------------------
        // To-Do
        // ------------------------------------------------------------------
        private void DrawTodo(Color ink, Color muted, Color faint, Color accent)
        {
            float k = ScalePercent / 100.0f;
            int total = _state.TodoList.Count;

            _renderer.DrawTextStr("To do", new RectangleF(16 * k, 12 * k, 56 * k, 20 * k), 13.0f * k, true, ink);
            _renderer.DrawTextStr(total.ToString(), new RectangleF(62 * k, 12 * k, 32 * k, 20 * k), 13.0f * k, false, muted);

            float plusCx = Width - 24.0f * k, plusCy = 22.0f * k;
            var plusHit = new RectangleF(plusCx - 12 * k, plusCy - 12 * k, 24 * k, 24 * k);
            bool plusHov = _renderer.IsHovered(plusHit, _hoverX, _hoverY);
            _renderer.FillCircle(plusCx, plusCy, 11.0f * k, Color.FromArgb(plusHov ? 46 : 24, 255, 255, 255));
            _renderer.DrawLucideIcon("plus", plusCx, plusCy, 11.0f * k, ink);
            _renderer.AddHitRegion("todo-add", plusHit, OpenTodoWindow);

            if (total == 0)
            {
                _renderer.DrawTextStr("Right-click or tap + to add tasks", new RectangleF(16 * k, 52 * k, Width - 32 * k, 24 * k), 11.0f * k, false, muted, hAlign: StringAlignment.Center);
                return;
            }

            float y = 40.0f * k;
            float rowH = 26.0f * k;
            int shown = Math.Min(5, total);
            for (int i = 0; i < shown; ++i)
            {
                TodoItem item = _state.TodoList[i];
                var row = new RectangleF(10 * k, y, Width - 20 * k, rowH - 2 * k);
                bool hover = _renderer.IsHovered(row, _hoverX, _hoverY);
                if (hover) _renderer.FillRoundedRect(row, 10 * k, Color.FromArgb(20, 255, 255, 255));

                float cx = row.X + 14.0f * k;
                float cy = row.Y + row.Height * 0.5f;
                if (item.Done)
                {
                    _renderer.FillCircle(cx, cy, 6.2f * k, accent);
                    _renderer.DrawLucideIcon("check", cx, cy, 8.5f * k, ThemeSpec.AdaptiveInkForBackground(accent), 1.9f * k);
                }
                else
                {
                    _renderer.DrawCircle(cx, cy, 5.8f * k, Color.FromArgb(135, ink.R, ink.G, ink.B), 1.4f * k);
                }

                string label = item.Text.Length > 32 ? item.Text.Substring(0, 31) + "\u2026" : item.Text;
                _renderer.DrawTextStr(label, new RectangleF(row.X + 28 * k, row.Y, row.Width - 34 * k, row.Height), 12.0f * k, false,
                    item.Done ? faint : ink);

                int index = i;
                _renderer.AddHitRegion($"todo-{i}", row, () =>
                {
                    lock (_state.SyncRoot)
                    {
                        if (index < _state.TodoList.Count) _state.TodoList[index].Done = !_state.TodoList[index].Done;
                    }
                    RenderNow();
                });
                y += rowH;
            }

            if (total > shown)
            {
                _renderer.DrawTextStr($"+{total - shown} more", new RectangleF(16 * k, Height - 20.0f * k, Width - 32 * k, 16 * k), 10.0f * k, false, faint);
            }
            // Left-click drags the To-Do widget; right-click opens menu / editor.
        }

        private static TodoListWindow _todoWindow;

        internal void OpenTodoWindowPublic() => OpenTodoWindow();

        private void OpenTodoWindow()
        {
            if (_todoWindow != null && !_todoWindow.IsDisposed)
            {
                _todoWindow.Activate();
                return;
            }
            _todoWindow = new TodoListWindow(_state, RenderNow);
            _todoWindow.Show();
        }

        // ------------------------------------------------------------------
        // Photos
        // ------------------------------------------------------------------
        private void DrawPhotos(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            if (_photo == null || Environment.TickCount64 - _photoScanMs > 20000)
            {
                LoadNextPhoto();
                _photoScanMs = Environment.TickCount64;
            }

            var area = new RectangleF(6, 6, Width - 12, Height - 12);
            if (_photo != null)
            {
                try
                {
                    Graphics g = _renderer.G;
                    using var path = RoundedPath(area, 14);
                    Region old = g.Clip;
                    // Keep the host clip (preview card + Settings scroll pane).
                    g.SetClip(path, CombineMode.Intersect);
                    // Cover-fit so portrait photos do not letterbox inside the tile.
                    float scale = Math.Max(area.Width / _photo.Width, area.Height / _photo.Height);
                    float w = _photo.Width * scale;
                    float h = _photo.Height * scale;
                    g.DrawImage(_photo, area.X + (area.Width - w) * 0.5f, area.Y + (area.Height - h) * 0.5f, w, h);
                    g.Clip = old;
                }
                catch { }
                _renderer.DrawTextStr(Path.GetFileNameWithoutExtension(_photoPath),
                    new RectangleF(16, Height - 32.0f * k, Width - 100, 20), 8.5f * k, false, Color.FromArgb(210, 255, 255, 255));
            }
            else
            {
                _renderer.DrawLucideIcon("folder", Width * 0.5f, Height * 0.42f, 30.0f * k, muted);
                _renderer.DrawTextStr("Choose a folder in Settings", new RectangleF(16, Height * 0.58f, Width - 32, 20), 9.0f * k, false, muted, hAlign: StringAlignment.Center);
            }

            _renderer.AddHitRegion("photo-next", new RectangleF(2, 2, Width - 4, Height - 4), () =>
            {
                LoadNextPhoto();
                RenderNow();
            });
        }

        private void LoadNextPhoto()
        {
            try
            {
                string folder = _state.Settings.PhotosFolder;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

                if (_photoFiles.Count == 0 || _photo == null)
                {
                    _photoFiles = new List<string>();
                    foreach (string pattern in new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp" })
                    {
                        try { _photoFiles.AddRange(Directory.GetFiles(folder, pattern)); } catch { }
                    }
                    _photoFiles.Sort(StringComparer.OrdinalIgnoreCase);
                }
                if (_photoFiles.Count == 0) return;

                if (_photoIndex >= _photoFiles.Count) _photoIndex = 0;
                string next = _photoFiles[_photoIndex++];

                Bitmap loaded = null;
                try
                {
                    // Load through a stream so the file is not locked while shown.
                    using FileStream fs = new(next, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var temp = Image.FromStream(fs);
                    loaded = new Bitmap(temp);
                }
                catch { loaded = null; }

                if (loaded != null)
                {
                    _photo?.Dispose();
                    _photo = loaded;
                    _photoPath = next;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Batteries
        // ------------------------------------------------------------------
        private void DrawBatteries(Color ink, Color muted, Color faint, Color accent)
        {
            float k = ScalePercent / 100.0f;
            EnsureBatteryScan();
            _renderer.DrawTextStr("BATTERIES", new RectangleF(16, 10, Width - 32, 20), 9.5f * k, true, ink, mono: true);

            List<BatteryReading> readings;
            lock (BatterySync) readings = new List<BatteryReading>(_batteries);

            if (readings.Count == 0)
            {
                bool hasBattery = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Unknown;
                if (!hasBattery)
                {
                    _renderer.DrawTextStr("No battery on this PC", new RectangleF(16, 60, Width - 32, 20), 9.5f * k, false, muted, hAlign: StringAlignment.Center);
                    return;
                }
                int pct = (int)Math.Round(SystemInformation.PowerStatus.BatteryLifePercent * 100.0f);
                readings.Add(new BatteryReading
                {
                    Name = "System battery",
                    Percent = Math.Clamp(pct, 0, 100),
                    Charging = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
                    HasPercent = pct >= 0
                });
            }

            float y = 36.0f * k;
            int shown = Math.Min(3, readings.Count);
            for (int i = 0; i < shown; ++i)
            {
                BatteryReading bat = readings[i];
                _renderer.DrawTextStr(bat.Name.Length > 22 ? bat.Name.Substring(0, 21) + "\u2026" : bat.Name,
                    new RectangleF(16, y, Width - 80, 16), 8.8f * k, false, muted);
                _renderer.DrawTextStr(bat.HasPercent ? $"{bat.Percent}%" : "\u2014",
                    new RectangleF(Width - 68, y, 52, 16), 9.0f * k, true, ink, mono: true, hAlign: StringAlignment.Far);

                var bar = new RectangleF(16, y + 18.0f * k, Width - 32.0f, 5.0f * k);
                _renderer.FillRoundedRect(bar, 2.5f, Color.FromArgb(36, 255, 255, 255));
                if (bat.HasPercent)
                {
                    Color fill = bat.Charging ? accent : (bat.Percent <= 20 ? Color.FromArgb(255, 255, 69, 58) : ink);
                    _renderer.FillRoundedRect(new RectangleF(bar.X, bar.Y, Math.Max(3.0f, bar.Width * bat.Percent / 100.0f), bar.Height), 2.5f, fill);
                }
                if (bat.Charging) _renderer.DrawTextStr("\u26A1", new RectangleF(Width - 26, y - 1, 16, 16), 9.0f * k, false, accent);
                y += 34.0f * k;
            }
        }

        private static void EnsureBatteryScan()
        {
            if (_batteryScanInFlight || Environment.TickCount64 - _batteryScanMs < 30000) return;
            _batteryScanInFlight = true;
            _batteryScanMs = Environment.TickCount64;
            _ = Task.Run(() =>
            {
                var found = new List<BatteryReading>();
                try
                {
                    using var searcher = new ManagementObjectSearcher(
                        "SELECT Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
                    foreach (ManagementBaseObject mo in searcher.Get())
                    {
                        try
                        {
                            var reading = new BatteryReading
                            {
                                Name = mo["Name"]?.ToString() ?? "Battery",
                                Charging = Convert.ToInt32(mo["BatteryStatus"] ?? 0) == 2
                            };
                            if (mo["EstimatedChargeRemaining"] != null)
                            {
                                reading.Percent = Math.Clamp(Convert.ToInt32(mo["EstimatedChargeRemaining"]), 0, 100);
                                reading.HasPercent = true;
                            }
                            found.Add(reading);
                        }
                        catch { }
                    }
                }
                catch { }
                finally
                {
                    lock (BatterySync)
                    {
                        _batteries = found;
                        _batteryScanInFlight = false;
                    }
                }
            });
        }

        // ------------------------------------------------------------------
        // Focus timer
        // ------------------------------------------------------------------
        private void DrawFocusTimer(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            int total = Math.Max(60, _state.FocusTimerTotalMin * 60);
            int remaining = Math.Clamp(_state.FocusTimerRemainingSec, 0, total);
            float frac = Math.Clamp(remaining / (float)total, 0.0f, 1.0f);
            string timeText = IslandTabsRenderer.FormatTimeSec(remaining);

            // Left circular progress ring with glowing dot + monospace countdown (image_1 & image_2)
            float ringD = Math.Min(Height - 26.0f, 76.0f * k);
            var ring = new RectangleF(16.0f * k, (Height - ringD) * 0.5f, ringD, ringD);
            using (var trackPen = new Pen(Color.FromArgb(52, ink.R, ink.G, ink.B), 3.2f * k))
                _renderer.G.DrawEllipse(trackPen, ring);
            if (frac > 0.005f)
            {
                using var progPen = new Pen(ink, 3.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                _renderer.G.DrawArc(progPen, ring, -90.0f, 360.0f * frac);
            }
            // Bright indicator dot at top of ring
            _renderer.FillCircle(ring.X + ring.Width * 0.5f, ring.Y, 3.2f * k, ink);
            _renderer.DrawTextStr(timeText, ring, 12.5f * k, true, ink, mono: true, hAlign: StringAlignment.Center);

            // Right column: editable Focus label, "25 + 5 min", white Pause/Play circle + Reset button
            float rx = ring.Right + 14.0f * k;
            float rw = Math.Max(60.0f, Width - rx - 12.0f * k);
            string title = string.IsNullOrWhiteSpace(_state.FocusTimerLabel) ? "Focus" : char.ToUpper(_state.FocusTimerLabel[0]) + _state.FocusTimerLabel.Substring(1);
            var titleRect = new RectangleF(rx, 16.0f * k, rw, 22.0f * k);
            _renderer.DrawTextStr(title, titleRect, 13.5f * k, true, ink);
            _renderer.AddHitRegion("focus-rename", titleRect, () =>
            {
                string next = TextPromptForm.Ask("Focus label", "What are you focusing on?", _state.FocusTimerLabel ?? "focus");
                if (!string.IsNullOrWhiteSpace(next))
                {
                    _state.FocusTimerLabel = next.Trim();
                    RenderNow();
                }
            });

            _renderer.DrawTextStr($"{_state.FocusTimerTotalMin} + {_state.FocusTimerBreakMin} min",
                new RectangleF(rx, 38.0f * k, rw, 18.0f * k), 10.2f * k, false, muted);

            float btnD = 30.0f * k;
            float btnY = Height - btnD - 18.0f * k;
            var playRect = new RectangleF(rx, btnY, btnD, btnD);
            _renderer.FillCircle(playRect.X + btnD * 0.5f, playRect.Y + btnD * 0.5f, btnD * 0.5f, ink);
            _renderer.DrawLucideIcon(_state.FocusTimerRunning ? "pause" : "play",
                playRect.X + btnD * 0.5f, playRect.Y + btnD * 0.5f, 11.5f * k,
                ThemeSpec.AdaptiveInkForBackground(ink));
            _renderer.AddHitRegion("focus-toggle", playRect, () =>
            {
                if (!_state.FocusTimerRunning && _state.FocusTimerRemainingSec <= 0)
                    _state.FocusTimerRemainingSec = _state.FocusTimerTotalMin * 60;
                _state.FocusTimerRunning = !_state.FocusTimerRunning;
                RenderNow();
            });

            if (!_state.FocusTimerRunning)
            {
                // Stopped state: - and + minute adjustment pills matching live OpenPixel widget
                var minusRect = new RectangleF(playRect.Right + 8.0f * k, btnY + 1.0f * k, 28.0f * k, 28.0f * k);
                _renderer.FillRoundedRect(minusRect, 9.0f * k, Color.FromArgb(30, ink.R, ink.G, ink.B));
                _renderer.DrawTextStr("\u2212", minusRect, 13.0f * k, true, muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion("focus-minus", minusRect, () =>
                {
                    _state.FocusTimerTotalMin = Math.Max(5, _state.FocusTimerTotalMin - 5);
                    _state.FocusTimerRemainingSec = _state.FocusTimerTotalMin * 60;
                    RenderNow();
                });

                var plusRect = new RectangleF(minusRect.Right + 6.0f * k, btnY + 1.0f * k, 28.0f * k, 28.0f * k);
                _renderer.FillRoundedRect(plusRect, 9.0f * k, Color.FromArgb(30, ink.R, ink.G, ink.B));
                _renderer.DrawTextStr("+", plusRect, 13.0f * k, true, muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion("focus-plus", plusRect, () =>
                {
                    _state.FocusTimerTotalMin = Math.Min(90, _state.FocusTimerTotalMin + 5);
                    _state.FocusTimerRemainingSec = _state.FocusTimerTotalMin * 60;
                    RenderNow();
                });
            }
            else
            {
                // Running state: Reset button next to Pause
                var resetRect = new RectangleF(playRect.Right + 8.0f * k, btnY + 1.0f * k, 28.0f * k, 28.0f * k);
                _renderer.FillRoundedRect(resetRect, 9.0f * k, Color.FromArgb(30, ink.R, ink.G, ink.B));
                _renderer.DrawTextStr("\u21BA", resetRect, 12.5f * k, true, muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion("focus-reset", resetRect, () =>
                {
                    _state.FocusTimerRemainingSec = _state.FocusTimerTotalMin * 60;
                    _state.FocusTimerRunning = false;
                    RenderNow();
                });
            }
        }

        // ------------------------------------------------------------------
        // PC stats
        // ------------------------------------------------------------------
        private void DrawPcStats(Color ink, Color muted, Color faint)
        {
            // Exact match to OpenPixel glass Stats widget: Rose CPU, Purple GPU, Orange RAM sparklines + temps + network
            float k = ScalePercent / 100.0f;
            TelemetryHistory.Copy("cpu", _sparkCpu);
            TelemetryHistory.Copy("gpu", _sparkGpu);
            TelemetryHistory.Copy("ram", _sparkRam);

            HardwareTelemetry t = _state.Telemetry;
            float y = 14.0f * k;
            SparkRow("CPU", t.CpuPercent, t.CpuTempAvailable ? $"{t.CpuTempC:0}\u00B0" : "", _sparkCpu, Color.FromArgb(255, 232, 122, 154), ink, muted, y, 100.0f); y += 26.0f * k;
            SparkRow("GPU", t.GpuPercentAvailable ? t.GpuPercent : 0.0f, t.GpuTempAvailable ? $"{t.GpuTempC:0}\u00B0" : "", _sparkGpu, Color.FromArgb(255, 184, 92, 255), ink, muted, y, 100.0f); y += 26.0f * k;
            SparkRow("RAM", t.RamPercent, "", _sparkRam, Color.FromArgb(255, 245, 158, 11), ink, muted, y, 100.0f);

            float netY = Height - 26.0f * k;
            _renderer.DrawTextStr($"\u2193 {FormatRate(t.NetDownKbps)}", new RectangleF(16.0f * k, netY, Width * 0.5f - 20.0f * k, 18.0f * k), 10.2f * k, false, muted, mono: true);
            _renderer.DrawTextStr($"\u2191 {FormatRate(t.NetUpKbps)}", new RectangleF(Width * 0.5f, netY, Width * 0.5f - 16.0f * k, 18.0f * k), 10.2f * k, false, muted, mono: true, hAlign: StringAlignment.Far);
        }

        private void SparkRow(string label, float value, string tempStr, float[] data, Color line, Color ink, Color muted, float y, float max)
        {
            float k = ScalePercent / 100.0f;
            float pad = 16.0f * k;
            _renderer.DrawTextStr(label, new RectangleF(pad, y, 36.0f * k, 18.0f * k), 10.2f * k, false, muted, mono: true);
            float sparkX = pad + 40.0f * k;
            float sparkW = Math.Max(32.0f * k, Width - pad * 2.0f - 122.0f * k);
            DrawSparkline(new RectangleF(sparkX, y - 1.0f * k, sparkW, 17.0f * k), data, line, max);
            _renderer.DrawTextStr($"{(int)Math.Round(value)}%", new RectangleF(Width - pad - 74.0f * k, y, 40.0f * k, 18.0f * k), 10.5f * k, true, ink, mono: true, hAlign: StringAlignment.Far);
            if (!string.IsNullOrEmpty(tempStr))
                _renderer.DrawTextStr(tempStr, new RectangleF(Width - pad - 34.0f * k, y, 34.0f * k, 18.0f * k), 10.2f * k, false, muted, mono: true, hAlign: StringAlignment.Far);
        }

        private void DrawSparkline(RectangleF r, float[] data, Color color, float max)
        {
            if (r.Width < 10 || r.Height < 4) return;
            Graphics g = _renderer.G;
            int n = TelemetryHistory.Count;
            if (n < 2) return;

            using var path = new GraphicsPath();
            float stepX = r.Width / Math.Max(1, n - 1);
            for (int i = 0; i < n; ++i)
            {
                float v = Math.Clamp(data[i], 0.0f, max) / max;
                float x = r.X + i * stepX;
                float y = r.Bottom - v * r.Height;
                if (i == 0) path.AddLine(x, y, x, y);
                else path.AddLine(r.X + (i - 1) * stepX, r.Bottom - Math.Clamp(data[i - 1], 0.0f, max) / max * r.Height, x, y);
            }
            using var pen = new Pen(color, 1.3f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawPath(pen, path);
        }

        private static string FormatRate(float kbps)
        {
            if (kbps >= 1024.0f) return $"{kbps / 1024.0f:0.0} MB/s";
            if (kbps <= 0.01f) return "0 KB/s";
            return $"{kbps:0} KB/s";
        }

        // ------------------------------------------------------------------
        // Stocks
        // ------------------------------------------------------------------
        private void DrawStocks(Color ink, Color muted, Color faint, Color accent)
        {
            float k = ScalePercent / 100.0f;
            _renderer.DrawTextStr("MARKETS", new RectangleF(16, 9, Width - 32, 18), 9.0f * k, true, muted, mono: true);
            _renderer.DrawTextStr(StockQuotes.IsStale ? "..." : "LIVE",
                new RectangleF(Width - 60, 9, 44, 18), 8.0f * k, false,
                StockQuotes.IsStale ? faint : accent, mono: true, hAlign: StringAlignment.Far);

            var symbols = _state.Settings.StockSymbols;
            float y = 32.0f * k;
            int shown = Math.Min(3, symbols?.Count ?? 0);
            for (int i = 0; i < shown; ++i)
            {
                string symbol = symbols[i];
                StockQuotes.TryGet(symbol, out StockQuote quote);
                string price = quote != null ? StockQuotes.FormatPrice(quote) : "\u2014";
                string change = quote != null && quote.Valid
                    ? (quote.ChangePercent >= 0 ? "+" : "") + quote.ChangePercent.ToString("0.00") + "%"
                    : "";
                Color changeColor = quote != null && quote.Valid && quote.ChangePercent < 0
                    ? Color.FromArgb(255, 255, 105, 97)
                    : Color.FromArgb(255, 120, 220, 150);

                _renderer.DrawTextStr(symbol.ToUpperInvariant(), new RectangleF(16, y, 70, 18), 9.5f * k, true, ink, mono: true);
                _renderer.DrawTextStr(price, new RectangleF(Width - 130, y, 72, 18), 9.5f * k, true, ink, mono: true, hAlign: StringAlignment.Far);
                if (change.Length > 0)
                    _renderer.DrawTextStr(change, new RectangleF(Width - 56, y, 40, 18), 8.5f * k, false, changeColor, mono: true, hAlign: StringAlignment.Far);
                y += 30.0f * k;
            }

            if (shown == 0)
            {
                _renderer.DrawTextStr("Add symbols in Settings", new RectangleF(16, 56, Width - 32, 20), 9.0f * k, false, muted, hAlign: StringAlignment.Center);
            }

            _renderer.AddHitRegion("stocks-refresh", new RectangleF(2, 2, Width - 4, Height - 4), () =>
            {
                StockQuotes.Refresh(_state.Settings.StockSymbols);
                RenderNow();
            });
        }

        private void UpdateStockWidget()
        {
            StockQuotes.Refresh(_state.Settings.StockSymbols);
        }

        // ------------------------------------------------------------------
        // Script tile
        // ------------------------------------------------------------------
        private void DrawMinimalClock(DateTime now, Color ink, Color muted)
        {
            if (!string.IsNullOrWhiteSpace(Archetype))
            {
                DrawArchetypeClock(now, ink, muted, CustomColorArgb != 0 ? Color.FromArgb(CustomColorArgb) : _state.Settings.AccentColorArgb != 0 ? Color.FromArgb(_state.Settings.AccentColorArgb) : CustomAccent);
                return;
            }
            float k = ScalePercent / 100.0f;
            string timeText = _state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm");
            string ampm = _state.Settings.Use24HourClock ? "" : now.ToString("tt");
            string dateText = now.ToString("dddd, MMM d");

            // Pure frameless clock directly on wallpaper — zero boxes, zero buttons
            var timeRect = new RectangleF(6.0f * k, 10.0f * k, Width - 12.0f * k, 64.0f * k);
            // Soft drop shadow for effortless readability over any wallpaper
            _renderer.DrawTextStr(timeText, new RectangleF(timeRect.X, timeRect.Y + 2.0f * k, timeRect.Width, timeRect.Height),
                44.0f * k, true, Color.FromArgb(95, 0, 0, 0), hAlign: StringAlignment.Center);
            _renderer.DrawTextStr(timeText, timeRect, 44.0f * k, true, ink, hAlign: StringAlignment.Center);

            string sub = string.IsNullOrEmpty(ampm) ? dateText : $"{dateText}  ·  {ampm}";
            var subRect = new RectangleF(6.0f * k, 74.0f * k, Width - 12.0f * k, 24.0f * k);
            _renderer.DrawTextStr(sub, new RectangleF(subRect.X, subRect.Y + 1.5f * k, subRect.Width, subRect.Height),
                12.0f * k, false, Color.FromArgb(90, 0, 0, 0), hAlign: StringAlignment.Center);
            _renderer.DrawTextStr(sub, subRect, 12.0f * k, false, muted, hAlign: StringAlignment.Center);
        }

        private void DrawArchetypeClock(DateTime now, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            string arch = (Archetype ?? "").Trim().ToLowerInvariant();
            string fam = string.IsNullOrWhiteSpace(CustomFontFamily) ? "Segoe UI" : CustomFontFamily;
            StringAlignment hAlign = CustomAlign switch
            {
                "center" => StringAlignment.Center,
                "right" => StringAlignment.Far,
                _ => StringAlignment.Near
            };
            string timeText = _state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm");
            string hh = _state.Settings.Use24HourClock ? now.ToString("HH") : now.ToString("hh");
            string mm = now.ToString("mm");
            string dateUpper = now.ToString("ddd · MMM dd", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant();
            string label = string.IsNullOrWhiteSpace(CustomLabel) ? dateUpper : CustomLabel.ToUpperInvariant();
            Color shadow = Color.FromArgb(145, 0, 0, 0);
            float pad = 12.0f * k;

            switch (arch)
            {
                case "giant-hero-serif":
                {
                    string serif = string.IsNullOrWhiteSpace(CustomFontFamily) ? "Georgia" : fam;
                    _renderer.DrawTextWithFamily(label, new RectangleF(pad, 6.0f * k, Width - pad * 2, 20.0f * k), 11.5f * k, serif, FontStyle.Regular, accent, hAlign);
                    float tSz = Math.Clamp(Height * 0.48f, 38.0f * k, 84.0f * k);
                    var tRect = new RectangleF(pad, 24.0f * k, Width - pad * 2, tSz * 1.15f);
                    _renderer.DrawTextWithFamily(timeText, new RectangleF(tRect.X, tRect.Y + 2.5f * k, tRect.Width, tRect.Height), tSz, serif, FontStyle.Italic | FontStyle.Bold, shadow, hAlign);
                    _renderer.DrawTextWithFamily(timeText, tRect, tSz, serif, FontStyle.Italic | FontStyle.Bold, Color.FromArgb(242, ink.R, ink.G, ink.B), hAlign);
                    float lineY = tRect.Bottom + 4.0f * k;
                    float lineW = Math.Min(110.0f * k, Width * 0.34f);
                    float lineX = hAlign == StringAlignment.Center ? (Width - lineW) * 0.5f : (hAlign == StringAlignment.Far ? Width - pad - lineW : pad);
                    using (var pen = new Pen(Color.FromArgb(180, accent.R, accent.G, accent.B), 1.6f * k))
                        _renderer.G.DrawLine(pen, lineX, lineY, lineX + lineW, lineY);
                    _renderer.DrawTextWithFamily(now.ToString("dddd, MMMM d", System.Globalization.CultureInfo.InvariantCulture),
                        new RectangleF(pad, lineY + 6.0f * k, Width - pad * 2, 20.0f * k), 12.0f * k, serif, FontStyle.Regular, muted, hAlign);
                    break;
                }
                case "vertical-stacked-neon":
                {
                    float barX = hAlign == StringAlignment.Far ? Width - 5.0f * k : 3.0f * k;
                    using (var barPen = new Pen(accent, 3.0f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        _renderer.G.DrawLine(barPen, barX, 16.0f * k, barX, Height - 16.0f * k);
                    float digitSz = Math.Clamp(Height * 0.25f, 34.0f * k, 64.0f * k);
                    var r1 = new RectangleF(pad, 14.0f * k, Width - pad * 2, digitSz * 1.1f);
                    var r2 = new RectangleF(pad, r1.Bottom - 4.0f * k, Width - pad * 2, digitSz * 1.1f);
                    _renderer.DrawTextWithFamily(hh, new RectangleF(r1.X, r1.Y + 2.0f * k, r1.Width, r1.Height), digitSz, fam, FontStyle.Bold, shadow, hAlign);
                    _renderer.DrawTextWithFamily(hh, r1, digitSz, fam, FontStyle.Bold, ink, hAlign);
                    _renderer.DrawTextWithFamily(mm, new RectangleF(r2.X, r2.Y + 2.0f * k, r2.Width, r2.Height), digitSz, fam, FontStyle.Bold, Color.FromArgb(120, accent.R, accent.G, accent.B), hAlign);
                    _renderer.DrawTextWithFamily(mm, r2, digitSz, fam, FontStyle.Bold, accent, hAlign);
                    _renderer.DrawTextWithFamily(label, new RectangleF(pad, Height - 44.0f * k, Width - pad * 2, 16.0f * k), 9.5f * k, fam, FontStyle.Bold, muted, hAlign);
                    _renderer.DrawTextWithFamily(now.ToString("ddd dd MMM", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant(),
                        new RectangleF(pad, Height - 26.0f * k, Width - pad * 2, 16.0f * k), 10.0f * k, fam, FontStyle.Regular, ink, hAlign);
                    break;
                }
                case "split-poster-condensed":
                {
                    string cond = string.IsNullOrWhiteSpace(CustomFontFamily) ? "Bahnschrift Condensed" : fam;
                    float stripeX = hAlign == StringAlignment.Far ? Width - pad - 4.0f * k : pad;
                    using (var sp = new Pen(accent, 4.0f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        _renderer.G.DrawLine(sp, stripeX, 14.0f * k, stripeX, Height - 14.0f * k);
                    float textL = hAlign == StringAlignment.Far ? pad : pad + 12.0f * k;
                    float textW = Math.Max(60.0f, Width - pad * 2 - 14.0f * k);
                    _renderer.DrawTextWithFamily(label, new RectangleF(textL, 12.0f * k, textW, 18.0f * k), 10.5f * k, cond, FontStyle.Bold, accent, hAlign);
                    float dSz = Math.Clamp(Height * 0.46f, 38.0f * k, 72.0f * k);
                    var dRect = new RectangleF(textL, 30.0f * k, textW, dSz * 1.12f);
                    _renderer.DrawTextWithFamily(timeText, new RectangleF(dRect.X, dRect.Y + 2.5f * k, dRect.Width, dRect.Height), dSz, cond, FontStyle.Bold, shadow, hAlign);
                    _renderer.DrawTextWithFamily(timeText, dRect, dSz, cond, FontStyle.Bold, ink, hAlign);
                    _renderer.DrawTextWithFamily(dateUpper, new RectangleF(textL, Height - 26.0f * k, textW, 18.0f * k), 10.5f * k, fam, FontStyle.Regular, muted, hAlign);
                    break;
                }
                case "orbital-ring-minimal":
                {
                    float ringD = Math.Clamp(Height - 28.0f * k, 64.0f * k, 114.0f * k);
                    float rx = 14.0f * k;
                    float ry = (Height - ringD) * 0.5f;
                    var ring = new RectangleF(rx, ry, ringD, ringD);
                    using (var track = new Pen(Color.FromArgb(55, accent.R, accent.G, accent.B), 1.8f * k))
                        _renderer.G.DrawEllipse(track, ring);
                    using (var orb = new Pen(accent, 2.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        _renderer.G.DrawArc(orb, ring, -90.0f, (now.Second / 60.0f) * 360.0f + 18.0f);
                    var moon = DesktopTemplateService.ComputeMoonPhase(DateTime.UtcNow);
                    _renderer.DrawTextStr(moon.Glyph, ring, 22.0f * k, false, accent, hAlign: StringAlignment.Center);
                    float tx = ring.Right + 14.0f * k;
                    float tw = Math.Max(80.0f, Width - tx - pad);
                    _renderer.DrawTextWithFamily(label, new RectangleF(tx, ry + 4.0f * k, tw, 16.0f * k), 9.2f * k, fam, FontStyle.Bold, accent);
                    _renderer.DrawTextWithFamily(timeText, new RectangleF(tx, ry + 20.0f * k, tw, 44.0f * k), 34.0f * k, fam, FontStyle.Regular, ink);
                    _renderer.DrawTextWithFamily($"{moon.PhaseName} · {moon.IlluminationPercent}%", new RectangleF(tx, ry + 66.0f * k, tw, 18.0f * k), 10.0f * k, fam, FontStyle.Regular, muted);
                    break;
                }
                case "pitwall-telemetry-hud":
                {
                    using (var topBar = new Pen(accent, 2.5f * k))
                        _renderer.G.DrawLine(topBar, 14.0f * k, 10.0f * k, Width - 14.0f * k, 10.0f * k);
                    _renderer.DrawTextWithFamily(label, new RectangleF(pad, 14.0f * k, Width * 0.55f, 16.0f * k), 9.0f * k, "Consolas", FontStyle.Bold, accent);
                    _renderer.DrawTextWithFamily("SYNC LOCK", new RectangleF(Width * 0.5f, 14.0f * k, Width * 0.5f - pad, 16.0f * k), 8.5f * k, "Consolas", FontStyle.Regular, muted, StringAlignment.Far);
                    _renderer.DrawTextWithFamily(now.ToString("HH:mm:ss"), new RectangleF(pad, 32.0f * k, Width - pad * 2, 42.0f * k), 30.0f * k, "Consolas", FontStyle.Bold, ink);
                    var t = _state.Telemetry;
                    float by = Height - 34.0f * k;
                    int batPct = (int)Math.Clamp(Math.Round(SystemInformation.PowerStatus.BatteryLifePercent * 100.0f), 0, 100);
                    string stats = $"CPU {t.CpuPercent:0}%   RAM {t.RamPercent:0}%   BAT {batPct}%";
                    _renderer.DrawTextWithFamily(stats, new RectangleF(pad, by, Width - pad * 2, 18.0f * k), 10.0f * k, "Consolas", FontStyle.Regular, muted);
                    break;
                }
                case "broadcast-scoreboard":
                {
                    using (var sp = new Pen(accent, 4.0f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        _renderer.G.DrawLine(sp, 12.0f * k, 14.0f * k, 12.0f * k, Height - 14.0f * k);
                    _renderer.DrawTextWithFamily(label, new RectangleF(24.0f * k, 12.0f * k, Width - 38.0f * k, 18.0f * k), 9.5f * k, fam, FontStyle.Bold, accent);
                    _renderer.DrawTextWithFamily(timeText, new RectangleF(24.0f * k, 32.0f * k, Width * 0.56f, 44.0f * k), 33.0f * k, fam, FontStyle.Bold, ink);
                    float rx = Width * 0.58f;
                    _renderer.DrawTextWithFamily(now.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant(),
                        new RectangleF(rx, 36.0f * k, Width - rx - pad, 18.0f * k), 10.0f * k, fam, FontStyle.Bold, ink, StringAlignment.Far);
                    int batPct2 = (int)Math.Clamp(Math.Round(SystemInformation.PowerStatus.BatteryLifePercent * 100.0f), 0, 100);
                    _renderer.DrawTextWithFamily($"{_state.Settings.WeatherTempC:0}°C · {batPct2}%",
                        new RectangleF(rx, 56.0f * k, Width - rx - pad, 18.0f * k), 10.0f * k, fam, FontStyle.Regular, muted, StringAlignment.Far);
                    break;
                }
                case "minimal-bar-clock":
                {
                    string pillText = $"{timeText}   |   {now.ToString("ddd MMM d", System.Globalization.CultureInfo.InvariantCulture)}   |   {_state.Settings.WeatherTempC:0}°C";
                    _renderer.FillCircle(18.0f * k, Height * 0.5f, 4.0f * k, accent);
                    _renderer.DrawTextWithFamily(pillText, new RectangleF(30.0f * k, 6.0f * k, Width - 42.0f * k, Height - 12.0f * k),
                        16.5f * k, fam, FontStyle.Bold, ink, StringAlignment.Near, StringAlignment.Center);
                    break;
                }
                case "bottom-left-editorial":
                default:
                {
                    float tSz = Math.Clamp(Height * 0.44f, 34.0f * k, 64.0f * k);
                    var tRect = new RectangleF(pad, 10.0f * k, Width - pad * 2, tSz * 1.15f);
                    _renderer.DrawTextWithFamily(timeText, new RectangleF(tRect.X, tRect.Y + 2.0f * k, tRect.Width, tRect.Height), tSz, fam, FontStyle.Bold, shadow, hAlign);
                    _renderer.DrawTextWithFamily(timeText, tRect, tSz, fam, FontStyle.Bold, ink, hAlign);
                    using (var pen = new Pen(Color.FromArgb(190, accent.R, accent.G, accent.B), 1.8f * k))
                        _renderer.G.DrawLine(pen, pad, tRect.Bottom + 4.0f * k, Math.Min(Width - pad, pad + 64.0f * k), tRect.Bottom + 4.0f * k);
                    _renderer.DrawTextWithFamily(label, new RectangleF(pad, tRect.Bottom + 10.0f * k, Width - pad * 2, 18.0f * k), 10.5f * k, fam, FontStyle.Bold, accent, hAlign);
                    _renderer.DrawTextWithFamily(now.ToString("dddd, MMMM d", System.Globalization.CultureInfo.InvariantCulture),
                        new RectangleF(pad, Height - 24.0f * k, Width - pad * 2, 18.0f * k), 10.5f * k, fam, FontStyle.Regular, muted, hAlign);
                    break;
                }
            }
        }

        private void DrawVinylPlayer(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 12.0f * k;
            var m = _state.Media;

            // Spinning vinyl record on the left
            float discSz = Math.Clamp(Height - pad * 2.0f, 64.0f * k, 92.0f * k);
            float cx = pad + discSz * 0.5f;
            float cy = Height * 0.5f;
            float rad = discSz * 0.5f;
            float angleDeg = m.IsPlaying ? (float)((Environment.TickCount64 * 0.045) % 360.0) : 0.0f;

            var g = _renderer.G;
            var prevState = g.Save();
            try
            {
                g.TranslateTransform(cx, cy);
                g.RotateTransform(angleDeg);

                // Outer matte-black vinyl body + subtle grooves
                using (var vinylBr = new SolidBrush(Color.FromArgb(245, 16, 16, 20)))
                    g.FillEllipse(vinylBr, -rad, -rad, discSz, discSz);
                using (var groovePen = new Pen(Color.FromArgb(34, 255, 255, 255), 0.9f))
                {
                    g.DrawEllipse(groovePen, -rad * 0.84f, -rad * 0.84f, discSz * 0.84f, discSz * 0.84f);
                    g.DrawEllipse(groovePen, -rad * 0.68f, -rad * 0.68f, discSz * 0.68f, discSz * 0.68f);
                }
                using (var sheenPen = new Pen(Color.FromArgb(52, 255, 255, 255), 1.4f))
                    g.DrawArc(sheenPen, -rad * 0.9f, -rad * 0.9f, discSz * 0.9f, discSz * 0.9f, -55, 50);

                // Center album art label
                float lblR = rad * 0.44f;
                var lblRect = new RectangleF(-lblR, -lblR, lblR * 2.0f, lblR * 2.0f);
                using (var clipPath = new GraphicsPath())
                {
                    clipPath.AddEllipse(lblRect);
                    g.SetClip(clipPath, CombineMode.Intersect);
                    if (m.HasSession && m.AlbumArt != null)
                    {
                        try { g.DrawImage(m.AlbumArt, lblRect); } catch { }
                    }
                    else
                    {
                        using var accBr = new SolidBrush(Color.FromArgb(220, accent.R, accent.G, accent.B));
                        g.FillEllipse(accBr, lblRect);
                    }
                }
                g.ResetClip();
                // Center spindle hole
                float holeR = 3.2f * k;
                using (var holeBr = new SolidBrush(Color.FromArgb(240, 14, 14, 18)))
                    g.FillEllipse(holeBr, -holeR, -holeR, holeR * 2.0f, holeR * 2.0f);
            }
            finally { g.Restore(prevState); }

            // Track title, artist & subtle controls on the right
            float tx = pad + discSz + 14.0f * k;
            float tw = Math.Max(80.0f, Width - tx - pad);
            string title = m.HasSession && !string.IsNullOrWhiteSpace(m.Title) ? m.Title : "Nothing Playing";
            string artist = m.HasSession && !string.IsNullOrWhiteSpace(m.Artist) ? m.Artist : "Play music to spin";

            _renderer.DrawTextStr(title, new RectangleF(tx, pad + 6.0f * k, tw, 22.0f * k), 12.2f * k, true, ink);
            _renderer.DrawTextStr(artist, new RectangleF(tx, pad + 28.0f * k, tw, 18.0f * k), 10.0f * k, false, muted);

            float btnY = Height - pad - 28.0f * k;
            float btnSz = 26.0f * k;
            float midX = tx + tw * 0.5f;
            var prevR = new RectangleF(midX - btnSz * 1.55f, btnY, btnSz, btnSz);
            var playR = new RectangleF(midX - btnSz * 0.5f, btnY, btnSz, btnSz);
            var nextR = new RectangleF(midX + btnSz * 0.55f, btnY, btnSz, btnSz);

            if (_renderer.IsHovered(prevR, _hoverX, _hoverY)) _renderer.FillCircle(prevR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, btnSz * 0.48f, Color.FromArgb(34, ink.R, ink.G, ink.B));
            _renderer.DrawLucideIcon("skip-back", prevR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, 12.0f * k, muted, 1.7f);
            _renderer.AddHitRegion("dw-vin-prev", prevR, () => { WindowsSystemHooks.MediaPreviousTrack(_state); ForceRenderNow(); });

            if (_renderer.IsHovered(playR, _hoverX, _hoverY)) _renderer.FillCircle(playR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, btnSz * 0.5f, Color.FromArgb(42, ink.R, ink.G, ink.B));
            _renderer.DrawLucideIcon(m.IsPlaying ? "pause" : "play", playR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, 13.5f * k, ink, 1.85f);
            _renderer.AddHitRegion("dw-vin-play", playR, () => { WindowsSystemHooks.MediaTogglePlayPause(_state); ForceRenderNow(); });

            if (_renderer.IsHovered(nextR, _hoverX, _hoverY)) _renderer.FillCircle(nextR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, btnSz * 0.48f, Color.FromArgb(34, ink.R, ink.G, ink.B));
            _renderer.DrawLucideIcon("skip-forward", nextR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, 12.0f * k, muted, 1.7f);
            _renderer.AddHitRegion("dw-vin-next", nextR, () => { WindowsSystemHooks.MediaNextTrack(_state); ForceRenderNow(); });
        }

        private void DrawAlbumCard(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            var m = _state.Media;
            var fullRect = new RectangleF(1.0f, 1.0f, Width - 2.0f, Height - 2.0f);
            float rad = 22.0f * k;

            using (var clip = RoundedPath(fullRect, rad))
            {
                Region prev = _renderer.G.Clip;
                _renderer.G.SetClip(clip, CombineMode.Intersect);
                if (m.HasSession && m.AlbumArt != null)
                {
                    try { _renderer.G.DrawImage(m.AlbumArt, fullRect); } catch { }
                }
                else
                {
                    using var bgGrad = new LinearGradientBrush(fullRect,
                        Color.FromArgb(235, 34, 38, 52), Color.FromArgb(245, 16, 18, 26), LinearGradientMode.ForwardDiagonal);
                    _renderer.G.FillRectangle(bgGrad, fullRect);
                    _renderer.DrawLucideIcon("music", Width * 0.5f, Height * 0.40f, 36.0f * k, Color.FromArgb(140, 255, 255, 255), 1.8f);
                }

                // Smooth bottom dark gradient scrim for crisp white title & playback icons
                var scrimRect = new RectangleF(0, Height * 0.42f, Width, Height * 0.58f);
                using (var scrim = new LinearGradientBrush(scrimRect, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(228, 8, 8, 12), 90.0f))
                    _renderer.G.FillRectangle(scrim, scrimRect);
                _renderer.G.Clip = prev;
            }
            _renderer.DrawRoundedRect(fullRect, rad, Color.FromArgb(46, 255, 255, 255), 1.0f);

            float pad = 12.0f * k;
            string title = m.HasSession && !string.IsNullOrWhiteSpace(m.Title) ? m.Title : "Nothing Playing";
            string artist = m.HasSession && !string.IsNullOrWhiteSpace(m.Artist) ? m.Artist : "meniq Music";
            _renderer.DrawTextStr(title, new RectangleF(pad, Height - 66.0f * k, Width - pad * 2.0f, 20.0f * k), 11.8f * k, true, Color.White);
            _renderer.DrawTextStr(artist, new RectangleF(pad, Height - 48.0f * k, Width - pad * 2.0f, 16.0f * k), 9.4f * k, false, Color.FromArgb(205, 232, 234, 242));

            float btnY = Height - 30.0f * k;
            float btnSz = 24.0f * k;
            float cx = Width * 0.5f;
            var prevR = new RectangleF(cx - 42.0f * k, btnY, btnSz, btnSz);
            var playR = new RectangleF(cx - btnSz * 0.5f, btnY, btnSz, btnSz);
            var nextR = new RectangleF(cx + 18.0f * k, btnY, btnSz, btnSz);

            _renderer.DrawLucideIcon("skip-back", prevR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, 11.5f * k, Color.FromArgb(225, 255, 255, 255), 1.7f);
            _renderer.AddHitRegion("dw-alb-prev", prevR, () => { WindowsSystemHooks.MediaPreviousTrack(_state); ForceRenderNow(); });

            _renderer.DrawLucideIcon(m.IsPlaying ? "pause" : "play", playR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, 13.5f * k, Color.White, 1.9f);
            _renderer.AddHitRegion("dw-alb-play", playR, () => { WindowsSystemHooks.MediaTogglePlayPause(_state); ForceRenderNow(); });

            _renderer.DrawLucideIcon("skip-forward", nextR.X + btnSz * 0.5f, btnY + btnSz * 0.5f, 11.5f * k, Color.FromArgb(225, 255, 255, 255), 1.7f);
            _renderer.AddHitRegion("dw-alb-next", nextR, () => { WindowsSystemHooks.MediaNextTrack(_state); ForceRenderNow(); });
        }

        private void DrawLyricsCard(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            var m = _state.Media;

            // Header: mini album cover + track title & artist
            float miniSz = 30.0f * k;
            var artR = new RectangleF(pad, pad, miniSz, miniSz);
            using (var clip = RoundedPath(artR, 7.0f * k))
            {
                Region prev = _renderer.G.Clip;
                _renderer.G.SetClip(clip, CombineMode.Intersect);
                if (m.HasSession && m.AlbumArt != null)
                {
                    try { _renderer.G.DrawImage(m.AlbumArt, artR); } catch { }
                }
                else
                {
                    _renderer.FillRoundedRect(artR, 7.0f * k, Color.FromArgb(48, accent.R, accent.G, accent.B));
                    _renderer.DrawLucideIcon("music", artR.X + miniSz * 0.5f, artR.Y + miniSz * 0.5f, 13.0f * k, ink, 1.7f);
                }
                _renderer.G.Clip = prev;
            }
            string title = m.HasSession && !string.IsNullOrWhiteSpace(m.Title) ? m.Title : "Live Lyrics";
            string artist = m.HasSession && !string.IsNullOrWhiteSpace(m.Artist) ? m.Artist : "Play a track to sync lyrics";
            _renderer.DrawTextStr(title, new RectangleF(artR.Right + 9.0f * k, pad - 1.0f, Width - artR.Right - pad - 12.0f * k, 17.0f * k), 10.6f * k, true, ink);
            _renderer.DrawTextStr(artist, new RectangleF(artR.Right + 9.0f * k, pad + 15.0f * k, Width - artR.Right - pad - 12.0f * k, 15.0f * k), 8.8f * k, false, muted);

            // Synced multi-line lyrics body
            float bodyTop = pad + miniSz + 14.0f * k;
            float bodyBottom = Height - 20.0f * k;
            var lines = m.Lyrics;
            if (lines == null || lines.Count == 0)
            {
                string msg = m.LyricsFetching ? "Fetching synced lyrics..." : (m.HasSession ? "No synced lyrics for this track" : "Waiting for music...");
                _renderer.DrawTextStr(msg, new RectangleF(pad, bodyTop + 40.0f * k, Width - pad * 2.0f, 36.0f * k),
                    10.2f * k, false, muted, hAlign: StringAlignment.Center);
            }
            else
            {
                int activeIdx = 0;
                double pos = m.PositionSec;
                for (int i = 0; i < lines.Count; ++i)
                {
                    if (lines[i].TimestampSec <= pos + 0.25) activeIdx = i;
                    else break;
                }
                int start = Math.Max(0, activeIdx - 2);
                float ly = bodyTop;
                float lineStep = 34.0f * k;
                for (int i = start; i < lines.Count && ly + 24.0f * k <= bodyBottom; ++i)
                {
                    bool isCur = i == activeIdx;
                    int dist = Math.Abs(i - activeIdx);
                    int alpha = isCur ? 255 : (dist == 1 ? 148 : 88);
                    Color lineCol = Color.FromArgb(alpha, ink.R, ink.G, ink.B);
                    _renderer.DrawTextStr(lines[i].Text, new RectangleF(pad, ly, Width - pad * 2.0f, 30.0f * k),
                        (isCur ? 12.8f : 11.4f) * k, isCur, lineCol);
                    ly += lineStep;
                }
            }

            // Thin bottom progress bar
            float barW = Width - pad * 2.0f;
            float barY = Height - 11.0f * k;
            var trackR = new RectangleF(pad, barY, barW, 3.0f * k);
            _renderer.FillRoundedRect(trackR, 1.5f * k, Color.FromArgb(42, ink.R, ink.G, ink.B));
            float prog = m.DurationSec > 0.1 ? Math.Clamp((float)(m.PositionSec / m.DurationSec), 0.0f, 1.0f) : 0.0f;
            if (prog > 0.005f)
                _renderer.FillRoundedRect(new RectangleF(pad, barY, barW * prog, 3.0f * k), 1.5f * k, Color.FromArgb(225, ink.R, ink.G, ink.B));
        }

        private void DrawNowPlaying(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            var m = _state.Media;
            bool albumGrad = StyleMode == 0 && _state.Settings.CardBackground == CardBackgroundMode.AlbumColours && m.HasSession;
            Color primaryInk = albumGrad ? Color.FromArgb(255, 250, 250, 252) : ink;
            Color secondaryInk = albumGrad ? Color.FromArgb(215, 236, 238, 246) : muted;

            // Album Art / Song Logo on the left
            float artSz = Math.Clamp(Height - pad * 2.0f - 10.0f * k, 46.0f * k, 74.0f * k);
            var artRect = new RectangleF(pad, (Height - artSz - 6.0f * k) * 0.5f, artSz, artSz);
            float artR = 14.0f * k;
            using (var artClip = RoundedPath(artRect, artR))
            {
                Region prev = _renderer.G.Clip;
                _renderer.G.SetClip(artClip, CombineMode.Intersect);
                if (m.HasSession && m.AlbumArt != null)
                {
                    try { _renderer.G.DrawImage(m.AlbumArt, artRect); } catch { }
                }
                else
                {
                    _renderer.FillRoundedRect(artRect, artR, Color.FromArgb(46, accent.R, accent.G, accent.B));
                    _renderer.DrawLucideIcon("music", artRect.X + artRect.Width * 0.5f, artRect.Y + artRect.Height * 0.5f, 24.0f * k, primaryInk, 1.8f);
                }
                _renderer.G.Clip = prev;
                _renderer.DrawRoundedRect(artRect, artR, Color.FromArgb(55, 255, 255, 255), 1.0f);
            }

            // Transport controls on the right: Prev | Play/Pause | Next
            float playSz = 34.0f * k;
            float skipSz = 24.0f * k;
            float ctrlGap = 4.0f * k;
            float nextX = Width - pad - skipSz;
            float playX = nextX - ctrlGap - playSz;
            float prevX = playX - ctrlGap - skipSz;
            float ctrlCy = artRect.Y + artSz * 0.5f;

            var prevRect = new RectangleF(prevX, ctrlCy - skipSz * 0.5f, skipSz, skipSz);
            var playRect = new RectangleF(playX, ctrlCy - playSz * 0.5f, playSz, playSz);
            var nextRect = new RectangleF(nextX, ctrlCy - skipSz * 0.5f, skipSz, skipSz);

            bool prevHov = _renderer.IsHovered(prevRect, _hoverX, _hoverY);
            bool playHov = _renderer.IsHovered(playRect, _hoverX, _hoverY);
            bool nextHov = _renderer.IsHovered(nextRect, _hoverX, _hoverY);

            if (prevHov) _renderer.FillCircle(prevRect.X + skipSz * 0.5f, ctrlCy, skipSz * 0.5f, Color.FromArgb(36, primaryInk.R, primaryInk.G, primaryInk.B));
            _renderer.DrawLucideIcon("skip-back", prevRect.X + skipSz * 0.5f, ctrlCy, 13.5f * k, primaryInk, 1.7f);
            _renderer.AddHitRegion("dw-np-prev", prevRect, () =>
            {
                WindowsSystemHooks.MediaPreviousTrack(_state);
                ForceRenderNow();
            });

            Color btnFill = Color.FromArgb(playHov ? 255 : 230, primaryInk.R, primaryInk.G, primaryInk.B);
            _renderer.FillCircle(playRect.X + playSz * 0.5f, ctrlCy, playSz * 0.5f, btnFill);
            Color glyphCol = ThemeSpec.AdaptiveInkForBackground(primaryInk);
            _renderer.DrawLucideIcon(m.IsPlaying ? "pause" : "play",
                playRect.X + playSz * 0.5f + (m.IsPlaying ? 0.0f : 1.0f * k),
                ctrlCy, 15.0f * k, glyphCol, 1.8f);
            _renderer.AddHitRegion("dw-np-play", playRect, () =>
            {
                WindowsSystemHooks.MediaTogglePlayPause(_state);
                ForceRenderNow();
            });

            if (nextHov) _renderer.FillCircle(nextRect.X + skipSz * 0.5f, ctrlCy, skipSz * 0.5f, Color.FromArgb(36, primaryInk.R, primaryInk.G, primaryInk.B));
            _renderer.DrawLucideIcon("skip-forward", nextRect.X + skipSz * 0.5f, ctrlCy, 13.5f * k, primaryInk, 1.7f);
            _renderer.AddHitRegion("dw-np-next", nextRect, () =>
            {
                WindowsSystemHooks.MediaNextTrack(_state);
                ForceRenderNow();
            });

            // Song Title & Author in the middle
            float textX = artRect.Right + 10.0f * k;
            float textW = Math.Max(48.0f, prevX - textX - 8.0f * k);
            string title = m.HasSession && !string.IsNullOrWhiteSpace(m.Title) ? m.Title : "Nothing playing";
            string author = m.HasSession && !string.IsNullOrWhiteSpace(m.Artist) ? m.Artist : "Play music on Spotify or web";
            _renderer.DrawTextStr(title, new RectangleF(textX, artRect.Y + 6.0f * k, textW, 22.0f * k), 12.5f * k, true, primaryInk);
            _renderer.DrawTextStr(author, new RectangleF(textX, artRect.Y + 29.0f * k, textW, 18.0f * k), 10.0f * k, false, secondaryInk);

            // Interactive progress/seek bar along the bottom
            float barY = Height - 13.0f * k;
            float barW = Width - pad * 2.0f;
            float prog = (m.HasSession && m.DurationSec > 0.1) ? Math.Clamp((float)(m.PositionSec / m.DurationSec), 0.0f, 1.0f) : 0.0f;
            Color barCol = _state.Settings.AccentColorArgb != 0
                ? Color.FromArgb(255, Color.FromArgb(_state.Settings.AccentColorArgb))
                : Color.FromArgb(255, 248, 248, 250);
            float barLum = (0.2126f * barCol.R + 0.7152f * barCol.G + 0.0722f * barCol.B) / 255.0f;
            if (barLum < 0.26f) barCol = Color.FromArgb(255, 248, 248, 250);
            _renderer.FillRoundedRect(new RectangleF(pad, barY, barW, 4.0f * k), 2.0f * k, Color.FromArgb(52, primaryInk.R, primaryInk.G, primaryInk.B));
            if (prog > 0.005f)
                _renderer.FillRoundedRect(new RectangleF(pad, barY, Math.Max(4.0f * k, barW * prog), 4.0f * k), 2.0f * k, barCol);
            if (m.HasSession && m.DurationSec > 0.1)
            {
                _renderer.AddHitRegion("dw-np-seek", new RectangleF(pad, barY - 8.0f * k, barW, 20.0f * k), null, normX =>
                {
                    WindowsSystemHooks.SeekMediaPosition(_state, normX * m.DurationSec);
                    ForceRenderNow();
                });
            }
        }

        private void DrawFlipClock(DateTime now, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            float gap = 10.0f * k;
            float cardW = (Width - pad * 2.0f - gap) * 0.5f;
            float cardH = Height - pad * 2.0f - 14.0f * k;
            float cardY = pad;
            bool use24 = _state.Settings.Use24HourClock;
            string hh = use24 ? now.ToString("HH") : now.ToString("hh");
            string mm = now.ToString("mm");

            void DrawFlap(float x, string val, string corner)
            {
                var r = new RectangleF(x, cardY, cardW, cardH);
                _renderer.FillRoundedRect(r, 12.0f * k, Color.FromArgb(42, 0, 0, 0));
                _renderer.DrawRoundedRect(r, 12.0f * k, Color.FromArgb(36, ink.R, ink.G, ink.B), 1.0f);
                _renderer.DrawTextStr(val, r, 36.0f * k, true, ink, mono: true, hAlign: StringAlignment.Center);
                // Split-flap horizontal hinge line
                float midY = r.Y + r.Height * 0.5f;
                _renderer.DrawLine(r.X + 2.0f, midY, r.Right - 2.0f, midY, Color.FromArgb(110, 0, 0, 0), 1.5f * k);
                if (!string.IsNullOrEmpty(corner))
                {
                    _renderer.DrawTextStr(corner, new RectangleF(r.X + 7.0f * k, r.Y + 4.0f * k, 32.0f * k, 14.0f * k), 8.2f * k, true, muted);
                }
            }
            DrawFlap(pad, hh, use24 ? "" : now.ToString("tt"));
            DrawFlap(pad + cardW + gap, mm, "");

            _renderer.DrawTextStr($"{now:ddd, MMM d}  ·  :{now:ss}",
                new RectangleF(pad, Height - 18.0f * k, Width - pad * 2.0f, 14.0f * k),
                8.8f * k, true, muted, mono: true, hAlign: StringAlignment.Center);
        }

        private void DrawNetSpeed(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            float down = _state.Telemetry.NetDownKbps;
            float up = _state.Telemetry.NetUpKbps;
            _renderer.DrawTextStr("NETWORK", new RectangleF(pad, pad - 2.0f * k, Width - pad * 2.0f, 14.0f * k), 8.4f * k, true, muted);

            float colW = (Width - pad * 2.0f - 8.0f * k) * 0.5f;
            float valY = pad + 18.0f * k;
            Color dlCol = Color.FromArgb(255, 48, 209, 88);
            Color ulCol = Color.FromArgb(255, 64, 156, 255);

            _renderer.DrawTextStr("\u2193 DOWN", new RectangleF(pad, valY, colW, 13.0f * k), 8.0f * k, true, dlCol);
            _renderer.DrawTextStr(FormatRate(down), new RectangleF(pad, valY + 13.0f * k, colW, 22.0f * k), 13.5f * k, true, ink, mono: true);

            _renderer.DrawTextStr("\u2191 UP", new RectangleF(pad + colW + 8.0f * k, valY, colW, 13.0f * k), 8.0f * k, true, ulCol);
            _renderer.DrawTextStr(FormatRate(up), new RectangleF(pad + colW + 8.0f * k, valY + 13.0f * k, colW, 22.0f * k), 13.5f * k, true, ink, mono: true);

            var sparkR = new RectangleF(pad, Height - 32.0f * k, Width - pad * 2.0f, 20.0f * k);
            _renderer.FillRoundedRect(sparkR, 6.0f * k, Color.FromArgb(22, ink.R, ink.G, ink.B));
            Array.Copy(_netHist, 1, _netHist, 0, _netHist.Length - 1);
            _netHist[_netHist.Length - 1] = down;
            float maxNet = 500.0f;
            for (int i = 0; i < _netHist.Length; ++i) if (_netHist[i] > maxNet) maxNet = _netHist[i];
            DrawSparkline(sparkR, _netHist, dlCol, maxNet);
        }

        private void DrawCountdown(DateTime now, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            string label = "Next Weekend";
            DateTime target = now.Date.AddDays(((int)DayOfWeek.Saturday - (int)now.DayOfWeek + 7) % 7);
            if (target <= now) target = target.AddDays(7);

            // Prefer the user's next upcoming reminder if one exists
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ReminderItem nextRem = null;
            foreach (var r in _state.Reminders)
            {
                if (!r.Completed && r.DueTimestampMs > nowUnix && (nextRem == null || r.DueTimestampMs < nextRem.DueTimestampMs))
                    nextRem = r;
            }
            if (nextRem != null)
            {
                label = string.IsNullOrWhiteSpace(nextRem.Title) ? "Upcoming Reminder" : nextRem.Title;
                target = DateTimeOffset.FromUnixTimeMilliseconds(nextRem.DueTimestampMs).LocalDateTime;
            }

            TimeSpan left = target > now ? (target - now) : TimeSpan.Zero;
            _renderer.DrawTextStr("COUNTDOWN", new RectangleF(pad, pad - 2.0f * k, Width - pad * 2.0f, 14.0f * k), 8.2f * k, true, accent);
            _renderer.DrawTextStr(label, new RectangleF(pad, pad + 13.0f * k, Width - pad * 2.0f, 18.0f * k), 11.2f * k, true, ink);

            string big = left.Days > 0
                ? $"{left.Days}d {left.Hours:D2}h {left.Minutes:D2}m"
                : $"{left.Hours:D2}h {left.Minutes:D2}m {left.Seconds:D2}s";
            _renderer.DrawTextStr(big, new RectangleF(pad, pad + 36.0f * k, Width - pad * 2.0f, 34.0f * k), 21.0f * k, true, ink, mono: true);
            _renderer.DrawTextStr(target.ToString("ddd, MMM d · h:mm tt"), new RectangleF(pad, Height - 20.0f * k, Width - pad * 2.0f, 14.0f * k), 8.5f * k, false, muted);
        }

        private int _friendsPlatformFilter = 0; // 0 = All, 1 = Discord, 2 = Xbox, 3 = Steam

        private void DrawOnlineFriends(Color ink, Color muted, Color faint, Color accent)
        {
            OnlineFriendsService.RefreshIfStale(_state);
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;

            List<OnlineFriendInfo> snapshot;
            bool loading;
            string statusNote;
            lock (_state.SyncRoot)
            {
                loading = _state.OnlineFriends.Loading;
                statusNote = _state.OnlineFriends.StatusNote ?? "";
                snapshot = new List<OnlineFriendInfo>(_state.OnlineFriends.Friends);
            }

            var filtered = new List<OnlineFriendInfo>(snapshot.Count);
            foreach (var f in snapshot)
            {
                if (_friendsPlatformFilter == 0 ||
                    (_friendsPlatformFilter == 1 && f.Platform == FriendPlatform.Discord) ||
                    (_friendsPlatformFilter == 2 && f.Platform == FriendPlatform.Xbox) ||
                    (_friendsPlatformFilter == 3 && f.Platform == FriendPlatform.Steam))
                {
                    filtered.Add(f);
                }
            }

            // Header row: title + online count + Refresh + Setup
            _renderer.DrawTextStr("ONLINE FRIENDS", new RectangleF(pad, pad, 130.0f * k, 16.0f * k), 8.6f * k, true, muted);
            string badge = $"{filtered.Count}";
            var badgeR = new RectangleF(pad + 102.0f * k, pad + 1.0f * k, 24.0f * k, 14.0f * k);
            _renderer.FillRoundedRect(badgeR, 7.0f * k, Color.FromArgb(46, 48, 209, 88));
            _renderer.DrawTextStr(badge, badgeR, 8.0f * k, true, Color.FromArgb(255, 72, 232, 114), mono: true, hAlign: StringAlignment.Center);

            var setupR = new RectangleF(Width - pad - 68.0f * k, pad - 1.0f * k, 42.0f * k, 16.0f * k);
            _renderer.FillRoundedRect(setupR, 7.0f * k, Color.FromArgb(28, ink.R, ink.G, ink.B));
            _renderer.DrawTextStr("Keys", setupR, 7.8f * k, true, ink, hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("dw-friends-keys", setupR, () => PromptFriendsKeys(_state));

            var refR = new RectangleF(Width - pad - 22.0f * k, pad - 1.0f * k, 22.0f * k, 16.0f * k);
            _renderer.FillRoundedRect(refR, 7.0f * k, Color.FromArgb(28, ink.R, ink.G, ink.B));
            _renderer.DrawTextStr(loading ? "…" : "\u21BB", refR, 8.6f * k, true, ink, hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("dw-friends-refresh", refR, () => OnlineFriendsService.RefreshIfStale(_state, force: true));

            // Platform filter chips: All · Discord · Xbox · Steam
            float chipY = pad + 20.0f * k;
            (string Label, int FilterIdx, Color Col)[] chips =
            {
                ("All",     0, accent),
                ("Discord", 1, Color.FromArgb(255, 88, 101, 242)),
                ("Xbox",    2, Color.FromArgb(255, 16, 156, 36)),
                ("Steam",   3, Color.FromArgb(255, 42, 157, 244))
            };
            float cx = pad;
            for (int c = 0; c < chips.Length; ++c)
            {
                float cw = (c == 0 ? 34.0f : 56.0f) * k;
                var cr = new RectangleF(cx, chipY, cw, 18.0f * k);
                bool active = _friendsPlatformFilter == chips[c].FilterIdx;
                _renderer.FillRoundedRect(cr, 9.0f * k, active
                    ? Color.FromArgb(72, chips[c].Col.R, chips[c].Col.G, chips[c].Col.B)
                    : Color.FromArgb(20, ink.R, ink.G, ink.B));
                _renderer.DrawTextStr(chips[c].Label, cr, 7.8f * k, active, active ? ink : muted, hAlign: StringAlignment.Center);
                int capIdx = chips[c].FilterIdx;
                _renderer.AddHitRegion($"dw-friends-flt-{c}", cr, () => { _friendsPlatformFilter = capIdx; RenderNow(); });
                cx += cw + 5.0f * k;
            }

            float listY = chipY + 24.0f * k;
            if (filtered.Count == 0)
            {
                string msg = string.IsNullOrWhiteSpace(statusNote) ? "No friends online" : statusNote;
                _renderer.DrawTextStr(msg, new RectangleF(pad, listY + 22.0f * k, Width - pad * 2.0f, 34.0f * k),
                    9.4f * k, false, muted, hAlign: StringAlignment.Center, noWrap: false);
                return;
            }

            int maxRows = 4;
            float rowH = 30.0f * k;
            for (int i = 0; i < Math.Min(maxRows, filtered.Count); ++i)
            {
                var f = filtered[i];
                float ry = listY + i * rowH;
                Color platCol = f.Platform switch
                {
                    FriendPlatform.Discord => Color.FromArgb(255, 88, 101, 242),
                    FriendPlatform.Xbox => Color.FromArgb(255, 16, 156, 36),
                    _ => Color.FromArgb(255, 42, 157, 244)
                };
                string platTag = f.Platform switch
                {
                    FriendPlatform.Discord => "D",
                    FriendPlatform.Xbox => "X",
                    _ => "S"
                };

                var pBadge = new RectangleF(pad, ry + 5.0f * k, 18.0f * k, 18.0f * k);
                _renderer.FillRoundedRect(pBadge, 6.0f * k, Color.FromArgb(220, platCol.R, platCol.G, platCol.B));
                _renderer.DrawTextStr(platTag, pBadge, 8.2f * k, true, Color.White, hAlign: StringAlignment.Center);

                Color dotCol = f.Status.Equals("Away", StringComparison.OrdinalIgnoreCase)
                    ? Color.FromArgb(255, 255, 190, 40)
                    : f.Status.Equals("Busy", StringComparison.OrdinalIgnoreCase)
                        ? Color.FromArgb(255, 255, 84, 74)
                        : Color.FromArgb(255, 48, 209, 88);
                _renderer.FillCircle(pBadge.Right - 1.5f * k, pBadge.Bottom - 1.5f * k, 3.0f * k, dotCol);

                float tx = pBadge.Right + 8.0f * k;
                float tw = Width - tx - pad;
                if (!string.IsNullOrWhiteSpace(f.Activity))
                {
                    _renderer.DrawTextStr(f.Name, new RectangleF(tx, ry + 1.0f * k, tw, 14.0f * k), 9.4f * k, true, ink);
                    _renderer.DrawTextStr(f.Activity, new RectangleF(tx, ry + 14.5f * k, tw, 12.0f * k), 7.8f * k, false, muted);
                }
                else
                {
                    _renderer.DrawTextStr(f.Name, new RectangleF(tx, ry + 5.0f * k, tw - 48.0f * k, 16.0f * k), 9.6f * k, true, ink);
                    _renderer.DrawTextStr(f.Status, new RectangleF(Width - pad - 52.0f * k, ry + 6.0f * k, 52.0f * k, 14.0f * k), 7.8f * k, false, dotCol, hAlign: StringAlignment.Far);
                }
            }
        }

        private static void PromptFriendsKeys(GlobalAppState state)
        {
            string steamCurrent = CredentialStore.Read(FeatureCredentialTargets.SteamApiKey);
            string steamNew = TextPromptForm.AskSecret(
                "Steam Web API Key",
                "Optional: paste your Steam Web API key (steamcommunity.com/dev/apikey) to show online Steam friends. Leave blank to keep/skip.",
                steamCurrent);
            if (steamNew != null && steamNew != steamCurrent)
            {
                if (string.IsNullOrWhiteSpace(steamNew)) CredentialStore.Delete(FeatureCredentialTargets.SteamApiKey);
                else CredentialStore.Save(FeatureCredentialTargets.SteamApiKey, steamNew.Trim());
            }

            string xboxCurrent = CredentialStore.Read(FeatureCredentialTargets.XboxApiKey);
            string xboxNew = TextPromptForm.AskSecret(
                "Xbox Live API Key (OpenXBL)",
                "Optional: paste your OpenXBL API key (xbl.io) to show online Xbox friends. Leave blank to keep/skip.",
                xboxCurrent);
            if (xboxNew != null && xboxNew != xboxCurrent)
            {
                if (string.IsNullOrWhiteSpace(xboxNew)) CredentialStore.Delete(FeatureCredentialTargets.XboxApiKey);
                else CredentialStore.Save(FeatureCredentialTargets.XboxApiKey, xboxNew.Trim());
            }
            OnlineFriendsService.RefreshIfStale(state, force: true);
        }

        private void DrawDailyQuote(Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 16.0f * k;
            string q = CuratedQuotes[_quoteIndex % CuratedQuotes.Length];
            _renderer.DrawTextStr("\u201C", new RectangleF(pad - 2.0f * k, pad - 8.0f * k, 24.0f * k, 28.0f * k), 24.0f * k, true, accent);
            _renderer.DrawTextStr(q, new RectangleF(pad, pad + 14.0f * k, Width - pad * 2.0f, Height - pad * 2.0f - 24.0f * k),
                11.4f * k, true, ink, vAlign: StringAlignment.Center, noWrap: false);
            _renderer.DrawTextStr("Click for next quote", new RectangleF(pad, Height - 19.0f * k, Width - pad * 2.0f, 13.0f * k),
                8.0f * k, false, muted, hAlign: StringAlignment.Far);
            _renderer.AddHitRegion("dw-quote-next", new RectangleF(pad, pad, Width - pad * 2.0f, Height - pad * 2.0f), () =>
            {
                _quoteIndex = (_quoteIndex + 1) % CuratedQuotes.Length;
                RenderNow();
            });
        }

        private void DrawCustomTile(Color ink, Color muted, Color faint, Color accent)
        {
            float k = ScalePercent / 100.0f;
            string arch = (Archetype ?? "").Trim().ToLowerInvariant();
            string fam = string.IsNullOrWhiteSpace(CustomFontFamily) ? "Segoe UI" : CustomFontFamily;
            if (arch == "astronomy-moon")
            {
                var moon = DesktopTemplateService.ComputeMoonPhase(DateTime.UtcNow);
                float pad = 14.0f * k;
                float orbR = 20.0f * k;
                float cx = pad + orbR;
                float cy = Height * 0.5f;
                using (var orbBr = new SolidBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)))
                    _renderer.G.FillEllipse(orbBr, cx - orbR, cy - orbR, orbR * 2, orbR * 2);
                using (var orbPen = new Pen(Color.FromArgb(165, accent.R, accent.G, accent.B), 1.4f * k))
                    _renderer.G.DrawEllipse(orbPen, cx - orbR, cy - orbR, orbR * 2, orbR * 2);
                _renderer.DrawTextStr(moon.Glyph, new RectangleF(cx - orbR, cy - orbR, orbR * 2, orbR * 2), 18.0f * k, false, ink, hAlign: StringAlignment.Center);
                float tx = cx + orbR + 12.0f * k;
                float tw = Math.Max(70.0f, Width - tx - pad);
                string top = string.IsNullOrWhiteSpace(CustomLabel) ? "LUNAR TELEMETRY" : CustomLabel.ToUpperInvariant();
                _renderer.DrawTextWithFamily(top, new RectangleF(tx, 14.0f * k, tw, 16.0f * k), 8.8f * k, fam, FontStyle.Bold, accent);
                _renderer.DrawTextWithFamily(moon.PhaseName, new RectangleF(tx, 34.0f * k, tw, 22.0f * k), 13.0f * k, fam, FontStyle.Bold, ink);
                _renderer.DrawTextWithFamily($"{moon.IlluminationPercent}% Illuminated", new RectangleF(tx, Height - 30.0f * k, tw, 18.0f * k), 10.0f * k, fam, FontStyle.Regular, muted);
                return;
            }
            if (arch == "matchday-badge" || arch == "accent-stripe")
            {
                using (var sp = new Pen(accent, 3.5f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    _renderer.G.DrawLine(sp, 14.0f * k, 14.0f * k, 14.0f * k, Height - 14.0f * k);
                string lbl = string.IsNullOrWhiteSpace(CustomLabel) ? "MATCHDAY · LIVE" : CustomLabel.ToUpperInvariant();
                _renderer.DrawTextWithFamily(lbl, new RectangleF(26.0f * k, 16.0f * k, Width - 38.0f * k, 20.0f * k), 10.5f * k, fam, FontStyle.Bold, accent);
                _renderer.DrawTextWithFamily($"{_state.Settings.WeatherTempC:0}°C · {_state.Settings.WeatherCity}",
                    new RectangleF(26.0f * k, 40.0f * k, Width - 38.0f * k, 22.0f * k), 12.5f * k, fam, FontStyle.Bold, ink);
                int batPct3 = (int)Math.Clamp(Math.Round(SystemInformation.PowerStatus.BatteryLifePercent * 100.0f), 0, 100);
                _renderer.DrawTextWithFamily($"BAT {batPct3}% · CPU {_state.Telemetry.CpuPercent:0}%",
                    new RectangleF(26.0f * k, Height - 28.0f * k, Width - 38.0f * k, 18.0f * k), 9.5f * k, fam, FontStyle.Regular, muted);
                return;
            }
            if (_state.CustomTiles.Count == 0)
            {
                _renderer.DrawTextStr("\u25A2", new RectangleF(16, 18, Width - 32, 34), 24.0f * k, false, faint, hAlign: StringAlignment.Center);
                _renderer.DrawTextStr("Local tile", new RectangleF(16, 60, Width - 32, 18), 10.0f * k, true, ink, hAlign: StringAlignment.Center);
                _renderer.DrawTextStr("POST /tile to 127.0.0.1:47823", new RectangleF(16, 80, Width - 32, 18), 8.0f * k, false, muted, hAlign: StringAlignment.Center);
                return;
            }

            CustomTileData tile = _state.CustomTiles[0];
            _renderer.FillCircle(24, 24, 4.0f * k, accent);
            _renderer.DrawTextStr(tile.Title.ToUpperInvariant(), new RectangleF(36, 14, Width - 56, 20), 9.0f * k, true, muted, mono: true);
            _renderer.DrawTextStr(tile.Value, new RectangleF(16, 38, Width - 32, 42), 26.0f * k, true, ink, mono: true);
            if (!string.IsNullOrEmpty(tile.Subtitle))
                _renderer.DrawTextStr(tile.Subtitle, new RectangleF(16, Height - 28.0f * k, Width - 32, 18), 8.5f * k, false, faint);

            _renderer.AddHitRegion("tile-cycle", new RectangleF(2, 2, Width - 4, Height - 4), () =>
            {
                if (_state.CustomTiles.Count > 1)
                {
                    lock (_state.SyncRoot)
                    {
                        CustomTileData first = _state.CustomTiles[0];
                        _state.CustomTiles.RemoveAt(0);
                        _state.CustomTiles.Add(first);
                    }
                }
                RenderNow();
            });
        }

        private static void DrawTrackedFontLine(Graphics g, Font font, string text, float centerX, float top, float tracking, Color color)
        {
            using (font)
            using (var brush = new SolidBrush(color))
            using (var fmt = StringFormat.GenericTypographic)
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                if (string.IsNullOrEmpty(text)) return;
                float[] widths = new float[text.Length];
                float totalW = 0.0f;
                for (int i = 0; i < text.Length; ++i)
                {
                    widths[i] = g.MeasureString(text[i].ToString(), font, 1000, fmt).Width;
                    totalW += widths[i];
                    if (i < text.Length - 1) totalW += tracking;
                }
                float cx = centerX - totalW * 0.5f;
                for (int i = 0; i < text.Length; ++i)
                {
                    g.DrawString(text[i].ToString(), font, brush, cx, top, fmt);
                    cx += widths[i] + tracking;
                }
            }
        }

        private static GraphicsPath RoundedPath(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(2.0f, radius * 2.0f);
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void CycleSmartStack(int delta)
        {
            if (StackTypes.Count == 0)
                StackTypes = new List<int>(_state?.Settings?.DefaultSmartStackTypes ?? new List<int> { 26, 27, 28, 29 });
            int count = Math.Max(1, StackTypes.Count);
            ActiveStackIndex = (ActiveStackIndex + (delta > 0 ? 1 : -1) + count) % count;
            _stackAnimOffset = delta > 0 ? 1.0f : -1.0f;
            if (_stackAnimTimer == null && !_previewOnly)
            {
                _stackAnimTimer = new System.Windows.Forms.Timer { Interval = 16 };
                _stackAnimTimer.Tick += (_, _) =>
                {
                    _stackAnimOffset *= 0.72f;
                    if (Math.Abs(_stackAnimOffset) < 0.015f)
                    {
                        _stackAnimOffset = 0.0f;
                        _stackAnimTimer.Stop();
                    }
                    if (!IsDisposed && Visible) RenderNow();
                };
            }
            _stackAnimTimer?.Start();
            RenderNow();
            AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
        }

        private void DrawRoundArcRing(float cx, float cy, float radius, float stroke, float fraction, Color trackCol, Color ringCol, bool glow = false)
        {
            Graphics g = _renderer.G;
            var rc = new RectangleF(cx - radius, cy - radius, radius * 2.0f, radius * 2.0f);
            using var trackPen = new Pen(trackCol, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawEllipse(trackPen, rc);
            float sweep = Math.Clamp(fraction, 0.0f, 1.0f) * 360.0f;
            if (sweep < 2.0f) return;
            if (glow)
            {
                using var glowPen = new Pen(Color.FromArgb(62, ringCol.R, ringCol.G, ringCol.B), stroke + 4.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(glowPen, rc, -90.0f, sweep);
            }
            using var ringPen = new Pen(ringCol, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(ringPen, rc, -90.0f, sweep);
        }

        private void DrawIosSmartStack(RectangleF box, DateTime now, Color ink, Color muted, Color faint, Color accent)
        {
            if (StackTypes.Count == 0)
                StackTypes = new List<int>(_state?.Settings?.DefaultSmartStackTypes ?? new List<int> { 26, 27, 28, 29 });
            int count = Math.Max(1, StackTypes.Count);
            int idx = Math.Clamp(ActiveStackIndex, 0, count - 1);
            WidgetType activeType = Enum.IsDefined(typeof(WidgetType), StackTypes[idx])
                ? (WidgetType)StackTypes[idx]
                : WidgetType.IosWeatherSky;

            Graphics g = _renderer.G;
            float r = Math.Clamp(CornerRadiusDip, 12.0f, 32.0f);
            using var clipPath = RoundedPath(box, r);
            Region oldClip = g.Clip;
            g.SetClip(clipPath, CombineMode.Intersect);
            float yShift = _stackAnimOffset * (box.Height * 0.28f);
            if (Math.Abs(yShift) > 0.5f) g.TranslateTransform(0, yShift);

            var innerBox = new RectangleF(box.X, box.Y, box.Width - 10.0f, box.Height);
            switch (activeType)
            {
                case WidgetType.IosBatteryRings: DrawIosBatteryRings(innerBox, ink, muted, faint, accent); break;
                case WidgetType.IosWeatherSky: DrawIosWeatherSky(box, now, ink, muted, accent); break;
                case WidgetType.IosActivityRings: DrawIosActivityRings(innerBox, ink, muted, accent); break;
                case WidgetType.IosCalendarCountdown: DrawIosCalendarCountdown(innerBox, now, ink, muted, accent); break;
                case WidgetType.IosWorldClock: DrawIosWorldClock(innerBox, now, ink, muted, accent); break;
                case WidgetType.IosPhotosMemory: DrawIosPhotosMemory(box, ink, muted, accent); break;
                case WidgetType.IosNowPlaying: DrawIosNowPlaying(innerBox, ink, muted, accent); break;
                default: DrawIosWeatherSky(box, now, ink, muted, accent); break;
            }
            if (Math.Abs(yShift) > 0.5f) g.TranslateTransform(0, -yShift);
            g.Clip = oldClip;

            // Apple Smart Stack right-edge translucent pagination dots (clickable!)
            float k = ScalePercent / 100.0f;
            float dotSpacing = 10.0f * k;
            float totalH = (count - 1) * dotSpacing;
            float dotsX = box.Right - 11.0f * k;
            float dotsTop = box.Y + (box.Height - totalH) * 0.5f;
            var stackPill = new RectangleF(dotsX - 5.0f * k, dotsTop - 7.0f * k, 10.0f * k, totalH + 14.0f * k);
            _renderer.FillRoundedRect(stackPill, 5.0f * k, Color.FromArgb(65, 0, 0, 0));

            for (int i = 0; i < count; ++i)
            {
                float dy = dotsTop + i * dotSpacing;
                bool active = i == idx;
                Color dCol = active ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(95, 255, 255, 255);
                _renderer.FillCircle(dotsX, dy, (active ? 2.6f : 1.9f) * k, dCol);
                int capI = i;
                var hitR = new RectangleF(dotsX - 9.0f * k, dy - 5.0f * k, 18.0f * k, 10.0f * k);
                _renderer.AddHitRegion($"ios-stack-dot-{i}", hitR, () =>
                {
                    int delta = capI >= ActiveStackIndex ? 1 : -1;
                    ActiveStackIndex = capI;
                    _stackAnimOffset = delta * 0.7f;
                    RenderNow();
                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
                });
            }
        }

        private void DrawIosBatteryRings(RectangleF box, Color ink, Color muted, Color faint, Color accent)
        {
            IosWidgetTelemetryService.EnsureBluetoothBatteriesFresh(_state);
            float k = ScalePercent / 100.0f;
            bool small = box.Width < 250.0f * k;
            float pad = 14.0f * k;

            var items = new List<(string Name, int Percent, bool Charging, string Icon)>();
            var t = _state.Telemetry;
            if (t.HasBattery || SystemInformation.PowerStatus.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery)
            {
                int lPct = t.HasBattery ? t.BatteryPercent : Math.Clamp((int)Math.Round(SystemInformation.PowerStatus.BatteryLifePercent * 100.0), 0, 100);
                items.Add(("This PC", lPct, t.IsCharging, "laptop"));
            }
            else
            {
                items.Add(("AC Desktop", 100, true, "monitor"));
            }

            if (_state.PhoneBatteryPercent >= 0)
            {
                items.Add((string.IsNullOrWhiteSpace(_state.PhoneDeviceName) ? "iPhone" : _state.PhoneDeviceName,
                    _state.PhoneBatteryPercent, _state.PhoneBatteryCharging, "smartphone"));
            }

            lock (_state.SyncRoot)
            {
                foreach (var bt in _state.BluetoothBatteries)
                {
                    if (items.Count >= 4) break;
                    items.Add((bt.Name, bt.Percent, bt.Charging, bt.IconKind));
                }
            }

            if (small)
            {
                // Small 2x2: up to 4 Apple circular battery rings in crisp 2x2 grid
                float cols = 2, rows = 2;
                float cellW = (box.Width - pad * 2.0f) / cols;
                float cellH = (box.Height - pad * 2.0f) / rows;
                float radius = Math.Min(cellW, cellH) * 0.34f;
                for (int i = 0; i < Math.Min(4, items.Count); ++i)
                {
                    var it = items[i];
                    int c = i % 2, r = i / 2;
                    float cx = box.X + pad + c * cellW + cellW * 0.5f;
                    float cy = box.Y + pad + r * cellH + cellH * 0.44f;
                    Color ringCol = it.Charging ? Color.FromArgb(255, 48, 209, 88)
                                  : (it.Percent <= 20 ? Color.FromArgb(255, 255, 69, 58) : Color.FromArgb(255, 52, 199, 89));
                    DrawRoundArcRing(cx, cy, radius, 4.4f * k, it.Percent / 100.0f, Color.FromArgb(38, 255, 255, 255), ringCol, glow: it.Charging);
                    _renderer.DrawLucideIcon(it.Icon, cx, cy, 13.5f * k, ink, 1.7f);
                    _renderer.DrawTextStr($"{it.Percent}%", new RectangleF(cx - cellW * 0.5f, cy + radius + 2.0f * k, cellW, 14.0f * k),
                        8.8f * k, true, ink, mono: true, hAlign: StringAlignment.Center);
                }
                if (items.Count == 1)
                {
                    _renderer.DrawTextStr(items[0].Name, new RectangleF(box.X + pad, box.Bottom - 26.0f * k, box.Width - pad * 2, 16.0f * k),
                        9.2f * k, false, muted, hAlign: StringAlignment.Center);
                }
            }
            else
            {
                // Medium 4x2: 4 clean side-by-side rings with device labels & percentages
                _renderer.DrawTextStr("BATTERIES", new RectangleF(box.X + pad, box.Y + 12.0f * k, box.Width - pad * 2, 14.0f * k),
                    8.5f * k, true, muted);
                int showCount = Math.Max(1, Math.Min(4, items.Count));
                float slotW = (box.Width - pad * 2.0f) / 4.0f;
                float cy = box.Y + box.Height * 0.48f;
                float radius = Math.Min(slotW * 0.34f, 26.0f * k);
                for (int i = 0; i < 4; ++i)
                {
                    float cx = box.X + pad + i * slotW + slotW * 0.5f;
                    if (i < showCount)
                    {
                        var it = items[i];
                        Color ringCol = it.Charging ? Color.FromArgb(255, 48, 209, 88)
                                      : (it.Percent <= 20 ? Color.FromArgb(255, 255, 69, 58) : Color.FromArgb(255, 52, 199, 89));
                        DrawRoundArcRing(cx, cy, radius, 5.2f * k, it.Percent / 100.0f, Color.FromArgb(38, 255, 255, 255), ringCol, glow: it.Charging);
                        _renderer.DrawLucideIcon(it.Icon, cx, cy, 15.0f * k, ink, 1.7f);
                        _renderer.DrawTextStr($"{it.Percent}%", new RectangleF(cx - slotW * 0.5f, cy + radius + 5.0f * k, slotW, 15.0f * k),
                            9.6f * k, true, ink, mono: true, hAlign: StringAlignment.Center);
                        string lbl = it.Name.Length > 10 ? it.Name.Substring(0, 9) + "\u2026" : it.Name;
                        _renderer.DrawTextStr(lbl, new RectangleF(cx - slotW * 0.5f, cy + radius + 21.0f * k, slotW, 14.0f * k),
                            8.2f * k, false, muted, hAlign: StringAlignment.Center);
                    }
                    else
                    {
                        DrawRoundArcRing(cx, cy, radius, 4.2f * k, 0.0f, Color.FromArgb(20, 255, 255, 255), Color.Transparent);
                        _renderer.DrawLucideIcon(i == 1 ? "smartphone" : "headphones", cx, cy, 14.0f * k, faint, 1.4f);
                        _renderer.DrawTextStr(i == 1 ? "Link" : "BT", new RectangleF(cx - slotW * 0.5f, cy + radius + 7.0f * k, slotW, 14.0f * k),
                            8.2f * k, false, faint, hAlign: StringAlignment.Center);
                    }
                }
            }
        }

        private void DrawIosWeatherSky(RectangleF box, DateTime now, Color ink, Color muted, Color accent)
        {
            WeatherService.EnsureFresh(_state);
            float k = ScalePercent / 100.0f;
            float pad = 15.0f * k;
            bool small = box.Width < 250.0f * k;

            string city = string.IsNullOrWhiteSpace(_state.Settings.WeatherCity) ? "Local" : _state.Settings.WeatherCity;
            int tempC = _state.Settings.WeatherTempC;
            int hi = _state.Settings.WeatherHighC;
            int lo = _state.Settings.WeatherLowC;
            string cond = string.IsNullOrWhiteSpace(_state.Settings.WeatherCondition) ? "Fair" : _state.Settings.WeatherCondition;
            bool isNight = _state.WeatherIsNight;
            bool isRain = cond.Contains("Rain", StringComparison.OrdinalIgnoreCase) || cond.Contains("Drizzle", StringComparison.OrdinalIgnoreCase) || cond.Contains("Storm", StringComparison.OrdinalIgnoreCase);

            // Dynamic iOS sky gradient inside the widget squircle
            Color topSky = isNight
                ? Color.FromArgb(232, 14, 21, 46)
                : (isRain ? Color.FromArgb(232, 34, 48, 72) : Color.FromArgb(232, 26, 84, 152));
            Color botSky = isNight
                ? Color.FromArgb(238, 28, 36, 68)
                : (isRain ? Color.FromArgb(238, 52, 68, 92) : Color.FromArgb(238, 66, 132, 198));
            float r = Math.Clamp(CornerRadiusDip, 12.0f, 32.0f);
            Graphics g = _renderer.G;
            using (var skyPath = RoundedPath(box, r))
            using (var skyBrush = new LinearGradientBrush(box, topSky, botSky, 90.0f))
            {
                Region old = g.Clip;
                g.SetClip(skyPath, CombineMode.Intersect);
                g.FillRectangle(skyBrush, box);
                g.Clip = old;
            }

            Color wInk = Color.FromArgb(255, 250, 252, 255);
            Color wSub = Color.FromArgb(210, 224, 236, 252);
            string ico = WeatherService.IconForCondition(cond);
            if (isNight && ico == "sun") ico = "moon";

            if (small)
            {
                _renderer.DrawTextStr(city, new RectangleF(box.X + pad, box.Y + pad, box.Width - pad * 2, 18 * k), 11.5f * k, true, wInk);
                _renderer.DrawTextStr($"{tempC}\u00B0", new RectangleF(box.X + pad, box.Y + pad + 18 * k, box.Width - pad * 2, 46 * k), 34.0f * k, false, wInk);
                _renderer.DrawLucideIcon(ico, box.X + pad + 10 * k, box.Bottom - pad - 34 * k, 18.0f * k, Color.FromArgb(255, 255, 214, 10), 1.8f);
                _renderer.DrawTextStr(cond, new RectangleF(box.X + pad, box.Bottom - pad - 22 * k, box.Width - pad * 2, 15 * k), 9.6f * k, true, wInk);
                _renderer.DrawTextStr($"H:{hi}\u00B0  L:{lo}\u00B0", new RectangleF(box.X + pad, box.Bottom - pad - 8 * k, box.Width - pad * 2, 14 * k), 8.8f * k, false, wSub, mono: true);
            }
            else
            {
                // Top row: left City + Temp, right Icon + Condition + H/L + UV
                _renderer.DrawTextStr(city, new RectangleF(box.X + pad, box.Y + pad, 180 * k, 18 * k), 12.0f * k, true, wInk);
                _renderer.DrawTextStr($"{tempC}\u00B0", new RectangleF(box.X + pad, box.Y + pad + 18 * k, 140 * k, 46 * k), 34.0f * k, false, wInk);

                _renderer.DrawLucideIcon(ico, box.Right - pad - 12 * k, box.Y + pad + 10 * k, 19.0f * k, isNight ? Color.FromArgb(255, 200, 220, 255) : Color.FromArgb(255, 255, 214, 10), 1.8f);
                _renderer.DrawTextStr(cond, new RectangleF(box.Right - 156 * k - pad, box.Y + pad + 22 * k, 156 * k, 16 * k), 10.2f * k, true, wInk, hAlign: StringAlignment.Far);
                _renderer.DrawTextStr($"H:{hi}\u00B0  L:{lo}\u00B0  ·  UV {_state.WeatherUvIndex}", new RectangleF(box.Right - 170 * k - pad, box.Y + pad + 40 * k, 170 * k, 15 * k), 8.8f * k, false, wSub, mono: true, hAlign: StringAlignment.Far);

                // Bottom 5-hour forecast strip
                float stripY = box.Bottom - 62.0f * k;
                _renderer.DrawLine(box.X + pad, stripY - 6 * k, box.Right - pad, stripY - 6 * k, Color.FromArgb(46, 255, 255, 255), 1.0f);
                float colW = (box.Width - pad * 2) / 5.0f;
                for (int i = 0; i < 5; ++i)
                {
                    var slot = _state.WeatherHourly[i];
                    string hr = slot?.HourLabel ?? $"{(now.Hour + i + 1) % 24:D2}";
                    int hTemp = slot?.TempC ?? tempC;
                    string hIco = WeatherService.IconForCondition(slot?.Condition ?? cond);
                    if (slot != null && slot.IsNight && hIco == "sun") hIco = "moon";
                    float cx = box.X + pad + i * colW + colW * 0.5f;
                    _renderer.DrawTextStr(hr, new RectangleF(cx - colW * 0.5f, stripY, colW, 14 * k), 8.5f * k, true, wSub, mono: true, hAlign: StringAlignment.Center);
                    _renderer.DrawLucideIcon(hIco, cx, stripY + 24 * k, 14.5f * k, Color.FromArgb(245, 255, 240, 180), 1.6f);
                    _renderer.DrawTextStr($"{hTemp}\u00B0", new RectangleF(cx - colW * 0.5f, stripY + 36 * k, colW, 15 * k), 9.5f * k, true, wInk, mono: true, hAlign: StringAlignment.Center);
                }
            }

            _renderer.AddHitRegion("ios-weather-refresh", box, () =>
            {
                WeatherService.EnsureFresh(_state, force: true);
                RenderNow();
            });
        }

        private void DrawIosActivityRings(RectangleF box, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            bool small = box.Width < 250.0f * k;
            var t = _state.Telemetry;
            float cpuFrac = Math.Clamp(t.CpuPercent / 100.0f, 0.03f, 1.0f);
            float ramFrac = Math.Clamp(t.RamPercent / 100.0f, 0.03f, 1.0f);
            float netOrGpuFrac = t.GpuPercentAvailable
                ? Math.Clamp(t.GpuPercent / 100.0f, 0.03f, 1.0f)
                : Math.Clamp((t.NetDownKbps + t.NetUpKbps) / 4096.0f, 0.04f, 1.0f);

            Color coral = Color.FromArgb(255, 255, 45, 85);
            Color lime = Color.FromArgb(255, 50, 215, 75);
            Color cyan = Color.FromArgb(255, 0, 212, 255);

            float ringArea = small ? Math.Min(box.Width, box.Height) : box.Height;
            float cx = small ? box.X + box.Width * 0.5f : box.X + pad + (ringArea - pad * 2) * 0.5f;
            float cy = small ? box.Y + box.Height * 0.44f : box.Y + box.Height * 0.5f;
            float outerR = Math.Clamp((ringArea - pad * 2) * 0.42f, 34.0f * k, 56.0f * k);
            float stroke = Math.Clamp(outerR * 0.21f, 6.5f * k, 11.5f * k);
            float step = stroke + 2.6f * k;

            DrawRoundArcRing(cx, cy, outerR, stroke, cpuFrac, Color.FromArgb(44, coral.R, coral.G, coral.B), coral, glow: true);
            DrawRoundArcRing(cx, cy, outerR - step, stroke, ramFrac, Color.FromArgb(44, lime.R, lime.G, lime.B), lime, glow: true);
            DrawRoundArcRing(cx, cy, outerR - step * 2.0f, stroke, netOrGpuFrac, Color.FromArgb(44, cyan.R, cyan.G, cyan.B), cyan, glow: true);

            if (small)
            {
                _renderer.DrawTextStr($"CPU {(int)Math.Round(t.CpuPercent)}% · RAM {(int)Math.Round(t.RamPercent)}%",
                    new RectangleF(box.X + 8, box.Bottom - 22.0f * k, box.Width - 16, 15 * k), 8.2f * k, true, ink, mono: true, hAlign: StringAlignment.Center);
            }
            else
            {
                float infoX = cx + outerR + 18.0f * k;
                float infoW = Math.Max(80.0f, box.Right - pad - infoX);
                _renderer.DrawTextStr("SYSTEM ACTIVITY", new RectangleF(infoX, box.Y + 14.0f * k, infoW, 14.0f * k), 8.4f * k, true, muted);
                (string Label, string Val, Color Col)[] rows =
                {
                    ("CPU Load", $"{t.CpuPercent:0}%", coral),
                    ("Memory", $"{t.RamPercent:0}%", lime),
                    (t.GpuPercentAvailable ? "GPU Engine" : "Network", t.GpuPercentAvailable ? $"{t.GpuPercent:0}%" : $"{t.NetDownKbps / 1024f:0.0} MB/s", cyan)
                };
                for (int i = 0; i < rows.Length; ++i)
                {
                    float ry = box.Y + 38.0f * k + i * 40.0f * k;
                    _renderer.DrawTextStr(rows[i].Label, new RectangleF(infoX, ry, infoW, 14.0f * k), 8.8f * k, false, muted);
                    _renderer.DrawTextStr(rows[i].Val, new RectangleF(infoX, ry + 14.0f * k, infoW, 20.0f * k), 14.0f * k, true, rows[i].Col, mono: true);
                }
            }
        }

        private void DrawIosCalendarCountdown(RectangleF box, DateTime now, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            bool small = box.Width < 250.0f * k;
            var cd = IosWidgetTelemetryService.ResolvePrimaryCountdown(_state);
            Color appleRed = Color.FromArgb(255, 255, 59, 48);

            if (small)
            {
                // Small 2x2: Red weekday + giant date + countdown pill
                _renderer.DrawTextStr(now.ToString("dddd").ToUpperInvariant(), new RectangleF(box.X + pad, box.Y + pad, box.Width - pad * 2, 15.0f * k), 9.5f * k, true, appleRed);
                _renderer.DrawTextStr(now.Day.ToString(), new RectangleF(box.X + pad, box.Y + pad + 14.0f * k, box.Width - pad * 2, 54.0f * k), 42.0f * k, true, ink);

                var evPill = new RectangleF(box.X + pad, box.Bottom - pad - 44.0f * k, box.Width - pad * 2, 42.0f * k);
                _renderer.FillRoundedRect(evPill, 11.0f * k, Color.FromArgb(24, 255, 255, 255));
                _renderer.FillRoundedRect(new RectangleF(evPill.X + 6 * k, evPill.Y + 7 * k, 3.0f * k, evPill.Height - 14 * k), 1.5f, accent);
                _renderer.DrawTextStr(cd.Title, new RectangleF(evPill.X + 14 * k, evPill.Y + 5 * k, evPill.Width - 20 * k, 15 * k), 9.2f * k, true, ink);
                _renderer.DrawTextStr($"in {cd.CountdownText}", new RectangleF(evPill.X + 14 * k, evPill.Y + 21 * k, evPill.Width - 20 * k, 14 * k), 8.4f * k, false, muted, mono: true);
            }
            else
            {
                // Medium 4x2: Left mini month grid, Right countdown + live Todo items
                float leftW = box.Width * 0.46f;
                _renderer.DrawTextStr(now.ToString("MMMM yyyy").ToUpperInvariant(), new RectangleF(box.X + pad, box.Y + 12 * k, leftW - pad, 14 * k), 8.6f * k, true, appleRed);
                DateTime first = new DateTime(now.Year, now.Month, 1);
                int startCol = (int)first.DayOfWeek;
                int daysInMo = DateTime.DaysInMonth(now.Year, now.Month);
                float cellW = (leftW - pad - 4 * k) / 7.0f;
                float cellH = 18.5f * k;
                string[] dHdr = { "S", "M", "T", "W", "T", "F", "S" };
                for (int c = 0; c < 7; ++c)
                    _renderer.DrawTextStr(dHdr[c], new RectangleF(box.X + pad + c * cellW, box.Y + 30 * k, cellW, 13 * k), 7.6f * k, true, muted, hAlign: StringAlignment.Center);

                for (int d = 1; d <= daysInMo; ++d)
                {
                    int slot = startCol + (d - 1);
                    int r = slot / 7, col = slot % 7;
                    if (r >= 6) break;
                    float cx = box.X + pad + col * cellW;
                    float cy = box.Y + 46 * k + r * cellH;
                    var dcRect = new RectangleF(cx, cy, cellW, cellH);
                    if (d == now.Day)
                    {
                        _renderer.FillCircle(cx + cellW * 0.5f, cy + cellH * 0.48f, Math.Min(cellW, cellH) * 0.44f, appleRed);
                        _renderer.DrawTextStr(d.ToString(), dcRect, 8.2f * k, true, Color.White, mono: true, hAlign: StringAlignment.Center);
                    }
                    else
                    {
                        _renderer.DrawTextStr(d.ToString(), dcRect, 8.2f * k, false, ink, mono: true, hAlign: StringAlignment.Center);
                    }
                }

                float rightX = box.X + leftW + 8.0f * k;
                float rightW = box.Right - pad - rightX;
                _renderer.DrawLine(rightX - 8 * k, box.Y + 16 * k, rightX - 8 * k, box.Bottom - 16 * k, Color.FromArgb(24, 255, 255, 255), 1.0f);

                // Countdown banner at top right
                var cdCard = new RectangleF(rightX, box.Y + 12 * k, rightW, 38 * k);
                _renderer.FillRoundedRect(cdCard, 10.0f * k, Color.FromArgb(30, accent.R, accent.G, accent.B));
                _renderer.DrawTextStr(cd.Title, new RectangleF(cdCard.X + 8 * k, cdCard.Y + 4 * k, cdCard.Width - 16 * k, 15 * k), 9.2f * k, true, ink);
                _renderer.DrawTextStr($"In {cd.CountdownText}", new RectangleF(cdCard.X + 8 * k, cdCard.Y + 20 * k, cdCard.Width - 16 * k, 14 * k), 8.6f * k, true, accent, mono: true);

                // Interactive Todo checklist below countdown
                var todos = _state.TodoList;
                float ty = cdCard.Bottom + 8.0f * k;
                if (todos.Count == 0)
                {
                    _renderer.DrawTextStr("All clear today", new RectangleF(rightX, ty + 6 * k, rightW, 18 * k), 9.2f * k, false, muted);
                }
                else
                {
                    for (int ti = 0; ti < Math.Min(4, todos.Count); ++ti)
                    {
                        var td = todos[ti];
                        var tr = new RectangleF(rightX, ty + ti * 24.0f * k, rightW, 21.0f * k);
                        float dotCx = tr.X + 8 * k, dotCy = tr.Y + tr.Height * 0.5f;
                        if (td.Done)
                        {
                            _renderer.FillCircle(dotCx, dotCy, 5.5f * k, Color.FromArgb(255, 50, 215, 75));
                            _renderer.DrawTextStr("\u2713", new RectangleF(dotCx - 6, dotCy - 6, 12, 12), 7.5f * k, true, Color.Black, hAlign: StringAlignment.Center);
                        }
                        else
                        {
                            _renderer.DrawCircle(dotCx, dotCy, 5.5f * k, muted, 1.3f);
                        }
                        _renderer.DrawTextStr(td.Text, new RectangleF(tr.X + 18 * k, tr.Y, tr.Width - 18 * k, tr.Height), 9.0f * k, false, td.Done ? muted : ink);
                        TodoItem capTd = td;
                        _renderer.AddHitRegion($"ios-cal-td-{ti}", tr, () =>
                        {
                            capTd.Done = !capTd.Done;
                            ConfigManager.SaveAtomic(_state);
                            RenderNow();
                        });
                    }
                }
            }
        }

        private void DrawIosWorldClock(RectangleF box, DateTime now, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            bool small = box.Width < 250.0f * k;
            DateTime utcNow = DateTime.UtcNow;

            void DrawMiniDial(float cx, float cy, float radius, DateTime zTime, bool showNumbers)
            {
                bool isNightFace = zTime.Hour < 6 || zTime.Hour >= 18;
                Color faceFill = isNightFace ? Color.FromArgb(235, 22, 23, 28) : Color.FromArgb(245, 244, 245, 248);
                Color handCol = isNightFace ? Color.FromArgb(255, 245, 246, 250) : Color.FromArgb(255, 18, 18, 22);
                Color tickCol = isNightFace ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(120, 20, 20, 24);
                _renderer.FillCircle(cx, cy, radius, faceFill);
                _renderer.DrawCircle(cx, cy, radius, Color.FromArgb(65, 255, 255, 255), 1.0f);

                for (int i = 0; i < 12; ++i)
                {
                    double ang = (i * 30.0 - 90.0) * Math.PI / 180.0;
                    float r1 = radius * 0.78f, r2 = radius * 0.90f;
                    _renderer.DrawLine(cx + (float)Math.Cos(ang) * r1, cy + (float)Math.Sin(ang) * r1,
                        cx + (float)Math.Cos(ang) * r2, cy + (float)Math.Sin(ang) * r2, tickCol, (i % 3 == 0 ? 1.6f : 1.0f) * k);
                    if (showNumbers && (i % 3 == 0))
                    {
                        int num = i == 0 ? 12 : i;
                        float nr = radius * 0.62f;
                        _renderer.DrawTextStr(num.ToString(), new RectangleF(cx + (float)Math.Cos(ang) * nr - 11, cy + (float)Math.Sin(ang) * nr - 8, 22, 16),
                            9.0f * k, true, handCol, hAlign: StringAlignment.Center);
                    }
                }

                double sec = zTime.Second + (PowerAndDisplayProfile.IsBatteryLowPowerActive(_state) ? 0.0 : zTime.Millisecond / 1000.0);
                double minAng = ((zTime.Minute + sec / 60.0) * 6.0 - 90.0) * Math.PI / 180.0;
                double hrAng = (((zTime.Hour % 12) + zTime.Minute / 60.0) * 30.0 - 90.0) * Math.PI / 180.0;
                double secAng = (sec * 6.0 - 90.0) * Math.PI / 180.0;

                _renderer.DrawLine(cx, cy, cx + (float)Math.Cos(hrAng) * (radius * 0.50f), cy + (float)Math.Sin(hrAng) * (radius * 0.50f), handCol, 2.4f * k);
                _renderer.DrawLine(cx, cy, cx + (float)Math.Cos(minAng) * (radius * 0.74f), cy + (float)Math.Sin(minAng) * (radius * 0.74f), handCol, 1.8f * k);
                _renderer.DrawLine(cx, cy, cx + (float)Math.Cos(secAng) * (radius * 0.80f), cy + (float)Math.Sin(secAng) * (radius * 0.80f), Color.FromArgb(255, 255, 149, 0), 1.1f * k);
                _renderer.FillCircle(cx, cy, 2.5f * k, Color.FromArgb(255, 255, 149, 0));
            }

            if (small)
            {
                float radius = Math.Min(box.Width, box.Height) * 0.37f;
                DrawMiniDial(box.X + box.Width * 0.5f, box.Y + box.Height * 0.45f, radius, now, true);
                _renderer.DrawTextStr(now.ToString("ddd, MMM d"), new RectangleF(box.X + pad, box.Bottom - 22 * k, box.Width - pad * 2, 15 * k),
                    8.6f * k, true, muted, hAlign: StringAlignment.Center);
            }
            else
            {
                var zones = _state.Settings.IosWorldClockZones;
                if (zones == null || zones.Count == 0)
                {
                    zones = new List<WorldClockZoneRecord>
                    {
                        new() { Code = "DEL", City = "New Delhi", TimeZoneId = "India Standard Time", FallbackOffsetHours = 5.5 },
                        new() { Code = "LON", City = "London", TimeZoneId = "GMT Standard Time", FallbackOffsetHours = 0 },
                        new() { Code = "NYC", City = "New York", TimeZoneId = "Eastern Standard Time", FallbackOffsetHours = -5 },
                        new() { Code = "TYO", City = "Tokyo", TimeZoneId = "Tokyo Standard Time", FallbackOffsetHours = 9 }
                    };
                }

                int cols = Math.Min(4, zones.Count);
                float slotW = (box.Width - pad * 2) / cols;
                float cy = box.Y + box.Height * 0.38f;
                float radius = Math.Min(slotW * 0.37f, 34.0f * k);
                for (int i = 0; i < cols; ++i)
                {
                    var z = zones[i];
                    DateTime zt = IosWidgetTelemetryService.GetTimeInZone(z, utcNow);
                    float cx = box.X + pad + i * slotW + slotW * 0.5f;
                    DrawMiniDial(cx, cy, radius, zt, false);
                    _renderer.DrawTextStr(string.IsNullOrWhiteSpace(z.Code) ? z.City : z.Code,
                        new RectangleF(cx - slotW * 0.5f, cy + radius + 7 * k, slotW, 16 * k), 10.2f * k, true, ink, hAlign: StringAlignment.Center);
                    _renderer.DrawTextStr(zt.ToString("HH:mm"),
                        new RectangleF(cx - slotW * 0.5f, cy + radius + 23 * k, slotW, 14 * k), 8.6f * k, false, muted, mono: true, hAlign: StringAlignment.Center);
                }
            }
        }

        private void DrawIosPhotosMemory(RectangleF box, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            if (_photo == null || Environment.TickCount64 - _photoScanMs > 30000)
            {
                LoadNextPhoto();
                _photoScanMs = Environment.TickCount64;
            }

            float r = Math.Clamp(CornerRadiusDip, 12.0f, 32.0f);
            if (_photo != null)
            {
                try
                {
                    Graphics g = _renderer.G;
                    using var clipPath = RoundedPath(box, r);
                    Region old = g.Clip;
                    g.SetClip(clipPath, CombineMode.Intersect);
                    float scale = Math.Max(box.Width / _photo.Width, box.Height / _photo.Height);
                    float w = _photo.Width * scale;
                    float h = _photo.Height * scale;
                    g.DrawImage(_photo, box.X + (box.Width - w) * 0.5f, box.Y + (box.Height - h) * 0.5f, w, h);

                    var scrim = new RectangleF(box.X, box.Bottom - 54.0f * k, box.Width, 54.0f * k);
                    using var grad = new LinearGradientBrush(scrim, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(185, 0, 0, 0), 90.0f);
                    g.FillRectangle(grad, scrim);
                    g.Clip = old;
                }
                catch { }
                string title = Path.GetFileNameWithoutExtension(_photoPath);
                if (string.IsNullOrWhiteSpace(title)) title = "Memory";
                _renderer.DrawTextStr(title, new RectangleF(box.X + 14 * k, box.Bottom - 28.0f * k, box.Width - 28 * k, 18 * k), 9.8f * k, true, Color.White);
            }
            else
            {
                _renderer.DrawLucideIcon("image", box.X + box.Width * 0.5f, box.Y + box.Height * 0.42f, 28.0f * k, muted);
                _renderer.DrawTextStr("Pick Photos Folder", new RectangleF(box.X + 12, box.Y + box.Height * 0.58f, box.Width - 24, 18 * k), 9.2f * k, false, muted, hAlign: StringAlignment.Center);
            }

            _renderer.AddHitRegion("ios-photo-next", box, () =>
            {
                LoadNextPhoto();
                RenderNow();
            });
        }

        private void DrawIosNowPlaying(RectangleF box, Color ink, Color muted, Color accent)
        {
            float k = ScalePercent / 100.0f;
            float pad = 14.0f * k;
            var m = _state.Media;
            Color primaryInk = m.HasSession ? Color.FromArgb(255, 250, 250, 252) : ink;
            Color secondaryInk = m.HasSession ? Color.FromArgb(215, 232, 236, 246) : muted;

            float artSz = Math.Clamp(box.Height - pad * 2.0f - 18.0f * k, 58.0f * k, 108.0f * k);
            var artRect = new RectangleF(box.X + pad, box.Y + pad, artSz, artSz);
            float artR = 16.0f * k;
            using (var artClip = RoundedPath(artRect, artR))
            {
                Region prev = _renderer.G.Clip;
                _renderer.G.SetClip(artClip, CombineMode.Intersect);
                if (m.HasSession && m.AlbumArt != null)
                {
                    try { _renderer.G.DrawImage(m.AlbumArt, artRect); } catch { }
                }
                else
                {
                    _renderer.FillRoundedRect(artRect, artR, Color.FromArgb(46, accent.R, accent.G, accent.B));
                    _renderer.DrawLucideIcon("music", artRect.X + artRect.Width * 0.5f, artRect.Y + artRect.Height * 0.5f, 28.0f * k, primaryInk, 1.8f);
                }
                _renderer.G.Clip = prev;
                _renderer.DrawRoundedRect(artRect, artR, Color.FromArgb(52, 255, 255, 255), 1.0f);
            }

            float infoX = artRect.Right + 14.0f * k;
            float infoW = Math.Max(80.0f, box.Right - pad - infoX);

            // Live 4-bar equalizer icon at top right
            double tSec = Environment.TickCount64 / 1000.0;
            for (int b = 0; b < 4; ++b)
            {
                float frac = m.IsPlaying
                    ? 0.35f + 0.65f * Math.Abs((float)Math.Sin(tSec * (5.2 + b * 1.4) + b))
                    : 0.22f;
                float bh = 13.0f * k * frac;
                _renderer.FillRoundedRect(new RectangleF(box.Right - pad - (4 - b) * 4.5f * k, box.Y + pad + 13.0f * k - bh, 2.8f * k, bh), 1.4f, accent);
            }

            string title = m.HasSession && !string.IsNullOrWhiteSpace(m.Title) ? m.Title : "Nothing Playing";
            string artist = m.HasSession && !string.IsNullOrWhiteSpace(m.Artist) ? m.Artist : "Play Spotify or Apple Music";
            MultiScriptTextRenderer.DrawOnGdiGraphics(_renderer.G, title,
                new RectangleF(infoX, artRect.Y + 2.0f * k, Math.Max(40, infoW - 24.0f * k), 22.0f * k),
                12.5f * k, true, primaryInk, StringAlignment.Near);
            MultiScriptTextRenderer.DrawOnGdiGraphics(_renderer.G, artist,
                new RectangleF(infoX, artRect.Y + 25.0f * k, infoW, 18.0f * k),
                10.0f * k, false, secondaryInk, StringAlignment.Near);

            // Transport row
            float ctrlCy = artRect.Bottom - 18.0f * k;
            float skipSz = 26.0f * k, playSz = 34.0f * k;
            var prevR = new RectangleF(infoX, ctrlCy - skipSz * 0.5f, skipSz, skipSz);
            var playR = new RectangleF(infoX + 42.0f * k, ctrlCy - playSz * 0.5f, playSz, playSz);
            var nextR = new RectangleF(infoX + 92.0f * k, ctrlCy - skipSz * 0.5f, skipSz, skipSz);

            if (_renderer.IsHovered(prevR, _hoverX, _hoverY)) _renderer.FillCircle(prevR.X + skipSz * 0.5f, ctrlCy, skipSz * 0.5f, Color.FromArgb(36, 255, 255, 255));
            _renderer.DrawLucideIcon("skip-back", prevR.X + skipSz * 0.5f, ctrlCy, 14.0f * k, primaryInk, 1.8f);
            _renderer.AddHitRegion("ios-np-prev", prevR, () => { WindowsSystemHooks.MediaPreviousTrack(_state); ForceRenderNow(); });

            _renderer.FillCircle(playR.X + playSz * 0.5f, ctrlCy, playSz * 0.5f, Color.FromArgb(240, primaryInk.R, primaryInk.G, primaryInk.B));
            _renderer.DrawLucideIcon(m.IsPlaying ? "pause" : "play", playR.X + playSz * 0.5f + (m.IsPlaying ? 0 : 1.0f * k), ctrlCy, 15.0f * k, ThemeSpec.AdaptiveInkForBackground(primaryInk), 1.8f);
            _renderer.AddHitRegion("ios-np-play", playR, () => { WindowsSystemHooks.MediaTogglePlayPause(_state); ForceRenderNow(); });

            if (_renderer.IsHovered(nextR, _hoverX, _hoverY)) _renderer.FillCircle(nextR.X + skipSz * 0.5f, ctrlCy, skipSz * 0.5f, Color.FromArgb(36, 255, 255, 255));
            _renderer.DrawLucideIcon("skip-forward", nextR.X + skipSz * 0.5f, ctrlCy, 14.0f * k, primaryInk, 1.8f);
            _renderer.AddHitRegion("ios-np-next", nextR, () => { WindowsSystemHooks.MediaNextTrack(_state); ForceRenderNow(); });

            // Bottom scrubber
            float barY = box.Bottom - 16.0f * k;
            float barW = box.Width - pad * 2.0f;
            float prog = (m.HasSession && m.DurationSec > 0.1) ? Math.Clamp((float)(m.PositionSec / m.DurationSec), 0.0f, 1.0f) : 0.0f;
            _renderer.FillRoundedRect(new RectangleF(box.X + pad, barY, barW, 4.0f * k), 2.0f, Color.FromArgb(46, 255, 255, 255));
            if (prog > 0.005f) _renderer.FillRoundedRect(new RectangleF(box.X + pad, barY, Math.Max(4.0f * k, barW * prog), 4.0f * k), 2.0f, accent);
            if (m.HasSession && m.DurationSec > 0.1)
            {
                _renderer.AddHitRegion("ios-np-seek", new RectangleF(box.X + pad, barY - 8.0f * k, barW, 20.0f * k), null, nx =>
                {
                    WindowsSystemHooks.SeekMediaPosition(_state, nx * m.DurationSec);
                    ForceRenderNow();
                });
            }
        }

        // ------------------------------------------------------------------
        // Interaction: drag anywhere, controls first
        // ------------------------------------------------------------------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button == MouseButtons.Right)
            {
                ShowWidgetContextMenu();
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                bool canEdit = (_state.WidgetsEditMode || (ModifierKeys & Keys.Alt) != 0) && !_state.Settings.LockDesktopWidgets;
                if (canEdit && _state.WidgetsEditMode && e.X >= Width - 16 && e.Y >= Height - 16)
                {
                    _isResizing = true;
                    _resizeStartCursor = Cursor.Position;
                    _resizeStartScale = ScalePercent;
                    Capture = true;
                    RenderNow();
                    return;
                }

                try
                {
                    if (_renderer.DispatchClick(e.X, e.Y))
                    {
                        if (!string.IsNullOrEmpty(_renderer.ActiveDragId)) Capture = true;
                        return;
                    }
                }
                catch { }

                if (!canEdit) return;
                Point cursor = Cursor.Position;
                _dragOffsetX = cursor.X - _screenX;
                _dragOffsetY = cursor.Y - _screenY;
                _isDragging = true;
                Capture = true;
                ScreenSnapGuideForm.ShowFor(Screen.FromPoint(cursor).Bounds, false, false, null, null);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hoverX = e.X;
            _hoverY = e.Y;
            if (!string.IsNullOrEmpty(_renderer.ActiveDragId) && (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                _renderer.DispatchDrag(e.X, e.Y);
                return;
            }
            if (!_pointerInside)
            {
                _pointerInside = true;
                RenderNow();
            }

            bool overButton = _renderer.TryGetHoverRegion(e.X, e.Y, out _, out _);
            if (_state.WidgetsEditMode && !_state.Settings.LockDesktopWidgets)
            {
                if (e.X >= Width - 16 && e.Y >= Height - 16) Cursor = Cursors.SizeNWSE;
                else if (overButton) Cursor = Cursors.Hand;
                else Cursor = Cursors.SizeAll;
            }
            else if (overButton)
            {
                Cursor = Cursors.Hand;
            }
            else
            {
                Cursor = Cursors.Default;
            }

            if (_isResizing && !_state.Settings.LockDesktopWidgets)
            {
                if ((Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _isResizing = false;
                    Capture = false;
                    return;
                }
                Point cur = Cursor.Position;
                int delta = ((cur.X - _resizeStartCursor.X) + (cur.Y - _resizeStartCursor.Y)) / 4;
                int targetScale = Math.Clamp(_resizeStartScale + delta, 60, 200);
                if (targetScale != ScalePercent)
                {
                    ApplyScale(targetScale);
                }
                return;
            }

            if (_isDragging && !_state.Settings.LockDesktopWidgets)
            {
                if ((Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    _isDragging = false;
                    Capture = false;
                    ScreenSnapGuideForm.HideGuide();
                    return;
                }

                // Zero-lag native move + center snap + smart widget-to-widget alignment guides + grid snap
                Point cursor = Cursor.Position;
                int nx = cursor.X - _dragOffsetX;
                int ny = cursor.Y - _dragOffsetY;

                Rectangle mon = Screen.FromPoint(cursor).Bounds;
                int centerX = mon.Left + (mon.Width - Width) / 2;
                int centerY = mon.Top + (mon.Height - Height) / 2;
                const int snapThreshold = 14;
                bool snapX = Math.Abs(nx - centerX) <= snapThreshold;
                bool snapY = Math.Abs(ny - centerY) <= snapThreshold;
                if (snapX) nx = centerX;
                if (snapY) ny = centerY;

                float? alignX = null;
                float? alignY = null;
                const int widgetSnap = 10;
                foreach (var other in AuxiliaryWindows.ActiveWidgets)
                {
                    if (other == null || other == this || other.IsDisposed || !other.Visible) continue;
                    int oLeft = other.Left, oRight = other.Left + other.Width, oMidX = other.Left + other.Width / 2;
                    int oTop = other.Top, oBot = other.Top + other.Height, oMidY = other.Top + other.Height / 2;

                    if (!snapX && !alignX.HasValue)
                    {
                        if (Math.Abs(nx - oLeft) <= widgetSnap) { nx = oLeft; alignX = oLeft - mon.Left; }
                        else if (Math.Abs((nx + Width) - oRight) <= widgetSnap) { nx = oRight - Width; alignX = oRight - mon.Left; }
                        else if (Math.Abs((nx + Width / 2) - oMidX) <= widgetSnap) { nx = oMidX - Width / 2; alignX = oMidX - mon.Left; }
                        else if (Math.Abs(nx - (oRight + 12)) <= widgetSnap) { nx = oRight + 12; alignX = oRight + 12 - mon.Left; }
                        else if (Math.Abs((nx + Width) - (oLeft - 12)) <= widgetSnap) { nx = oLeft - 12 - Width; alignX = oLeft - 12 - mon.Left; }
                    }
                    if (!snapY && !alignY.HasValue)
                    {
                        if (Math.Abs(ny - oTop) <= widgetSnap) { ny = oTop; alignY = oTop - mon.Top; }
                        else if (Math.Abs((ny + Height) - oBot) <= widgetSnap) { ny = oBot - Height; alignY = oBot - mon.Top; }
                        else if (Math.Abs((ny + Height / 2) - oMidY) <= widgetSnap) { ny = oMidY - Height / 2; alignY = oMidY - mon.Top; }
                        else if (Math.Abs(ny - (oBot + 12)) <= widgetSnap) { ny = oBot + 12; alignY = oBot + 12 - mon.Top; }
                        else if (Math.Abs((ny + Height) - (oTop - 12)) <= widgetSnap) { ny = oTop - 12 - Height; alignY = oTop - 12 - mon.Top; }
                    }
                }

                // Subtle 12px snap grid when not aligned to center or sibling widget
                const int gridStep = 12;
                const int gridSnap = 5;
                if (!snapX && !alignX.HasValue)
                {
                    int gx = mon.Left + (int)Math.Round((nx - mon.Left) / (double)gridStep) * gridStep;
                    if (Math.Abs(nx - gx) <= gridSnap) nx = gx;
                }
                if (!snapY && !alignY.HasValue)
                {
                    int gy = mon.Top + (int)Math.Round((ny - mon.Top) / (double)gridStep) * gridStep;
                    if (Math.Abs(ny - gy) <= gridSnap) ny = gy;
                }

                ScreenSnapGuideForm.ShowFor(mon, snapX, snapY, alignX, alignY);

                if (nx == _screenX && ny == _screenY) return;
                _screenX = nx;
                _screenY = ny;
                PositionWindow(); // Native SetWindowPos only — zero per-pixel GDI repaint lag!
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!string.IsNullOrEmpty(_renderer.ActiveDragId))
            {
                _renderer.ClearActiveDrag();
                Capture = false;
                return;
            }
            if (e.Button == MouseButtons.Left && _isResizing)
            {
                _isResizing = false;
                Capture = false;
                if (WidgetType == WidgetType.DayClock)
                    _state.Settings.DayClockScalePercent = ScalePercent;
                AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
                ConfigManager.SaveAtomic(_state);
                RenderNow();
                return;
            }
            if (e.Button == MouseButtons.Left && _isDragging)
            {
                _isDragging = false;
                Capture = false;
                ScreenSnapGuideForm.HideGuide();
                // Refresh glass backdrop once on drop and persist position
                RenderNow();
                AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, this);
                ConfigManager.SaveAtomic(_state);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_pointerInside && !_isDragging && !_isResizing)
            {
                _pointerInside = false;
                _hoverX = -9999.0f;
                _hoverY = -9999.0f;
                RenderNow();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (WidgetType == WidgetType.IosSmartStack && (ModifierKeys & Keys.Control) == 0)
            {
                CycleSmartStack(e.Delta < 0 ? 1 : -1);
                return;
            }
            if (_state.Settings.LockDesktopWidgets) return;
            ApplyScale(ScalePercent + (e.Delta > 0 ? 10 : -10));
        }

        private void ShowWidgetContextMenu()
        {
            ThemedWidgetMenuForm.ShowFor(_state, this, Cursor.Position);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _stackAnimTimer?.Stop(); _stackAnimTimer?.Dispose(); } catch { }
                // Close() destroys the handle first; reading Handle here would
                // recreate it on a disposed form.
                try { if (IsHandleCreated) DesktopLayer.Detach(Handle); } catch { }
                if (_ownsRenderer) _renderer.Dispose();
                _photo?.Dispose();
                _photo = null;
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Full to-do list, opened by clicking a To-Do widget.
    // ========================================================================
    public sealed class TodoListWindow : Form
    {
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private readonly GlobalAppState _state;
        private readonly Action _onChanged;
        private readonly CheckedListBox _list;
        private readonly TextBox _entry;

        public TodoListWindow(GlobalAppState state, Action onChanged)
        {
            _state = state;
            _onChanged = onChanged;

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            bool light = theme.IsLight;
            Color bgWin = light ? Color.FromArgb(245, 245, 248) : (theme.IsGlass ? Color.FromArgb(14, 15, 20) : theme.Fill);
            Color bgHdr = light ? Color.FromArgb(234, 235, 240) : Color.FromArgb(Math.Min(255, bgWin.R + 8), Math.Min(255, bgWin.G + 8), Math.Min(255, bgWin.B + 10));
            Color bgList = light ? Color.White : Color.FromArgb(Math.Min(255, bgWin.R + 12), Math.Min(255, bgWin.G + 12), Math.Min(255, bgWin.B + 16));
            Color fgMain = light ? Color.FromArgb(16, 18, 22) : Color.FromArgb(242, 242, 246);
            Color accentCol = _state.Settings.AccentColorArgb != 0
                ? Color.FromArgb(255, Color.FromArgb(_state.Settings.AccentColorArgb))
                : theme.Accent;

            Text = "To-Do";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = bgWin;
            ForeColor = fgMain;
            ClientSize = new Size(368, 438);
            TopMost = true;
            KeyPreview = true;
            Padding = new Padding(1);

            Paint += (_, pe) =>
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var pen = new Pen(light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(48, 255, 255, 255), 1.2f);
                pe.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            };
            HandleCreated += (_, _) =>
            {
                try { Region = Region.FromHrgn(CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 22, 22)); } catch { }
            };

            // Draggable theme-matched header bar with Close button
            var header = new Panel { Left = 0, Top = 0, Width = Width, Height = 44, BackColor = bgHdr };
            header.MouseDown += DragBar;
            var title = new Label
            {
                Text = "To-Do",
                Left = 18,
                Top = 11,
                Width = 220,
                Height = 22,
                ForeColor = fgMain,
                Font = Rendering.UiFonts.Get(12.0f, true)
            };
            title.MouseDown += DragBar;
            header.Controls.Add(title);

            var btnClose = new Button
            {
                Text = "\u00D7",
                Left = Width - 38,
                Top = 8,
                Width = 28,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = fgMain,
                Font = Rendering.UiFonts.Get(13.0f, false),
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.FlatAppearance.MouseOverBackColor = Color.FromArgb(210, 255, 69, 58);
            btnClose.Click += (_, _) => Close();
            header.Controls.Add(btnClose);
            Controls.Add(header);

            _list = new CheckedListBox
            {
                Left = 16,
                Top = 56,
                Width = 336,
                Height = 278,
                BackColor = bgList,
                ForeColor = fgMain,
                BorderStyle = BorderStyle.None,
                CheckOnClick = true,
                Font = Rendering.UiFonts.Get(10.5f, false)
            };
            _list.ItemCheck += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= _state.TodoList.Count) return;
                _state.TodoList[e.Index].Done = e.NewValue == CheckState.Checked;
                ConfigManager.SaveAtomic(_state);
                BeginInvoke(new Action(() => _onChanged?.Invoke()));
            };
            Controls.Add(_list);

            _entry = new TextBox
            {
                Left = 16,
                Top = 346,
                Width = 252,
                BackColor = bgList,
                ForeColor = fgMain,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Rendering.UiFonts.Get(10.5f, false),
                PlaceholderText = "Add a task..."
            };
            _entry.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    AddCurrent();
                    e.SuppressKeyPress = true;
                }
            };
            Controls.Add(_entry);

            var add = new Button
            {
                Text = "Add",
                Left = 276,
                Top = 345,
                Width = 76,
                Height = 28,
                BackColor = accentCol,
                ForeColor = ThemeSpec.AdaptiveInkForBackground(accentCol),
                FlatStyle = FlatStyle.Flat,
                Font = Rendering.UiFonts.Get(10.0f, true),
                Cursor = Cursors.Hand
            };
            add.FlatAppearance.BorderSize = 0;
            add.Click += (_, _) => AddCurrent();
            Controls.Add(add);

            var remove = new Button
            {
                Text = "Remove selected",
                Left = 16,
                Top = 388,
                Width = 152,
                Height = 30,
                BackColor = bgHdr,
                ForeColor = fgMain,
                FlatStyle = FlatStyle.Flat,
                Font = Rendering.UiFonts.Get(9.5f, false),
                Cursor = Cursors.Hand
            };
            remove.FlatAppearance.BorderSize = 0;
            remove.Click += (_, _) =>
            {
                int i = _list.SelectedIndex;
                if (i < 0 || i >= _state.TodoList.Count) return;
                _state.TodoList.RemoveAt(i);
                ConfigManager.SaveAtomic(_state);
                RefreshList();
                _onChanged?.Invoke();
            };
            Controls.Add(remove);

            RefreshList();
        }

        private void DragBar(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
        }

        private void AddCurrent()
        {
            string text = _entry.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            _state.TodoList.Add(new TodoItem { Text = text });
            _entry.Clear();
            ConfigManager.SaveAtomic(_state);
            RefreshList();
            _onChanged?.Invoke();
        }

        private void RefreshList()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            lock (_state.SyncRoot)
            {
                foreach (TodoItem item in _state.TodoList)
                    _list.Items.Add(item.Text, item.Done);
            }
            _list.EndUpdate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
        }
    }

    // ========================================================================
    // Full-screen translucent '+' center-snap crosshair shown while dragging
    // any desktop widget so you can align smoothly to exact screen center.
    // ========================================================================
    internal sealed class ScreenSnapGuideForm : Form
    {
        private static ScreenSnapGuideForm _inst;
        private readonly LiquidGlassRenderer _renderer = new();
        private bool _snapX;
        private bool _snapY;
        private float? _alignX;
        private float? _alignY;

        private ScreenSnapGuideForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x00000020 | 0x08000000; // LAYERED | TOOLWINDOW | TRANSPARENT | NOACTIVATE
                return cp;
            }
        }

        public static void ShowFor(Rectangle monitorBounds, bool snapX, bool snapY, float? alignX = null, float? alignY = null)
        {
            try
            {
                if (_inst == null || _inst.IsDisposed) _inst = new ScreenSnapGuideForm();
                if (_inst.Bounds != monitorBounds) _inst.Bounds = monitorBounds;
                bool changed = !_inst.Visible || _inst._snapX != snapX || _inst._snapY != snapY ||
                               _inst._alignX != alignX || _inst._alignY != alignY;
                _inst._snapX = snapX;
                _inst._snapY = snapY;
                _inst._alignX = alignX;
                _inst._alignY = alignY;
                if (!_inst.Visible) _inst.Show();
                if (changed) _inst.RenderGuide();
            }
            catch { }
        }

        public static void HideGuide()
        {
            try
            {
                if (_inst != null && !_inst.IsDisposed && _inst.Visible) _inst.Hide();
            }
            catch { }
        }

        private void RenderGuide()
        {
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
            float cx = Width * 0.5f;
            float cy = Height * 0.5f;

            // Subtle gray alignment grid (48px cells) so you can place & align widgets cleanly anywhere
            const int gridStep = 48;
            using (var gridPen = new Pen(Color.FromArgb(34, 195, 200, 210), 1.0f))
            {
                for (int gx = gridStep; gx < Width; gx += gridStep)
                {
                    if (Math.Abs(gx - cx) < 6) continue;
                    _renderer.G.DrawLine(gridPen, gx, 0, gx, Height);
                }
                for (int gy = gridStep; gy < Height; gy += gridStep)
                {
                    if (Math.Abs(gy - cy) < 6) continue;
                    _renderer.G.DrawLine(gridPen, 0, gy, Width, gy);
                }
            }

            // Blue center guidelines on both vertical and horizontal middles
            Color vCol = _snapX ? Color.FromArgb(230, 43, 228, 234) : Color.FromArgb(110, 56, 189, 248);
            Color hCol = _snapY ? Color.FromArgb(230, 43, 228, 234) : Color.FromArgb(110, 56, 189, 248);
            _renderer.DrawLine(cx, 0, cx, Height, vCol, _snapX ? 1.8f : 1.15f);
            _renderer.DrawLine(0, cy, Width, cy, hCol, _snapY ? 1.8f : 1.15f);

            // Smart widget-to-widget alignment lines when snapped to another widget
            if (_alignX.HasValue || _alignY.HasValue)
            {
                using var alignPen = new Pen(Color.FromArgb(225, 43, 228, 234), 1.4f) { DashStyle = DashStyle.Dash };
                if (_alignX.HasValue) _renderer.G.DrawLine(alignPen, _alignX.Value, 0, _alignX.Value, Height);
                if (_alignY.HasValue) _renderer.G.DrawLine(alignPen, 0, _alignY.Value, Width, _alignY.Value);
            }

            // Crisp '+' center marker
            Color plusCol = (_snapX || _snapY) ? Color.FromArgb(245, 43, 228, 234) : Color.FromArgb(175, 56, 189, 248);
            _renderer.DrawLine(cx - 10, cy, cx + 10, cy, plusCol, 2.0f);
            _renderer.DrawLine(cx, cy - 10, cx, cy + 10, plusCol, 2.0f);
            _renderer.EndLayeredFrame(Handle, Location, 255);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _renderer.Dispose();
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Custom Theme-Matching Right-Click Context Menu for Desktop Widgets
    // Replaces the legacy Windows ContextMenuStrip with a rounded glass/themed
    // floating card matching the user's active OpenPixel ThemeSpec.
    // ========================================================================
    internal sealed class ThemedWidgetMenuForm : Form
    {
        private static ThemedWidgetMenuForm _active;

        private readonly GlobalAppState _state;
        private readonly DesktopWidgetForm _widget;
        private readonly LiquidGlassRenderer _renderer = new();
        private float _hoverX = -9999.0f;
        private float _hoverY = -9999.0f;
        private bool _closing = false;

        private const int MenuW = 248;

        public static void ShowFor(GlobalAppState state, DesktopWidgetForm widget, Point screenPt)
        {
            try
            {
                if (_active != null && !_active.IsDisposed)
                {
                    _active.Close();
                    _active = null;
                }
            }
            catch { }

            var menu = new ThemedWidgetMenuForm(state, widget, screenPt);
            _active = menu;
            menu.Show();
            menu.Activate();
        }

        private ThemedWidgetMenuForm(GlobalAppState state, DesktopWidgetForm widget, Point screenPt)
        {
            _state = state;
            _widget = widget;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;

            int h = ComputeHeight();
            Size = new Size(MenuW, h);

            Rectangle work = Screen.FromPoint(screenPt).WorkingArea;
            int x = Math.Clamp(screenPt.X + 2, work.Left + 8, Math.Max(work.Left + 8, work.Right - MenuW - 8));
            int y = Math.Clamp(screenPt.Y + 2, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - h - 8));
            Location = new Point(x, y);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x00000008; // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
                return cp;
            }
        }

        private int ComputeHeight()
        {
            int h = 14; // top + bottom pad
            h += 28;    // header
            h += 28;    // customize in Settings
            h += 28;    // edit layout toggle
            h += 30;    // lock toggle
            h += 44;    // scale pills
            h += 44;    // surface pills
            h += 44;    // corner radius & opacity pills
            h += 44;    // glass intensity pills
            if (Screen.AllScreens.Length > 1) h += 44; // move to display (supports 6+ monitors)
            h += 30;    // choose colour
            if (_widget.WidgetType == WidgetType.DayClock)
            {
                h += 10;          // divider
                h += 7 * 26;      // 7 visibility toggles
                h += 32;          // letter spacing stepper
            }
            if (_widget.WidgetType == WidgetType.TodoList)
            {
                h += 10 + 28;     // divider + edit tasks
            }
            h += 10 + 30;         // divider + unpin
            return h;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RenderMenu();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            SafeClose();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                SafeClose();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _hoverX = e.X;
            _hoverY = e.Y;
            RenderMenu();
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverX = -9999.0f;
            _hoverY = -9999.0f;
            RenderMenu();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_renderer.DispatchClick(e.X, e.Y))
                {
                    if (!IsDisposed && !_closing) RenderMenu();
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                SafeClose();
            }
            base.OnMouseDown(e);
        }

        private void SafeClose()
        {
            if (_closing || IsDisposed) return;
            _closing = true;
            try
            {
                if (_active == this) _active = null;
                Close();
            }
            catch { }
        }

        private void RenderMenu()
        {
            if (_closing || IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
            _renderer.ClearHitRegions();

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            bool light = theme.IsLight;
            Color ink = theme.TextPrimary;
            Color muted = theme.TextMuted;
            Color accent = _state.Settings.AccentColorArgb != 0
                ? Color.FromArgb(_state.Settings.AccentColorArgb)
                : theme.Accent;
            Color chipBg = light ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(24, 255, 255, 255);
            Color hoverBg = light ? Color.FromArgb(24, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255);
            Color divCol = light ? Color.FromArgb(24, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255);

            var card = new RectangleF(2, 2, Width - 4, Height - 4);
            const float radius = 16.0f;

            // Frosted glass backdrop for Glass themes, or rich themed surface for Dark/Light/Soft themes
            using (var clip = new GraphicsPath())
            {
                float d = radius * 2.0f;
                clip.AddArc(card.X, card.Y, d, d, 180, 90);
                clip.AddArc(card.Right - d, card.Y, d, d, 270, 90);
                clip.AddArc(card.Right - d, card.Bottom - d, d, d, 0, 90);
                clip.AddArc(card.X, card.Bottom - d, d, d, 90, 90);
                clip.CloseFigure();

                Region prev = _renderer.G.Clip;
                _renderer.G.SetClip(clip, CombineMode.Replace);
                bool drewGlass = false;
                if (theme.IsGlass)
                {
                    drewGlass = _renderer.RenderWidgetGlassBackdrop(
                        new Rectangle(Left + 2, Top + 2, Width - 4, Height - 4),
                        card.X, card.Y, card.Width, card.Height,
                        Math.Max(14.0f, _state.Settings.GlassBlurRadius), cornerSheen: 0.7f);
                    if (drewGlass)
                    {
                        Color tint = light ? Color.FromArgb(196, 248, 248, 250) : Color.FromArgb(196, 14, 15, 20);
                        _renderer.FillRoundedRect(card, radius, tint);
                    }
                }
                if (!drewGlass)
                {
                    Color fill = light
                        ? Color.FromArgb(246, 248, 248, 250)
                        : Color.FromArgb(246, Math.Max(16, (int)theme.Fill.R), Math.Max(16, (int)theme.Fill.G), Math.Max(20, (int)theme.Fill.B));
                    _renderer.FillRoundedRect(card, radius, fill);
                }
                _renderer.G.Clip = prev;

                Color rimTop = light ? Color.FromArgb(52, 0, 0, 0) : Color.FromArgb(72, 255, 255, 255);
                Color rimBot = light ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255);
                using var rimGrad = new LinearGradientBrush(card, rimTop, rimBot, 45.0f);
                using var rimPen = new Pen(rimGrad, 1.1f);
                _renderer.G.DrawPath(rimPen, clip);
            }

            float padX = 12.0f;
            float innerW = Width - padX * 2.0f;
            float y = 10.0f;

            // Title header
            string title = _widget.WidgetType switch
            {
                WidgetType.DayClock => "Custom Day Widget",
                WidgetType.AnalogClock => "Analog Clock",
                WidgetType.WorldClock => "World Clock",
                WidgetType.MinimalWeather or WidgetType.PlainWeather => "Weather Widget",
                WidgetType.TodoList => "To-Do Widget",
                WidgetType.FocusTimer => "Focus Timer",
                WidgetType.PcStats => "PC Stats",
                WidgetType.StockPrices => "Stocks Widget",
                WidgetType.NowPlaying => "Now Playing Widget",
                WidgetType.FlipClock => "Flip Clock",
                WidgetType.NetSpeed => "Net Speed",
                WidgetType.Countdown => "Countdown",
                WidgetType.DailyQuote => "Daily Quote",
                WidgetType.OnlineFriends => "Online Friends",
                WidgetType.CustomTile => "Custom Tile",
                _ => _widget.WidgetType.ToString()
            };
            _renderer.DrawTextStr(title, new RectangleF(padX + 4.0f, y, innerW - 8.0f, 20.0f), 10.5f, true, muted);
            y += 24.0f;

            void Divider()
            {
                _renderer.DrawLine(padX + 4.0f, y + 4.0f, Width - padX - 4.0f, y + 4.0f, divCol, 1.0f);
                y += 10.0f;
            }

            void ToggleRow(string id, string label, bool active, Action onClick, float rowH = 26.0f, Color? textCol = null, Color? swatch = null)
            {
                var rect = new RectangleF(padX, y, innerW, rowH);
                bool hov = _renderer.IsHovered(rect, _hoverX, _hoverY);
                if (hov) _renderer.FillRoundedRect(rect, 8.0f, hoverBg);
                _renderer.DrawTextStr(label, new RectangleF(rect.X + 8.0f, rect.Y, rect.Width - 34.0f, rect.Height),
                    10.2f, false, textCol ?? ink);
                if (swatch.HasValue)
                {
                    _renderer.FillCircle(rect.Right - 14.0f, rect.Y + rect.Height * 0.5f, 5.5f, swatch.Value);
                    _renderer.DrawCircle(rect.Right - 14.0f, rect.Y + rect.Height * 0.5f, 5.5f, divCol, 1.0f);
                }
                else if (active)
                {
                    _renderer.DrawTextStr("\u2713", new RectangleF(rect.Right - 24.0f, rect.Y, 18.0f, rect.Height),
                        10.8f, true, accent, hAlign: StringAlignment.Center);
                }
                _renderer.AddHitRegion(id, rect, onClick);
                y += rowH;
            }

            // Customize in Settings Studio
            ToggleRow("wm-customize", "Customize in Settings...", false, () =>
            {
                SafeClose();
                if (string.IsNullOrWhiteSpace(_widget.InstanceId))
                    _widget.InstanceId = Guid.NewGuid().ToString("N").Substring(0, 8);
                SettingsWindow.PendingSelectedWidgetInstanceId = _widget.InstanceId;
                IslandMainForm.ActiveInstance?.OpenSettingsNow(SettingsCategory.Widgets);
            }, rowH: 28.0f);

            // Edit widgets layout toggle
            ToggleRow("wm-edit", _state.WidgetsEditMode ? "Done editing widgets" : "Edit All Widgets (Move/Resize)", _state.WidgetsEditMode, () =>
            {
                SafeClose();
                if (_state.Settings.LockDesktopWidgets) _state.Settings.LockDesktopWidgets = false;
                AuxiliaryWindows.SetWidgetsEditMode(_state, !_state.WidgetsEditMode);
            }, rowH: 28.0f);

            // Lock widgets toggle
            ToggleRow("wm-lock", "Lock widgets in place", _state.Settings.LockDesktopWidgets, () =>
            {
                _state.Settings.LockDesktopWidgets = !_state.Settings.LockDesktopWidgets;
                ConfigManager.SaveAtomic(_state);
                _widget.RenderNow();
            }, rowH: 28.0f);

            // Scale segmented row
            _renderer.DrawTextStr("Scale", new RectangleF(padX + 6.0f, y + 2.0f, innerW, 14.0f), 8.6f, true, muted);
            y += 17.0f;
            int[] scales = { 75, 100, 125, 150 };
            float pillGap = 4.0f;
            float pillW = (innerW - pillGap * (scales.Length - 1)) / scales.Length;
            for (int i = 0; i < scales.Length; i++)
            {
                int pct = scales[i];
                var r = new RectangleF(padX + i * (pillW + pillGap), y, pillW, 23.0f);
                bool sel = _widget.ScalePercent == pct;
                bool hov = _renderer.IsHovered(r, _hoverX, _hoverY);
                Color bg = sel ? Color.FromArgb(62, accent.R, accent.G, accent.B) : (hov ? hoverBg : chipBg);
                _renderer.FillRoundedRect(r, 8.0f, bg);
                if (sel) _renderer.DrawRoundedRect(r, 8.0f, Color.FromArgb(165, accent.R, accent.G, accent.B), 1.0f);
                _renderer.DrawTextStr($"{pct}%", r, 9.2f, sel, sel ? ink : muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion($"wm-sc-{pct}", r, () =>
                {
                    _widget.ApplyScale(pct);
                    if (_widget.WidgetType == WidgetType.DayClock) _state.Settings.DayClockScalePercent = pct;
                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, _widget);
                    ConfigManager.SaveAtomic(_state);
                });
            }
            y += 28.0f;

            // Corner radius & opacity row
            _renderer.DrawTextStr("Opacity / Corners", new RectangleF(padX + 6.0f, y + 2.0f, innerW, 14.0f), 8.6f, true, muted);
            y += 17.0f;
            int[] opacities = { 65, 85, 100 };
            float[] radii = { 10.0f, 22.0f, 32.0f };
            string[] rNames = { "Sharp", "Round", "Pill" };
            float subW = (innerW - pillGap * 5) / 6.0f;
            for (int i = 0; i < 3; i++)
            {
                int opVal = opacities[i];
                var rOp = new RectangleF(padX + i * (subW + pillGap), y, subW, 23.0f);
                bool selOp = Math.Abs(_widget.OpacityPercent - opVal) <= 5;
                _renderer.FillRoundedRect(rOp, 7.0f, selOp ? Color.FromArgb(62, accent.R, accent.G, accent.B) : (_renderer.IsHovered(rOp, _hoverX, _hoverY) ? hoverBg : chipBg));
                _renderer.DrawTextStr($"{opVal}%", rOp, 8.2f, selOp, selOp ? ink : muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion($"wm-op-{opVal}", rOp, () =>
                {
                    _widget.OpacityPercent = opVal;
                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, _widget);
                    ConfigManager.SaveAtomic(_state);
                    _widget.RenderNow();
                });

                float radVal = radii[i];
                var rRad = new RectangleF(padX + (3 + i) * (subW + pillGap), y, subW, 23.0f);
                bool selRad = Math.Abs(_widget.CornerRadiusDip - radVal) < 3.0f;
                _renderer.FillRoundedRect(rRad, 7.0f, selRad ? Color.FromArgb(62, accent.R, accent.G, accent.B) : (_renderer.IsHovered(rRad, _hoverX, _hoverY) ? hoverBg : chipBg));
                _renderer.DrawTextStr(rNames[i], rRad, 8.0f, selRad, selRad ? ink : muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion($"wm-cr-{i}", rRad, () =>
                {
                    _widget.CornerRadiusDip = radVal;
                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, _widget);
                    ConfigManager.SaveAtomic(_state);
                    _widget.RenderNow();
                });
            }
            y += 28.0f;

            // Glass intensity row
            _renderer.DrawTextStr("Glass blur intensity", new RectangleF(padX + 6.0f, y + 2.0f, innerW, 14.0f), 8.6f, true, muted);
            y += 17.0f;
            (float BlurVal, string BlurLabel)[] blurs = { (-1.0f, "Auto"), (8.0f, "Soft"), (24.0f, "Deep") };
            float bW = (innerW - pillGap * 2) / 3.0f;
            for (int i = 0; i < 3; i++)
            {
                float bv = blurs[i].BlurVal;
                var rB = new RectangleF(padX + i * (bW + pillGap), y, bW, 23.0f);
                bool selB = (_widget.GlassBlurOverride < 0 && bv < 0) || (_widget.GlassBlurOverride >= 0 && Math.Abs(_widget.GlassBlurOverride - bv) < 4.0f);
                _renderer.FillRoundedRect(rB, 8.0f, selB ? Color.FromArgb(62, accent.R, accent.G, accent.B) : (_renderer.IsHovered(rB, _hoverX, _hoverY) ? hoverBg : chipBg));
                _renderer.DrawTextStr(blurs[i].BlurLabel, rB, 9.0f, selB, selB ? ink : muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion($"wm-bl-{i}", rB, () =>
                {
                    _widget.GlassBlurOverride = bv;
                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, _widget);
                    ConfigManager.SaveAtomic(_state);
                    _widget.RenderNow();
                });
            }
            y += 28.0f;

            // Surface segmented row
            _renderer.DrawTextStr("Surface", new RectangleF(padX + 6.0f, y + 2.0f, innerW, 14.0f), 8.6f, true, muted);
            y += 17.0f;
            string[] modes = { "Glass", "Dark", "Light", "Text" };
            float modeW = (innerW - pillGap * (modes.Length - 1)) / modes.Length;
            for (int i = 0; i < modes.Length; i++)
            {
                int mIdx = i;
                var r = new RectangleF(padX + i * (modeW + pillGap), y, modeW, 23.0f);
                bool sel = _widget.StyleMode == mIdx;
                bool hov = _renderer.IsHovered(r, _hoverX, _hoverY);
                Color bg = sel ? Color.FromArgb(62, accent.R, accent.G, accent.B) : (hov ? hoverBg : chipBg);
                _renderer.FillRoundedRect(r, 8.0f, bg);
                if (sel) _renderer.DrawRoundedRect(r, 8.0f, Color.FromArgb(165, accent.R, accent.G, accent.B), 1.0f);
                _renderer.DrawTextStr(modes[i], r, 9.2f, sel, sel ? ink : muted, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion($"wm-st-{mIdx}", r, () =>
                {
                    _widget.StyleMode = mIdx;
                    AuxiliaryWindows.NotifyWidgetLayoutChanged(_state, _widget);
                    ConfigManager.SaveAtomic(_state);
                    _widget.RenderNow();
                });
            }
            y += 28.0f;

            // Move to Display row (supports 2, 4, 6+ displays!)
            Screen[] allDisplays = Screen.AllScreens;
            if (allDisplays.Length > 1)
            {
                _renderer.DrawTextStr($"Move to Display ({allDisplays.Length})", new RectangleF(padX + 6.0f, y + 2.0f, innerW, 14.0f), 8.6f, true, muted);
                y += 17.0f;
                Screen curScr = Screen.FromPoint(new Point(_widget.Left + _widget.Width / 2, _widget.Top + _widget.Height / 2));
                float dW = (innerW - pillGap * (allDisplays.Length - 1)) / allDisplays.Length;
                for (int i = 0; i < allDisplays.Length; i++)
                {
                    int dIdx = i;
                    var r = new RectangleF(padX + i * (dW + pillGap), y, dW, 23.0f);
                    bool sel = allDisplays[i].DeviceName == curScr.DeviceName;
                    bool hov = _renderer.IsHovered(r, _hoverX, _hoverY);
                    Color bg = sel ? Color.FromArgb(62, accent.R, accent.G, accent.B) : (hov ? hoverBg : chipBg);
                    _renderer.FillRoundedRect(r, 8.0f, bg);
                    if (sel) _renderer.DrawRoundedRect(r, 8.0f, Color.FromArgb(165, accent.R, accent.G, accent.B), 1.0f);
                    _renderer.DrawTextStr($"{i + 1}", r, 9.2f, sel, sel ? ink : muted, hAlign: StringAlignment.Center);
                    _renderer.AddHitRegion($"wm-disp-{dIdx}", r, () => _widget.MoveToDisplay(dIdx));
                }
                y += 28.0f;
            }

            // Choose colour (applies ONLY to this specific widget; Settings color picker changes all widgets)
            Color curSwatch = _widget.CustomColorArgb != 0
                ? Color.FromArgb(_widget.CustomColorArgb)
                : Color.FromArgb(_state.Settings.DayClockAccentColorArgb);
            if (curSwatch.A < 30) curSwatch = _widget.CustomAccent;
            ToggleRow("wm-color", "Choose colour…", false, () =>
            {
                SafeClose();
                using var cd = new ColorDialog { Color = curSwatch, FullOpen = true };
                if (cd.ShowDialog() == DialogResult.OK)
                {
                    _widget.CustomAccent = cd.Color;
                    _widget.CustomColorArgb = cd.Color.ToArgb();
                    _widget.ForceRenderNow();
                }
            }, rowH: 28.0f, swatch: curSwatch);

            if (_widget.WidgetType == WidgetType.DayClock)
            {
                Divider();
                var s = _state.Settings;
                void DayToggle(string id, string label, Func<bool> get, Action<bool> set)
                {
                    ToggleRow(id, label, get(), () =>
                    {
                        set(!get());
                        ConfigManager.SaveAtomic(_state);
                        _widget.RenderNow();
                    }, rowH: 26.0f);
                }
                DayToggle("dc-t-day", "Show day name", () => s.DayClockShowWeekday, v => s.DayClockShowWeekday = v);
                DayToggle("dc-t-date", "Show date", () => s.DayClockShowDate, v => s.DayClockShowDate = v);
                DayToggle("dc-t-time", "Show time", () => s.DayClockShowTime, v => s.DayClockShowTime = v);
                DayToggle("dc-t-dash", "Dashes around time", () => s.DayClockShowDashes, v => s.DayClockShowDashes = v);
                DayToggle("dc-t-play", "Show now playing", () => s.DayClockShowNowPlaying, v => s.DayClockShowNowPlaying = v);
                DayToggle("dc-t-wth", "Show weather", () => s.DayClockShowWeather, v => s.DayClockShowWeather = v);
                DayToggle("dc-t-bin", "Show Recycle Bin", () => s.DayClockShowRecycleBin, v => s.DayClockShowRecycleBin = v);

                // Inline letter spacing stepper
                var spRow = new RectangleF(padX, y + 2.0f, innerW, 26.0f);
                _renderer.DrawTextStr($"Letter spacing ({s.DayClockLetterSpacing}px)",
                    new RectangleF(spRow.X + 8.0f, spRow.Y, spRow.Width - 68.0f, spRow.Height), 9.6f, false, muted);
                var minusBtn = new RectangleF(spRow.Right - 56.0f, spRow.Y + 2.0f, 24.0f, 22.0f);
                var plusBtn = new RectangleF(spRow.Right - 28.0f, spRow.Y + 2.0f, 24.0f, 22.0f);
                _renderer.FillRoundedRect(minusBtn, 7.0f, _renderer.IsHovered(minusBtn, _hoverX, _hoverY) ? hoverBg : chipBg);
                _renderer.FillRoundedRect(plusBtn, 7.0f, _renderer.IsHovered(plusBtn, _hoverX, _hoverY) ? hoverBg : chipBg);
                _renderer.DrawTextStr("\u2212", minusBtn, 11.0f, true, ink, hAlign: StringAlignment.Center);
                _renderer.DrawTextStr("+", plusBtn, 11.0f, true, ink, hAlign: StringAlignment.Center);
                _renderer.AddHitRegion("dc-sp-minus", minusBtn, () =>
                {
                    s.DayClockLetterSpacing = Math.Max(0, s.DayClockLetterSpacing - 2);
                    ConfigManager.SaveAtomic(_state);
                    _widget.RenderNow();
                });
                _renderer.AddHitRegion("dc-sp-plus", plusBtn, () =>
                {
                    s.DayClockLetterSpacing = Math.Min(24, s.DayClockLetterSpacing + 2);
                    ConfigManager.SaveAtomic(_state);
                    _widget.RenderNow();
                });
                y += 32.0f;
            }

            if (_widget.WidgetType == WidgetType.TodoList)
            {
                Divider();
                ToggleRow("wm-todo", "Edit tasks…", false, () =>
                {
                    SafeClose();
                    _widget.OpenTodoWindowPublic();
                }, rowH: 28.0f);
            }

            Divider();
            ToggleRow("wm-unpin", "Unpin from desktop", false, () =>
            {
                SafeClose();
                AuxiliaryWindows.RemoveDesktopWidgetInstance(_state, _widget);
            }, rowH: 28.0f, textCol: Color.FromArgb(255, 255, 92, 84));

            _renderer.EndLayeredFrame(Handle, Location, 255);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_active == this) _active = null;
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class WidgetsEditBarForm : Form
    {
        private static WidgetsEditBarForm _inst;
        private readonly GlobalAppState _state;
        private readonly LiquidGlassRenderer _renderer = new();
        private float _hoverX = -9999.0f;
        private float _hoverY = -9999.0f;

        private WidgetsEditBarForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(340, 44);
            Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + 62);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x00000008 | 0x08000000;
                return cp;
            }
        }

        public static void ShowBar(GlobalAppState state)
        {
            if (_inst == null || _inst.IsDisposed) _inst = new WidgetsEditBarForm(state);
            if (!_inst.Visible) _inst.Show();
            _inst.RenderBar();
        }

        public static void HideBar()
        {
            try
            {
                if (_inst != null && !_inst.IsDisposed) { _inst.Close(); _inst.Dispose(); }
                _inst = null;
            }
            catch { }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _hoverX = e.X; _hoverY = e.Y;
            Cursor = _renderer.TryGetHoverRegion(e.X, e.Y, out _, out _) ? Cursors.Hand : Cursors.Default;
            RenderBar();
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _renderer.DispatchClick(e.X, e.Y);
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                AuxiliaryWindows.SetWidgetsEditMode(_state, false);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private void RenderBar()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
            _renderer.ClearHitRegions();
            var pill = new RectangleF(1, 1, Width - 2, Height - 2);
            _renderer.FillRoundedRect(pill, 21.0f, Color.FromArgb(236, 14, 16, 22));
            _renderer.DrawRoundedRect(pill, 21.0f, Color.FromArgb(95, 255, 255, 255), 1.0f);
            _renderer.DrawTextStr("Editing Widgets · Drag or resize", new RectangleF(16, 1, 218, Height - 2), 9.6f, true, Color.FromArgb(245, 246, 250));
            var doneR = new RectangleF(Width - 88, 8, 76, Height - 16);
            bool hov = _renderer.IsHovered(doneR, _hoverX, _hoverY);
            _renderer.FillRoundedRect(doneR, 14.0f, hov ? Color.FromArgb(255, 68, 214, 240) : Color.FromArgb(235, 43, 210, 232));
            _renderer.DrawTextStr("Done", doneR, 9.6f, true, Color.FromArgb(12, 14, 18), hAlign: StringAlignment.Center);
            _renderer.AddHitRegion("done", doneR, () => AuxiliaryWindows.SetWidgetsEditMode(_state, false));
            _renderer.EndLayeredFrame(Handle, Location, 255);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (_inst == this) _inst = null; _renderer.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
