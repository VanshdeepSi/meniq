using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenPixel.Core;
using OpenPixel.UI;
using SkiaSharp;

namespace OpenPixel.Rendering
{
    // ========================================================================
    // GPU-Accelerated SkiaSharp SkSL Runtime Shader Engine for Lyrics Studio
    // Ported from BetterLyrics shaders cleanly to native SkiaSharp SKRuntimeEffect:
    //   1. FluidMeshSksl: 4-color domain-warped fluid mesh + light wave + tri-dither
    //   2. AmbientFogParticlesSksl: rotated fBm atmospheric fog + drifting bokeh embers
    //   3. RetroPostSksl: CRT barrel curvature, scanlines, RGB phosphor grille,
    //      pixelation, palette quantization, and Kinetic Pop chromatic accent
    // Strict GPU budget: offscreen fluid/fog shaders render at 0.5x resolution and
    // upscale smoothly with linear filtering.
    // ========================================================================
    public sealed class LyricsShaderEngine : IDisposable
    {
        private const string FluidMeshSksl = @"
uniform float2 u_res;
uniform float u_time;
uniform float3 u_c1;
uniform float3 u_c2;
uniform float3 u_c3;
uniform float3 u_c4;
uniform float u_beat;
uniform float u_lightWave;

float2 rot2(float2 p, float a) {
    float c = cos(a);
    float s = sin(a);
    return float2(p.x * c - p.y * s, p.x * s + p.y * c);
}

float2 hash22(float2 p) {
    p = float2(dot(p, float2(2127.1, 81.17)), dot(p, float2(1269.5, 283.37)));
    return fract(sin(p) * 43758.5453);
}

float noise2(float2 p) {
    float2 i = floor(p);
    float2 f = fract(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float n = mix(
        mix(dot(-1.0 + 2.0 * hash22(i + float2(0.0, 0.0)), f - float2(0.0, 0.0)),
            dot(-1.0 + 2.0 * hash22(i + float2(1.0, 0.0)), f - float2(1.0, 0.0)), u.x),
        mix(dot(-1.0 + 2.0 * hash22(i + float2(0.0, 1.0)), f - float2(0.0, 1.0)),
            dot(-1.0 + 2.0 * hash22(i + float2(1.0, 1.0)), f - float2(1.0, 1.0)), u.x),
        u.y);
    return 0.5 + 0.5 * n;
}

float ditherTri(float2 sp, float t) {
    float dv = dot(float2(131.0, 312.0), sp + t);
    float f = fract(dv / 97.0);
    float o = f * 2.0 - 1.0;
    float d = o * inversesqrt(max(abs(o), 0.0001));
    return (clamp(d, -1.0, 1.0) - sign(o) + 0.5) / 48.0;
}

half4 main(float2 fragCoord) {
    float2 res = max(u_res, float2(1.0));
    float2 uv = fragCoord / res;
    float2 tuv = uv - 0.5;
    float deg = noise2(float2(u_time * 0.09, tuv.x * tuv.y * 2.2));
    tuv = rot2(tuv, radians((deg - 0.5) * 640.0 + 180.0));

    float spd = u_time * 0.72;
    tuv.x += sin(tuv.y * 4.8 + spd) / 22.0;
    tuv.y += sin(tuv.x * 7.2 + spd) / 11.5;

    float rx = rot2(tuv, radians(-5.0)).x;
    float3 layer1 = mix(u_c1, u_c2, smoothstep(-0.32, 0.24, rx));
    float3 layer2 = mix(u_c3, u_c4, smoothstep(-0.32, 0.24, rx));
    float3 col = mix(layer1, layer2, smoothstep(0.52, -0.32, tuv.y));

    if (u_lightWave > 0.5) {
        float t = u_time * 0.22;
        float2 p = -1.0 + 1.6 * uv;
        float wave = 0.5 + 0.5 * sin(p.x * 2.1 + cos(p.y * 1.8 + t) + t * 0.8);
        col *= mix(0.84, 1.16, wave);
    }

    col *= (1.0 + u_beat * 0.22);
    col += ditherTri(fragCoord, u_time);
    return half4(clamp(half3(col), half3(0.0), half3(1.0)), half(1.0));
}
";

        private const string AmbientFogParticlesSksl = @"
uniform float2 u_res;
uniform float u_time;
uniform float u_intensity;
uniform float3 u_tint;

float hash12(float2 p) {
    return fract(sin(dot(p, float2(127.1, 311.7))) * 43758.5453123) * 2.0 - 1.0;
}

float vnoise(float2 p) {
    float2 i = floor(p);
    float2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash12(i + float2(0.0, 0.0)), hash12(i + float2(1.0, 0.0)), f.x),
        mix(hash12(i + float2(0.0, 1.0)), hash12(i + float2(1.0, 1.0)), f.x),
        f.y);
}

float2 rotM(float2 p) {
    return float2(1.6 * p.x + 1.2 * p.y, -1.2 * p.x + 1.6 * p.y);
}

half4 main(float2 fragCoord) {
    float2 res = max(u_res, float2(1.0));
    float2 uv = -1.0 + 2.0 * (fragCoord / res);
    float aspect = res.x / res.y;

    // 2-octave flowing atmospheric mist
    float2 fp = float2(uv.x * aspect, uv.y) * 1.35 + float2(u_time * 0.05, -u_time * 0.03);
    float f = 0.5 * vnoise(fp * 2.4 + u_time * 0.14);
    fp = rotM(fp);
    f += 0.28 * vnoise(fp * 2.2 - u_time * 0.11);
    float fog = pow(max(0.0, (f * 0.5 + 0.25) * (1.0 - uv.y * 0.35)), 1.45) * 0.28 * u_intensity;

    // Multi-depth drifting bokeh particles
    float snow = 0.0;
    for (int k = 0; k < 4; ++k) {
        float fk = float(k);
        for (int i = 1; i < 6; ++i) {
            float fi = float(i);
            float cell = 2.6 + fi * 2.8;
            float downSpd = 0.045 / fi;
            float2 puv = fragCoord / res.x + float2(
                0.008 * sin((u_time + fk * 61.0) * 0.55 + fi) * (4.0 / fi),
                downSpd * (u_time + fk * 13.0)
            );
            float2 stepUv = ceil(puv * cell - 0.5) / cell;
            float rx = fract(sin(dot(stepUv, float2(12.9898 + fk * 12.0, 78.233))) * 43758.54) - 0.5;
            float ry = fract(sin(dot(stepUv, float2(62.2364 + fk * 23.0, 94.674))) * 62159.84) - 0.5;
            float2 jit = float2(rx * sin(ry), ry) * (0.55 / cell);
            float d = length(stepUv + jit - puv) * cell * 4.2;
            float mask = fract(sin(dot(stepUv, float2(32.469, 94.615))) * 31572.16);
            if (mask < 0.32 * clamp(u_intensity, 0.25, 1.0)) {
                snow += clamp(1.0 - d * 1.45, 0.0, 1.0) * (0.14 + 0.12 * (rx + 0.5));
            }
        }
    }

    float a = clamp(fog + snow * 0.45 * u_intensity, 0.0, 0.85);
    half3 rgb = mix(half3(u_tint), half3(1.0), half(0.45)) * half(a);
    return half4(rgb, half(a));
}
";

        private const string RetroPostSksl = @"
uniform shader u_input;
uniform float2 u_res;
uniform float u_curvature;
uniform float u_scanlines;
uniform float u_phosphor;
uniform float u_pixelate;
uniform float u_quantize;
uniform float u_chromatic;

half4 main(float2 fragCoord) {
    float2 res = max(u_res, float2(1.0));
    float2 uv = fragCoord / res;

    // Optional CRT barrel curvature
    if (u_curvature > 0.005) {
        float2 dc = uv - 0.5;
        float r2 = dot(dc, dc);
        uv = 0.5 + dc * (1.0 + u_curvature * r2 * 2.2);
    }

    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
        return half4(0.0, 0.0, 0.0, 1.0);
    }

    float2 sampleCoord = uv * res;
    if (u_pixelate >= 1.5) {
        sampleCoord = (floor(sampleCoord / u_pixelate) + 0.5) * u_pixelate;
    }

    half4 src;
    if (u_chromatic > 0.005) {
        float shift = u_chromatic * 3.0;
        half r = u_input.eval(clamp(sampleCoord + float2(shift, 0.0), float2(0.5), res - 0.5)).r;
        half4 gc = u_input.eval(clamp(sampleCoord, float2(0.5), res - 0.5));
        half b = u_input.eval(clamp(sampleCoord - float2(shift, 0.0), float2(0.5), res - 0.5)).b;
        src = half4(r, gc.g, b, gc.a);
    } else {
        src = u_input.eval(clamp(sampleCoord, float2(0.5), res - 0.5));
    }

    half3 rgb = src.rgb;
    if (u_quantize >= 2.0) {
        float q = u_quantize;
        rgb = floor(rgb * half(q) + 0.5) / half(q);
    }

    if (u_scanlines > 0.005) {
        float sl = sin(uv.y * res.y * 1.55);
        rgb *= half(1.0 - u_scanlines * 0.24 * (0.5 - 0.5 * sl));
    }

    if (u_phosphor > 0.005) {
        float px = mod(floor(fragCoord.x), 3.0);
        half3 mask = px < 0.5 ? half3(1.12, 0.88, 0.88) : (px < 1.5 ? half3(0.88, 1.12, 0.88) : half3(0.88, 0.88, 1.12));
        rgb *= mix(half3(1.0), mask, half(u_phosphor));
    }

    if (u_curvature > 0.005) {
        float vig = smoothstep(0.95, 0.35, length(uv - 0.5) * 1.35);
        rgb *= half(mix(0.65, 1.0, vig));
    }

    return half4(clamp(rgb, half3(0.0), half3(1.0)), src.a);
}
";

        private static readonly object CompileSync = new();
        private static SKRuntimeEffect _fluidEffect;
        private static SKRuntimeEffect _fogEffect;
        private static SKRuntimeEffect _retroEffect;
        private static bool _effectsCompiled;

        private SKSurface _halfShaderSurf;
        private int _halfW, _halfH;
        private SKSurface _postSceneSurf;
        private int _postW, _postH;
        private readonly SKPaint _fluidPaint = new();
        private readonly SKPaint _fogPaint = new() { BlendMode = SKBlendMode.Screen };
        private readonly SKPaint _darkVeilPaint = new() { Color = new SKColor(6, 7, 11, 108) };
        private readonly SKPaint _fallbackBgPaint = new();
        private readonly SKPaint _fallbackOrbPaint = new() { BlendMode = SKBlendMode.Screen };
        private readonly SKPaint _postPaint = new();
        private readonly SKPaint _scanlinePaint = new();
        private static readonly SKSamplingOptions LinearSampling = new(SKFilterMode.Linear);

        private static void EnsureEffectsCompiled()
        {
            if (_effectsCompiled) return;
            lock (CompileSync)
            {
                if (_effectsCompiled) return;
                _effectsCompiled = true;
                try { _fluidEffect = SKRuntimeEffect.CreateShader(FluidMeshSksl, out _); } catch { _fluidEffect = null; }
                try { _fogEffect = SKRuntimeEffect.CreateShader(AmbientFogParticlesSksl, out _); } catch { _fogEffect = null; }
                try { _retroEffect = SKRuntimeEffect.CreateShader(RetroPostSksl, out _); } catch { _retroEffect = null; }
            }
        }

        public static void ExtractChameleonPalette(
            Bitmap albumArt, Color domFallback, Color secFallback, bool useChameleon, bool useWallpaper,
            out SKColor c1, out SKColor c2, out SKColor c3, out SKColor c4)
        {
            Color baseDom = domFallback;
            Color baseSec = secFallback;
            if (useChameleon && useWallpaper && albumArt == null && AuxiliaryWindows.TryGetWallpaperColor(out Color wallCol))
            {
                baseDom = wallCol;
                baseSec = Color.FromArgb(255,
                    Math.Clamp((int)(wallCol.R * 0.65f + 22), 16, 235),
                    Math.Clamp((int)(wallCol.G * 0.65f + 24), 16, 235),
                    Math.Clamp((int)(wallCol.B * 0.65f + 42), 20, 245));
            }
            else if (useChameleon && albumArt != null)
            {
                SampleAlbumCorners(albumArt, domFallback, secFallback, out c1, out c2, out c3, out c4);
                return;
            }

            c1 = BoostVibrant(baseDom, new SKColor(52, 92, 184, 255));
            c2 = BoostVibrant(baseSec, new SKColor(124, 52, 172, 255));
            c3 = new SKColor(
                (byte)Math.Clamp((c1.Red + c2.Blue) / 2, 20, 210),
                (byte)Math.Clamp((c1.Green + c2.Red) / 2, 20, 195),
                (byte)Math.Clamp((c2.Blue + c1.Red) / 2, 32, 235), 255);
            c4 = new SKColor(
                (byte)Math.Clamp(c1.Red / 2 + 12, 12, 140),
                (byte)Math.Clamp(c1.Green / 2 + 12, 12, 140),
                (byte)Math.Clamp(c2.Blue / 2 + 18, 18, 165), 255);
        }

        private static void SampleAlbumCorners(
            Bitmap bmp, Color domFallback, Color secFallback,
            out SKColor c1, out SKColor c2, out SKColor c3, out SKColor c4)
        {
            c1 = BoostVibrant(domFallback, new SKColor(52, 92, 184, 255));
            c2 = BoostVibrant(secFallback, new SKColor(124, 52, 172, 255));
            c3 = new SKColor((byte)Math.Clamp((c1.Red + 36) / 2, 20, 210), (byte)Math.Clamp((c2.Green + 36) / 2, 20, 210), (byte)Math.Clamp((c1.Blue + c2.Blue) / 2, 28, 220), 255);
            c4 = new SKColor((byte)(c2.Red / 2 + 14), (byte)(c1.Green / 2 + 14), (byte)(c2.Blue / 2 + 24), 255);
            try
            {
                using var mini = new Bitmap(4, 4, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(mini))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.DrawImage(bmp, new Rectangle(0, 0, 4, 4));
                }
                c1 = BoostVibrant(mini.GetPixel(0, 0), c1);
                c2 = BoostVibrant(mini.GetPixel(3, 1), c2);
                c3 = BoostVibrant(mini.GetPixel(1, 3), c3);
                c4 = BoostVibrant(mini.GetPixel(3, 3), c4);
            }
            catch { }
        }

        public static SKColor BoostVibrant(Color raw, SKColor fallback)
        {
            float r = raw.R / 255f, g = raw.G / 255f, b = raw.B / 255f;
            float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b));
            float sat = max > 0.001f ? (max - min) / max : 0.0f;
            if (max < 0.06f) return fallback;
            float mid = (r + g + b) / 3.0f;
            float boost = sat < 0.16f ? 1.15f : 1.42f;
            byte cr = (byte)Math.Clamp((int)((mid + (r - mid) * boost) * 238f), 14, 240);
            byte cg = (byte)Math.Clamp((int)((mid + (g - mid) * boost) * 238f), 14, 240);
            byte cb = (byte)Math.Clamp((int)((mid + (b - mid) * boost) * 238f), 18, 246);
            return new SKColor(cr, cg, cb, 255);
        }

        private SKSurface EnsureHalfSurface(int targetW, int targetH)
        {
            int hw = Math.Clamp((int)MathF.Ceiling(targetW * 0.5f), 48, 960);
            int hh = Math.Clamp((int)MathF.Ceiling(targetH * 0.5f), 32, 540);
            if (_halfShaderSurf == null || _halfW != hw || _halfH != hh)
            {
                _halfShaderSurf?.Dispose();
                _halfShaderSurf = SKSurface.Create(new SKImageInfo(hw, hh, SKColorType.Bgra8888, SKAlphaType.Premul));
                _halfW = hw;
                _halfH = hh;
            }
            return _halfShaderSurf;
        }

        public SKSurface EnsurePostSceneSurface(int w, int h)
        {
            if (_postSceneSurf == null || _postW != w || _postH != h)
            {
                _postSceneSurf?.Dispose();
                _postSceneSurf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
                _postW = w;
                _postH = h;
            }
            return _postSceneSurf;
        }

        public void DrawBackground(
            SKCanvas canvas, int w, int h, float timeSec, float beatEnergy,
            SKColor c1, SKColor c2, SKColor c3, SKColor c4,
            LyricsStudioSettings cfg, bool batterySaverActive, bool transparentBase)
        {
            if (transparentBase)
            {
                canvas.Clear(SKColors.Transparent);
                return;
            }

            EnsureEffectsCompiled();
            bool renderFluid = cfg.FluidGradientEnabled;
            bool renderFog = !batterySaverActive && cfg.FogParticlesIntensity > 0.02f;

            if (!renderFluid)
            {
                canvas.Clear(new SKColor(10, 11, 16, 255));
                return;
            }

            SKSurface half = EnsureHalfSurface(w, h);
            if (half == null)
            {
                DrawFallbackOrbs(canvas, w, h, timeSec, beatEnergy, c1, c2, c3);
                return;
            }

            var hc = half.Canvas;
            hc.Clear(new SKColor(8, 9, 14, 255));

            float fluidT = timeSec * Math.Clamp(cfg.FluidSpeed, 0.1f, 3.0f);
            bool usedFluidSksl = false;
            if (_fluidEffect != null)
            {
                try
                {
                    using var uniforms = new SKRuntimeEffectUniforms(_fluidEffect);
                    uniforms["u_res"] = new[] { (float)_halfW, (float)_halfH };
                    uniforms["u_time"] = fluidT;
                    uniforms["u_c1"] = new[] { c1.Red / 255f, c1.Green / 255f, c1.Blue / 255f };
                    uniforms["u_c2"] = new[] { c2.Red / 255f, c2.Green / 255f, c2.Blue / 255f };
                    uniforms["u_c3"] = new[] { c3.Red / 255f, c3.Green / 255f, c3.Blue / 255f };
                    uniforms["u_c4"] = new[] { c4.Red / 255f, c4.Green / 255f, c4.Blue / 255f };
                    uniforms["u_beat"] = Math.Clamp(beatEnergy * cfg.AudioReactiveIntensity, 0.0f, 1.2f);
                    uniforms["u_lightWave"] = 1.0f;

                    using SKShader sh = _fluidEffect.ToShader(uniforms);
                    if (sh != null)
                    {
                        _fluidPaint.Shader = sh;
                        hc.DrawRect(0, 0, _halfW, _halfH, _fluidPaint);
                        _fluidPaint.Shader = null;
                        usedFluidSksl = true;
                    }
                }
                catch { _fluidPaint.Shader = null; usedFluidSksl = false; }
            }

            if (!usedFluidSksl)
                DrawFallbackOrbs(hc, _halfW, _halfH, fluidT, beatEnergy, c1, c2, c3);

            if (renderFog && _fogEffect != null)
            {
                try
                {
                    using var fUniforms = new SKRuntimeEffectUniforms(_fogEffect);
                    fUniforms["u_res"] = new[] { (float)_halfW, (float)_halfH };
                    fUniforms["u_time"] = timeSec * 1.15f;
                    fUniforms["u_intensity"] = Math.Clamp(cfg.FogParticlesIntensity, 0.0f, 1.5f);
                    fUniforms["u_tint"] = new[] { c1.Red / 255f, c1.Green / 255f, c1.Blue / 255f };

                    using SKShader fSh = _fogEffect.ToShader(fUniforms);
                    if (fSh != null)
                    {
                        _fogPaint.Shader = fSh;
                        hc.DrawRect(0, 0, _halfW, _halfH, _fogPaint);
                        _fogPaint.Shader = null;
                    }
                }
                catch { _fogPaint.Shader = null; }
            }

            half.Flush();
            using SKImage bgImg = half.Snapshot();
            canvas.DrawImage(bgImg, new SKRect(0, 0, w, h), LinearSampling);
            canvas.DrawRect(0, 0, w, h, _darkVeilPaint);
        }

        private void DrawFallbackOrbs(SKCanvas c, float w, float h, float t, float beat, SKColor dom, SKColor sec, SKColor third)
        {
            c.Clear(new SKColor(9, 10, 16, 255));
            using (var bg = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h),
                new[] { dom.WithAlpha(185), sec.WithAlpha(175) }, SKShaderTileMode.Clamp))
            {
                _fallbackBgPaint.Shader = bg;
                c.DrawRect(0, 0, w, h, _fallbackBgPaint);
                _fallbackBgPaint.Shader = null;
            }

            float pulse = 1.0f + beat * 0.14f;
            void Orb(float nx, float ny, float radFrac, SKColor col, byte alpha)
            {
                float r = MathF.Max(w, h) * radFrac * pulse;
                var pt = new SKPoint(w * nx, h * ny);
                using var sh = SKShader.CreateRadialGradient(pt, r, new[] { col.WithAlpha(alpha), col.WithAlpha(0) }, SKShaderTileMode.Clamp);
                _fallbackOrbPaint.Shader = sh;
                c.DrawCircle(pt, r, _fallbackOrbPaint);
                _fallbackOrbPaint.Shader = null;
            }
            Orb(0.24f + 0.18f * MathF.Sin(t * 0.42f), 0.28f + 0.16f * MathF.Cos(t * 0.33f), 0.55f, dom, 155);
            Orb(0.76f + 0.16f * MathF.Cos(t * 0.37f), 0.72f + 0.16f * MathF.Sin(t * 0.29f), 0.52f, sec, 145);
            Orb(0.50f + 0.20f * MathF.Sin(t * 0.25f + 1.4f), 0.50f + 0.18f * MathF.Cos(t * 0.31f), 0.46f, third, 105);
        }

        public bool NeedsPostProcess(LyricsStudioSettings cfg, bool batterySaverActive)
        {
            if (cfg == null || batterySaverActive) return false;
            return cfg.CrtEnabled || cfg.PixelateSize >= 1.5f || cfg.PaletteQuantizeLevels >= 2 || cfg.Preset == LyricsPresetId.KineticPop;
        }

        public void ApplyPostProcess(SKCanvas targetCanvas, SKSurface sourceSurf, int w, int h, LyricsStudioSettings cfg, bool batterySaverActive)
        {
            if (sourceSurf == null) return;
            sourceSurf.Flush();
            using SKImage srcImg = sourceSurf.Snapshot();
            if (!NeedsPostProcess(cfg, batterySaverActive))
            {
                targetCanvas.DrawImage(srcImg, 0, 0, SKSamplingOptions.Default);
                return;
            }

            EnsureEffectsCompiled();
            if (_retroEffect != null)
            {
                try
                {
                    using var uniforms = new SKRuntimeEffectUniforms(_retroEffect);
                    uniforms["u_res"] = new[] { (float)w, (float)h };
                    uniforms["u_curvature"] = cfg.CrtEnabled ? Math.Clamp(cfg.CrtCurvature, 0.0f, 0.35f) : 0.0f;
                    uniforms["u_scanlines"] = cfg.CrtEnabled ? Math.Clamp(cfg.CrtScanlines, 0.0f, 1.0f) : 0.0f;
                    uniforms["u_phosphor"] = cfg.CrtEnabled ? Math.Clamp(cfg.PhosphorMask, 0.0f, 1.0f) : 0.0f;
                    uniforms["u_pixelate"] = cfg.PixelateSize >= 1.5f ? Math.Clamp(cfg.PixelateSize, 1.5f, 20.0f) : 0.0f;
                    uniforms["u_quantize"] = cfg.PaletteQuantizeLevels >= 2 ? (float)Math.Clamp(cfg.PaletteQuantizeLevels, 2, 32) : 0.0f;
                    uniforms["u_chromatic"] = cfg.Preset == LyricsPresetId.KineticPop ? 0.55f : 0.0f;

                    using var children = new SKRuntimeEffectChildren(_retroEffect);
                    using SKShader imgShader = srcImg.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling);
                    children["u_input"] = imgShader;

                    using SKShader postSh = _retroEffect.ToShader(uniforms, children);
                    if (postSh != null)
                    {
                        _postPaint.Shader = postSh;
                        targetCanvas.DrawRect(0, 0, w, h, _postPaint);
                        _postPaint.Shader = null;
                        return;
                    }
                }
                catch { _postPaint.Shader = null; }
            }

            targetCanvas.DrawImage(srcImg, 0, 0, SKSamplingOptions.Default);
            if (cfg.CrtEnabled && cfg.CrtScanlines > 0.05f)
            {
                byte alpha = (byte)Math.Clamp((int)(cfg.CrtScanlines * 58), 8, 90);
                _scanlinePaint.Color = new SKColor(0, 0, 0, alpha);
                for (int y = 0; y < h; y += 3)
                    targetCanvas.DrawRect(0, y, w, 1, _scanlinePaint);
            }
        }

        public void Dispose()
        {
            _halfShaderSurf?.Dispose();
            _halfShaderSurf = null;
            _postSceneSurf?.Dispose();
            _postSceneSurf = null;
            _fluidPaint.Dispose();
            _fogPaint.Dispose();
            _darkVeilPaint.Dispose();
            _fallbackBgPaint.Dispose();
            _fallbackOrbPaint.Dispose();
            _postPaint.Dispose();
            _scanlinePaint.Dispose();
        }
    }
}
