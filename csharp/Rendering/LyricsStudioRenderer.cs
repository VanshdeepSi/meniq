using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using OpenPixel.Core;
using OpenPixel.Services;
using OpenPixel.UI;
using SkiaSharp;

namespace OpenPixel.Rendering
{
    public sealed class LyricsRenderHitRegions
    {
        public RectangleF CloseRect;
        public RectangleF SwitchMonitorRect;
        public RectangleF FloatToggleRect;
        public RectangleF ClickThroughRect;
        public RectangleF LockRect;
        public RectangleF PrevRect;
        public RectangleF PlayRect;
        public RectangleF NextRect;
        public RectangleF ScrubRect;
        public RectangleF OffsetMinusRect;
        public RectangleF OffsetPlusRect;
        public readonly List<(RectangleF Rect, double SeekSec)> LyricLines = new();

        public void Clear()
        {
            CloseRect = RectangleF.Empty;
            SwitchMonitorRect = RectangleF.Empty;
            FloatToggleRect = RectangleF.Empty;
            ClickThroughRect = RectangleF.Empty;
            LockRect = RectangleF.Empty;
            PrevRect = RectangleF.Empty;
            PlayRect = RectangleF.Empty;
            NextRect = RectangleF.Empty;
            ScrubRect = RectangleF.Empty;
            OffsetMinusRect = RectangleF.Empty;
            OffsetPlusRect = RectangleF.Empty;
            LyricLines.Clear();
        }
    }

    // ========================================================================
    // Unified Creative Lyrics Studio Renderer (SkiaSharp)
    // Shared across:
    //   1. Fullscreen Aesthetic Studio (FullscreenLyricsForm)
    //   2. Floating Transparent Canvas & Desktop WorkerW Layer
    //   3. Settings -> Lyrics Studio Live Preview
    // Zero per-frame Bitmap/Typeface leak design; spring physics & syllable sync.
    // ========================================================================
    public sealed class LyricsStudioRenderer : IDisposable
    {
        private readonly object _renderLock = new();
        private volatile bool _disposed;
        private readonly LyricsShaderEngine _shaders = new();
        private readonly float[] _spectrumBars = new float[LoopbackAudioAnalyzer.BarCount];
        private readonly Dictionary<(string Family, int Weight, bool Italic), SKTypeface> _typeCache = new();
        private readonly Dictionary<(SKTypeface Tf, float QSize), SKFont> _skFontCache = new();
        private readonly Dictionary<float, SKImageFilter> _blurCache = new();
        private readonly Dictionary<float, SKMaskFilter> _maskBlurCache = new();
        private readonly SKPaint _fillPaint = new() { IsAntialias = true };
        private readonly SKPaint _strokePaint = new() { IsAntialias = true, IsStroke = true };
        private readonly SKPaint _blurPaint = new() { IsAntialias = true };
        private readonly SKPaint _maskPaint = new() { IsAntialias = true };
        private readonly SKPaint _shaderPaint = new() { IsAntialias = true };
        private readonly SKPathBuilder _reusableBuilder = new();
        private static readonly SKTypeface SkUiBold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        private static readonly SKTypeface SkUiReg = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal) ?? SKTypeface.Default;
        private static readonly SKTypeface SkMono = SKTypeface.FromFamilyName("Consolas", SKFontStyle.Normal) ?? SKTypeface.Default;

        private SKFont GetFont(SKTypeface tf, float size)
        {
            SKTypeface keyTf = tf ?? SkUiReg;
            float q = MathF.Round(Math.Clamp(size, 6.0f, 120.0f) * 2.0f) * 0.5f;
            var key = (keyTf, q);
            if (_skFontCache.TryGetValue(key, out SKFont cached)) return cached;
            if (_skFontCache.Count > 128)
            {
                foreach (SKFont f in _skFontCache.Values) f?.Dispose();
                _skFontCache.Clear();
            }
            var created = new SKFont(keyTf, q) { Edging = SKFontEdging.Antialias, Subpixel = true };
            _skFontCache[key] = created;
            return created;
        }

        private SKImageFilter GetBlurFilter(float sigma)
        {
            float q = MathF.Round(Math.Clamp(sigma, 0.25f, 36.0f) * 2.0f) * 0.5f;
            if (_blurCache.TryGetValue(q, out SKImageFilter f)) return f;
            if (_blurCache.Count > 64)
            {
                _blurPaint.ImageFilter = null;
                foreach (var bf in _blurCache.Values) bf?.Dispose();
                _blurCache.Clear();
            }
            var created = SKImageFilter.CreateBlur(q, q, SKShaderTileMode.Clamp);
            _blurCache[q] = created;
            return created;
        }

        private SKMaskFilter GetMaskBlur(float sigma)
        {
            float q = MathF.Round(Math.Clamp(sigma, 0.5f, 20.0f) * 2.0f) * 0.5f;
            if (_maskBlurCache.TryGetValue(q, out SKMaskFilter mf)) return mf;
            if (_maskBlurCache.Count > 32)
            {
                _maskPaint.MaskFilter = null;
                foreach (var m in _maskBlurCache.Values) m?.Dispose();
                _maskBlurCache.Clear();
            }
            var created = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, q);
            _maskBlurCache[q] = created;
            return created;
        }

        private Bitmap _cachedArtRef;
        private SKImage _cachedSkArt;

        private float _smoothIdx = 0.0f;
        private float _smoothVel = 0.0f;
        private float _tiltX = 0.0f;
        private float _tiltY = 0.0f;

        public void UpdatePointerTilt(Point hoverPt, int w, int h, float maxAngleDeg = 9.0f)
        {
            if (hoverPt.X < 0 || hoverPt.Y < 0 || hoverPt.X > w || hoverPt.Y > h || w < 10 || h < 10)
            {
                _tiltX += (0.0f - _tiltX) * 0.14f;
                _tiltY += (0.0f - _tiltY) * 0.14f;
                return;
            }
            float nx = (hoverPt.X - w * 0.5f) / (w * 0.5f);
            float ny = (hoverPt.Y - h * 0.5f) / (h * 0.5f);
            float targetX = Math.Clamp(ny * maxAngleDeg, -maxAngleDeg, maxAngleDeg);
            float targetY = Math.Clamp(-nx * maxAngleDeg, -maxAngleDeg, maxAngleDeg);
            _tiltX += (targetX - _tiltX) * 0.16f;
            _tiltY += (targetY - _tiltY) * 0.16f;
        }

        private SKTypeface ResolveTypeface(string family, int weight, bool italic)
        {
            string f = string.IsNullOrWhiteSpace(family) ? "Segoe UI" : family.Trim();
            int w = Math.Clamp(weight, 300, 900);
            var key = (f, w, italic);
            if (_typeCache.TryGetValue(key, out SKTypeface cached)) return cached;

            SKFontStyleWeight skW = w switch
            {
                >= 850 => SKFontStyleWeight.Black,
                >= 650 => SKFontStyleWeight.Bold,
                >= 550 => SKFontStyleWeight.SemiBold,
                _ => SKFontStyleWeight.Normal
            };
            var style = new SKFontStyle(skW, SKFontStyleWidth.Normal, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            SKTypeface tf = SKTypeface.FromFamilyName(f, style) ?? SKTypeface.FromFamilyName("Segoe UI", style) ?? SKTypeface.Default;
            if (_typeCache.Count > 24)
            {
                // Dispose SKFont wrappers BEFORE disposing their underlying SKTypeface handles
                foreach (SKFont sf in _skFontCache.Values) sf?.Dispose();
                _skFontCache.Clear();
                foreach (var old in _typeCache.Values) if (old != SKTypeface.Default) old?.Dispose();
                _typeCache.Clear();
            }
            _typeCache[key] = tf;
            return tf;
        }

        private SKImage ResolveSkAlbumArt(Bitmap bmp)
        {
            if (bmp == null)
            {
                _cachedSkArt?.Dispose();
                _cachedSkArt = null;
                _cachedArtRef = null;
                return null;
            }
            if (ReferenceEquals(bmp, _cachedArtRef) && _cachedSkArt != null)
                return _cachedSkArt;

            _cachedSkArt?.Dispose();
            _cachedSkArt = null;
            _cachedArtRef = bmp;

            try
            {
                int w = Math.Min(512, bmp.Width);
                int h = Math.Min(512, bmp.Height);
                if (w <= 0 || h <= 0) return null;
                using var clone = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(clone))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.DrawImage(bmp, 0, 0, w, h);
                }
                using var skBmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                BitmapData bd = clone.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int bytes = Math.Abs(bd.Stride) * h;
                    byte[] tmp = new byte[bytes];
                    Marshal.Copy(bd.Scan0, tmp, 0, bytes);
                    Marshal.Copy(tmp, 0, skBmp.GetPixels(), bytes);
                }
                finally { clone.UnlockBits(bd); }
                _cachedSkArt = SKImage.FromBitmap(skBmp);
            }
            catch { _cachedSkArt = null; }
            return _cachedSkArt;
        }

        public void RenderFrame(
            SKCanvas destCanvas, int w, int h, float dt, float timeSec, GlobalAppState state,
            LyricsLayoutTemplate layout, bool isFullscreen, bool transparentCanvas, bool showToolbarChrome,
            Point hoverPt, int monitorCount, int monitorIdx, bool batterySaverActive,
            LyricsRenderHitRegions hits, bool useSampleIfIdle = false)
        {
            if (_disposed || destCanvas == null || state == null || w < 20 || h < 20) return;
            lock (_renderLock)
            {
                if (_disposed) return;
                try
                {
                    RenderFrameLocked(destCanvas, w, h, dt, timeSec, state, layout, isFullscreen,
                        transparentCanvas, showToolbarChrome, hoverPt, monitorCount, monitorIdx,
                        batterySaverActive, hits, useSampleIfIdle);
                }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("LyricsStudioRenderer.RenderFrame", ex);
                }
            }
        }

        private void RenderFrameLocked(
            SKCanvas destCanvas, int w, int h, float dt, float timeSec, GlobalAppState state,
            LyricsLayoutTemplate layout, bool isFullscreen, bool transparentCanvas, bool showToolbarChrome,
            Point hoverPt, int monitorCount, int monitorIdx, bool batterySaverActive,
            LyricsRenderHitRegions hits, bool useSampleIfIdle = false)
        {
            hits?.Clear();

            var cfg = state.Settings.LyricsStudio ?? new LyricsStudioSettings();
            bool reduceMotion = state.Settings.ReduceMotion;

            string title, artist, providerName, trackKey;
            double posSec, durSec;
            bool isPlaying, hasSession, fetching;
            Bitmap artBmp;
            Color domRaw, secRaw;
            List<LyricLine> lyrics;
            int offsetMs;
            SKColor sliderCol;

            lock (state.SyncRoot)
            {
                var m = state.Media;
                hasSession = m.HasSession;
                isPlaying = m.IsPlaying;
                fetching = m.LyricsFetching;
                trackKey = m.LyricsTrackKey;
                offsetMs = cfg.GetTrackOffsetMs(trackKey);
                posSec = hasSession ? m.GetInterpolatedPositionSec(offsetMs) : 0.0;
                durSec = m.DurationSec;
                title = hasSession && !string.IsNullOrWhiteSpace(m.Title) ? m.Title : (useSampleIfIdle ? "Starlight Drift" : "Nothing playing");
                artist = hasSession ? (m.Artist ?? "") : (useSampleIfIdle ? "meniq Studio" : "Play a track to sync lyrics");
                providerName = m.LyricsProviderName ?? "";
                artBmp = m.AlbumArt;
                domRaw = m.DominantColor;
                secRaw = m.SecondaryColor;
                lyrics = new List<LyricLine>(m.Lyrics);

                Color sc = state.Settings.AccentColorArgb != 0
                    ? Color.FromArgb(255, Color.FromArgb(state.Settings.AccentColorArgb))
                    : Color.FromArgb(255, 248, 248, 250);
                float slLum = (0.2126f * sc.R + 0.7152f * sc.G + 0.0722f * sc.B) / 255.0f;
                if (slLum < 0.26f) sc = Color.FromArgb(255, 248, 248, 250);
                sliderCol = new SKColor(sc.R, sc.G, sc.B, 255);
            }

            if (useSampleIfIdle && (!hasSession || lyrics.Count == 0))
            {
                BuildSamplePreviewData(timeSec, out title, out artist, out providerName, out posSec, out durSec, out lyrics);
                hasSession = true;
                isPlaying = true;
            }

            // Compute active index cleanly on high-res interpolated timeline
            int activeIdx = ComputeActiveIndex(lyrics, posSec + 0.14);
            float targetIdx = Math.Max(0, activeIdx);
            if (reduceMotion || MathF.Abs(targetIdx - _smoothIdx) > 5.0f)
            {
                _smoothIdx = targetIdx;
                _smoothVel = 0.0f;
            }
            else
            {
                // Critically / softly damped spring scroll physics
                float k = Math.Clamp(cfg.SpringStiffness, 30.0f, 360.0f);
                float c = Math.Clamp(cfg.SpringDamping, 6.0f, 45.0f);
                float force = -k * (_smoothIdx - targetIdx) - c * _smoothVel;
                _smoothVel += force * Math.Clamp(dt, 0.002f, 0.04f);
                _smoothIdx += _smoothVel * Math.Clamp(dt, 0.002f, 0.04f);
            }

            float beatEnergy = (!batterySaverActive && (cfg.AudioReactiveIntensity > 0.02f || cfg.ShowAudioSpectrum))
                ? LoopbackAudioAnalyzer.GetSpectrumSnapshot(_spectrumBars)
                : 0.0f;
            if (batterySaverActive) Array.Clear(_spectrumBars, 0, _spectrumBars.Length);

            LyricsShaderEngine.ExtractChameleonPalette(artBmp, domRaw, secRaw, cfg.ChameleonPaletteMode, !hasSession,
                out SKColor c1, out SKColor c2, out SKColor c3, out SKColor c4);

            bool usePost = !transparentCanvas && _shaders.NeedsPostProcess(cfg, batterySaverActive);
            SKSurface postSurf = usePost ? _shaders.EnsurePostSceneSurface(w, h) : null;
            SKCanvas canvas = postSurf != null ? postSurf.Canvas : destCanvas;

            // 1. Background (floating canvas renders pure borderless typography; hover shows subtle outline)
            _shaders.DrawBackground(canvas, w, h, timeSec, beatEnergy, c1, c2, c3, c4, cfg, batterySaverActive, transparentCanvas);
            if (transparentCanvas && showToolbarChrome)
            {
                float r = Math.Clamp(cfg.AlbumArtCornerRadius, 12.0f, 26.0f);
                using var glassBg = new SKPaint { Color = new SKColor(10, 12, 16, 86), IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(1, 1, w - 1, h - 1), r, r, glassBg);
                using var glassRim = new SKPaint { Color = new SKColor(255, 255, 255, 58), IsAntialias = true, IsStroke = true, StrokeWidth = 1.0f };
                canvas.DrawRoundRect(new SKRect(1, 1, w - 1, h - 1), r, r, glassRim);
            }

            // 2. Chrome controls (Fullscreen header / Floating hover toolbar)
            if (showToolbarChrome)
            {
                DrawChromeToolbar(canvas, w, h, isFullscreen, transparentCanvas, monitorCount, monitorIdx,
                    providerName, offsetMs, cfg, hoverPt, hits);
            }

            // 3. Layout geometry across templates (LeftArt, RightArt, LyricsOnly, ArtOnly, CompactStrip)
            bool isCompact = !isFullscreen && h < 300;
            bool portrait = h > w && !isCompact;
            SKImage skArt = ResolveSkAlbumArt(artBmp);

            float pad = isCompact ? 16.0f : MathF.Min(w, h) * 0.055f;
            float topPad = showToolbarChrome ? (isCompact ? 34.0f : 62.0f) : pad;
            float botPad = isCompact ? 14.0f : pad;

            RectangleF artZone = RectangleF.Empty;
            RectangleF lyricsZone;

            if (layout == LyricsLayoutTemplate.LyricsOnly)
            {
                lyricsZone = new RectangleF(pad, topPad, w - pad * 2, h - topPad - botPad);
            }
            else if (layout == LyricsLayoutTemplate.AlbumArtOnly)
            {
                float artMax = MathF.Min(w - pad * 2, h - topPad - botPad - 64.0f);
                artZone = new RectangleF((w - artMax) * 0.5f, topPad, artMax, artMax);
                lyricsZone = RectangleF.Empty;
            }
            else if (isCompact)
            {
                float artSz = Math.Clamp(h - topPad - botPad - 8.0f, 52.0f, 128.0f);
                if (layout == LyricsLayoutTemplate.RightArtLeftLyrics)
                {
                    artZone = new RectangleF(w - pad - artSz, (h + topPad - botPad - artSz) * 0.5f, artSz, artSz);
                    lyricsZone = new RectangleF(pad, topPad, w - pad * 3 - artSz, h - topPad - botPad);
                }
                else
                {
                    artZone = new RectangleF(pad, (h + topPad - botPad - artSz) * 0.5f, artSz, artSz);
                    lyricsZone = new RectangleF(artZone.Right + 16.0f, topPad, w - artZone.Right - 16.0f - pad, h - topPad - botPad);
                }
            }
            else if (portrait)
            {
                float artSz = Math.Clamp(MathF.Min(w * 0.44f, h * 0.28f), 140.0f, 290.0f);
                artZone = new RectangleF((w - artSz) * 0.5f, topPad + 4.0f, artSz, artSz);
                float lyrTop = artZone.Bottom + 94.0f;
                lyricsZone = new RectangleF(pad, lyrTop, w - pad * 2, Math.Max(80.0f, h - lyrTop - botPad));
            }
            else
            {
                float artColW = Math.Clamp(w * 0.36f, 220.0f, 460.0f);
                float artSz = Math.Clamp(MathF.Min(artColW * 0.84f, h * 0.46f), 160.0f, 380.0f);
                float midSplit = pad + artColW + Math.Clamp(w * 0.04f, 20.0f, 56.0f);
                if (layout == LyricsLayoutTemplate.RightArtLeftLyrics)
                {
                    float ax = w - pad - artColW + (artColW - artSz) * 0.5f;
                    artZone = new RectangleF(ax, topPad + (h - topPad - botPad - artSz - 108.0f) * 0.45f, artSz, artSz);
                    lyricsZone = new RectangleF(pad, topPad + 6.0f, w - pad * 2 - artColW - 24.0f, h - topPad - botPad - 12.0f);
                }
                else
                {
                    float ax = pad + (artColW - artSz) * 0.5f;
                    artZone = new RectangleF(ax, topPad + (h - topPad - botPad - artSz - 108.0f) * 0.45f, artSz, artSz);
                    lyricsZone = new RectangleF(midSplit, topPad + 6.0f, w - midSplit - pad, h - topPad - botPad - 12.0f);
                }
            }

            // 4. Album Art + Track Metadata + Scrubber/Controls (when not LyricsOnly)
            if (!artZone.IsEmpty)
            {
                DrawAlbumArtAndTransport(canvas, skArt, artZone, isCompact, isFullscreen, hasSession, isPlaying,
                    title, artist, posSec, durSec, c1, sliderCol, beatEnergy, cfg, hoverPt, hits, w);
            }

            // 5. Audio-Reactive Spectrum Bars (ambient backdrop bottom or compact baseline)
            if (!batterySaverActive && cfg.ShowAudioSpectrum && !isCompact && layout != LyricsLayoutTemplate.CompactStrip)
            {
                DrawAudioSpectrum(canvas, w, h, sliderCol, c1, c2);
            }

            // 6. Rich Syllable-Synced Lyrics Stage
            if (!lyricsZone.IsEmpty)
            {
                DrawLyricsStage(canvas, lyricsZone, isCompact, isFullscreen, hasSession, fetching, lyrics,
                    activeIdx, posSec, c1, sliderCol, cfg, hoverPt, transparentCanvas, hits);
            }

            if (postSurf != null)
            {
                _shaders.ApplyPostProcess(destCanvas, postSurf, w, h, cfg, batterySaverActive);
            }
            destCanvas.Flush();
        }

        private void DrawChromeToolbar(
            SKCanvas canvas, int w, int h, bool isFullscreen, bool transparentCanvas,
            int monitorCount, int monitorIdx, string providerName, int offsetMs,
            LyricsStudioSettings cfg, Point hoverPt, LyricsRenderHitRegions hits)
        {
            float btnH = isFullscreen ? 32.0f : 22.0f;
            float topY = isFullscreen ? 20.0f : 7.0f;
            float gap = 6.0f;

            void DrawPillButton(string label, RectangleF r, bool active, bool danger, out RectangleF outR)
            {
                outR = r;
                bool hov = r.Contains(hoverPt);
                SKColor fill = danger && hov
                    ? new SKColor(226, 56, 68, 220)
                    : (active
                        ? new SKColor(255, 255, 255, 228)
                        : new SKColor(255, 255, 255, (byte)(hov ? 68 : 34)));
                var sr = new SKRect(r.Left, r.Top, r.Right, r.Bottom);
                _fillPaint.Color = fill;
                canvas.DrawRoundRect(sr, btnH * 0.5f, btnH * 0.5f, _fillPaint);
                SKFont tf = GetFont(SkUiBold, isFullscreen ? 11.5f : 9.2f);
                DrawTextAligned(canvas, label, tf, active ? new SKColor(14, 15, 20, 255) : SKColors.White, sr, SKTextAlign.Center);
            }

            float rightX = w - (isFullscreen ? 24.0f : 8.0f);
            string closeTxt = isFullscreen ? "Esc · Close" : "\u00D7";
            float closeW = isFullscreen ? 94.0f : 24.0f;
            DrawPillButton(closeTxt, new RectangleF(rightX - closeW, topY, closeW, btnH), false, true, out RectangleF cR);
            if (hits != null) hits.CloseRect = cR;
            rightX = cR.Left - gap;

            if (isFullscreen)
            {
                float flW = 86.0f;
                DrawPillButton("Float Mode", new RectangleF(rightX - flW, topY, flW, btnH), false, false, out RectangleF fR);
                if (hits != null) hits.FloatToggleRect = fR;
                rightX = fR.Left - gap;

                if (monitorCount > 1)
                {
                    float mw = 104.0f;
                    DrawPillButton($"Display {monitorIdx + 1}/{monitorCount}", new RectangleF(24.0f, topY, mw, btnH), false, false, out RectangleF mR);
                    if (hits != null) hits.SwitchMonitorRect = mR;
                }
            }
            else if (transparentCanvas)
            {
                float fsW = 54.0f;
                DrawPillButton("Studio", new RectangleF(rightX - fsW, topY, fsW, btnH), false, false, out RectangleF fR);
                if (hits != null) hits.FloatToggleRect = fR;
                rightX = fR.Left - gap;

                float ctW = 68.0f;
                DrawPillButton(cfg.FloatingClickThrough ? "Ghost On" : "Ghost", new RectangleF(rightX - ctW, topY, ctW, btnH), cfg.FloatingClickThrough, false, out RectangleF ctR);
                if (hits != null) hits.ClickThroughRect = ctR;
                rightX = ctR.Left - gap;

                float lkW = 46.0f;
                DrawPillButton(cfg.FloatingLocked ? "Locked" : "Lock", new RectangleF(rightX - lkW, topY, lkW, btnH), cfg.FloatingLocked, false, out RectangleF lkR);
                if (hits != null) hits.LockRect = lkR;
                rightX = lkR.Left - gap;
            }

            // Timing offset nudge & source badge (fullscreen or floating hover)
            if (isFullscreen || w >= 260)
            {
                float leftX = isFullscreen && monitorCount > 1 ? 136.0f : (isFullscreen ? 24.0f : 10.0f);
                if (!string.IsNullOrEmpty(providerName) && leftX + 200.0f < rightX)
                {
                    SKFont pf = GetFont(SkMono, isFullscreen ? 10.5f : 8.5f);
                    string badge = offsetMs != 0
                        ? $"{providerName} · {(offsetMs > 0 ? "+" : "")}{offsetMs}ms"
                        : providerName;
                    float bw = pf.MeasureText(badge) + 16.0f;
                    if (leftX + bw + 86.0f < rightX)
                    {
                        var br = new SKRect(leftX, topY, leftX + bw, topY + btnH);
                        _fillPaint.Color = new SKColor(255, 255, 255, 26);
                        canvas.DrawRoundRect(br, btnH * 0.5f, btnH * 0.5f, _fillPaint);
                        DrawTextAligned(canvas, badge, pf, new SKColor(236, 240, 248, 210), br, SKTextAlign.Center);
                        leftX = br.Right + gap;
                    }
                }

                if (leftX + 74.0f < rightX)
                {
                    float nw = isFullscreen ? 42.0f : 36.0f;
                    DrawPillButton("-0.1s", new RectangleF(leftX, topY, nw, btnH), false, false, out RectangleF mr);
                    DrawPillButton("+0.1s", new RectangleF(mr.Right + 4.0f, topY, nw, btnH), false, false, out RectangleF pr);
                    if (hits != null) { hits.OffsetMinusRect = mr; hits.OffsetPlusRect = pr; }
                }
            }
        }

        private void DrawAlbumArtAndTransport(
            SKCanvas canvas, SKImage skArt, RectangleF artRect, bool isCompact, bool isFullscreen,
            bool hasSession, bool isPlaying, string title, string artist, double posSec, double durSec,
            SKColor c1, SKColor sliderCol, float beatEnergy, LyricsStudioSettings cfg,
            Point hoverPt, LyricsRenderHitRegions hits, int canvasW)
        {
            float artRad = Math.Clamp(cfg.AlbumArtCornerRadius, 6.0f, artRect.Height * 0.45f);
            float beatScale = 1.0f + beatEnergy * cfg.AudioReactiveIntensity * 0.045f;
            float cx = artRect.X + artRect.Width * 0.5f;
            float cy = artRect.Y + artRect.Height * 0.5f;

            canvas.Save();
            canvas.Translate(cx, cy);
            canvas.Scale(beatScale);
            if (cfg.AlbumArtTilt3D && (MathF.Abs(_tiltX) > 0.05f || MathF.Abs(_tiltY) > 0.05f))
            {
                // Subtle 3D perspective skew/tilt anchored smoothly on hover
                canvas.Skew(_tiltY * 0.008f, -_tiltX * 0.008f);
                canvas.Translate(_tiltY * 0.55f, -_tiltX * 0.55f);
            }
            canvas.Translate(-cx, -cy);

            var skArtRect = new SKRect(artRect.Left, artRect.Top, artRect.Right, artRect.Bottom);
            if (cfg.AlbumArtGlowIntensity > 0.02f)
            {
                float glowSig = Math.Clamp(12.0f + 22.0f * cfg.AlbumArtGlowIntensity + beatEnergy * 10.0f, 8.0f, 36.0f);
                byte glowAlpha = (byte)Math.Clamp((int)(120 * cfg.AlbumArtGlowIntensity + beatEnergy * 60), 0, 210);
                _blurPaint.Color = c1.WithAlpha(glowAlpha);
                _blurPaint.ImageFilter = GetBlurFilter(glowSig);
                canvas.DrawRoundRect(skArtRect, artRad, artRad, _blurPaint);
                _blurPaint.ImageFilter = null;
            }

            canvas.Save();
            _reusableBuilder.Reset();
            _reusableBuilder.AddRoundRect(skArtRect, artRad, artRad);
            using (SKPath clipPath = _reusableBuilder.Detach())
                canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);
            if (hasSession && skArt != null)
            {
                canvas.DrawImage(skArt, skArtRect, new SKSamplingOptions(SKFilterMode.Linear));
            }
            else
            {
                using (var grad = SKShader.CreateLinearGradient(new SKPoint(skArtRect.Left, skArtRect.Top), new SKPoint(skArtRect.Right, skArtRect.Bottom),
                    new[] { c1.WithAlpha(210), new SKColor(22, 24, 34, 245) }, SKShaderTileMode.Clamp))
                {
                    _shaderPaint.Shader = grad;
                    canvas.DrawRect(skArtRect, _shaderPaint);
                    _shaderPaint.Shader = null;
                }
                SKFont mf = GetFont(SkUiBold, artRect.Width * 0.28f);
                DrawTextAligned(canvas, "\u266B", mf, new SKColor(255, 255, 255, 210), skArtRect, SKTextAlign.Center);
            }
            canvas.Restore();

            _strokePaint.Color = new SKColor(255, 255, 255, 72);
            _strokePaint.StrokeWidth = 1.2f;
            canvas.DrawRoundRect(skArtRect, artRad, artRad, _strokePaint);
            canvas.Restore();

            if (isCompact) return;

            // Title, Artist & Transport controls below Art
            float infoW = MathF.Max(artRect.Width + 40.0f, MathF.Min(canvasW * 0.34f, 400.0f));
            float infoX = cx - infoW * 0.5f;
            float titleY = artRect.Bottom + 16.0f;
            float artistY = titleY + 26.0f;
            float barY = artistY + 28.0f;
            float ctrlY = barY + 30.0f;

            SKFont tf = GetFont(SkUiBold, 21.0f);
            string titleDraw = MultiScriptTextRenderer.Ellipsize(title, "Segoe UI", 700, false, 21.0f, infoW);
            _fillPaint.Color = SKColors.White;
            MultiScriptTextRenderer.DrawShapedLine(canvas, titleDraw, infoX + infoW * 0.5f, titleY + 19.0f, "Segoe UI", 700, false, 21.0f, _fillPaint, SKTextAlign.Center);

            SKFont af = GetFont(SkUiReg, 14.5f);
            string artistDraw = MultiScriptTextRenderer.Ellipsize(artist, "Segoe UI", 400, false, 14.5f, infoW);
            _fillPaint.Color = new SKColor(236, 238, 246, 200);
            MultiScriptTextRenderer.DrawShapedLine(canvas, artistDraw, infoX + infoW * 0.5f, artistY + 13.0f, "Segoe UI", 400, false, 14.5f, _fillPaint, SKTextAlign.Center);
            _ = tf; _ = af;

            if (hits != null) hits.ScrubRect = new RectangleF(infoX, barY - 8.0f, infoW, 20.0f);
            float prog = (hasSession && durSec > 0.1) ? Math.Clamp((float)(posSec / durSec), 0.0f, 1.0f) : 0.0f;
            _fillPaint.Color = new SKColor(255, 255, 255, 56);
            canvas.DrawRoundRect(new SKRect(infoX, barY, infoX + infoW, barY + 5.0f), 2.5f, 2.5f, _fillPaint);
            if (prog > 0.004f)
            {
                _fillPaint.Color = sliderCol;
                canvas.DrawRoundRect(new SKRect(infoX, barY, infoX + Math.Max(6.0f, infoW * prog), barY + 5.0f), 2.5f, 2.5f, _fillPaint);
            }
            SKFont tm = GetFont(SkMono, 11.0f);
            DrawTextAligned(canvas, IslandTabsRenderer.FormatTimeSec(posSec), tm, new SKColor(240, 242, 248, 185), new SKRect(infoX, barY + 9, infoX + 60, barY + 23), SKTextAlign.Left);
            DrawTextAligned(canvas, "-" + IslandTabsRenderer.FormatTimeSec(Math.Max(0.0, durSec - posSec)), tm, new SKColor(240, 242, 248, 185), new SKRect(infoX + infoW - 60, barY + 9, infoX + infoW, barY + 23), SKTextAlign.Right);

            if (isFullscreen)
            {
                var prevR = new RectangleF(cx - 74.0f, ctrlY, 36.0f, 36.0f);
                var playR = new RectangleF(cx - 22.0f, ctrlY - 4.0f, 44.0f, 44.0f);
                var nextR = new RectangleF(cx + 38.0f, ctrlY, 36.0f, 36.0f);
                if (hits != null) { hits.PrevRect = prevR; hits.PlayRect = playR; hits.NextRect = nextR; }

                DrawControlPill(canvas, prevR, false, hoverPt);
                DrawSkipGlyph(canvas, prevR, SKColors.White, back: true);
                DrawControlPill(canvas, playR, true, hoverPt);
                DrawPlayPauseGlyph(canvas, playR, new SKColor(14, 15, 20, 255), isPlaying);
                DrawControlPill(canvas, nextR, false, hoverPt);
                DrawSkipGlyph(canvas, nextR, SKColors.White, back: false);
            }
        }

        private void DrawAudioSpectrum(SKCanvas canvas, int w, int h, SKColor sliderCol, SKColor c1, SKColor c2)
        {
            int bars = _spectrumBars.Length;
            float totalW = MathF.Min(w * 0.42f, 460.0f);
            float startX = (w - totalW) * 0.5f;
            float barStep = totalW / bars;
            float barW = Math.Clamp(barStep * 0.58f, 3.0f, 10.0f);
            float maxBarH = 38.0f;
            float baseY = h - 18.0f;

            for (int i = 0; i < bars; ++i)
            {
                float v = Math.Clamp(_spectrumBars[i], 0.03f, 1.0f);
                float bh = Math.Max(3.0f, v * maxBarH);
                float bx = startX + i * barStep + (barStep - barW) * 0.5f;
                byte a = (byte)(65 + (int)(v * 145));
                _fillPaint.Color = sliderCol.WithAlpha(a);
                canvas.DrawRoundRect(new SKRect(bx, baseY - bh, bx + barW, baseY), barW * 0.5f, barW * 0.5f, _fillPaint);
            }
        }

        private void DrawLyricsStage(
            SKCanvas canvas, RectangleF lyricsRect, bool isCompact, bool isFullscreen,
            bool hasSession, bool fetching, List<LyricLine> lyrics, int activeIdx, double posSec,
            SKColor c1, SKColor sliderCol, LyricsStudioSettings cfg, Point hoverPt, bool transparentBg,
            LyricsRenderHitRegions hits)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect(lyricsRect.Left, lyricsRect.Top, lyricsRect.Right, lyricsRect.Bottom), SKClipOperation.Intersect, true);

            if (!hasSession || lyrics.Count == 0)
            {
                // Transparent desktop overlays must stay cleanly blank instead of painting a fallback notice on the wallpaper.
                if (transparentBg && (!hasSession || !fetching))
                {
                    canvas.Restore();
                    return;
                }
                string msg = fetching ? "Searching synced lyrics..." : (hasSession ? "No synced lyrics found for this track" : "Play music to preview lyrics");
                float msgSz = isCompact ? 15.0f : 22.0f;
                MultiScriptTextRenderer.GetLineMetrics(msg, cfg.FontFamily, cfg.FontWeight, cfg.Italic, msgSz, out float asc, out float desc);
                float baseY = lyricsRect.Top + lyricsRect.Height * 0.5f - (asc + desc) * 0.5f;
                _fillPaint.Color = new SKColor(240, 242, 248, 195);
                MultiScriptTextRenderer.DrawShapedLine(canvas, msg, lyricsRect.Left + lyricsRect.Width * 0.5f, baseY,
                    cfg.FontFamily, cfg.FontWeight, cfg.Italic, msgSz, _fillPaint, SKTextAlign.Center);
                canvas.Restore();
                return;
            }

            int count = lyrics.Count;
            int act = Math.Clamp(activeIdx, 0, count - 1);
            float baseFontSize = isCompact
                ? Math.Clamp(cfg.FontSize * 0.54f, 14.0f, 23.0f)
                : Math.Clamp(cfg.FontSize * (isFullscreen ? 1.0f : 0.72f), 14.0f, 54.0f);

            bool hasAuxAny = (cfg.ShowTranslation || cfg.ShowRomanization) && !isCompact;
            float rowPitch = baseFontSize * Math.Clamp(cfg.LineSpacing, 1.1f, 2.2f) * (hasAuxAny ? 1.56f : 1.28f) + (isCompact ? 14.0f : 24.0f);
            float centerY = lyricsRect.Top + lyricsRect.Height * (isCompact ? 0.50f : 0.43f);
            float fadeBand = MathF.Min(isCompact ? 34.0f : 120.0f, lyricsRect.Height * 0.24f);

            SKTextAlign align = cfg.Alignment switch
            {
                LyricsAlignment.Center => SKTextAlign.Center,
                LyricsAlignment.Right => SKTextAlign.Right,
                _ => SKTextAlign.Left
            };

            SKColor activeCol = cfg.ActiveColorArgb != 0 ? ToSkColor(Color.FromArgb(cfg.ActiveColorArgb)) : SKColors.White;
            SKColor inactiveBaseCol = cfg.InactiveColorArgb != 0 ? ToSkColor(Color.FromArgb(cfg.InactiveColorArgb)) : new SKColor(235, 238, 248, 150);

            int span = (int)Math.Ceiling(lyricsRect.Height / Math.Max(24.0f, rowPitch)) + 2;
            int fromI = Math.Max(0, act - span);
            int toI = Math.Min(count - 1, act + span);

            for (int i = fromI; i <= toI; ++i)
            {
                LyricLine line = lyrics[i];
                float rel = i - _smoothIdx;
                float yCenter = centerY + rel * rowPitch;
                float edgeDist = MathF.Min(yCenter - lyricsRect.Top, lyricsRect.Bottom - yCenter);
                if (edgeDist <= 4.0f) continue;

                float edgeFade = Math.Clamp(edgeDist / Math.Max(8.0f, fadeBand), 0.0f, 1.0f);
                edgeFade = edgeFade * edgeFade * (3.0f - 2.0f * edgeFade);

                bool isAct = (i == act);
                float dist = MathF.Abs(rel);
                float falloff = Math.Clamp(1.0f - dist * cfg.DistanceFadeStrength * 0.16f, 0.14f, 1.0f);
                float alpha01 = (isAct ? 1.0f : 0.58f * falloff) * edgeFade;
                if (alpha01 <= 0.02f) continue;

                float scaleFactor = isAct
                    ? Math.Clamp(cfg.ActiveScale, 1.0f, 1.4f)
                    : (line.IsBackgroundVocal ? 0.84f : Math.Clamp(1.0f - Math.Min(dist, 3.0f) * 0.04f, 0.84f, 1.0f));
                float fontSize = baseFontSize * scaleFactor;
                float blurSigma = (!isAct && cfg.DistanceBlurIntensity > 0.1f)
                    ? Math.Clamp(dist * cfg.DistanceBlurIntensity * 0.34f, 0.0f, 8.0f)
                    : 0.0f;

                float fanArcX = cfg.PerspectiveTiltFan > 0.01f
                    ? (rel * rel) * cfg.PerspectiveTiltFan * (align == SKTextAlign.Right ? -18.0f : 18.0f)
                    : 0.0f;

                float usableLeft = lyricsRect.Left + 8.0f + fanArcX;
                float usableRight = lyricsRect.Right - 8.0f;
                float usableW = Math.Max(60.0f, usableRight - usableLeft);

                var rowSkRect = new SKRect(usableLeft, yCenter - rowPitch * 0.45f, usableRight, yCenter + rowPitch * 0.45f);
                if (hits != null && line.TimestampSec >= 0.0)
                    hits.LyricLines.Add((new RectangleF(rowSkRect.Left, rowSkRect.Top, rowSkRect.Width, rowSkRect.Height), line.TimestampSec));

                string lineDisplay = ApplyTextTransform(line.Text, cfg.TextTransform);
                float txtW = MultiScriptTextRenderer.MeasureWidth(lineDisplay, cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, cfg.LetterSpacing);
                float effFontSize = fontSize;
                if (txtW > usableW && txtW > 1.0f)
                {
                    effFontSize = Math.Max(11.0f, fontSize * (usableW / txtW));
                    txtW = MultiScriptTextRenderer.MeasureWidth(lineDisplay, cfg.FontFamily, cfg.FontWeight, cfg.Italic, effFontSize, cfg.LetterSpacing);
                }

                SKTextAlign effAlign = line.IsBackgroundVocal && align == SKTextAlign.Left
                    ? SKTextAlign.Right
                    : (MultiScriptTextRenderer.IsPrimarilyRtl(lineDisplay) && align == SKTextAlign.Left ? SKTextAlign.Right : align);
                float startX = effAlign switch
                {
                    SKTextAlign.Center => rowSkRect.MidX - txtW * 0.5f,
                    SKTextAlign.Right => rowSkRect.Right - txtW,
                    _ => rowSkRect.Left
                };

                bool lineHover = !isAct && hits != null && new RectangleF(rowSkRect.Left, rowSkRect.Top, rowSkRect.Width, rowSkRect.Height).Contains(hoverPt);
                if (lineHover)
                {
                    alpha01 = Math.Max(alpha01, 0.85f * edgeFade);
                    blurSigma = 0.0f;
                }

                string romaText = line.Romanization;
                if (cfg.ShowRomanization && string.IsNullOrWhiteSpace(romaText) && MultiScriptTextRenderer.NeedsComplexShaping(line.Text))
                {
                    romaText = LocalRomanizer.TryRomanizeLine(line.Text);
                    if (!string.IsNullOrEmpty(romaText)) line.Romanization = romaText;
                }
                bool hasSubText = hasAuxAny && ((cfg.ShowTranslation && !string.IsNullOrWhiteSpace(line.Translation)) || (cfg.ShowRomanization && !string.IsNullOrWhiteSpace(romaText)));
                float textBaselineY = yCenter + effFontSize * 0.33f - (hasSubText ? effFontSize * 0.24f : 0.0f);

                // Multi-layer soft shadow / neon halo on active or floating text over wallpaper
                if ((isAct && cfg.GlowRadius > 0.5f) || cfg.TextShadowRadius > 0.5f || transparentBg)
                {
                    float shSig = isAct ? Math.Clamp(cfg.GlowRadius * 0.45f + 1.5f, 1.5f, 14.0f) : Math.Clamp(cfg.TextShadowRadius * 0.35f, 1.0f, 6.0f);
                    if (transparentBg || cfg.TextShadowRadius > 1.0f)
                    {
                        _maskPaint.Color = new SKColor(0, 0, 0, (byte)(transparentBg ? 185 * edgeFade : 105 * alpha01));
                        _maskPaint.MaskFilter = GetMaskBlur(Math.Clamp(shSig * 0.55f, 1.2f, 6.0f));
                        MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, textBaselineY + 1.5f,
                            cfg.FontFamily, cfg.FontWeight, cfg.Italic, effFontSize, _maskPaint, SKTextAlign.Left, cfg.LetterSpacing);
                    }
                    if (isAct && cfg.LongNoteGlowEnabled && cfg.GlowRadius > 1.0f)
                    {
                        _maskPaint.Color = c1.WithAlpha((byte)(135 * edgeFade));
                        _maskPaint.MaskFilter = GetMaskBlur(shSig);
                        MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, textBaselineY,
                            cfg.FontFamily, cfg.FontWeight, cfg.Italic, effFontSize, _maskPaint, SKTextAlign.Left, cfg.LetterSpacing);
                    }
                    _maskPaint.MaskFilter = null;
                }

                if (isAct && cfg.SyllableKaraokeEnabled)
                {
                    DrawKaraokeSyllableLine(canvas, line, lineDisplay, posSec, startX, textBaselineY, txtW, effFontSize,
                        cfg, activeCol, edgeFade, c1);
                }
                else
                {
                    SKColor col = inactiveBaseCol.WithAlpha((byte)Math.Clamp((int)(alpha01 * 255), 14, 245));
                    if (cfg.TextStrokeWidth > 0.2f)
                    {
                        _strokePaint.Color = new SKColor(0, 0, 0, (byte)(alpha01 * 185));
                        _strokePaint.StrokeWidth = cfg.TextStrokeWidth;
                        MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, textBaselineY,
                            cfg.FontFamily, cfg.FontWeight, cfg.Italic, effFontSize, _strokePaint, SKTextAlign.Left, cfg.LetterSpacing);
                    }
                    _blurPaint.Color = col;
                    _blurPaint.ImageFilter = blurSigma > 0.25f ? GetBlurFilter(blurSigma) : null;
                    MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, textBaselineY,
                        cfg.FontFamily, cfg.FontWeight, cfg.Italic, effFontSize, _blurPaint, SKTextAlign.Left, cfg.LetterSpacing);
                    _blurPaint.ImageFilter = null;
                }

                // Translation & Romanization lines (using secondary font family & weight + full multi-script shaping)
                float subY = textBaselineY + effFontSize * 0.92f;
                string secFam = string.IsNullOrWhiteSpace(cfg.SecondaryFontFamily) ? "Segoe UI" : cfg.SecondaryFontFamily;
                int secW = Math.Clamp(cfg.SecondaryFontWeight, 300, 900);

                if (cfg.ShowRomanization && !string.IsNullOrWhiteSpace(romaText) && !isCompact)
                {
                    float rSz = Math.Max(10.5f, effFontSize * 0.46f);
                    float rw = MultiScriptTextRenderer.MeasureWidth(romaText, secFam, secW, false, rSz, 0.2f);
                    float rx = effAlign switch
                    {
                        SKTextAlign.Center => rowSkRect.MidX - rw * 0.5f,
                        SKTextAlign.Right => rowSkRect.Right - rw,
                        _ => rowSkRect.Left
                    };
                    _fillPaint.Color = new SKColor(225, 230, 245, (byte)(185 * (isAct ? edgeFade : alpha01 * 0.85f)));
                    MultiScriptTextRenderer.DrawShapedLine(canvas, romaText, rx, subY, secFam, secW, false, rSz, _fillPaint, SKTextAlign.Left, 0.2f);
                    subY += rSz * 1.15f;
                }

                if (cfg.ShowTranslation && !string.IsNullOrWhiteSpace(line.Translation) && !isCompact)
                {
                    float trSz = Math.Max(11.0f, effFontSize * 0.50f);
                    float trW = MultiScriptTextRenderer.MeasureWidth(line.Translation, secFam, secW, false, trSz);
                    float trx = effAlign switch
                    {
                        SKTextAlign.Center => rowSkRect.MidX - trW * 0.5f,
                        SKTextAlign.Right => rowSkRect.Right - trW,
                        _ => rowSkRect.Left
                    };
                    _fillPaint.Color = new SKColor(235, 238, 248, (byte)(210 * (isAct ? edgeFade : alpha01 * 0.9f)));
                    MultiScriptTextRenderer.DrawShapedLine(canvas, line.Translation, trx, subY, secFam, secW, false, trSz, _fillPaint, SKTextAlign.Left);
                }
            }

            canvas.Restore();
        }

        private static string ApplyTextTransform(string text, LyricsTextTransform tf)
        {
            if (string.IsNullOrEmpty(text) || tf == LyricsTextTransform.None) return text ?? "";
            if (MultiScriptTextRenderer.IsPrimarilyRtl(text)) return text;
            return tf == LyricsTextTransform.Uppercase
                ? text.ToUpper(System.Globalization.CultureInfo.CurrentCulture)
                : System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(System.Globalization.CultureInfo.CurrentCulture));
        }

        private void DrawKaraokeSyllableLine(
            SKCanvas canvas, LyricLine line, string lineDisplay, double posSec, float startX, float baselineY, float totalW,
            float fontSize, LyricsStudioSettings cfg, SKColor activeCol, float edgeFade, SKColor glowCol)
        {
            if (cfg.TextStrokeWidth > 0.2f)
            {
                _strokePaint.Color = new SKColor(0, 0, 0, (byte)(200 * edgeFade));
                _strokePaint.StrokeWidth = cfg.TextStrokeWidth;
                MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, baselineY,
                    cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, _strokePaint, SKTextAlign.Left, cfg.LetterSpacing);
            }

            _fillPaint.Color = activeCol.WithAlpha((byte)(108 * edgeFade));
            MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, baselineY,
                cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, _fillPaint, SKTextAlign.Left, cfg.LetterSpacing);

            SKShader activeGrad = null;
            if (cfg.GradientTextFill)
            {
                SKColor endCol = ToSkColor(Color.FromArgb(cfg.GradientTextEndArgb));
                activeGrad = SKShader.CreateLinearGradient(
                    new SKPoint(startX, baselineY - fontSize * 0.8f),
                    new SKPoint(startX + MathF.Max(20.0f, totalW), baselineY + fontSize * 0.2f),
                    new[] { activeCol.WithAlpha((byte)(255 * edgeFade)), endCol.WithAlpha((byte)(255 * edgeFade)) },
                    SKShaderTileMode.Clamp);
            }

            try
            {
                bool rtl = MultiScriptTextRenderer.IsPrimarilyRtl(lineDisplay);
                if (!rtl && line.HasRealSyllables && line.Syllables.Count > 1 && !MultiScriptTextRenderer.NeedsComplexShaping(lineDisplay))
                {
                    float cx = startX;
                    for (int s = 0; s < line.Syllables.Count; ++s)
                    {
                        LyricSyllable syl = line.Syllables[s];
                        string sTxt = ApplyTextTransform(syl.Text, cfg.TextTransform);
                        float sw = MultiScriptTextRenderer.MeasureWidth(sTxt, cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, cfg.LetterSpacing);
                        double dur = Math.Max(0.06, syl.EndSec - syl.StartSec);
                        float prog = Math.Clamp((float)((posSec - syl.StartSec) / dur), 0.0f, 1.0f);

                        if (prog > 0.005f)
                        {
                            bool isSustained = cfg.LongNoteGlowEnabled && dur >= 0.65 && prog > 0.05f && prog < 0.99f;
                            float lift = isSustained ? -2.4f * MathF.Sin(prog * MathF.PI) : (prog > 0.02f && prog < 0.98f ? -1.1f * MathF.Sin(prog * MathF.PI) : 0.0f);

                            if (isSustained)
                            {
                                _maskPaint.Color = glowCol.WithAlpha((byte)(190 * edgeFade));
                                _maskPaint.MaskFilter = GetMaskBlur(9.0f);
                                MultiScriptTextRenderer.DrawShapedLine(canvas, sTxt, cx, baselineY + lift,
                                    cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, _maskPaint, SKTextAlign.Left, cfg.LetterSpacing);
                                _maskPaint.MaskFilter = null;
                            }

                            canvas.Save();
                            float clipW = Math.Clamp(sw * prog + 1.0f, 0.0f, sw + 2.0f);
                            canvas.ClipRect(new SKRect(cx - 1.0f, baselineY - fontSize * 1.4f, cx + clipW, baselineY + fontSize * 0.5f));
                            _shaderPaint.Color = activeCol.WithAlpha((byte)(255 * edgeFade));
                            _shaderPaint.Shader = activeGrad;
                            MultiScriptTextRenderer.DrawShapedLine(canvas, sTxt, cx, baselineY + lift,
                                cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, _shaderPaint, SKTextAlign.Left, cfg.LetterSpacing);
                            _shaderPaint.Shader = null;
                            canvas.Restore();
                        }
                        cx += sw + cfg.LetterSpacing;
                    }
                }
                else
                {
                    // Full-line HarfBuzz sweep preserves ligatures/combining vowel signs cleanly across Gurmukhi/Devanagari/Arabic/CJK!
                    double lStart = line.TimestampSec;
                    double lEnd = line.EndSec > lStart + 0.1 ? line.EndSec : (lStart + 4.0);
                    float lineProg = Math.Clamp((float)((posSec - lStart) / Math.Max(0.35, lEnd - lStart)), 0.02f, 1.0f);
                    float sweepW = (totalW + 8.0f) * Math.Clamp(lineProg * 1.05f, 0.03f, 1.0f);
                    canvas.Save();
                    SKRect clipR = rtl
                        ? new SKRect(startX + totalW + 4.0f - sweepW, baselineY - fontSize * 1.45f, startX + totalW + 4.0f, baselineY + fontSize * 0.55f)
                        : new SKRect(startX - 4.0f, baselineY - fontSize * 1.45f, startX + sweepW, baselineY + fontSize * 0.55f);
                    canvas.ClipRect(clipR);
                    _shaderPaint.Color = activeCol.WithAlpha((byte)(255 * edgeFade));
                    _shaderPaint.Shader = activeGrad;
                    MultiScriptTextRenderer.DrawShapedLine(canvas, lineDisplay, startX, baselineY,
                        cfg.FontFamily, cfg.FontWeight, cfg.Italic, fontSize, _shaderPaint, SKTextAlign.Left, cfg.LetterSpacing);
                    _shaderPaint.Shader = null;
                    canvas.Restore();
                }
            }
            finally
            {
                activeGrad?.Dispose();
            }
        }

        private static float MeasureSpacedText(string text, SKFont font, float letterSpacing)
        {
            if (string.IsNullOrEmpty(text)) return 0.0f;
            float baseW = font.MeasureText(text);
            return letterSpacing > 0.05f ? baseW + Math.Max(0, text.Length - 1) * letterSpacing : baseW;
        }

        private static void DrawSpacedText(SKCanvas canvas, string text, float x, float y, SKFont font, SKPaint paint, float letterSpacing)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (letterSpacing <= 0.1f)
            {
                canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
                return;
            }
            float cx = x;
            foreach (char ch in text)
            {
                string s = ch.ToString();
                canvas.DrawText(s, cx, y, SKTextAlign.Left, font, paint);
                cx += font.MeasureText(s) + letterSpacing;
            }
        }

        private void DrawTextAligned(SKCanvas canvas, string text, SKFont font, SKColor color, SKRect rect, SKTextAlign align)
        {
            if (string.IsNullOrEmpty(text)) return;
            _fillPaint.Color = color;
            var fm = font.Metrics;
            float y = rect.MidY - (fm.Ascent + fm.Descent) * 0.5f;
            float x = align switch
            {
                SKTextAlign.Center => rect.MidX,
                SKTextAlign.Right => rect.Right,
                _ => rect.Left
            };
            canvas.DrawText(text, x, y, align, font, _fillPaint);
        }

        private static string Ellipsize(string text, SKFont font, float maxW)
        {
            if (string.IsNullOrEmpty(text) || font.MeasureText(text) <= maxW) return text ?? "";
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (font.MeasureText(text.Substring(0, mid) + "\u2026") <= maxW) lo = mid;
                else hi = mid - 1;
            }
            return lo <= 0 ? "\u2026" : text.Substring(0, lo) + "\u2026";
        }

        private void DrawControlPill(SKCanvas canvas, RectangleF r, bool primary, Point hoverPt)
        {
            bool hov = r.Contains(hoverPt);
            var skR = new SKRect(r.Left, r.Top, r.Right, r.Bottom);
            _fillPaint.Color = primary
                ? new SKColor(255, 255, 255, (byte)(hov ? 255 : 235))
                : new SKColor(255, 255, 255, (byte)(hov ? 72 : 32));
            canvas.DrawRoundRect(skR, r.Height * 0.5f, r.Height * 0.5f, _fillPaint);
        }

        private void DrawPlayPauseGlyph(SKCanvas canvas, RectangleF r, SKColor col, bool playing)
        {
            float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f, s = 17.0f;
            _fillPaint.Color = col;
            if (playing)
            {
                float bw = s * 0.23f, bh = s * 0.72f, gap = s * 0.16f;
                canvas.DrawRoundRect(new SKRect(cx - gap - bw, cy - bh * 0.5f, cx - gap, cy + bh * 0.5f), 2, 2, _fillPaint);
                canvas.DrawRoundRect(new SKRect(cx + gap, cy - bh * 0.5f, cx + gap + bw, cy + bh * 0.5f), 2, 2, _fillPaint);
            }
            else
            {
                _reusableBuilder.Reset();
                _reusableBuilder.MoveTo(cx - s * 0.25f, cy - s * 0.38f);
                _reusableBuilder.LineTo(cx + s * 0.42f, cy);
                _reusableBuilder.LineTo(cx - s * 0.25f, cy + s * 0.38f);
                _reusableBuilder.Close();
                using SKPath path = _reusableBuilder.Detach();
                canvas.DrawPath(path, _fillPaint);
            }
        }

        private void DrawSkipGlyph(SKCanvas canvas, RectangleF r, SKColor col, bool back)
        {
            float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f, s = 14.5f;
            _fillPaint.Color = col;
            float dir = back ? -1.0f : 1.0f;
            canvas.DrawRoundRect(new SKRect(cx + dir * s * 0.26f - 1.3f, cy - s * 0.34f, cx + dir * s * 0.26f + 1.3f, cy + s * 0.34f), 1.2f, 1.2f, _fillPaint);
            _reusableBuilder.Reset();
            _reusableBuilder.MoveTo(cx - dir * s * 0.34f, cy - s * 0.34f);
            _reusableBuilder.LineTo(cx + dir * s * 0.20f, cy);
            _reusableBuilder.LineTo(cx - dir * s * 0.34f, cy + s * 0.34f);
            _reusableBuilder.Close();
            using SKPath path = _reusableBuilder.Detach();
            canvas.DrawPath(path, _fillPaint);
        }

        private static SKColor ToSkColor(Color c) => new(c.R, c.G, c.B, c.A);

        public static void BuildSamplePreviewData(
            float timeSec, out string title, out string artist, out string provider,
            out double posSec, out double durSec, out List<LyricLine> lines)
        {
            title = "Everything We Want";
            artist = "Mira Sol";
            provider = "AMLL TTML (Preview)";
            durSec = 187.0;
            posSec = 2.6 + (timeSec % 9.0);
            lines = new List<LyricLine>
            {
                new()
                {
                    TimestampSec = 0.2, EndSec = 3.0, Text = "Glass reflections on midnight rain",
                    HasRealSyllables = false
                },
                new()
                {
                    TimestampSec = 3.0, EndSec = 7.4,
                    Text = "Everything we want comes alive tonight",
                    Translation = "Every melody shimmers in the glass",
                    HasRealSyllables = true,
                    Syllables = new()
                    {
                        new() { StartSec = 3.0, EndSec = 3.8, Text = "Every" },
                        new() { StartSec = 3.8, EndSec = 4.3, Text = "thing " },
                        new() { StartSec = 4.3, EndSec = 4.7, Text = "we " },
                        new() { StartSec = 4.7, EndSec = 5.4, Text = "want " },
                        new() { StartSec = 5.4, EndSec = 6.0, Text = "comes " },
                        new() { StartSec = 6.0, EndSec = 6.6, Text = "alive " },
                        new() { StartSec = 6.6, EndSec = 7.4, Text = "tonight" }
                    }
                },
                new()
                {
                    TimestampSec = 7.4, EndSec = 11.8,
                    Text = "Floating softly across open skies",
                    HasRealSyllables = false
                },
                new()
                {
                    TimestampSec = 11.8, EndSec = 16.0,
                    Text = "Hold the rhythm before morning fades",
                    HasRealSyllables = false
                }
            };
        }

        public static int ComputeActiveIndex(List<LyricLine> lines, double posSec)
        {
            if (lines == null || lines.Count == 0) return -1;
            int active = -1;
            for (int i = 0; i < lines.Count; ++i)
            {
                if (lines[i].TimestampSec >= 0.0 && posSec >= lines[i].TimestampSec)
                    active = i;
                else if (lines[i].TimestampSec > posSec)
                    break;
            }
            return active < 0 ? 0 : active;
        }

        public void Dispose()
        {
            lock (_renderLock)
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    _blurPaint.ImageFilter = null;
                    _maskPaint.MaskFilter = null;
                    _shaderPaint.Shader = null;

                    _blurPaint.Dispose();
                    _maskPaint.Dispose();
                    _shaderPaint.Dispose();
                    _fillPaint.Dispose();
                    _strokePaint.Dispose();

                    foreach (var f in _skFontCache.Values) f?.Dispose();
                    _skFontCache.Clear();
                    foreach (var bf in _blurCache.Values) bf?.Dispose();
                    _blurCache.Clear();
                    foreach (var mf in _maskBlurCache.Values) mf?.Dispose();
                    _maskBlurCache.Clear();
                    foreach (var tf in _typeCache.Values) if (tf != SKTypeface.Default) tf?.Dispose();
                    _typeCache.Clear();

                    _cachedSkArt?.Dispose();
                    _cachedSkArt = null;
                    _reusableBuilder.Dispose();
                    _shaders.Dispose();
                }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("LyricsStudioRenderer.Dispose", ex);
                }
            }
        }
    }
}
