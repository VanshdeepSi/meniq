using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    /// <summary>
    /// Isolated Liquid Glass backdrop cache exclusively for BottomTaskbarForm.
    /// - Over fullscreen apps: 0 Hz screen capture (serves pre-baked translucent smoked Liquid Glass).
    /// - During slide / dock magnification / drag: freezes current cached texture (0 BitBlt / 0 blur).
    /// - When settled & idle on desktop: refreshes <= 4 Hz (>= 280ms) with hash-gating.
    /// </summary>
    internal sealed class TaskbarBackdropCache : IDisposable
    {
        private readonly SkiaLiquidGlass _glassEngine = new();
        private Bitmap _scratchBmp;
        private Graphics _scratchG;
        private SKImage _liveGlassImg;
        private SKImage _smokedGlassImg;

        private int _liveW, _liveH;
        private SurfaceTheme _liveTheme = (SurfaceTheme)(-1);
        private float _liveBlur = -1.0f;
        private Rectangle _liveScreenRect = Rectangle.Empty;
        private long _lastCaptureMs = 0;
        private long _lastSceneEpoch = -1;
        private long _lastWpGen = -1;

        public void Invalidate()
        {
            _lastCaptureMs = 0;
            _lastSceneEpoch = -1;
        }

        public bool IsDirty => _lastSceneEpoch != SkiaLiquidGlass.SceneEpoch;

        private int _smokedW, _smokedH;
        private SurfaceTheme _smokedTheme = (SurfaceTheme)(-1);

        public float LastLuminance { get; private set; } = 0.14f;

        /// <summary>
        /// Returns an immutable SKImage to draw behind the taskbar contour.
        /// Never performs screen capture or blur during fullscreen, sliding, hover, or drag.
        /// </summary>
        public SKImage GetBackdropImage(
            Rectangle screenBounds,
            int physW,
            int physH,
            float dipW,
            float dipH,
            float dpiScale,
            float cornerRadiusDip,
            float flarePadDip,
            SurfaceTheme theme,
            float blurRadiusPx,
            bool isFullscreenActive,
            bool isAnimatingOrInteracting,
            bool isBatterySaverOff,
            out bool usedLiveGlass)
            => GetBackdropImage(screenBounds, physW, physH, dipW, dipH, dpiScale, cornerRadiusDip, flarePadDip,
                theme, blurRadiusPx, isFullscreenActive, isAnimatingOrInteracting, isBatterySaverOff, false, out usedLiveGlass);

        public SKImage GetBackdropImage(
            Rectangle screenBounds,
            int physW,
            int physH,
            float dipW,
            float dipH,
            float dpiScale,
            float cornerRadiusDip,
            float flarePadDip,
            SurfaceTheme theme,
            float blurRadiusPx,
            bool isFullscreenActive,
            bool isAnimatingOrInteracting,
            bool isBatterySaverOff,
            bool isNormalBatteryRateLimit,
            out bool usedLiveGlass)
        {
            usedLiveGlass = false;
            if (physW <= 4 || physH <= 4) return null;

            bool wantsGlass = theme == SurfaceTheme.LiquidGlass ||
                              theme == SurfaceTheme.CandyGlass ||
                              theme == SurfaceTheme.Acrylic ||
                              theme == SurfaceTheme.Rose ||
                              theme == SurfaceTheme.Lavender ||
                              theme == SurfaceTheme.Peach ||
                              theme == SurfaceTheme.Sakura ||
                              ThemeSpec.Get(theme).IsGlass;

            // Always ensure fast pre-baked smoked Liquid Glass texture is ready (0 readback)
            SKImage smoked = EnsureSmokedFallback(physW, physH, theme);
            if (!wantsGlass)
            {
                LastLuminance = ThemeSpec.Get(theme).IsLight ? 0.85f : 0.12f;
                return smoked;
            }

            // Over fullscreen apps or when Windows Battery Saver is ON: 0 Hz readback — return pre-baked smoked Liquid Glass.
            long curEpoch = SkiaLiquidGlass.SceneEpoch;
            bool sceneChanged = curEpoch != _lastSceneEpoch;
            if (isFullscreenActive || isBatterySaverOff)
            {
                LastLuminance = 0.12f;
                _lastSceneEpoch = curEpoch;
                return smoked;
            }

            // Default zero-capture optical translucent glass mode:
            // Uses the single shared 480x270 pre-blurred wallpaper SKImage blended with refined
            // semi-transparent obsidian/tinted glass fill (zero GetDC/StretchBlt, zero capture RAM).
            if (GlobalAppState.Instance?.Settings?.LiveBehindWindowBlur != true)
            {
                _scratchG?.Dispose();
                _scratchG = null;
                _scratchBmp?.Dispose();
                _scratchBmp = null;
                _glassEngine.TrimIdleMemory();

                long wpGen = WallpaperSyncService.CurrentGeneration;
                bool behindApp = SkiaLiquidGlass.HasAppWindowUnderRect(screenBounds);
                if (!sceneChanged &&
                    _liveGlassImg != null &&
                    _liveW == physW && _liveH == physH &&
                    _liveTheme == theme &&
                    MathF.Abs(_liveBlur - blurRadiusPx) < 0.8f &&
                    _liveScreenRect == screenBounds &&
                    _lastWpGen == wpGen &&
                    _lastBehindApp == behindApp)
                {
                    usedLiveGlass = false; // Already baked with balanced translucent legibility
                    return _liveGlassImg;
                }

                if (RefreshZeroCaptureBackdrop(screenBounds, physW, physH, theme, blurRadiusPx, wpGen, behindApp))
                {
                    _lastSceneEpoch = curEpoch;
                    return _liveGlassImg;
                }
                return smoked;
            }

            // During slide animations or drag-reorder: freeze existing texture cleanly so animation locks at native Hz
            // (never run synchronous StretchBlt or Gaussian blur mid-slide!).
            if (isAnimatingOrInteracting)
            {
                if (_liveGlassImg != null && _liveW == physW && _liveH == physH && _liveTheme == theme)
                {
                    usedLiveGlass = true;
                    return _liveGlassImg;
                }
                return smoked;
            }

            // Settled or scene changed: refresh cleanly (rate-limited <= ~4-5 Hz).
            long nowMs = Environment.TickCount64;
            int minInterval = isNormalBatteryRateLimit ? 480 : 280;
            bool sizeOrThemeChanged = _liveGlassImg == null ||
                                      _liveW != physW || _liveH != physH ||
                                      _liveTheme != theme ||
                                      MathF.Abs(_liveBlur - blurRadiusPx) >= 0.8f ||
                                      _liveScreenRect != screenBounds;

            if (sceneChanged || sizeOrThemeChanged || (nowMs - _lastCaptureMs) >= minInterval)
            {
                _lastCaptureMs = nowMs;
                if (RefreshLiveBackdrop(screenBounds, physW, physH, dipW, dipH, dpiScale, cornerRadiusDip, flarePadDip, theme, blurRadiusPx))
                {
                    _lastSceneEpoch = curEpoch;
                    usedLiveGlass = true;
                    return _liveGlassImg;
                }
            }

            if (_liveGlassImg != null && _liveW == physW && _liveH == physH && _liveTheme == theme)
            {
                usedLiveGlass = true;
                return _liveGlassImg;
            }

            return smoked;
        }

        private bool _lastBehindApp;

        private bool RefreshZeroCaptureBackdrop(
            Rectangle screenBounds,
            int physW,
            int physH,
            SurfaceTheme theme,
            float blurRadiusPx,
            long wpGen,
            bool behindApp)
        {
            try
            {
                Rectangle mon = Screen.FromPoint(new Point(screenBounds.Left + screenBounds.Width / 2, Math.Max(0, screenBounds.Top + screenBounds.Height / 2))).Bounds;
                float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
                float blur01 = safeBlur / 40.0f;
                Rectangle wpMon = Rectangle.Empty;
                SKImage wpImg = behindApp ? null : WallpaperSyncService.AcquireSharedBlurredWallpaperUi(mon, safeBlur, out wpMon);
                Rectangle wpMonSafe = wpImg != null ? wpMon : Rectangle.Empty;

                using var surf = SKSurface.Create(new SKImageInfo(physW, physH, SKColorType.Bgra8888, SKAlphaType.Premul));
                if (surf == null) return false;
                SKCanvas c = surf.Canvas;
                c.Clear(SKColors.Transparent);

                ThemeSpec spec = ThemeSpec.Get(theme);
                bool isSoftTint = theme == SurfaceTheme.Rose || theme == SurfaceTheme.Lavender ||
                                  theme == SurfaceTheme.Peach || theme == SurfaceTheme.Sakura;
                byte baseA;
                SKColor fillCol;
                if (theme == SurfaceTheme.Acrylic)
                {
                    baseA = (byte)MathF.Round(194 + 25 * blur01);
                    fillCol = new SKColor(14, 17, 24, baseA);
                }
                else if (theme == SurfaceTheme.CandyGlass)
                {
                    baseA = (byte)MathF.Round(162 + 36 * blur01);
                    fillCol = new SKColor(34, 14, 38, baseA);
                }
                else if (spec.IsLight)
                {
                    baseA = (byte)MathF.Round(184 + 30 * blur01);
                    fillCol = new SKColor(spec.Fill.R, spec.Fill.G, spec.Fill.B, baseA);
                }
                else if (isSoftTint)
                {
                    baseA = (byte)MathF.Round(158 + 38 * blur01);
                    fillCol = new SKColor(spec.Fill.R, spec.Fill.G, spec.Fill.B, baseA);
                }
                else
                {
                    baseA = (byte)MathF.Round(158 + 40 * blur01);
                    fillCol = new SKColor(10, 13, 20, baseA);
                }

                if (behindApp)
                    fillCol = new SKColor(fillCol.Red, fillCol.Green, fillCol.Blue, (byte)Math.Clamp(baseA + 16, 176, 228));

                using (var basePaint = new SKPaint { Color = fillCol, IsAntialias = false })
                {
                    c.DrawRect(0, 0, physW, physH, basePaint);
                }

                if (wpImg != null && wpMonSafe.Width > 0 && wpMonSafe.Height > 0)
                {
                    float sx = (float)wpImg.Width / wpMonSafe.Width;
                    float sy = (float)wpImg.Height / wpMonSafe.Height;
                    float srcX = Math.Clamp((screenBounds.Left - wpMonSafe.Left) * sx, 0.0f, Math.Max(0.0f, wpImg.Width - 2.0f));
                    float srcY = Math.Clamp((screenBounds.Top - wpMonSafe.Top) * sy, 0.0f, Math.Max(0.0f, wpImg.Height - 2.0f));
                    float srcW = Math.Clamp(screenBounds.Width * sx, 1.0f, wpImg.Width - srcX);
                    float srcH = Math.Clamp(screenBounds.Height * sy, 1.0f, wpImg.Height - srcY);
                    byte wpA = (byte)Math.Clamp((int)MathF.Round(255.0f * (theme == SurfaceTheme.Acrylic ? (0.14f + 0.12f * blur01) : (0.18f + 0.14f * blur01))), 16, 110);
                    using var wpPaint = new SKPaint { Color = new SKColor(255, 255, 255, wpA), IsAntialias = true };
                    c.DrawImage(wpImg, new SKRect(srcX, srcY, srcX + srcW, srcY + srcH), new SKRect(0, 0, physW, physH),
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), wpPaint);
                }

                // Subtle top-edge optical sheen without harsh white glare blowout
                using (var sheen = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0), new SKPoint(0, physH * 0.42f),
                    new[] { new SKColor(255, 255, 255, (byte)(spec.IsLight ? 22 : 10)), new SKColor(255, 255, 255, 0) },
                    SKShaderTileMode.Clamp))
                using (var sp = new SKPaint { Shader = sheen })
                {
                    c.DrawRect(0, 0, physW, physH * 0.42f, sp);
                }

                c.Flush();
                SKImage nextImg = surf.Snapshot();
                if (nextImg == null) return false;
                _liveGlassImg?.Dispose();
                _liveGlassImg = nextImg;
                _liveW = physW;
                _liveH = physH;
                _liveTheme = theme;
                _liveBlur = blurRadiusPx;
                _liveScreenRect = screenBounds;
                _lastWpGen = wpGen;
                _lastBehindApp = behindApp;
                LastLuminance = behindApp ? (spec.IsLight ? 0.84f : 0.16f) : WallpaperSyncService.SampleRegionLuminance(screenBounds, mon);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool RefreshLiveBackdrop(
            Rectangle screenBounds,
            int physW,
            int physH,
            float dipW,
            float dipH,
            float dpiScale,
            float cornerRadiusDip,
            float flarePadDip,
            SurfaceTheme theme,
            float blurRadiusPx)
        {
            try
            {
                if (_scratchBmp == null || _scratchBmp.Width != physW || _scratchBmp.Height != physH)
                {
                    _scratchG?.Dispose();
                    _scratchBmp?.Dispose();
                    _scratchBmp = new Bitmap(physW, physH, PixelFormat.Format32bppPArgb);
                    _scratchG = Graphics.FromImage(_scratchBmp);
                }

                _scratchG.ResetTransform();
                _scratchG.ScaleTransform(dpiScale, dpiScale);
                _scratchG.Clear(Color.Transparent);

                bool ok = _glassEngine.Render(
                    _scratchG,
                    screenBounds,
                    0, 0, dipW, dipH,
                    Math.Clamp(blurRadiusPx, 0.0f, 40.0f),
                    theme,
                    cornerRadiusDip,
                    flarePadDip,
                    cornerSheen: 1.0f,
                    reuseWithoutCaptureMs: 0.0f,
                    minRefreshIntervalMs: 0.0f);

                if (!ok) return false;
                _scratchG.Flush(FlushIntention.Flush);
                LastLuminance = _glassEngine.LastAverageLuminance;

                BitmapData bd = _scratchBmp.LockBits(new Rectangle(0, 0, physW, physH), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var info = new SKImageInfo(physW, physH, SKColorType.Bgra8888, SKAlphaType.Premul);
                    SKImage nextImg = SKImage.FromPixelCopy(info, bd.Scan0, bd.Stride);
                    if (nextImg != null)
                    {
                        _liveGlassImg?.Dispose();
                        _liveGlassImg = nextImg;
                        _liveW = physW;
                        _liveH = physH;
                        _liveTheme = theme;
                        _liveBlur = blurRadiusPx;
                        _liveScreenRect = screenBounds;
                        return true;
                    }
                }
                finally
                {
                    _scratchBmp.UnlockBits(bd);
                }
            }
            catch { }
            return false;
        }

        private SKImage EnsureSmokedFallback(int w, int h, SurfaceTheme theme)
        {
            if (_smokedGlassImg != null && _smokedW == w && _smokedH == h && _smokedTheme == theme)
                return _smokedGlassImg;

            ThemeSpec spec = ThemeSpec.Get(theme);
            using var surf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (surf == null) return _smokedGlassImg;

            SKCanvas c = surf.Canvas;
            c.Clear(SKColors.Transparent);

            SKColor topCol;
            SKColor botCol;
            if (theme == SurfaceTheme.CandyGlass)
            {
                topCol = new SKColor(52, 22, 54, 218);
                botCol = new SKColor(28, 13, 34, 232);
            }
            else if (theme == SurfaceTheme.Rose || theme == SurfaceTheme.Lavender || theme == SurfaceTheme.Peach || theme == SurfaceTheme.Sakura)
            {
                Color f = spec.Fill;
                topCol = new SKColor(f.R, f.G, f.B, 218);
                botCol = new SKColor((byte)Math.Max(0, f.R - 10), (byte)Math.Max(0, f.G - 10), (byte)Math.Max(0, f.B - 8), 234);
            }
            else if (spec.IsLight)
            {
                topCol = new SKColor(246, 248, 252, 226);
                botCol = new SKColor(226, 231, 240, 236);
            }
            else if (spec.IsGlass || theme == SurfaceTheme.Acrylic)
            {
                topCol = new SKColor(16, 19, 27, 224);
                botCol = new SKColor(8, 10, 15, 236);
            }
            else
            {
                Color f = spec.Fill;
                topCol = new SKColor(f.R, f.G, f.B, 250);
                botCol = new SKColor((byte)Math.Max(0, f.R - 3), (byte)Math.Max(0, f.G - 3), (byte)Math.Max(0, f.B - 2), 252);
            }

            using (var grad = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h),
                new[] { topCol, botCol },
                SKShaderTileMode.Clamp))
            using (var p = new SKPaint { Shader = grad, IsAntialias = true })
            {
                c.DrawRect(0, 0, w, h, p);
            }

            // Delicate directional 1px specular rim + upper obsidian sheen (rgba(255,255,255,0.20) top -> 0.05 bottom)
            using (var sheen = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h * 0.42f),
                new[] { new SKColor(255, 255, 255, (byte)(spec.IsLight ? 28 : 10)), new SKColor(255, 255, 255, 0) },
                SKShaderTileMode.Clamp))
            using (var sp = new SKPaint { Shader = sheen, BlendMode = SKBlendMode.Plus })
            {
                c.DrawRect(0, 0, w, h * 0.42f, sp);
            }
            using (var rim = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f, Color = new SKColor(255, 255, 255, 51) })
            {
                c.DrawLine(0, 0.5f, w, 0.5f, rim);
                rim.Color = new SKColor(255, 255, 255, 13);
                c.DrawLine(0, h - 0.5f, w, h - 0.5f, rim);
            }

            surf.Flush();
            SKImage next = surf.Snapshot();
            _smokedGlassImg?.Dispose();
            _smokedGlassImg = next;
            _smokedW = w;
            _smokedH = h;
            _smokedTheme = theme;
            return _smokedGlassImg;
        }

        public void TrimMemory()
        {
            _glassEngine.TrimIdleMemory();
            _liveGlassImg?.Dispose();
            _liveGlassImg = null;
            _liveScreenRect = Rectangle.Empty;
        }

        public void Dispose()
        {
            _glassEngine.Dispose();
            _scratchG?.Dispose();
            _scratchG = null;
            _scratchBmp?.Dispose();
            _scratchBmp = null;
            _liveGlassImg?.Dispose();
            _liveGlassImg = null;
            _smokedGlassImg?.Dispose();
            _smokedGlassImg = null;
        }
    }
}
