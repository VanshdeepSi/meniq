using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.Rendering
{
    // ========================================================================
    // Fast, Lightweight SkiaSharp Backdrop Blur Engine (matching the reference design)
    // - ZERO heavy per-pixel SDF shaders or refraction distortion.
    // - Downsampled Gaussian blur + saturation boost + clean theme tinting
    //   + crisp subtle top-edge sheen for minimal CPU/GPU usage.
    // - Low idle RAM: compact 960x540 wallpaper cache + zero-copy reusable DIB.
    // ========================================================================
    public sealed class SkiaLiquidGlass : IDisposable
    {
        // Fast, lightweight curved-edge optical glass refraction shader (no heavy SDF loops).
        // Runs ONLY when _zoneBitmap refreshes (cached for spring/hover frames -> 0ms hover cost).
        private const string OpticalGlassSksl = @"
uniform shader u_blur;
uniform float2 u_res;
uniform float u_mode;        // 0 = LiquidGlass, 1 = CandyGlass, 2 = Acrylic
uniform float u_sheen;       // 0..1
uniform float u_isBottomBar; // 1.0 for BottomTaskbarForm, 0.0 for Notch/other

half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_res, float2(1.0));
    float2 centered = (uv - 0.5) * 2.0;
    float edgeX = abs(centered.x);
    float edgeY = abs(centered.y);
    float rim = max(edgeX, edgeY);

    // Gentle optical edge lens refraction (2.0px-4.2px max displacement so bright text never smears)
    float isAcrylic = step(1.5, u_mode);
    float isCandy = step(0.5, u_mode) * (1.0 - isAcrylic);
    float maxRefractPx = isAcrylic > 0.5 ? 2.0 : 4.2;
    float refractPx = pow(clamp(rim, 0.0, 1.0), 3.0) * maxRefractPx;
    float2 dir = centered / max(length(centered), 0.001);
    float2 refracted = clamp(fragCoord - dir * refractPx, float2(0.5), u_res - float2(0.5));

    // Delicate chromatic edge dispersion
    half3 rgb;
    if (isAcrylic < 0.5) {
        float2 shift = dir * (refractPx * 0.25);
        half r = u_blur.eval(clamp(refracted + shift, float2(0.5), u_res - float2(0.5))).r;
        half g = u_blur.eval(refracted).g;
        half b = u_blur.eval(clamp(refracted - shift, float2(0.5), u_res - float2(0.5))).b;
        rgb = half3(r, g, b);
    } else {
        rgb = u_blur.eval(refracted).rgb;
    }

    // Soft highlight knee + clamp (<= 0.82), plus extra upper-band luminance clamp on BottomTaskbarForm
    // so dark windows like IDEs never cast a bright white glare band across the dock top edge.
    rgb = rgb / (half3(1.0) + max(rgb - half3(0.48), half3(0.0)) * half3(0.85));
    float topBand = u_isBottomBar * smoothstep(0.24, 0.0, uv.y);
    float maxRgb = mix(0.82, 0.44, topBand);
    rgb = min(rgb, half3(maxRgb));

    float lum = dot(rgb, half3(0.2126, 0.7152, 0.0722));
    float lumBoost = clamp(lum * 1.8 + 0.10, 0.10, 0.90);
    float topStrength = u_isBottomBar > 0.5 ? 0.012 : 0.022;
    float topSheen = smoothstep(0.28, 0.0, uv.y) * topStrength * lumBoost * u_sheen;
    float edgeSpec = smoothstep(0.95, 1.0, rim) * (u_isBottomBar > 0.5 ? 0.022 : 0.032) * lumBoost * u_sheen;
    half3 spec = half3(topSheen + edgeSpec);

    half3 outCol;
    if (isAcrylic > 0.5) {
        outCol = rgb * half(0.68) + half3(0.02, 0.024, 0.030) * half(lumBoost) + spec * half(0.45);
    } else if (isCandy > 0.5) {
        outCol = rgb * half3(0.96, 0.84, 0.94) + half3(0.05, 0.015, 0.042) + spec * half3(0.9, 0.78, 0.90);
    } else {
        outCol = rgb * half(0.90) + half3(0.008, 0.010, 0.014) + spec;
    }

    return half4(clamp(outCol, half3(0.0), half3(0.88)), half(1.0));
}
";
        private static readonly object EffectSync = new();
        private static SKRuntimeEffect _opticalEffect;
        private static bool _opticalCompiled;

        private static SKRuntimeEffect GetOpticalEffect()
        {
            if (_opticalCompiled) return _opticalEffect;
            lock (EffectSync)
            {
                if (_opticalCompiled) return _opticalEffect;
                _opticalCompiled = true;
                try { _opticalEffect = SKRuntimeEffect.CreateShader(OpticalGlassSksl, out string err); LastEffectError = err ?? ""; }
                catch (Exception ex) { LastEffectError = ex.ToString(); _opticalEffect = null; }
                return _opticalEffect;
            }
        }

        // Vivid saturation boost matrix with zero black-level lift (pure black stays pure black)
        private static readonly float[] GlassSaturationMatrix =
        {
            1.36f, -0.32f, -0.04f, 0f, 0.0f,
           -0.10f,  1.14f, -0.04f, 0f, 0.0f,
           -0.10f, -0.32f,  1.42f, 0f, 0.0f,
            0f,     0f,     0f,    1f, 0.0f
        };

        // Shared screen / ambient snapshots published atomically from non-blocking background workers.
        private sealed class ScreenCaptureSnapshot
        {
            public byte[] Bgra;
            public int W;
            public int H;
            public Rectangle TargetRect;
            public long CapturedMs;
        }

        private sealed class AmbientEdgeSnapshot
        {
            public byte[] Bgra; // 16x4 BGRA opaque ambient strip
            public int W;
            public int H;
            public Rectangle MonitorBounds;
            public bool IsTopAnchor;
            public long CapturedMs;
        }

        private static long _sceneEpoch = 1;
        public static long SceneEpoch => Volatile.Read(ref _sceneEpoch);
        public static void NotifySceneChanged() => Interlocked.Increment(ref _sceneEpoch);
        private long _renderedSceneEpoch = -1;

        private ScreenCaptureSnapshot _screenSnap;
        private int _screenInFlight;
        private AmbientEdgeSnapshot _ambientSnap;
        private int _ambientInFlight;
        private int _asyncBackdropVersion;
        private int _lastRenderedBackdropVersion;

        // Worker-only GDI capture buffer (accessed strictly when _screenInFlight / _ambientInFlight == 1, never on UI thread).
        private IntPtr _workerCapDc;
        private IntPtr _workerCapBmp;
        private IntPtr _workerCapOldBmp;
        private IntPtr _workerCapBits;
        private int _workerCapW;
        private int _workerCapH;








        // Reusable zero-copy GDI DIB capture surface
        private IntPtr _capDc;
        private IntPtr _capBmp;
        private IntPtr _capOldBmp;
        private IntPtr _capBits;
        private int _capBufW;
        private int _capBufH;



        // Gaussian pre-blur target, kept across frames: allocating and clearing a
        // surface per frame was pure overhead while the glass animates.
        private SKSurface _blurSurface;
        private int _blurSurfW;
        private int _blurSurfH;
        private SKColorFilter _cachedGlassSatFilter;
        private SKImageFilter _cachedBlurFilter;
        private float _cachedBlurSigma = -1.0f;
        private readonly SKPaint _blurPaint = new() { IsAntialias = false };
        private readonly SKPaint _compositePaint = new();
        private readonly SKPaint _tintPaint = new();

        private SKImageFilter GetOrCreateBlurFilter(float sigma)
        {
            if (sigma <= 0.2f) return null;
            float q = MathF.Round(sigma * 2.0f) * 0.5f;
            if (_cachedBlurFilter != null && MathF.Abs(_cachedBlurSigma - q) < 0.01f)
                return _cachedBlurFilter;
            _cachedBlurFilter?.Dispose();
            _cachedBlurFilter = SKImageFilter.CreateBlur(q, q, SKShaderTileMode.Clamp);
            _cachedBlurSigma = q;
            return _cachedBlurFilter;
        }

        private SKColorFilter GetOrCreateSatFilter()
        {
            return _cachedGlassSatFilter ??= SKColorFilter.CreateColorMatrix(GlassSaturationMatrix);
        }

        private Bitmap _outputBitmap;
        private Bitmap _zoneBitmap;
        private Rectangle _zoneRect;

        // Off-thread 0.25x baked glass results (swapped atomically onto UI thread -> < 0.5ms UI paint)
        private sealed class BakedGlassResult
        {
            public Bitmap Bitmap;
            public Rectangle ZoneRect;
            public double Variance;
            public byte AlphaSample;
            public ulong OutputHash;
            public float AverageLuminance;
        }
        private BakedGlassResult _readyAsyncZone;
        private int _zoneBakeInFlight;
        private SKSurface _asyncZoneBlurSurf;
        private int _asyncZoneBlurW, _asyncZoneBlurH;
        private SKImageFilter _asyncBlurFilter;
        private float _asyncBlurSigma = -1.0f;
        private readonly SKPaint _asyncBlurPaint = new() { IsAntialias = false };
        private readonly SKPaint _asyncCompositePaint = new();
        private readonly SKPaint _asyncTintPaint = new();

        private Bitmap _readyAsyncBlurOut;
        private int _blurBakeInFlight;
        private SKSurface _asyncBlurOnlySurf;
        private int _asyncBlurOnlyW, _asyncBlurOnlyH;
        private SKImageFilter _asyncBlurOnlyFilter;
        private float _asyncBlurOnlySigma = -1.0f;
        private readonly SKPaint _asyncBlurOnlyPaint = new() { IsAntialias = false };
        private readonly SKPaint _asyncBlurOnlyCompPaint = new();
        private readonly SKPaint _asyncBlurOnlyTintPaint = new();

        private ImageAttributes _cachedWpImgAttrs;
        private int _cachedWpAlphaKey = -1;

        private struct OccSlot
        {
            public Rectangle Rect;
            public long TickMs;
            public IntPtr FgHwnd;
            public bool Result;
        }
        private static readonly OccSlot[] _occSlots = new OccSlot[4];
        private static int _occNextSlot;
        private static readonly object _occGate = new();

        public static bool HasAppWindowUnderRect(Rectangle screenRect)
        {
            if (screenRect.Width <= 2 || screenRect.Height <= 2) return false;
            long nowMs = Environment.TickCount64;
            IntPtr fg = Win32Layered.GetForegroundWindow();
            lock (_occGate)
            {
                for (int i = 0; i < _occSlots.Length; ++i)
                {
                    if (_occSlots[i].Rect == screenRect &&
                        _occSlots[i].FgHwnd == fg &&
                        (nowMs - _occSlots[i].TickMs) < 120)
                    {
                        return _occSlots[i].Result;
                    }
                }
            }

            bool hit = false;
            int ownPid = Environment.ProcessId;
            try
            {
                Win32Layered.EnumWindows((hwnd, _) =>
                {
                    if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || WindowsSystemHooks.IsCloaked(hwnd))
                        return true;
                    Win32Layered.GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == 0 || (int)pid == ownPid) return true;
                    long ex = Win32Layered.GetWindowLongPtr(hwnd, -20).ToInt64();
                    if ((ex & 0x80L) != 0 || (ex & 0x20L) != 0) return true; // skip WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
                    string cls = GetWindowClassFast(hwnd);
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                        cls == "Shell_SecondaryTrayWnd" || cls == "NotifyIconOverflowWindow" ||
                        cls == "ApplicationManager_DesktopShellWindow" || cls == "tooltips_class32" ||
                        cls == "EdgeUiInputTopWndClass" || cls == "EdgeUiInputWndClass")
                        return true;
                    if (!Win32Layered.GetWindowRect(hwnd, out Win32Layered.RECT rc)) return true;
                    int w = rc.right - rc.left;
                    int h = rc.bottom - rc.top;
                    if (w < 64 || h < 32) return true;
                    // Ignore shell overlay CoreWindows that don't actually represent an app surface
                    if (cls == "Windows.UI.Core.CoreWindow" && (w < 220 || h < 220)) return true;
                    var wr = Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom);
                    var inter = Rectangle.Intersect(wr, screenRect);
                    if (inter.Width >= 12 && inter.Height >= 6)
                    {
                        hit = true;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            lock (_occGate)
            {
                int idx = _occNextSlot++ % _occSlots.Length;
                _occSlots[idx] = new OccSlot { Rect = screenRect, TickMs = nowMs, FgHwnd = fg, Result = hit };
            }
            return hit;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        private static string GetWindowClassFast(IntPtr hwnd)
        {
            var sb = new System.Text.StringBuilder(64);
            int len = GetClassName(hwnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : "";
        }

        private bool RenderZeroCaptureTranslucentGlass(
            Graphics targetGraphics,
            Rectangle screenRect,
            float dipX, float dipY, float dipW, float dipH,
            float blurRadiusPx, SurfaceTheme surfaceTheme,
            Color? customTint = null)
        {
            if (targetGraphics == null || dipW <= 2.0f || dipH <= 0.5f) return false;

            // Release any leftover screen-capture or zone buffers when running in fast zero-capture mode
            if (_capDc != IntPtr.Zero || _workerCapDc != IntPtr.Zero || _zoneBitmap != null || _outputBitmap != null || _blurSurface != null)
            {
                TrimIdleMemory();
                _zoneBitmap?.Dispose();
                _zoneBitmap = null;
                _outputBitmap?.Dispose();
                _outputBitmap = null;
            }

            Rectangle mon = Screen.FromPoint(new Point(screenRect.Left + screenRect.Width / 2, Math.Max(0, screenRect.Top + screenRect.Height / 2))).Bounds;
            float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
            float blur01 = safeBlur / 40.0f;
            bool behindApp = HasAppWindowUnderRect(screenRect);

            // Base semi-transparent glass fill:
            // - Glass / CandyGlass / Soft tints: 0.62..0.78 (158..199)
            // - Acrylic: 0.76..0.86 (194..219)
            // - Light: 0.72..0.84 (184..214)
            ThemeSpec spec = ThemeSpec.Get(surfaceTheme);
            int baseAlpha;
            Color fillRgb;
            if (customTint.HasValue)
            {
                Color ct = customTint.Value;
                baseAlpha = Math.Clamp((int)ct.A, 150, 224);
                fillRgb = ct;
            }
            else if (surfaceTheme == SurfaceTheme.Acrylic)
            {
                baseAlpha = (int)MathF.Round(194 + 25 * blur01);
                fillRgb = Color.FromArgb(14, 17, 24);
            }
            else if (surfaceTheme == SurfaceTheme.CandyGlass)
            {
                baseAlpha = (int)MathF.Round(162 + 36 * blur01);
                fillRgb = Color.FromArgb(34, 14, 38);
            }
            else if (spec.IsLight)
            {
                baseAlpha = (int)MathF.Round(184 + 30 * blur01);
                fillRgb = spec.Fill;
            }
            else if (surfaceTheme == SurfaceTheme.Rose || surfaceTheme == SurfaceTheme.Lavender ||
                     surfaceTheme == SurfaceTheme.Peach || surfaceTheme == SurfaceTheme.Sakura)
            {
                baseAlpha = (int)MathF.Round(158 + 38 * blur01);
                fillRgb = spec.Fill;
            }
            else
            {
                baseAlpha = (int)MathF.Round(158 + 40 * blur01);
                fillRgb = Color.FromArgb(10, 13, 20);
            }

            if (behindApp && !customTint.HasValue)
            {
                // When another app window is underneath, never bleed desktop wallpaper color through the glass;
                // boost base obsidian/tint legibility smoothly for crisp dark/light smoked optical glass.
                baseAlpha = Math.Clamp(baseAlpha + 16, 176, 228);
            }

            using (var baseBr = new SolidBrush(Color.FromArgb(baseAlpha, fillRgb.R, fillRgb.G, fillRgb.B)))
            {
                targetGraphics.FillRectangle(baseBr, dipX, dipY, dipW, dipH);
            }

            // Overlay tiny shared 0.5 MB pre-blurred wallpaper slice ONLY when open desktop is underneath
            Rectangle wpMon = Rectangle.Empty;
            Bitmap wpBmp = behindApp ? null : WallpaperSyncService.AcquireSharedBlurredWallpaperBitmapUi(mon, safeBlur, out wpMon);
            if (wpBmp != null && wpMon.Width > 0 && wpMon.Height > 0)
            {
                float wpOpacity = surfaceTheme == SurfaceTheme.Acrylic
                    ? (0.14f + 0.12f * blur01)
                    : (spec.IsLight ? (0.16f + 0.12f * blur01) : (0.18f + 0.14f * blur01));
                int alphaKey = Math.Clamp((int)MathF.Round(wpOpacity * 100.0f), 5, 80);
                if (_cachedWpImgAttrs == null || _cachedWpAlphaKey != alphaKey)
                {
                    _cachedWpImgAttrs?.Dispose();
                    _cachedWpImgAttrs = new ImageAttributes();
                    _cachedWpImgAttrs.SetColorMatrix(new ColorMatrix { Matrix33 = alphaKey / 100.0f });
                    _cachedWpAlphaKey = alphaKey;
                }

                float sx = (float)wpBmp.Width / wpMon.Width;
                float sy = (float)wpBmp.Height / wpMon.Height;
                float srcX = Math.Clamp((screenRect.Left - wpMon.Left) * sx, 0.0f, Math.Max(0.0f, wpBmp.Width - 2.0f));
                float srcY = Math.Clamp((screenRect.Top - wpMon.Top) * sy, 0.0f, Math.Max(0.0f, wpBmp.Height - 2.0f));
                float srcW = Math.Clamp(screenRect.Width * sx, 1.0f, wpBmp.Width - srcX);
                float srcH = Math.Clamp(screenRect.Height * sy, 1.0f, wpBmp.Height - srcY);

                var prevInterp = targetGraphics.InterpolationMode;
                targetGraphics.InterpolationMode = InterpolationMode.Bilinear;
                try
                {
                    targetGraphics.DrawImage(
                        wpBmp,
                        Rectangle.FromLTRB(
                            (int)MathF.Floor(dipX),
                            (int)MathF.Floor(dipY),
                            (int)MathF.Ceiling(dipX + dipW),
                            (int)MathF.Ceiling(dipY + dipH)),
                        srcX, srcY, srcW, srcH,
                        GraphicsUnit.Pixel,
                        _cachedWpImgAttrs);
                }
                finally
                {
                    targetGraphics.InterpolationMode = prevInterp;
                }
            }

            // Subtle top-edge optical refraction sheen
            float sheenH = Math.Clamp(dipH * 0.34f, 4.0f, 36.0f);
            var sheenRect = new RectangleF(dipX, dipY, dipW, sheenH);
            using (var sheenBr = new LinearGradientBrush(
                sheenRect,
                Color.FromArgb(spec.IsLight ? 24 : 14, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                LinearGradientMode.Vertical))
            {
                targetGraphics.FillRectangle(sheenBr, sheenRect);
            }

            LastAverageLuminance = behindApp ? (spec.IsLight ? 0.84f : 0.16f) : WallpaperSyncService.SampleRegionLuminance(screenRect, mon);
            LastBackdropAlphaSample = (byte)Math.Clamp(baseAlpha + 28, 0, 255);
            LastVariance = 0.16;
            LastOutputHash = (ulong)WallpaperSyncService.CurrentGeneration ^ ((ulong)surfaceTheme << 32) ^ (ulong)(int)MathF.Round(safeBlur * 10.0f) ^ (behindApp ? 0x9E3779B97F4A7C15UL : 0UL);
            return true;
        }

        private ulong _lastHash;
        private int _lastW;
        private int _lastH;
        private float _lastBlur = -1.0f;
        private float _lastRadius = -1.0f;
        private float _lastFlare = -1.0f;
        private float _lastSheen = 1.0f;
        private Rectangle _lastScreenRect;
        private float _lastDipW;
        private float _lastDipH;
        private int _lastTintKey;
        private SurfaceTheme _lastTheme;
        private long _lastRecomputeMs;

        public double LastVariance { get; private set; }
        public ulong LastOutputHash { get; private set; }
        public byte LastBackdropAlphaSample { get; private set; }
        public float LastAverageLuminance { get; private set; } = 0.15f;
        // Profiling: how much CPU the lens itself costs (capture + blur + shader),
        // ignoring frames that reuse a cached lens. Surfaced by --idle-test.
        public static double LensComputeMs { get; private set; }
        public static long LensComputeCount { get; private set; }
        public static string LastEffectError { get; private set; } = "";
        public static string LastRenderError { get; private set; } = "";
        // Set while a screen capture tool (e.g. Snipping Tool) is active so glass
        // surfaces reuse their last clean backdrop instead of capturing themselves.
        public static volatile bool FreezeBackdropCapture;

        private static SKColor GetBackdropTint(SurfaceTheme theme, float blurRadiusPx = 20.0f)
        {
            float blur01 = Math.Clamp(blurRadiusPx / 40.0f, 0.0f, 1.0f);
            return theme switch
            {
                SurfaceTheme.LiquidGlass => new SKColor(12, 16, 24, (byte)MathF.Round(72 + 38 * blur01)),
                SurfaceTheme.CandyGlass => new SKColor(48, 16, 52, (byte)MathF.Round(58 + 42 * blur01)),
                SurfaceTheme.Acrylic => new SKColor(14, 17, 24, (byte)MathF.Round(125 + 30 * blur01)),
                SurfaceTheme.Rose => new SKColor(58, 23, 43, (byte)MathF.Round(55 + 45 * blur01)),
                SurfaceTheme.Lavender => new SKColor(39, 29, 64, (byte)MathF.Round(55 + 45 * blur01)),
                SurfaceTheme.Peach => new SKColor(58, 34, 28, (byte)MathF.Round(55 + 45 * blur01)),
                SurfaceTheme.Sakura => new SKColor(44, 21, 34, (byte)MathF.Round(55 + 45 * blur01)),
                _ => new SKColor(12, 16, 24, (byte)MathF.Round(72 + 38 * blur01))
            };
        }

        private bool EnsureCaptureBuffer(IntPtr screenDc, int w, int h)
        {
            if (_capDc != IntPtr.Zero && _capBmp != IntPtr.Zero && _capBits != IntPtr.Zero && _capBufW == w && _capBufH == h)
                return true;

            ReleaseCaptureBuffer();
            _capDc = Win32Layered.CreateCompatibleDC(screenDc);
            if (_capDc == IntPtr.Zero) return false;

            var bmi = new Win32Layered.BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf<Win32Layered.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;

            _capBmp = Win32Layered.CreateDIBSection(screenDc, ref bmi, 0, out _capBits, IntPtr.Zero, 0);
            if (_capBmp == IntPtr.Zero || _capBits == IntPtr.Zero)
            {
                ReleaseCaptureBuffer();
                return false;
            }
            _capOldBmp = Win32Layered.SelectObject(_capDc, _capBmp);
            Win32Layered.SetStretchBltMode(_capDc, 4); // HALFTONE (smooth, zero pixelation!)
            _capBufW = w;
            _capBufH = h;
            return true;
        }

        private SKSurface EnsureBlurSurface(SKImageInfo info)
        {
            if (_blurSurface != null && _blurSurfW == info.Width && _blurSurfH == info.Height)
                return _blurSurface;

            _blurSurface?.Dispose();
            _blurSurface = null;
            _blurSurfW = 0;
            _blurSurfH = 0;
            try
            {
                _blurSurface = SKSurface.Create(info);
            }
            catch
            {
                return null;
            }
            if (_blurSurface != null)
            {
                _blurSurfW = info.Width;
                _blurSurfH = info.Height;
            }
            return _blurSurface;
        }

        private bool EnsureWorkerCaptureBuffer(IntPtr screenDc, int w, int h)
        {
            if (_workerCapDc != IntPtr.Zero && _workerCapBmp != IntPtr.Zero && _workerCapBits != IntPtr.Zero && _workerCapW == w && _workerCapH == h)
                return true;

            ReleaseWorkerCaptureBuffer();
            _workerCapDc = Win32Layered.CreateCompatibleDC(screenDc);
            if (_workerCapDc == IntPtr.Zero) return false;

            var bmi = new Win32Layered.BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf<Win32Layered.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;

            _workerCapBmp = Win32Layered.CreateDIBSection(screenDc, ref bmi, 0, out _workerCapBits, IntPtr.Zero, 0);
            if (_workerCapBmp == IntPtr.Zero || _workerCapBits == IntPtr.Zero)
            {
                ReleaseWorkerCaptureBuffer();
                return false;
            }
            _workerCapOldBmp = Win32Layered.SelectObject(_workerCapDc, _workerCapBmp);
            Win32Layered.SetStretchBltMode(_workerCapDc, 4); // HALFTONE
            _workerCapW = w;
            _workerCapH = h;
            return true;
        }

        private void ReleaseWorkerCaptureBuffer()
        {
            if (_workerCapDc != IntPtr.Zero)
            {
                if (_workerCapOldBmp != IntPtr.Zero) Win32Layered.SelectObject(_workerCapDc, _workerCapOldBmp);
                if (_workerCapBmp != IntPtr.Zero) Win32Layered.DeleteObject(_workerCapBmp);
                Win32Layered.DeleteDC(_workerCapDc);
            }
            _workerCapDc = IntPtr.Zero;
            _workerCapBmp = IntPtr.Zero;
            _workerCapOldBmp = IntPtr.Zero;
            _workerCapBits = IntPtr.Zero;
            _workerCapW = 0;
            _workerCapH = 0;
        }

        private void ReleaseCaptureBuffer()
        {
            ReleaseWorkerCaptureBuffer();
            if (_capDc != IntPtr.Zero)
            {
                if (_capOldBmp != IntPtr.Zero) Win32Layered.SelectObject(_capDc, _capOldBmp);
                if (_capBmp != IntPtr.Zero) Win32Layered.DeleteObject(_capBmp);
                Win32Layered.DeleteDC(_capDc);
            }
            _capDc = IntPtr.Zero;
            _capBmp = IntPtr.Zero;
            _capOldBmp = IntPtr.Zero;
            _capBits = IntPtr.Zero;
            _capBufW = 0;
            _capBufH = 0;
        }

        private static long _wallpaperGeneration = 1;
        private long _lastWallpaperGen = -1;

        public static void InvalidateWallpaperCache()
        {
            WallpaperSyncService.NotifyWallpaperChanged();
            Interlocked.Increment(ref _wallpaperGeneration);
            NotifySceneChanged();
        }

        private unsafe void ForceCapBitsOpaqueAlpha(int pixelCount)
        {
            if (_capBits == IntPtr.Zero || pixelCount <= 0) return;
            byte* p = (byte*)_capBits;
            for (int i = 0; i < pixelCount; ++i)
                p[i * 4 + 3] = 0xFF;
        }

        private unsafe bool TryCropWallpaperToCapBits(Rectangle screenRect, int capW, int capH)
        {
            try
            {
                WallpaperSyncService.EnsureInitialized();
                Rectangle mon = Screen.FromPoint(new Point(screenRect.Left + screenRect.Width / 2, Math.Max(0, screenRect.Top + screenRect.Height / 2))).Bounds;
                var snap = WallpaperSyncService.GetSnapshotNonBlocking(mon);
                if (snap == null || snap.BgraOpaque == null || snap.Width <= 0 || snap.Height <= 0 || _capBits == IntPtr.Zero)
                    return false;

                int sw = snap.Width;
                int sh = snap.Height;
                float scaleX = (float)sw / Math.Max(1, mon.Width);
                float scaleY = (float)sh / Math.Max(1, mon.Height);
                float relX = Math.Clamp((screenRect.Left - mon.Left) * scaleX, 0.0f, Math.Max(0.0f, sw - 1.0f));
                float relY = Math.Clamp((screenRect.Top - mon.Top) * scaleY, 0.0f, Math.Max(0.0f, sh - 1.0f));
                float relW = Math.Clamp(screenRect.Width * scaleX, 1.0f, Math.Max(1.0f, sw - relX));
                float relH = Math.Clamp(screenRect.Height * scaleY, 1.0f, Math.Max(1.0f, sh - relY));

                int srcStride = sw * 4;
                byte* dst = (byte*)_capBits;
                fixed (byte* srcBase = snap.BgraOpaque)
                {
                    float stepX = relW / Math.Max(1, capW);
                    float stepY = relH / Math.Max(1, capH);
                    for (int y = 0; y < capH; ++y)
                    {
                        float fy = Math.Clamp(relY + (y + 0.5f) * stepY - 0.5f, 0.0f, sh - 1.001f);
                        int y0 = (int)fy;
                        int y1 = Math.Min(sh - 1, y0 + 1);
                        int wy = (int)((fy - y0) * 256.0f);
                        int wyInv = 256 - wy;
                        byte* row0 = srcBase + y0 * srcStride;
                        byte* row1 = srcBase + y1 * srcStride;
                        byte* dRow = dst + y * capW * 4;

                        for (int x = 0; x < capW; ++x)
                        {
                            float fx = Math.Clamp(relX + (x + 0.5f) * stepX - 0.5f, 0.0f, sw - 1.001f);
                            int x0 = (int)fx;
                            int x1 = Math.Min(sw - 1, x0 + 1);
                            int wx = (int)((fx - x0) * 256.0f);
                            int wxInv = 256 - wx;

                            byte* p00 = row0 + x0 * 4;
                            byte* p10 = row0 + x1 * 4;
                            byte* p01 = row1 + x0 * 4;
                            byte* p11 = row1 + x1 * 4;

                            int w00 = (wxInv * wyInv) >> 8;
                            int w10 = (wx * wyInv) >> 8;
                            int w01 = (wxInv * wy) >> 8;
                            int w11 = Math.Max(0, 256 - w00 - w10 - w01);

                            dRow[x * 4 + 0] = (byte)((p00[0] * w00 + p10[0] * w10 + p01[0] * w01 + p11[0] * w11) >> 8);
                            dRow[x * 4 + 1] = (byte)((p00[1] * w00 + p10[1] * w10 + p01[1] * w01 + p11[1] * w11) >> 8);
                            dRow[x * 4 + 2] = (byte)((p00[2] * w00 + p10[2] * w10 + p01[2] * w01 + p11[2] * w11) >> 8);
                            dRow[x * 4 + 3] = 0xFF;
                        }
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private unsafe void BlendAmbientEdgeToCapBits(AmbientEdgeSnapshot amb, int capW, int capH, float blendRatio = 0.30f)
        {
            if (amb == null || amb.Bgra == null || amb.W <= 0 || amb.H <= 0 || _capBits == IntPtr.Zero)
                return;
            int mix = Math.Clamp((int)(blendRatio * 256.0f), 0, 256);
            int inv = 256 - mix;
            byte* dst = (byte*)_capBits;
            fixed (byte* src = amb.Bgra)
            {
                for (int y = 0; y < capH; ++y)
                {
                    int ay = Math.Clamp(y * amb.H / Math.Max(1, capH), 0, amb.H - 1);
                    byte* dRow = dst + y * capW * 4;
                    byte* sRow = src + ay * amb.W * 4;
                    for (int x = 0; x < capW; ++x)
                    {
                        int ax = Math.Clamp(x * amb.W / Math.Max(1, capW), 0, amb.W - 1);
                        byte* sp = sRow + ax * 4;
                        byte* dp = dRow + x * 4;
                        dp[0] = (byte)((dp[0] * inv + sp[0] * mix) >> 8);
                        dp[1] = (byte)((dp[1] * inv + sp[1] * mix) >> 8);
                        dp[2] = (byte)((dp[2] * inv + sp[2] * mix) >> 8);
                        dp[3] = 0xFF;
                    }
                }
            }
        }

        private void FillAmbientFallbackToCapBits(int capW, int capH, bool isCandy)
        {
            if (_capDc == IntPtr.Zero) return;
            using var g = Graphics.FromHdc(_capDc);
            using var br = new LinearGradientBrush(
                new Rectangle(0, 0, Math.Max(1, capW), Math.Max(1, capH)),
                isCandy ? Color.FromArgb(255, 68, 28, 62) : Color.FromArgb(255, 10, 12, 18),
                isCandy ? Color.FromArgb(255, 36, 20, 56) : Color.FromArgb(255, 4, 5, 9),
                LinearGradientMode.ForwardDiagonal);
            g.FillRectangle(br, 0, 0, capW, capH);
            ForceCapBitsOpaqueAlpha(capW * capH);
        }

        private void KickAsyncScreenReadback(Rectangle targetRect, int capW, int capH)
        {
            if (Interlocked.CompareExchange(ref _screenInFlight, 1, 0) != 0)
                return;

            Task.Run(() =>
            {
                IntPtr screenDc = IntPtr.Zero;
                try
                {
                    screenDc = Win32Layered.GetDC(IntPtr.Zero);
                    if (screenDc == IntPtr.Zero) return;
                    if (!EnsureWorkerCaptureBuffer(screenDc, capW, capH)) return;
                    bool ok = Win32Layered.StretchBlt(
                        _workerCapDc, 0, 0, capW, capH,
                        screenDc, targetRect.Left, targetRect.Top, targetRect.Width, targetRect.Height,
                        0x00CC0020);
                    if (!ok) return;

                    int byteCount = capW * capH * 4;
                    var buf = new byte[byteCount];
                    Marshal.Copy(_workerCapBits, buf, 0, byteCount);
                    for (int i = 3; i < byteCount; i += 4)
                        buf[i] = 0xFF;

                    Volatile.Write(ref _screenSnap, new ScreenCaptureSnapshot
                    {
                        Bgra = buf,
                        W = capW,
                        H = capH,
                        TargetRect = targetRect,
                        CapturedMs = Environment.TickCount64
                    });
                    Interlocked.Increment(ref _asyncBackdropVersion);
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                    try { OpenPixel.UI.AuxiliaryWindows.RequestTaskbarGlassWake(); } catch { }
                }
                catch { }
                finally
                {
                    if (screenDc != IntPtr.Zero) Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
                    Volatile.Write(ref _screenInFlight, 0);
                }
            });
        }

        private void KickAsyncEdgeAmbientSample(Rectangle targetRect, Rectangle mon, bool isTopAnchor)
        {
            if (Interlocked.CompareExchange(ref _ambientInFlight, 1, 0) != 0)
                return;

            Task.Run(() =>
            {
                IntPtr screenDc = IntPtr.Zero;
                const int aw = 16;
                const int ah = 4;
                try
                {
                    int sampleX = Math.Clamp(targetRect.Left + targetRect.Width / 4, mon.Left, Math.Max(mon.Left, mon.Right - 64));
                    int sampleW = Math.Clamp(Math.Max(64, targetRect.Width / 2), 64, Math.Max(64, mon.Right - sampleX));
                    int sampleY = isTopAnchor
                        ? Math.Clamp(targetRect.Bottom + 8, mon.Top, Math.Max(mon.Top, mon.Bottom - 8))
                        : Math.Clamp(targetRect.Top - 12, mon.Top, Math.Max(mon.Top, mon.Bottom - 8));

                    screenDc = Win32Layered.GetDC(IntPtr.Zero);
                    if (screenDc == IntPtr.Zero) return;
                    if (!EnsureWorkerCaptureBuffer(screenDc, aw, ah)) return;
                    bool ok = Win32Layered.StretchBlt(
                        _workerCapDc, 0, 0, aw, ah,
                        screenDc, sampleX, sampleY, sampleW, 4,
                        0x00CC0020);
                    if (!ok) return;

                    int byteCount = aw * ah * 4;
                    var buf = new byte[byteCount];
                    Marshal.Copy(_workerCapBits, buf, 0, byteCount);
                    for (int i = 3; i < byteCount; i += 4)
                        buf[i] = 0xFF;

                    Volatile.Write(ref _ambientSnap, new AmbientEdgeSnapshot
                    {
                        Bgra = buf,
                        W = aw,
                        H = ah,
                        MonitorBounds = mon,
                        IsTopAnchor = isTopAnchor,
                        CapturedMs = Environment.TickCount64
                    });
                    Interlocked.Increment(ref _asyncBackdropVersion);
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                    try { OpenPixel.UI.AuxiliaryWindows.RequestTaskbarGlassWake(); } catch { }
                }
                catch { }
                finally
                {
                    if (screenDc != IntPtr.Zero) Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
                    Volatile.Write(ref _ambientInFlight, 0);
                }
            });
        }

        private bool CaptureBackdropLockFree(
            Rectangle screenRect, int capW, int capH, bool isCandy, bool excludeFromCapture,
            out ulong inputHash)
        {
            inputHash = 0;
            if (_capBits == IntPtr.Zero) return false;
            long now = Environment.TickCount64;
            bool sceneChanged = SceneEpoch != _renderedSceneEpoch;
            Rectangle mon = Screen.FromPoint(new Point(screenRect.Left + screenRect.Width / 2, Math.Max(0, screenRect.Top + screenRect.Height / 2))).Bounds;

            if (excludeFromCapture)
            {
                // Path A (HideFromScreenshots / WDA_EXCLUDEFROMCAPTURE ON):
                // Read most recent background DWM-excluded screen readback without ever blocking UI thread.
                ScreenCaptureSnapshot cur = Volatile.Read(ref _screenSnap);
                bool validSnap = cur != null && cur.Bgra != null && cur.TargetRect == screenRect && cur.W == capW && cur.H == capH;
                if (validSnap)
                {
                    Marshal.Copy(cur.Bgra, 0, _capBits, capW * capH * 4);
                    ForceCapBitsOpaqueAlpha(capW * capH);
                }
                else
                {
                    if (!TryCropWallpaperToCapBits(screenRect, capW, capH))
                        FillAmbientFallbackToCapBits(capW, capH, isCandy);
                }

                if (!validSnap || sceneChanged || (now - cur.CapturedMs) >= 140)
                    KickAsyncScreenReadback(screenRect, capW, capH);
            }
            else
            {
                // Path B (HideFromScreenshots / WDA_NONE):
                // Never capture our own rect: render live synced desktop wallpaper + soft 16x4 edge ambient sample strictly outside bounds.
                if (!TryCropWallpaperToCapBits(screenRect, capW, capH))
                    FillAmbientFallbackToCapBits(capW, capH, isCandy);

                bool isTopAnchor = screenRect.Top <= mon.Top + mon.Height / 2;
                AmbientEdgeSnapshot amb = Volatile.Read(ref _ambientSnap);
                if (amb != null && amb.MonitorBounds == mon && amb.IsTopAnchor == isTopAnchor)
                    BlendAmbientEdgeToCapBits(amb, capW, capH, 0.30f);

                if (amb == null || amb.MonitorBounds != mon || amb.IsTopAnchor != isTopAnchor || sceneChanged || (now - amb.CapturedMs) >= 200)
                    KickAsyncEdgeAmbientSample(screenRect, mon, isTopAnchor);
            }

            ForceCapBitsOpaqueAlpha(capW * capH);
            inputHash = ComputeCapHashAndLuminance(capW, capH);
            return true;
        }

        private ulong ComputeCapHashAndLuminance(int capW, int capH)
        {
            if (RustNativeBridge.TrySampleHashAndLuminance(_capBits, capW, capH, out ulong rustHash, out float rustLum))
            {
                LastAverageLuminance = rustLum;
                return rustHash;
            }

            int totalPixels = capW * capH;
            int step = Math.Max(1, totalPixels / 48);

            ulong hash = 14695981039346656037UL;
            double lumSum = 0.0;
            double lumMax = 0.0;
            int lumCount = 0;
            for (int i = 0; i < totalPixels; i += step)
            {
                uint px = unchecked((uint)Marshal.ReadInt32(_capBits, i * 4));
                hash ^= px;
                hash *= 1099511628211UL;
                double b = px & 0xFFu;
                double g = (px >> 8) & 0xFFu;
                double r = (px >> 16) & 0xFFu;
                double lum = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
                lumSum += lum;
                if (lum > lumMax) lumMax = lum;
                lumCount++;
            }
            if (lumCount > 0)
            {
                double meanLum = lumSum / lumCount;
                LastAverageLuminance = Math.Clamp((float)(meanLum * 0.70 + lumMax * 0.30), 0.0f, 1.0f);
            }
            return hash;
        }

        // Pure frosted blur backdrop (for Settings window: NO LiquidGlass refraction or edge glow)
        private bool RenderBatterySmokedGlass(
            Graphics targetGraphics, float dipX, float dipY, float dipW, float dipH, SurfaceTheme surfaceTheme, Color? customTint = null)
        {
            try
            {
                var rect = new RectangleF(dipX, dipY, dipW, dipH);
                Color topCol;
                Color botCol;
                if (customTint.HasValue)
                {
                    Color t = customTint.Value;
                    topCol = Color.FromArgb(Math.Clamp((int)t.A, 160, 238), t.R, t.G, t.B);
                    botCol = Color.FromArgb(Math.Clamp((int)t.A + 16, 175, 245),
                        Math.Max(0, t.R - 6), Math.Max(0, t.G - 6), Math.Max(0, t.B - 4));
                    LastAverageLuminance = (0.2126f * t.R + 0.7152f * t.G + 0.0722f * t.B) / 255.0f;
                }
                else if (surfaceTheme == SurfaceTheme.CandyGlass)
                {
                    topCol = Color.FromArgb(228, 48, 20, 50);
                    botCol = Color.FromArgb(240, 24, 10, 30);
                    LastAverageLuminance = 0.14f;
                }
                else if (surfaceTheme == SurfaceTheme.PureWhite)
                {
                    topCol = Color.FromArgb(230, 244, 246, 250);
                    botCol = Color.FromArgb(240, 226, 230, 238);
                    LastAverageLuminance = 0.85f;
                }
                else
                {
                    topCol = Color.FromArgb(226, 24, 26, 34);
                    botCol = Color.FromArgb(240, 12, 13, 18);
                    LastAverageLuminance = 0.12f;
                }

                using (var br = new LinearGradientBrush(rect, topCol, botCol, LinearGradientMode.Vertical))
                    targetGraphics.FillRectangle(br, rect);

                float sheenH = MathF.Max(2.0f, dipH * 0.42f);
                var sheenRect = new RectangleF(dipX, dipY, dipW, sheenH);
                using (var sb = new LinearGradientBrush(
                    sheenRect,
                    Color.FromArgb(surfaceTheme == SurfaceTheme.PureWhite ? 42 : 22, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    LinearGradientMode.Vertical))
                {
                    targetGraphics.FillRectangle(sb, sheenRect);
                }
                LastVariance = 0.15;
                LastOutputHash = 0xBA77E41UL;
                return true;
            }
            catch { return false; }
        }

        public bool RenderBlurOnly(
            Graphics targetGraphics,
            Rectangle screenRect,
            float dipX, float dipY, float dipW, float dipH,
            float blurRadiusPx, Color tintOverlay)
        {
            if (targetGraphics == null || dipW <= 4.0f || dipH <= 4.0f) return false;
            if (screenRect.Width <= 8 || screenRect.Height <= 8 || screenRect.Width > 4096 || screenRect.Height > 4096)
                return false;

            if (PowerAndDisplayProfile.IsBatterySaverActiveForEffects(GlobalAppState.Instance))
                return RenderBatterySmokedGlass(targetGraphics, dipX, dipY, dipW, dipH, SurfaceTheme.LiquidGlass, tintOverlay);

            if (GlobalAppState.Instance?.Settings?.LiveBehindWindowBlur != true)
                return RenderZeroCaptureTranslucentGlass(targetGraphics, screenRect, dipX, dipY, dipW, dipH, blurRadiusPx, SurfaceTheme.LiquidGlass, tintOverlay);

            try
            {
                float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
                // Quarter-resolution (0.25x) pre-baked off-thread blur: 16x fewer pixels with identical smooth frost.
                int capW = Math.Clamp((int)MathF.Round(screenRect.Width * 0.25f), 24, 540);
                int capH = Math.Clamp((int)MathF.Round(screenRect.Height * 0.25f), 16, 320);
                bool isPinkTint = tintOverlay.R > tintOverlay.G + 14;
                int tintKey = tintOverlay.ToArgb();

                Bitmap readyAsyncOut = Interlocked.Exchange(ref _readyAsyncBlurOut, null);
                if (readyAsyncOut != null)
                {
                    _outputBitmap?.Dispose();
                    _outputBitmap = readyAsyncOut;
                }

                long now = Environment.TickCount64;
                if (FreezeBackdropCapture)
                {
                    if (_outputBitmap != null && screenRect == _lastScreenRect)
                    {
                        DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                        return true;
                    }
                    return false;
                }

                int curBackdropVer = Volatile.Read(ref _asyncBackdropVersion);
                long curSceneEpoch = SceneEpoch;
                long curWpGen = WallpaperSyncService.CurrentGeneration;
                bool sceneChanged = curSceneEpoch != _renderedSceneEpoch || curWpGen != _lastWallpaperGen;
                bool moved = screenRect != _lastScreenRect;
                long reuseMs = 1200;
                if (!moved &&
                    !sceneChanged &&
                    _outputBitmap != null &&
                    curBackdropVer == _lastRenderedBackdropVersion &&
                    tintKey == _lastTintKey &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    _lastRadius < 0.0f &&
                    now - _lastRecomputeMs < reuseMs)
                {
                    DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                    return true;
                }
                _lastRenderedBackdropVersion = curBackdropVer;
                if (sceneChanged) _lastHash = 0;

                bool excludeFromCapture = OpenPixel.Services.WindowsSystemHooks.ShouldExcludeFromCapture(OpenPixel.Core.GlobalAppState.Instance);
                IntPtr screenDcInit = Win32Layered.GetDC(IntPtr.Zero);
                if (screenDcInit == IntPtr.Zero) return false;
                try
                {
                    if (!EnsureCaptureBuffer(screenDcInit, capW, capH)) return false;
                }
                finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDcInit); }

                if (!CaptureBackdropLockFree(screenRect, capW, capH, isPinkTint, excludeFromCapture, out ulong hash))
                    return false;

                bool cacheHit = (hash == _lastHash &&
                                 capW == _lastW &&
                                 capH == _lastH &&
                                 curWpGen == _lastWallpaperGen &&
                                 MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                                 tintKey == _lastTintKey &&
                                 _lastRadius < 0.0f &&
                                 _outputBitmap != null);

                if (!cacheHit)
                {
                    _lastHash = hash;
                    _lastW = capW;
                    _lastH = capH;
                    _lastBlur = safeBlur;
                    _lastRadius = -1.0f;
                    _lastScreenRect = screenRect;
                    _lastTintKey = tintKey;
                    _lastRecomputeMs = now;
                    _renderedSceneEpoch = curSceneEpoch;
                    _lastWallpaperGen = curWpGen;

                    float sigma = safeBlur <= 0.25f ? 0.0f : Math.Clamp((safeBlur / 40.0f) * 10.5f, 0.35f, 10.5f);
                    if (_outputBitmap != null && _outputBitmap.Width == capW && _outputBitmap.Height == capH)
                    {
                        KickAsyncBlurOnlyBake(capW, capH, sigma, tintOverlay);
                    }
                    else
                    {
                        if (_outputBitmap == null || _outputBitmap.Width != capW || _outputBitmap.Height != capH)
                        {
                            _outputBitmap?.Dispose();
                            _outputBitmap = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
                        }
                        BakeBlurOnlyToBitmap(_capBits, _outputBitmap, capW, capH, sigma, tintOverlay, isUiThread: true);
                    }
                }

                DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                return true;
            }
            catch (Exception ex)
            {
                LastRenderError = ex.ToString();
                return false;
            }
        }

        private void DrawZoneSlice(Graphics targetGraphics, Rectangle screenRect, float dipX, float dipY, float dipW, float dipH)
        {
            if (_zoneBitmap == null || _zoneRect.Width <= 0 || _zoneRect.Height <= 0) return;
            float sx = (float)_zoneBitmap.Width / _zoneRect.Width;
            float sy = (float)_zoneBitmap.Height / _zoneRect.Height;
            float srcX = Math.Clamp((screenRect.Left - _zoneRect.Left) * sx, 0.0f, Math.Max(0.0f, _zoneBitmap.Width - 1.0f));
            float srcY = Math.Clamp((screenRect.Top - _zoneRect.Top) * sy, 0.0f, Math.Max(0.0f, _zoneBitmap.Height - 1.0f));
            float srcW = Math.Clamp(screenRect.Width * sx, 1.0f, _zoneBitmap.Width - srcX);
            float srcH = Math.Clamp(screenRect.Height * sy, 1.0f, _zoneBitmap.Height - srcY);
            var prevInterp = targetGraphics.InterpolationMode;
            var prevOffset = targetGraphics.PixelOffsetMode;
            targetGraphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            targetGraphics.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                targetGraphics.DrawImage(
                    _zoneBitmap,
                    new RectangleF(dipX, dipY, dipW, dipH),
                    new RectangleF(srcX, srcY, srcW, srcH),
                    GraphicsUnit.Pixel);
            }
            finally
            {
                targetGraphics.InterpolationMode = prevInterp;
                targetGraphics.PixelOffsetMode = prevOffset;
            }
        }

        public bool Render(
            Graphics targetGraphics,
            Rectangle screenRect,
            float dipX, float dipY, float dipW, float dipH,
            float blurRadiusPx, SurfaceTheme surfaceTheme,
            float cornerRadiusPx = -1.0f,
            float topNotchFlarePx = 0.0f,
            float cornerSheen = 1.0f,
            float reuseWithoutCaptureMs = 0.0f,
            float minRefreshIntervalMs = 0.0f)
        {
            if (targetGraphics == null || dipW <= 4.0f || dipH <= 0.5f) return false;
            if (screenRect.Width <= 8 || screenRect.Height <= 2 || screenRect.Width > 4096 || screenRect.Height > 4096)
                return false;

            if (PowerAndDisplayProfile.IsBatterySaverActiveForEffects(GlobalAppState.Instance))
                return RenderBatterySmokedGlass(targetGraphics, dipX, dipY, dipW, dipH, surfaceTheme);

            if (GlobalAppState.Instance?.Settings?.LiveBehindWindowBlur != true)
                return RenderZeroCaptureTranslucentGlass(targetGraphics, screenRect, dipX, dipY, dipW, dipH, blurRadiusPx, surfaceTheme);

            try
            {
                // Consume any off-thread baked 0.25x zone bitmap in O(1)
                BakedGlassResult readyAsync = Interlocked.Exchange(ref _readyAsyncZone, null);
                if (readyAsync != null)
                {
                    if (readyAsync.Bitmap != null)
                    {
                        _zoneBitmap?.Dispose();
                        _zoneBitmap = readyAsync.Bitmap;
                        _zoneRect = readyAsync.ZoneRect;
                        LastVariance = readyAsync.Variance;
                        LastBackdropAlphaSample = readyAsync.AlphaSample;
                        LastOutputHash = readyAsync.OutputHash;
                        LastAverageLuminance = readyAsync.AverageLuminance;
                    }
                    else
                    {
                        readyAsync.Bitmap?.Dispose();
                    }
                }

                float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
                long now = Environment.TickCount64;

                bool zoneCovers = _zoneBitmap != null &&
                                  _zoneRect.Left <= screenRect.Left &&
                                  _zoneRect.Top <= screenRect.Top &&
                                  _zoneRect.Right >= screenRect.Right &&
                                  _zoneRect.Bottom >= screenRect.Bottom;

                if (FreezeBackdropCapture)
                {
                    if (zoneCovers)
                    {
                        DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH);
                        return true;
                    }
                    return false;
                }

                float refreshMs = minRefreshIntervalMs > 0.0f
                    ? Math.Clamp(minRefreshIntervalMs, 16.0f, 2000.0f)
                    : 140.0f;
                float windowMs = MathF.Max(refreshMs, reuseWithoutCaptureMs);

                // Zero-CPU fast path during active 60-360Hz springs: reuse pre-baked zone directly (< 0.3ms UI cost)
                int curBackdropVer = Volatile.Read(ref _asyncBackdropVersion);
                long curSceneEpoch = SceneEpoch;
                long curWpGen = WallpaperSyncService.CurrentGeneration;
                bool sceneChanged = curSceneEpoch != _renderedSceneEpoch || curWpGen != _lastWallpaperGen;
                bool animatingSkipRecapture = !sceneChanged && reuseWithoutCaptureMs >= 400.0f && zoneCovers;
                if (zoneCovers &&
                    (animatingSkipRecapture ||
                     (!sceneChanged &&
                      curBackdropVer == _lastRenderedBackdropVersion &&
                      now - _lastRecomputeMs < windowMs)) &&
                    surfaceTheme == _lastTheme &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    MathF.Abs(cornerSheen - _lastSheen) < 0.01f)
                {
                    DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH);
                    return true;
                }
                _lastRenderedBackdropVersion = curBackdropVer;
                if (sceneChanged) _lastHash = 0;

                int rawCenterX = screenRect.Left + screenRect.Width / 2;
                Rectangle mon = Screen.FromPoint(new Point(rawCenterX, Math.Max(0, screenRect.Top))).Bounds;
                int monCenterX = mon.Left + mon.Width / 2;
                int centerX = Math.Abs(rawCenterX - monCenterX) <= 64 ? monCenterX : rawCenterX;
                bool isBottomBar = screenRect.Top > mon.Top + 120 && screenRect.Height <= 140;
                int zoneW = Math.Clamp(Math.Max(screenRect.Width + 64, isBottomBar ? screenRect.Width + 16 : 860), 64, 1920);
                int zoneH = isBottomBar
                    ? Math.Clamp(screenRect.Height + 16, 24, 180)
                    : Math.Clamp(Math.Max(screenRect.Height + 64, 560), 32, 900);
                if (!isBottomBar)
                {
                    if (_zoneBitmap != null && _zoneRect.Width > zoneW) zoneW = Math.Min(_zoneRect.Width, 1920);
                    if (_zoneBitmap != null && _zoneRect.Height > zoneH) zoneH = Math.Min(_zoneRect.Height, 900);
                }
                int zx = Math.Clamp(centerX - zoneW / 2, mon.Left, Math.Max(mon.Left, mon.Right - zoneW));
                int zy = (screenRect.Top <= mon.Top + 64)
                    ? mon.Top
                    : Math.Clamp(screenRect.Top, mon.Top, Math.Max(mon.Top, mon.Bottom - zoneH));
                zoneW = Math.Min(zoneW, mon.Right - zx);
                zoneH = Math.Min(zoneH, mon.Bottom - zy);
                var targetZone = new Rectangle(zx, zy, zoneW, zoneH);

                // Quarter-resolution (0.25x) glass bake: 16x fewer pixels (~0.8ms off-thread)
                int capW = Math.Clamp((int)MathF.Round(targetZone.Width * 0.25f), 24, 540);
                int capH = Math.Clamp((int)MathF.Round(targetZone.Height * 0.25f), 12, 320);

                bool excludeFromCapture = OpenPixel.Services.WindowsSystemHooks.ShouldExcludeFromCapture(OpenPixel.Core.GlobalAppState.Instance);
                IntPtr screenDcInit = Win32Layered.GetDC(IntPtr.Zero);
                if (screenDcInit == IntPtr.Zero) return false;
                try
                {
                    if (!EnsureCaptureBuffer(screenDcInit, capW, capH)) return false;
                }
                finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDcInit); }

                if (!CaptureBackdropLockFree(targetZone, capW, capH, surfaceTheme == SurfaceTheme.CandyGlass, excludeFromCapture, out ulong hash))
                {
                    if (_zoneBitmap != null)
                    {
                        DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH);
                        return true;
                    }
                    return false;
                }
                hash ^= (ulong)((int)surfaceTheme + 1) * 0x9E3779B97F4A7C15UL;

                bool cacheHit = (hash == _lastHash &&
                                 targetZone == _zoneRect &&
                                 curWpGen == _lastWallpaperGen &&
                                 MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                                 MathF.Abs(cornerSheen - _lastSheen) < 0.01f &&
                                 surfaceTheme == _lastTheme &&
                                 _zoneBitmap != null);

                if (!cacheHit)
                {
                    _lastHash = hash;
                    _lastW = capW;
                    _lastH = capH;
                    _lastBlur = safeBlur;
                    _lastRadius = Math.Max(0.0f, cornerRadiusPx);
                    _lastFlare = topNotchFlarePx;
                    _lastSheen = cornerSheen;
                    _lastScreenRect = screenRect;
                    _lastDipW = dipW;
                    _lastDipH = dipH;
                    _lastTheme = surfaceTheme;
                    _lastTintKey = 0;
                    _lastRecomputeMs = now;
                    _renderedSceneEpoch = curSceneEpoch;
                    _lastWallpaperGen = curWpGen;

                    float sigma = safeBlur <= 0.25f ? 0.0f : Math.Clamp((safeBlur / 40.0f) * 10.5f, 0.35f, 10.5f);
                    if (_zoneBitmap != null && zoneCovers)
                    {
                        // Never stall the UI thread on Gaussian blur / SkSL while we have a valid backdrop!
                        KickAsyncZoneBake(targetZone, capW, capH, sigma, safeBlur, surfaceTheme, cornerSheen, isBottomBar);
                    }
                    else
                    {
                        long lensStart = Stopwatch.GetTimestamp();
                        var baked = BakeZoneCore(_capBits, targetZone, capW, capH, sigma, safeBlur, surfaceTheme, cornerSheen, isBottomBar, useWorkerState: false);
                        LensComputeMs += Stopwatch.GetElapsedTime(lensStart).TotalMilliseconds;
                        ++LensComputeCount;
                        if (baked != null && baked.Bitmap != null)
                        {
                            _zoneBitmap?.Dispose();
                            _zoneBitmap = baked.Bitmap;
                            _zoneRect = baked.ZoneRect;
                            LastVariance = baked.Variance;
                            LastBackdropAlphaSample = baked.AlphaSample;
                            LastOutputHash = baked.OutputHash;
                            LastAverageLuminance = baked.AverageLuminance;
                        }
                        else if (_zoneBitmap == null)
                        {
                            return false;
                        }
                    }
                }
                else
                {
                    _lastRecomputeMs = now;
                    _renderedSceneEpoch = curSceneEpoch;
                }

                DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH);
                return true;
            }
            catch (Exception ex)
            {
                LastRenderError = ex.ToString();
                if (_zoneBitmap != null)
                {
                    try { DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH); return true; } catch { }
                }
                return false;
            }
        }

        private void DrawOutput(Graphics targetGraphics, float dipX, float dipY, float dipW, float dipH)
        {
            if (_outputBitmap == null) return;
            var prevInterp = targetGraphics.InterpolationMode;
            // The source is already blurred, so plain bilinear is indistinguishable from
            // HighQualityBilinear but cheaper — and this draw now happens on every frame.
            targetGraphics.InterpolationMode = InterpolationMode.Bilinear;
            targetGraphics.DrawImage(_outputBitmap, new RectangleF(dipX, dipY, dipW, dipH));
            targetGraphics.InterpolationMode = prevInterp;
        }

        /// <summary>
        /// Dedicated crystal-clear optical glass renderer for desktop widgets (WorkerW layer).
        /// Samples the real desktop wallpaper directly (so floating app windows never turn
        /// desktop widgets grey) and runs curved-bezel refraction over the exact widget bounds.
        /// Leaves the notch's Render() pipeline 100% untouched.
        /// </summary>
        public bool RenderWidgetGlass(
            Graphics targetGraphics,
            Rectangle screenRect,
            float dipX, float dipY, float dipW, float dipH,
            float blurRadiusPx,
            float cornerSheen = 1.0f)
        {
            if (targetGraphics == null || dipW <= 4.0f || dipH <= 4.0f) return false;
            if (screenRect.Width <= 8 || screenRect.Height <= 8 || screenRect.Width > 4096 || screenRect.Height > 4096)
                return false;

            if (PowerAndDisplayProfile.IsBatterySaverActiveForEffects(GlobalAppState.Instance))
                return RenderBatterySmokedGlass(targetGraphics, dipX, dipY, dipW, dipH, SurfaceTheme.LiquidGlass);

            try
            {
                int capW = Math.Clamp(screenRect.Width, 32, 1024);
                int capH = Math.Clamp(screenRect.Height, 32, 1024);
                float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);

                if (FreezeBackdropCapture)
                {
                    // Same rule as the island/settings glass: a widget must never
                    // capture itself while screenshot mode has WDA_NONE applied.
                    if (_outputBitmap != null && _lastScreenRect == screenRect)
                    {
                        DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                        return true;
                    }
                    return false;
                }

                Rectangle mon = Screen.FromPoint(new Point(screenRect.Left + screenRect.Width / 2, Math.Max(0, screenRect.Top + screenRect.Height / 2))).Bounds;
                WallpaperSyncService.EnsureInitialized();
                var wpSnap = WallpaperSyncService.GetSnapshotNonBlocking(mon);
                long wpGen = wpSnap?.Generation ?? 0;
                long nowWidgetMs = Environment.TickCount64;
                if (_outputBitmap != null &&
                    _lastWallpaperGen == wpGen &&
                    _lastScreenRect == screenRect &&
                    _lastW == capW && _lastH == capH &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    _lastTheme == SurfaceTheme.LiquidGlass)
                {
                    DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                    return true;
                }

                IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return false;
                bool captured;
                try
                {
                    if (!EnsureCaptureBuffer(screenDc, capW, capH)) return false;
                    captured = TryCropWallpaperToCapBits(screenRect, capW, capH);
                    if (!captured)
                    {
                        FillAmbientFallbackToCapBits(capW, capH, false);
                        captured = true;
                    }
                    ForceCapBitsOpaqueAlpha(capW * capH);
                }
                finally
                {
                    Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
                }

                if (!captured) return false;

                _lastScreenRect = screenRect;
                _lastW = capW;
                _lastH = capH;
                _lastBlur = safeBlur;
                _lastTheme = SurfaceTheme.LiquidGlass;
                _lastWallpaperGen = wpGen;
                _lastRecomputeMs = nowWidgetMs;

                var rawInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                var premulInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Premul);
                using SKImage rawImg = SKImage.FromPixels(rawInfo, _capBits, capW * 4);
                if (rawImg == null) return false;

                float sigma = Math.Clamp(0.5f + (safeBlur / 40.0f) * 31.5f, 0.5f, 32.0f);
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                SKImage blurImg = null;
                SKShader blurShader = null;
                try
                {
                    if (_outputBitmap == null || _outputBitmap.Width != capW || _outputBitmap.Height != capH)
                    {
                        var nextBmp = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
                        _outputBitmap?.Dispose();
                        _outputBitmap = nextBmp;
                    }

                    SKSurface blurSurf = EnsureBlurSurface(premulInfo);
                    if (blurSurf != null)
                    {
                        _blurPaint.ImageFilter = GetOrCreateBlurFilter(sigma);
                        _blurPaint.ColorFilter = GetOrCreateSatFilter();
                        blurSurf.Canvas.Clear(SKColors.Transparent);
                        blurSurf.Canvas.DrawImage(rawImg, 0, 0, sampling, _blurPaint);
                        blurSurf.Flush();
                        blurImg = blurSurf.Snapshot();
                    }

                    BitmapData bd = _outputBitmap.LockBits(new Rectangle(0, 0, capW, capH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        using var outSurface = SKSurface.Create(premulInfo, bd.Scan0, bd.Stride);
                        var canvas = outSurface.Canvas;
                        canvas.Clear(SKColors.Transparent);
                        if (blurImg != null)
                        {
                            canvas.DrawImage(blurImg, 0, 0, sampling);
                        }
                        _tintPaint.Color = GetBackdropTint(SurfaceTheme.LiquidGlass);
                        canvas.DrawRect(0, 0, capW, capH, _tintPaint);
                        canvas.Flush();
                    }
                    finally
                    {
                        _outputBitmap.UnlockBits(bd);
                    }
                }
                finally
                {
                    blurShader?.Dispose();
                    blurImg?.Dispose();
                }

                DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Releases cached capture/blur/output buffers while a window is hidden.
        /// They are lazily recreated on the next Render call with zero visual change.
        /// </summary>
        public void TrimIdleMemory()
        {
            // Keep pre-baked 0.25x _zoneBitmap & _outputBitmap (~100KB) across idle so frame 1 of
            // hover/open is instant (<0.5ms) with zero synchronous re-blur hitch. Release raw capture memory.
            ReleaseCaptureBuffer();
            _blurSurface?.Dispose();
            _blurSurface = null;
            _blurSurfW = 0;
            _blurSurfH = 0;
            Volatile.Write(ref _screenSnap, null);
            Volatile.Write(ref _ambientSnap, null);
        }

        public void Dispose()
        {
            ReleaseCaptureBuffer();
            _blurSurface?.Dispose();
            _blurSurface = null;
            _blurSurfW = 0;
            _blurSurfH = 0;
            _blurPaint.Dispose();
            _compositePaint.Dispose();
            _tintPaint.Dispose();
            _cachedBlurFilter?.Dispose();
            _cachedBlurFilter = null;
            _cachedGlassSatFilter?.Dispose();
            _cachedGlassSatFilter = null;

            _asyncZoneBlurSurf?.Dispose();
            _asyncBlurFilter?.Dispose();
            _asyncBlurPaint.Dispose();
            _asyncCompositePaint.Dispose();
            _asyncTintPaint.Dispose();

            _asyncBlurOnlySurf?.Dispose();
            _asyncBlurOnlyFilter?.Dispose();
            _asyncBlurOnlyPaint.Dispose();
            _asyncBlurOnlyCompPaint.Dispose();
            _asyncBlurOnlyTintPaint.Dispose();

            Interlocked.Exchange(ref _readyAsyncZone, null)?.Bitmap?.Dispose();
            Interlocked.Exchange(ref _readyAsyncBlurOut, null)?.Dispose();

            _outputBitmap?.Dispose();
            _outputBitmap = null;
            _zoneBitmap?.Dispose();
            _zoneBitmap = null;
            _cachedWpImgAttrs?.Dispose();
            _cachedWpImgAttrs = null;
            _cachedWpAlphaKey = -1;
            Volatile.Write(ref _screenSnap, null);
            Volatile.Write(ref _ambientSnap, null);
        }

        private unsafe void KickAsyncBlurOnlyBake(int capW, int capH, float sigma, Color tintOverlay)
        {
            if (_capBits == IntPtr.Zero || Interlocked.CompareExchange(ref _blurBakeInFlight, 1, 0) != 0)
                return;
            int bytes = capW * capH * 4;
            byte[] raw = new byte[bytes];
            Marshal.Copy(_capBits, raw, 0, bytes);
            Task.Run(() =>
            {
                try
                {
                    var bmp = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
                    fixed (byte* p = raw)
                    {
                        if (!BakeBlurOnlyToBitmap((IntPtr)p, bmp, capW, capH, sigma, tintOverlay, isUiThread: false))
                        {
                            bmp.Dispose();
                            return;
                        }
                    }
                    Interlocked.Exchange(ref _readyAsyncBlurOut, bmp)?.Dispose();
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                }
                catch { }
                finally
                {
                    Volatile.Write(ref _blurBakeInFlight, 0);
                }
            });
        }

        private bool BakeBlurOnlyToBitmap(IntPtr srcBits, Bitmap dstBmp, int capW, int capH, float sigma, Color tintOverlay, bool isUiThread)
        {
            if (srcBits == IntPtr.Zero || dstBmp == null) return false;
            BitmapData bd = dstBmp.LockBits(new Rectangle(0, 0, capW, capH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                if (sigma <= 0.25f || bd.Stride != capW * 4 || !RustNativeBridge.TryGlassBlurAndTint(srcBits, bd.Scan0, capW, capH, sigma, tintOverlay))
                {
                    var rawInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    var outInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using SKImage rawImg = SKImage.FromPixels(rawInfo, srcBits, capW * 4);
                    if (rawImg == null) return false;

                    using SKSurface outSurf = SKSurface.Create(outInfo, bd.Scan0, bd.Stride);
                    if (outSurf == null) return false;
                    outSurf.Canvas.Clear(SKColors.Black);
                    if (sigma > 0.25f)
                    {
                        SKSurface blurSurf = EnsureRoleBlurSurface(outInfo, isUiThread ? 0 : 2);
                        if (blurSurf == null) return false;
                        blurSurf.Canvas.Clear(SKColors.Transparent);
                        SKPaint bp = isUiThread ? _blurPaint : _asyncBlurOnlyPaint;
                        bp.ImageFilter = GetRoleBlurFilter(sigma, isUiThread ? 0 : 2);
                        bp.ColorFilter = null;
                        blurSurf.Canvas.DrawImage(rawImg, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), bp);
                        blurSurf.Flush();
                        using SKImage blurred = blurSurf.Snapshot();
                        outSurf.Canvas.DrawImage(blurred, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), isUiThread ? _compositePaint : _asyncBlurOnlyCompPaint);
                    }
                    else
                    {
                        outSurf.Canvas.DrawImage(rawImg, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), isUiThread ? _compositePaint : _asyncBlurOnlyCompPaint);
                    }
                    SKPaint tp = isUiThread ? _tintPaint : _asyncBlurOnlyTintPaint;
                    tp.Color = new SKColor(tintOverlay.R, tintOverlay.G, tintOverlay.B, tintOverlay.A);
                    outSurf.Canvas.DrawRect(0, 0, capW, capH, tp);
                    outSurf.Flush();
                }
                return true;
            }
            finally
            {
                dstBmp.UnlockBits(bd);
            }
        }

        private unsafe void KickAsyncZoneBake(
            Rectangle targetZone, int capW, int capH, float sigma, float safeBlur,
            SurfaceTheme surfaceTheme, float cornerSheen, bool isBottomBar)
        {
            if (_capBits == IntPtr.Zero || Interlocked.CompareExchange(ref _zoneBakeInFlight, 1, 0) != 0)
                return;
            int bytes = capW * capH * 4;
            byte[] raw = new byte[bytes];
            Marshal.Copy(_capBits, raw, 0, bytes);
            Task.Run(() =>
            {
                try
                {
                    long lensStart = Stopwatch.GetTimestamp();
                    BakedGlassResult res;
                    fixed (byte* p = raw)
                    {
                        res = BakeZoneCore((IntPtr)p, targetZone, capW, capH, sigma, safeBlur, surfaceTheme, cornerSheen, isBottomBar, useWorkerState: true);
                    }
                    LensComputeMs += Stopwatch.GetElapsedTime(lensStart).TotalMilliseconds;
                    ++LensComputeCount;
                    if (res != null && res.Bitmap != null)
                    {
                        Interlocked.Exchange(ref _readyAsyncZone, res)?.Bitmap?.Dispose();
                        try { WindowsSystemHooks.RequestUiWake(); } catch { }
                        try { OpenPixel.UI.AuxiliaryWindows.RequestTaskbarGlassWake(); } catch { }
                    }
                }
                catch { }
                finally
                {
                    Volatile.Write(ref _zoneBakeInFlight, 0);
                }
            });
        }

        private SKSurface EnsureRoleBlurSurface(SKImageInfo info, int role)
        {
            if (role == 0) return EnsureBlurSurface(info);
            if (role == 1)
            {
                if (_asyncZoneBlurSurf != null && _asyncZoneBlurW == info.Width && _asyncZoneBlurH == info.Height)
                    return _asyncZoneBlurSurf;
                _asyncZoneBlurSurf?.Dispose();
                _asyncZoneBlurSurf = null;
                try { _asyncZoneBlurSurf = SKSurface.Create(info); } catch { return null; }
                if (_asyncZoneBlurSurf != null) { _asyncZoneBlurW = info.Width; _asyncZoneBlurH = info.Height; }
                return _asyncZoneBlurSurf;
            }
            if (_asyncBlurOnlySurf != null && _asyncBlurOnlyW == info.Width && _asyncBlurOnlyH == info.Height)
                return _asyncBlurOnlySurf;
            _asyncBlurOnlySurf?.Dispose();
            _asyncBlurOnlySurf = null;
            try { _asyncBlurOnlySurf = SKSurface.Create(info); } catch { return null; }
            if (_asyncBlurOnlySurf != null) { _asyncBlurOnlyW = info.Width; _asyncBlurOnlyH = info.Height; }
            return _asyncBlurOnlySurf;
        }

        private SKImageFilter GetRoleBlurFilter(float sigma, int role)
        {
            if (sigma <= 0.2f) return null;
            if (role == 0) return GetOrCreateBlurFilter(sigma);
            float q = MathF.Round(sigma * 4.0f) * 0.25f;
            if (role == 1)
            {
                if (_asyncBlurFilter != null && MathF.Abs(_asyncBlurSigma - q) < 0.01f) return _asyncBlurFilter;
                _asyncBlurFilter?.Dispose();
                _asyncBlurFilter = SKImageFilter.CreateBlur(q, q, SKShaderTileMode.Clamp);
                _asyncBlurSigma = q;
                return _asyncBlurFilter;
            }
            if (_asyncBlurOnlyFilter != null && MathF.Abs(_asyncBlurOnlySigma - q) < 0.01f) return _asyncBlurOnlyFilter;
            _asyncBlurOnlyFilter?.Dispose();
            _asyncBlurOnlyFilter = SKImageFilter.CreateBlur(q, q, SKShaderTileMode.Clamp);
            _asyncBlurOnlySigma = q;
            return _asyncBlurOnlyFilter;
        }

        private unsafe BakedGlassResult BakeZoneCore(
            IntPtr srcBits, Rectangle targetZone, int capW, int capH, float sigma, float safeBlur,
            SurfaceTheme surfaceTheme, float cornerSheen, bool isBottomBar, bool useWorkerState)
        {
            if (srcBits == IntPtr.Zero) return null;
            var rawInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var premulInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using SKImage rawImg = SKImage.FromPixels(rawInfo, srcBits, capW * 4);
            if (rawImg == null) return null;

            int totalPixels = capW * capH;
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
            SKImage blurImg = null;
            SKShader blurShader = null;
            Bitmap outBmp = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
            SKPaint bp = useWorkerState ? _asyncBlurPaint : _blurPaint;
            SKPaint cp = useWorkerState ? _asyncCompositePaint : _compositePaint;
            SKPaint tp = useWorkerState ? _asyncTintPaint : _tintPaint;
            try
            {
                if (sigma > 0.2f)
                {
                    SKSurface blurSurf = EnsureRoleBlurSurface(premulInfo, useWorkerState ? 1 : 0);
                    if (blurSurf != null)
                    {
                        bp.ImageFilter = GetRoleBlurFilter(sigma, useWorkerState ? 1 : 0);
                        bp.ColorFilter = GetOrCreateSatFilter();
                        blurSurf.Canvas.Clear(SKColors.Transparent);
                        blurSurf.Canvas.DrawImage(rawImg, 0, 0, sampling, bp);
                        blurSurf.Flush();
                        blurImg = blurSurf.Snapshot();
                    }
                }

                double variance = 0.0;
                ulong outHash = 14695981039346656037UL;
                byte alphaSample = 0;
                float avgLum = 0.15f;

                BitmapData bd = outBmp.LockBits(new Rectangle(0, 0, capW, capH), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
                try
                {
                    using SKSurface outSurf = SKSurface.Create(premulInfo, bd.Scan0, bd.Stride);
                    if (outSurf == null) { outBmp.Dispose(); return null; }
                    SKCanvas canvas = outSurf.Canvas;

                    SKImage srcForShader = blurImg ?? rawImg;
                    SKRuntimeEffect optEff = surfaceTheme == SurfaceTheme.Acrylic ? null : GetOpticalEffect();
                    bool drewOptShader = false;
                    if (optEff != null && blurImg != null)
                    {
                        try
                        {
                            using var uniforms = new SKRuntimeEffectUniforms(optEff);
                            uniforms["u_res"] = new[] { (float)capW, (float)capH };
                            uniforms["u_mode"] = surfaceTheme == SurfaceTheme.CandyGlass ? 1.0f : 0.0f;
                            uniforms["u_sheen"] = Math.Clamp(cornerSheen, 0.0f, 1.0f);
                            uniforms["u_isBottomBar"] = isBottomBar ? 1.0f : 0.0f;
                            using var children = new SKRuntimeEffectChildren(optEff);
                            using SKShader imgSh = srcForShader.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
                            children["u_blur"] = imgSh;
                            blurShader = optEff.ToShader(uniforms, children);
                            if (blurShader != null)
                            {
                                cp.Shader = blurShader;
                                cp.ColorFilter = null;
                                canvas.DrawRect(0, 0, capW, capH, cp);
                                cp.Shader = null;
                                drewOptShader = true;
                            }
                        }
                        catch { cp.Shader = null; }
                    }
                    if (!drewOptShader)
                    {
                        if (blurImg != null)
                            canvas.DrawImage(blurImg, 0, 0, sampling);
                        else
                        {
                            cp.ColorFilter = GetOrCreateSatFilter();
                            canvas.DrawImage(rawImg, 0, 0, sampling, cp);
                            cp.ColorFilter = null;
                        }
                    }

                    tp.Color = GetBackdropTint(surfaceTheme, safeBlur);
                    canvas.DrawRect(0, 0, capW, capH, tp);
                    outSurf.Flush();

                    uint* pxPtr = (uint*)bd.Scan0;
                    double lumaSum = 0, lumaSqSum = 0;
                    int sampleCount = 0;
                    int sampleStep = Math.Max(1, totalPixels / 32);
                    for (int idx = 0; idx < totalPixels; idx += sampleStep)
                    {
                        uint px = pxPtr[idx];
                        double luma = 0.2126 * ((px >> 16) & 0xFF) + 0.7152 * ((px >> 8) & 0xFF) + 0.0722 * (px & 0xFF);
                        lumaSum += luma;
                        lumaSqSum += luma * luma;
                        ++sampleCount;
                        outHash ^= px;
                        outHash *= 1099511628211UL;
                    }
                    if (sampleCount > 0)
                    {
                        double mean = lumaSum / sampleCount;
                        variance = Math.Max(0.0, lumaSqSum / sampleCount - mean * mean);
                        avgLum = (float)(mean / 255.0);
                    }
                    if (totalPixels > 0)
                        alphaSample = (byte)((pxPtr[totalPixels / 2] >> 24) & 0xFF);
                }
                finally
                {
                    outBmp.UnlockBits(bd);
                }

                return new BakedGlassResult
                {
                    Bitmap = outBmp,
                    ZoneRect = targetZone,
                    Variance = variance,
                    AlphaSample = alphaSample,
                    OutputHash = outHash,
                    AverageLuminance = avgLum
                };
            }
            catch
            {
                try { outBmp.Dispose(); } catch { }
                return null;
            }
            finally
            {
                blurShader?.Dispose();
                blurImg?.Dispose();
            }
        }
    }
}
