using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using SkiaSharp;

namespace OpenPixel.Rendering
{
    public sealed class LiveShaderPresetInfo
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string AccentA { get; init; } = "#60A5FA";
        public string AccentB { get; init; } = "#818CF8";
        public float DefaultSpeed { get; init; } = 1.0f;
    }

    /// <summary>
    /// 10 Interactive SkiaSharp SkSL Live Wallpaper Shaders with matching uniforms:
    /// u_time, u_resolution, u_mouse, u_audioEnergy, u_accentA, u_accentB, u_intensity.
    /// Compiled &amp; cached once per effect; draws at ~0.55x internal resolution + native crisp vector accent details.
    /// </summary>
    public sealed class LiveWallpaperShaders : IDisposable
    {
        public static readonly LiveShaderPresetInfo[] Presets =
        {
            new() { Id = "gargantua-horizon",    Name = "Gargantua Horizon",   AccentA = "#F59E0B", AccentB = "#FDE68A", DefaultSpeed = 1.0f },
            new() { Id = "obsidian-meniscus",    Name = "Obsidian Meniscus",   AccentA = "#60A5FA", AccentB = "#818CF8", DefaultSpeed = 1.0f },
            new() { Id = "aurora-borealis",      Name = "Aurora Borealis",     AccentA = "#34D399", AccentB = "#8B5CF6", DefaultSpeed = 0.9f },
            new() { Id = "cyber-rain-tokyo",     Name = "Neo-Tokyo Rain",      AccentA = "#2BE4EA", AccentB = "#F43F5E", DefaultSpeed = 1.1f },
            new() { Id = "prism-audio-nebula",   Name = "Prism Audio Nebula",  AccentA = "#A855F7", AccentB = "#22D3EE", DefaultSpeed = 1.0f },
            new() { Id = "saturn-drift",         Name = "Saturn Orbital",      AccentA = "#EAB308", AccentB = "#F8FAFC", DefaultSpeed = 0.85f },
            new() { Id = "matchday-floodlights", Name = "Matchday Lights",     AccentA = "#A50044", AccentB = "#004D98", DefaultSpeed = 1.0f },
            new() { Id = "spider-noir-rain",     Name = "Crimson Horizon",     AccentA = "#EF4444", AccentB = "#38BDF8", DefaultSpeed = 1.15f },
            new() { Id = "lofi-rainy-window",    Name = "Rainy Window",        AccentA = "#FBBF24", AccentB = "#6366F1", DefaultSpeed = 0.95f },
            new() { Id = "apex-telemetry-grid",  Name = "Apex Telemetry Grid", AccentA = "#E11D48", AccentB = "#38BDF8", DefaultSpeed = 1.1f }
        };

        private static readonly ConcurrentDictionary<string, SKRuntimeEffect> EffectCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string> EffectErrors = new(StringComparer.OrdinalIgnoreCase);

        private SKSurface _lowResSurf;
        private int _lowW, _lowH;
        private readonly SKPaint _shaderPaint = new() { IsAntialias = false };
        private readonly SKPaint _blitPaint = new() { IsAntialias = true };
        private readonly SKPaint _vecPaint = new() { IsAntialias = true };

        private static readonly SKSamplingOptions LinearSample = new(SKFilterMode.Linear, SKMipmapMode.None);

        public static bool TryValidateAllShaders(out string errorSummary)
        {
            var errs = new List<string>();
            foreach (var p in Presets)
            {
                var eff = GetOrCompileEffect(p.Id);
                if (eff == null)
                {
                    EffectErrors.TryGetValue(p.Id, out string e);
                    errs.Add($"{p.Id}: {e}");
                }
            }
            errorSummary = string.Join(" | ", errs);
            return errs.Count == 0;
        }

        public static SKRuntimeEffect GetOrCompileEffect(string shaderId)
        {
            string id = NormalizeId(shaderId);
            return EffectCache.GetOrAdd(id, key =>
            {
                string src = BuildSkslSource(key);
                var eff = SKRuntimeEffect.CreateShader(src, out string err);
                if (eff == null || !string.IsNullOrEmpty(err))
                    EffectErrors[key] = err ?? "compile failed";
                return eff;
            });
        }

        public static string NormalizeId(string shaderId)
        {
            if (string.IsNullOrWhiteSpace(shaderId)) return "obsidian-meniscus";
            string s = shaderId.Trim().ToLowerInvariant();
            foreach (var p in Presets)
                if (p.Id == s) return p.Id;
            return "obsidian-meniscus";
        }

        private static float[] ParseRgb(string hex, float rDef, float gDef, float bDef)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    Color c = ColorTranslator.FromHtml(hex.Trim());
                    return new[] { c.R / 255.0f, c.G / 255.0f, c.B / 255.0f };
                }
            }
            catch { }
            return new[] { rDef, gDef, bDef };
        }

        public bool Render(
            SKCanvas dst,
            int fullW,
            int fullH,
            string shaderId,
            float timeSec,
            float mouseNormX,
            float mouseNormY,
            float audioEnergy,
            string accentAHex,
            string accentBHex,
            float intensity)
        {
            if (dst == null || fullW <= 8 || fullH <= 8) return false;
            string id = NormalizeId(shaderId);
            SKRuntimeEffect eff = GetOrCompileEffect(id);
            if (eff == null)
            {
                dst.Clear(new SKColor(8, 10, 15));
                return false;
            }

            // 0.55x smooth shader pass gives silky 60-120fps on CPU/GPU hybrid Skia surfaces
            int lw = Math.Clamp((int)MathF.Round(fullW * 0.55f), 240, 1440);
            int lh = Math.Clamp((int)MathF.Round(fullH * 0.55f), 135, 810);
            if (_lowResSurf == null || _lowW != lw || _lowH != lh)
            {
                _lowResSurf?.Dispose();
                _lowResSurf = SKSurface.Create(new SKImageInfo(lw, lh, SKColorType.Bgra8888, SKAlphaType.Premul));
                _lowW = lw;
                _lowH = lh;
            }
            if (_lowResSurf == null) return false;

            float[] colA = ParseRgb(accentAHex, 0.38f, 0.65f, 0.98f);
            float[] colB = ParseRgb(accentBHex, 0.50f, 0.55f, 0.97f);

            var uniforms = new SKRuntimeEffectUniforms(eff)
            {
                ["u_time"] = timeSec,
                ["u_resolution"] = new[] { (float)lw, (float)lh },
                ["u_mouse"] = new[] { Math.Clamp(mouseNormX, 0f, 1f), Math.Clamp(mouseNormY, 0f, 1f) },
                ["u_audioEnergy"] = Math.Clamp(audioEnergy, 0f, 1.5f),
                ["u_accentA"] = colA,
                ["u_accentB"] = colB,
                ["u_intensity"] = Math.Clamp(intensity, 0.35f, 1.8f)
            };

            using var shader = eff.ToShader(uniforms);
            if (shader == null) return false;

            _shaderPaint.Shader = shader;
            _lowResSurf.Canvas.Clear(SKColors.Black);
            _lowResSurf.Canvas.DrawRect(0, 0, lw, lh, _shaderPaint);
            _shaderPaint.Shader = null;
            _lowResSurf.Flush();

            using SKImage img = _lowResSurf.Snapshot();
            dst.Clear(SKColors.Black);
            dst.DrawImage(img, new SKRect(0, 0, fullW, fullH), LinearSample, _blitPaint);

            // Native resolution micro-stars / crisp rain glints for true 4K perceived sharpness
            DrawNativeDetailOverlay(dst, fullW, fullH, id, timeSec, mouseNormX, mouseNormY, audioEnergy, colA, colB);
            return true;
        }

        private void DrawNativeDetailOverlay(
            SKCanvas c, int w, int h, string id, float t, float mx, float my, float audio, float[] colA, float[] colB)
        {
            if (id == "gargantua-horizon" || id == "saturn-drift" || id == "aurora-borealis" || id == "prism-audio-nebula")
            {
                float px = (mx - 0.5f) * 18.0f;
                float py = (my - 0.5f) * 12.0f;
                int starCount = id == "aurora-borealis" ? 42 : 56;
                for (int i = 0; i < starCount; ++i)
                {
                    float s1 = MathF.Sin(i * 12.9898f) * 43758.5453f; s1 -= MathF.Floor(s1);
                    float s2 = MathF.Sin(i * 78.233f) * 29341.17f; s2 -= MathF.Floor(s2);
                    float yLimit = id == "aurora-borealis" ? 0.62f : 1.0f;
                    float sx = (s1 * w + px * (0.3f + s2 * 0.7f) + w) % w;
                    float sy = (s2 * h * yLimit + py * (0.3f + s1 * 0.7f) + h) % h;
                    float tw = 0.45f + 0.55f * MathF.Sin(t * (1.2f + (i % 5) * 0.35f) + i);
                    byte a = (byte)Math.Clamp((int)((35 + 145 * tw) * (1.0f + audio * 0.35f)), 0, 220);
                    _vecPaint.Style = SKPaintStyle.Fill;
                    _vecPaint.Color = new SKColor(248, 250, 255, a);
                    c.DrawCircle(sx, sy, (i % 7 == 0) ? 1.55f : 0.95f, _vecPaint);
                }
            }
            else if (id == "cyber-rain-tokyo" || id == "spider-noir-rain")
            {
                _vecPaint.Style = SKPaintStyle.Stroke;
                _vecPaint.StrokeCap = SKStrokeCap.Round;
                byte ar = (byte)(colA[0] * 255); byte ag = (byte)(colA[1] * 255); byte ab = (byte)(colA[2] * 255);
                byte br = (byte)(colB[0] * 255); byte bg = (byte)(colB[1] * 255); byte bb = (byte)(colB[2] * 255);
                for (int i = 0; i < 42; ++i)
                {
                    float seed = i * 0.371f;
                    float fracX = (MathF.Sin(i * 91.7f) * 43758.5f); fracX -= MathF.Floor(fracX);
                    float speed = 0.75f + (i % 6) * 0.14f;
                    float prog = (t * speed + seed) % 1.0f;
                    float x0 = fracX * w + (mx - 0.5f) * 28.0f + prog * -48.0f;
                    float y0 = prog * (h + 120.0f) - 80.0f;
                    float len = 28.0f + (i % 4) * 14.0f;
                    bool alt = (i & 1) == 0;
                    _vecPaint.StrokeWidth = (i % 3 == 0) ? 1.4f : 0.9f;
                    _vecPaint.Color = alt ? new SKColor(ar, ag, ab, 72) : new SKColor(br, bg, bb, 68);
                    c.DrawLine(x0, y0, x0 - 7.0f, y0 + len, _vecPaint);
                }
                _vecPaint.Style = SKPaintStyle.Fill;
            }
        }

        private const string SharedSkslHeader = @"
uniform float u_time;
uniform float2 u_resolution;
uniform float2 u_mouse;
uniform float u_audioEnergy;
uniform float3 u_accentA;
uniform float3 u_accentB;
uniform float u_intensity;

float hash21(float2 p) {
    p = fract(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float vnoise(float2 p) {
    float2 i = floor(p);
    float2 f = fract(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + float2(1.0, 0.0));
    float c = hash21(i + float2(0.0, 1.0));
    float d = hash21(i + float2(1.0, 1.0));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float fbm(float2 p) {
    float v = 0.0;
    float a = 0.5;
    float2 shift = float2(19.3, 41.7);
    for (int i = 0; i < 4; i++) {
        v += a * vnoise(p);
        p = p * 2.02 + shift;
        a *= 0.5;
    }
    return v;
}
";

        public static string BuildSkslSource(string id)
        {
            string body = id switch
            {
                "gargantua-horizon" => @"
half4 main(float2 fragCoord) {
    float2 uv = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
    float2 m = (u_mouse - 0.5) * float2(0.14, 0.09);
    float2 p = uv - m * 0.35;
    float r = length(p);
    float ang = atan(p.y, p.x);

    // Relativistic disk compression + lensing halo
    float2 diskUv = float2(p.x * 0.92, p.y * 4.4 + 0.05 * sin(p.x * 6.0 + u_time * 0.4));
    float diskR = length(diskUv);
    float swirl = fbm(float2(diskR * 7.5 - u_time * 0.45, cos(ang) * 1.8 + sin(ang) * 1.8 + diskR * 3.5));
    float doppler = clamp(0.75 + 0.38 * (p.x / max(r, 0.08)), 0.45, 1.25);

    float diskBand = exp(-abs(diskR - 0.27) * 20.0) + 0.45 * exp(-abs(diskR - 0.34) * 11.0);
    float haloRing = exp(-abs(r - 0.175) * 32.0) * (0.9 + 0.4 * u_audioEnergy);
    float outerLense = exp(-abs(r - 0.21) * 14.0) * (0.55 + 0.45 * fbm(p * 8.0 + u_time * 0.2));

    float blackCore = smoothstep(0.148, 0.168, r);
    float3 warmGlow = mix(u_accentA, u_accentB, clamp(swirl * 1.2, 0.0, 1.0));
    float3 nebBg = u_accentA * (0.045 * exp(-r * 1.6)) + float3(0.015, 0.014, 0.024);

    float3 col = nebBg;
    col += warmGlow * (diskBand * (0.65 + 0.85 * swirl) * doppler) * u_intensity;
    col += mix(u_accentA, float3(1.0, 0.96, 0.88), 0.55) * (haloRing * 1.25 + outerLense * 0.6) * u_intensity;
    col *= blackCore;
    col = clamp(col, float3(0.0), float3(1.0));
    return half4(half3(col), half(1.0));
}",
                "obsidian-meniscus" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float2 p = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
    float dMouse = length(uv - u_mouse);
    float ripple = sin(dMouse * 22.0 - u_time * 2.6) * exp(-dMouse * 4.2) * 0.06;

    float w1 = fbm(p * 2.4 + float2(u_time * 0.14, -u_time * 0.09) + ripple);
    float w2 = fbm(p * 3.8 + float2(-u_time * 0.11, u_time * 0.16) + w1 * 1.4);
    float ridge = pow(clamp(1.0 - abs(w1 - w2) * 3.2, 0.0, 1.0), 3.0);
    float caustic = pow(clamp(w2, 0.0, 1.0), 2.4);

    float3 baseObsidian = float3(0.022, 0.026, 0.042);
    float3 ribbon = mix(u_accentA, u_accentB, clamp(uv.x * 0.7 + w1 * 0.5, 0.0, 1.0));
    float energy = 1.0 + u_audioEnergy * 0.55;
    float3 col = baseObsidian
               + ribbon * (caustic * 0.36 + ridge * 0.72) * energy * u_intensity
               + u_accentA * (exp(-dMouse * 5.0) * 0.16 * u_intensity);
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "aurora-borealis" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float horizon = 0.68 + 0.03 * sin(uv.x * 5.5) + 0.02 * fbm(float2(uv.x * 6.0, 1.0));
    float skyMask = smoothstep(horizon + 0.015, horizon - 0.015, uv.y);

    float waveShift = (u_mouse.x - 0.5) * 0.35;
    float curX = uv.x * 3.2 + waveShift + sin(uv.y * 4.0 + u_time * 0.28) * 0.18;
    float curtain = fbm(float2(curX * 1.8, uv.y * 1.4 - u_time * 0.16));
    float vertBand = smoothstep(0.08, 0.45, uv.y) * smoothstep(horizon, 0.25, uv.y);
    float shimmer = pow(clamp(curtain * 1.35, 0.0, 1.0), 2.2) * vertBand;

    float3 skyBg = mix(float3(0.02, 0.035, 0.07), float3(0.035, 0.065, 0.12), 1.0 - uv.y);
    float3 auroraCol = mix(u_accentA, u_accentB, clamp(1.0 - uv.y * 1.4 + curtain * 0.35, 0.0, 1.0));
    float3 sky = skyBg + auroraCol * shimmer * (1.15 + u_audioEnergy * 0.5) * u_intensity;

    // Dark mountain silhouette + water shimmer below horizon
    float lakeMask = smoothstep(horizon + 0.055, horizon + 0.09, uv.y);
    float refWave = vnoise(float2(uv.x * 38.0, uv.y * 90.0 - u_time * 1.5));
    float3 refl = (float3(0.015, 0.025, 0.045) + auroraCol * (0.28 * refWave * (1.0 - uv.y))) * lakeMask;
    float3 ridgeCol = float3(0.012, 0.016, 0.024);
    float3 col = mix(mix(ridgeCol, refl, lakeMask), sky, skyMask);
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "cyber-rain-tokyo" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float horizon = 0.62;
    float2 fogUv = float2(uv.x * 3.0 - u_time * 0.06, uv.y * 2.2);
    float mist = fbm(fogUv);

    float3 bg = mix(float3(0.025, 0.03, 0.055), float3(0.05, 0.02, 0.06), uv.y);
    float glowA = exp(-length(uv - float2(0.28 + (u_mouse.x - 0.5) * 0.08, 0.42)) * 4.2);
    float glowB = exp(-length(uv - float2(0.74 - (u_mouse.x - 0.5) * 0.08, 0.36)) * 4.0);
    float puddle = smoothstep(horizon, 1.0, uv.y);
    float rip = sin(uv.y * 80.0 - u_time * 4.0 + mist * 6.0) * 0.5 + 0.5;

    float3 neon = u_accentA * (glowA * 0.72 + puddle * 0.35 * rip * (1.0 - uv.x))
                + u_accentB * (glowB * 0.78 + puddle * 0.38 * rip * uv.x);
    float3 col = bg + neon * (0.85 + 0.45 * mist + u_audioEnergy * 0.45) * u_intensity;
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "prism-audio-nebula" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float2 p = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
    float pulse = 1.0 + u_audioEnergy * 0.95;
    float2 m = (u_mouse - 0.5) * 0.16;

    float n1 = fbm((p - m) * 2.5 + float2(u_time * 0.16, u_time * 0.08));
    float n2 = fbm((p + m) * 4.2 - float2(u_time * 0.12, u_time * 0.19) + n1 * 1.6);
    float plasma = pow(clamp(sin(n2 * 6.28 + u_time * 0.5) * 0.5 + 0.5, 0.0, 1.0), 2.0);
    float coreBloom = exp(-length(p - m) * 1.9);

    float3 ribbon = mix(u_accentA, u_accentB, clamp(n1 * 1.25, 0.0, 1.0));
    float3 col = float3(0.018, 0.02, 0.036)
               + ribbon * (plasma * 0.58 + coreBloom * 0.42 * n2) * pulse * u_intensity;
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "saturn-drift" => @"
half4 main(float2 fragCoord) {
    float2 uv = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
    float2 center = uv - float2(0.06, 0.04) - (u_mouse - 0.5) * float2(0.08, 0.05);
    float rP = length(center);

    // Rotated luminous elliptical ring system
    float ca = 0.93; float sa = -0.36;
    float2 rot = float2(center.x * ca - center.y * sa, center.x * sa + center.y * ca);
    float ringD = length(float2(rot.x, rot.y * 4.3));
    float ringBands = (smoothstep(0.24, 0.255, ringD) * smoothstep(0.62, 0.59, ringD))
                    * (0.55 + 0.45 * sin(ringD * 95.0 - u_time * 0.8));
    float gapCassini = 1.0 - 0.82 * exp(-abs(ringD - 0.44) * 55.0);

    float planetMask = smoothstep(0.185, 0.192, rP);
    float sunRim = exp(-abs(rP - 0.188) * 34.0) * smoothstep(-0.15, 0.18, center.x - center.y * 0.6);
    float frontRing = rot.y > 0.0 ? 1.0 : planetMask;

    float3 space = float3(0.012, 0.014, 0.022) + u_accentA * (0.04 * exp(-rP * 1.8));
    float3 ringCol = mix(u_accentA, u_accentB, clamp((ringD - 0.24) * 2.6, 0.0, 1.0));
    float3 col = space * planetMask
               + u_accentA * (sunRim * 1.15)
               + ringCol * (ringBands * gapCassini * frontRing * 0.92 * u_intensity);
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "matchday-floodlights" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float sweep = (u_mouse.x - 0.5) * 0.22 + 0.08 * sin(u_time * 0.6);
    float2 b1 = uv - float2(0.16, 0.04);
    float2 b2 = uv - float2(0.84, 0.04);
    float a1 = exp(-abs((b1.x / max(b1.y + 0.18, 0.1)) - (0.55 + sweep)) * 5.2);
    float a2 = exp(-abs((b2.x / max(b2.y + 0.18, 0.1)) + (0.55 - sweep)) * 5.2);
    float haze = fbm(float2(uv.x * 3.8 + u_time * 0.18, uv.y * 2.6 - u_time * 0.08));
    float turfGlow = exp(-abs(uv.y - 0.88) * 7.0) * (0.35 + 0.4 * haze);

    float3 col = float3(0.02, 0.024, 0.04)
               + u_accentA * (a1 * (0.55 + 0.55 * haze) + turfGlow * 0.4) * u_intensity
               + u_accentB * (a2 * (0.55 + 0.55 * haze) + turfGlow * 0.4) * u_intensity
               + float3(0.9, 0.94, 1.0) * ((a1 + a2) * 0.22 * (1.0 - uv.y));
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "spider-noir-rain" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float skyLine = 0.58 + 0.12 * floor(vnoise(float2(floor(uv.x * 16.0), 2.0)) * 4.0) / 4.0;
    float isSky = smoothstep(skyLine + 0.008, skyLine - 0.008, uv.y);

    float flash = pow(clamp(sin(u_time * 1.45) * sin(u_time * 3.7), 0.0, 1.0), 8.0);
    float mist = fbm(float2(uv.x * 3.4 - u_time * 0.1, uv.y * 3.0));
    float spot = exp(-length(uv - float2(0.5 + (u_mouse.x - 0.5) * 0.2, 0.32)) * 2.6);

    float3 sky = float3(0.03, 0.02, 0.045)
               + u_accentA * (0.48 * spot + 0.28 * mist) * u_intensity
               + u_accentB * (0.65 * flash + 0.18 * (1.0 - uv.y)) * u_intensity;
    float3 bldg = float3(0.015, 0.016, 0.024) + u_accentA * (0.08 * exp(-abs(uv.y - skyLine) * 18.0));
    float3 col = mix(bldg, sky, isSky);
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "lofi-rainy-window" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float2 p = uv + (u_mouse - 0.5) * 0.05;

    // Warm golden + twilight indigo blurred city night bokeh
    float b1 = exp(-length(p - float2(0.26, 0.42)) * 4.2);
    float b2 = exp(-length(p - float2(0.68, 0.34)) * 3.6);
    float b3 = exp(-length(p - float2(0.52, 0.64)) * 4.8);
    float b4 = exp(-length(p - float2(0.82, 0.62)) * 5.2);

    // Trailing vertical raindrop cells down the glass pane
    float2 grid = float2(uv.x * 26.0, uv.y * 12.0);
    float2 id = floor(grid);
    float rnd = hash21(id);
    float dropT = fract(u_time * (0.35 + rnd * 0.45) + rnd * 7.0);
    float2 local = fract(grid) - float2(0.5, dropT);
    float drop = smoothstep(0.24, 0.05, length(local * float2(1.0, 0.42)));

    float3 bg = float3(0.024, 0.028, 0.052)
              + u_accentA * (b1 * 0.65 + b3 * 0.52) * u_intensity
              + u_accentB * (b2 * 0.58 + b4 * 0.42) * u_intensity;
    float3 col = bg + mix(u_accentA, float3(0.85, 0.92, 1.0), 0.5) * (drop * 0.42);
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                "apex-telemetry-grid" => @"
half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_resolution, float2(1.0));
    float horizonY = 0.44 + (u_mouse.y - 0.5) * 0.06;
    float2 p = float2(uv.x - 0.5 - (u_mouse.x - 0.5) * 0.08, uv.y - horizonY);
    float glowLine = exp(-abs(p.y) * 38.0) * (1.0 + u_audioEnergy * 0.65);

    float3 col = float3(0.02, 0.022, 0.032) + u_accentA * (glowLine * 0.95) * u_intensity;
    if (p.y > 0.004) {
        float depth = 1.0 / max(p.y, 0.015);
        float2 gUv = float2(p.x * depth * 0.72, depth * 0.36 - u_time * 1.9);
        float gx = abs(fract(gUv.x) - 0.5);
        float gy = abs(fract(gUv.y) - 0.5);
        float line = smoothstep(0.055, 0.0, min(gx, gy)) * clamp(1.0 - depth * 0.04, 0.0, 1.0);
        float3 gridCol = mix(u_accentA, u_accentB, clamp(abs(p.x) * 1.8, 0.0, 1.0));
        col += gridCol * (line * 0.85 * (1.0 + u_audioEnergy * 0.4)) * u_intensity;
    } else {
        float skyGlow = exp(-abs(p.y) * 9.0) * (0.45 + 0.35 * fbm(float2(uv.x * 4.0, u_time * 0.15)));
        col += mix(u_accentA, u_accentB, 0.35) * skyGlow * 0.45 * u_intensity;
    }
    return half4(half3(clamp(col, float3(0.0), float3(1.0))), half(1.0));
}",
                _ => @"
half4 main(float2 fragCoord) {
    return half4(0.03, 0.04, 0.06, 1.0);
}"
            };
            return SharedSkslHeader + body;
        }

        public void Dispose()
        {
            _lowResSurf?.Dispose();
            _lowResSurf = null;
            _shaderPaint.Dispose();
            _blitPaint.Dispose();
            _vecPaint.Dispose();
        }
    }
}
