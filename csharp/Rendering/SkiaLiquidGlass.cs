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
uniform float u_mode;  // 0 = LiquidGlass, 1 = CandyGlass, 2 = Acrylic
uniform float u_sheen; // 0..1

half4 main(float2 fragCoord) {
    float2 uv = fragCoord / max(u_res, float2(1.0));
    float2 centered = (uv - 0.5) * 2.0;
    float edgeX = abs(centered.x);
    float edgeY = abs(centered.y);
    float rim = max(edgeX, edgeY);

    // Smooth curved-glass lens refraction concentrated along the rounded perimeter bezel
    // (wraps underlying wallpaper curves inward along the rim just like optical glass)
    float isAcrylic = step(1.5, u_mode);
    float isCandy = step(0.5, u_mode) * (1.0 - isAcrylic);
    float distortStrength = isAcrylic > 0.5 ? 0.012 : 0.044;
    float bend = pow(clamp(rim, 0.0, 1.0), 3.2) * distortStrength;
    float2 dir = centered / max(length(centered), 0.001);
    float2 refracted = fragCoord - dir * (bend * min(u_res.x, u_res.y));
    refracted = clamp(refracted, float2(0.5), u_res - float2(0.5));

    // Subtle prismatic warm/cool edge dispersion along the curved bezel
    half3 rgb;
    if (isAcrylic < 0.5) {
        float ca = bend * 3.4;
        float2 shift = dir * ca;
        half r = u_blur.eval(clamp(refracted + shift, float2(0.5), u_res - float2(0.5))).r;
        half g = u_blur.eval(refracted).g;
        half b = u_blur.eval(clamp(refracted - shift, float2(0.5), u_res - float2(0.5))).b;
        rgb = half3(r, g, b);
    } else {
        rgb = u_blur.eval(refracted).rgb;
    }

    // Adaptive specular sheen driven by actual backdrop luminance:
    // stays true deep black over black wallpapers (zero grey wash), while catching
    // crisp optical light over colored/lit windows and wallpaper curves.
    float lum = dot(rgb, half3(0.2126, 0.7152, 0.0722));
    float lumBoost = clamp(lum * 2.2 + 0.12, 0.12, 1.0);
    float topSheen = smoothstep(0.32, 0.0, uv.y) * 0.032 * lumBoost * u_sheen;
    float edgeSpec = smoothstep(0.91, 1.0, rim) * 0.14 * lumBoost * u_sheen;
    half3 spec = half3(topSheen + edgeSpec);

    half3 outCol;
    if (isAcrylic > 0.5) {
        outCol = rgb * half(0.66) + half3(0.02, 0.022, 0.028) * half(lumBoost) + spec * half(0.45);
    } else if (isCandy > 0.5) {
        outCol = rgb * half3(1.02, 0.86, 0.96) + half3(0.06, 0.015, 0.048) + spec * half3(1.0, 0.82, 0.94);
    } else {
        // Pure deep optical glass: true backdrop color + refracted rim, zero grey floor
        outCol = rgb * half(0.95) + half3(0.002, 0.002, 0.003) + spec;
    }

    return half4(clamp(outCol, half3(0.0), half3(1.0)), half(1.0));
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

        // Compact shared Windows desktop wallpaper cache (max 960x540 -> ~2 MB RAM)
        private static readonly object WallpaperSync = new();
        private static Bitmap _wallpaperFullCache;
        private static string _wallpaperCachedPath = "";
        private static DateTime _wallpaperCachedMtime = DateTime.MinValue;
        private static Rectangle _wallpaperCachedBounds = Rectangle.Empty;
        private static long _lastWallpaperCheckMs;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Win32Layered.RECT pvAttribute, int cbAttribute);

        private static long _sceneEpoch = 1;
        public static long SceneEpoch => Volatile.Read(ref _sceneEpoch);
        public static void NotifySceneChanged() => Interlocked.Increment(ref _sceneEpoch);
        private long _renderedSceneEpoch = -1;
        private IntPtr _lastCaptureTopHwnd = IntPtr.Zero;

        private static bool IsWindowCloaked(IntPtr hwnd)
        {
            try
            {
                return DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
            }
            catch { return false; }
        }

        private readonly object _printLock = new();
        private Bitmap _printWinBmp;
        private Rectangle _printWinRect;
        private IntPtr _lastPrintHwnd;
        private long _lastPrintMs;
        private int _printInFlight;
        private int _printVersion;
        private int _lastRenderedPrintVersion;

        private readonly object _behindLock = new();
        private Bitmap _behindBmp;
        private Rectangle _behindTargetRect;
        private IntPtr _behindTopHwnd;
        private long _behindCapMs;
        private int _behindInFlight;
        private IntPtr _cachedLiveWallHwnd;
        private Rectangle _cachedLiveWallRect;
        private long _lastLiveWallScanMs;

        /// <summary>
        /// Locates a live wallpaper renderer window (Wallpaper Engine, Lively Wallpaper, Sucrose, etc.)
        /// hosted as a visible child of WorkerW or Progman behind desktop icons.
        /// </summary>
        private IntPtr FindLiveWallpaperHwnd(Rectangle targetRect, out Rectangle liveRect)
        {
            long now = Environment.TickCount64;
            if (_cachedLiveWallHwnd != IntPtr.Zero && (now - _lastLiveWallScanMs) < 1500)
            {
                if (Win32Layered.IsWindowVisible(_cachedLiveWallHwnd) &&
                    Win32Layered.GetWindowRect(_cachedLiveWallHwnd, out var cachedWr))
                {
                    var cr = Rectangle.FromLTRB(cachedWr.left, cachedWr.top, cachedWr.right, cachedWr.bottom);
                    if (cr.Width >= 400 && cr.Height >= 300 && cr.IntersectsWith(targetRect))
                    {
                        liveRect = cr;
                        return _cachedLiveWallHwnd;
                    }
                }
                _cachedLiveWallHwnd = IntPtr.Zero;
            }

            _lastLiveWallScanMs = now;
            liveRect = Rectangle.Empty;
            uint ownPid = (uint)Environment.ProcessId;

            // 1. Direct instant lookup on Progman first (Windows 11 24H2+ hosts live wallpapers as direct children of Progman,
            //    which sits at the very bottom of the Z-order past window #200+ so GetTopWindow loops miss it!).
            IntPtr progman = Win32Layered.FindWindowW("Progman", null);
            if (progman != IntPtr.Zero)
            {
                IntPtr pChild = Win32Layered.GetWindow(progman, 5); // GW_CHILD
                int pGuard = 0;
                while (pChild != IntPtr.Zero && ++pGuard < 32)
                {
                    if (Win32Layered.IsWindowVisible(pChild))
                    {
                        Win32Layered.GetWindowThreadProcessId(pChild, out uint cPid);
                        if (cPid != ownPid && cPid != 0)
                        {
                            var cCls = new StringBuilder(64);
                            Win32Layered.GetClassNameW(pChild, cCls, cCls.Capacity);
                            string cc = cCls.ToString();
                            if (!cc.Equals("SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase) &&
                                !cc.Equals("SysListView32", StringComparison.OrdinalIgnoreCase) &&
                                !cc.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                            {
                                if (Win32Layered.GetWindowRect(pChild, out var wr))
                                {
                                    var r = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
                                    if (r.Width >= 400 && r.Height >= 300 && r.IntersectsWith(targetRect))
                                    {
                                        _cachedLiveWallHwnd = pChild;
                                        _cachedLiveWallRect = r;
                                        liveRect = r;
                                        return pChild;
                                    }
                                }
                            }
                        }
                    }
                    pChild = Win32Layered.GetWindow(pChild, 2); // GW_HWNDNEXT
                }
            }

            // 2. Classic WorkerW scan (Windows 10 / 11 23H2 Wallpaper Engine & Lively)
            IntPtr cur = GetTopWindow(IntPtr.Zero);
            int guard = 0;
            while (cur != IntPtr.Zero && ++guard < 600)
            {
                var cls = new StringBuilder(64);
                Win32Layered.GetClassNameW(cur, cls, cls.Capacity);
                string cName = cls.ToString();
                if (cName.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                    cName.Equals("Progman", StringComparison.OrdinalIgnoreCase))
                {
                    IntPtr child = Win32Layered.GetWindow(cur, 5); // GW_CHILD
                    int cGuard = 0;
                    while (child != IntPtr.Zero && ++cGuard < 24)
                    {
                        if (Win32Layered.IsWindowVisible(child))
                        {
                            Win32Layered.GetWindowThreadProcessId(child, out uint cPid);
                            if (cPid != ownPid && cPid != 0)
                            {
                                var cCls = new StringBuilder(64);
                                Win32Layered.GetClassNameW(child, cCls, cCls.Capacity);
                                string cc = cCls.ToString();
                                if (!cc.Equals("SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase) &&
                                    !cc.Equals("SysListView32", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (Win32Layered.GetWindowRect(child, out var wr))
                                    {
                                        var r = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
                                        if (r.Width >= 400 && r.Height >= 300 && r.IntersectsWith(targetRect))
                                        {
                                            _cachedLiveWallHwnd = child;
                                            _cachedLiveWallRect = r;
                                            liveRect = r;
                                            return child;
                                        }
                                    }
                                }
                            }
                        }
                        child = Win32Layered.GetWindow(child, 2); // GW_HWNDNEXT
                    }
                }
                cur = Win32Layered.GetWindow(cur, 2); // GW_HWNDNEXT
            }

            _cachedLiveWallHwnd = IntPtr.Zero;
            return IntPtr.Zero;
        }

        private void KickAsyncPrintWindow(IntPtr targetHwnd, Rectangle targetBounds)
        {
            if (Interlocked.CompareExchange(ref _printInFlight, 1, 0) != 0)
                return;

            int capW = Math.Clamp(targetBounds.Width, 16, 3840);
            int capH = Math.Clamp(targetBounds.Height, 16, 2160);
            Task.Run(() =>
            {
                Bitmap compact = null;
                try
                {
                    using (var raw = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb))
                    {
                        bool printed;
                        using (var wg = Graphics.FromImage(raw))
                        {
                            IntPtr wHdc = wg.GetHdc();
                            try
                            {
                                printed = PrintWindow(targetHwnd, wHdc, 0x00000002); // PW_RENDERFULLCONTENT
                            }
                            finally { wg.ReleaseHdc(wHdc); }
                        }
                        if (!printed) return;

                        // Downscale immediately to max 960x540 (~2 MB instead of 15-33 MB)
                        // since the glass backdrop is blurred anyway — cuts RAM by ~90%.
                        float scale = MathF.Min(1.0f, MathF.Min(960.0f / capW, 540.0f / capH));
                        int dw = Math.Max(16, (int)MathF.Round(capW * scale));
                        int dh = Math.Max(16, (int)MathF.Round(capH * scale));
                        compact = new Bitmap(dw, dh, PixelFormat.Format32bppPArgb);
                        using (var dg = Graphics.FromImage(compact))
                        {
                            dg.InterpolationMode = InterpolationMode.Bilinear;
                            dg.DrawImage(raw, 0, 0, dw, dh);
                        }
                    }

                    Bitmap oldBmp;
                    lock (_printLock)
                    {
                        oldBmp = _printWinBmp;
                        _printWinBmp = compact;
                        _printWinRect = targetBounds;
                        _lastPrintHwnd = targetHwnd;
                        _lastPrintMs = Environment.TickCount64;
                        compact = null;
                    }
                    oldBmp?.Dispose();
                    Interlocked.Increment(ref _printVersion);
                    // Wake UI thread immediately so Liquid Glass / Acrylic repaints with the fresh
                    // window capture instead of staying stuck on the wallpaper fallback.
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                }
                catch { }
                finally
                {
                    compact?.Dispose();
                    Volatile.Write(ref _printInFlight, 0);
                }
            });
        }

        /// <summary>
        /// Captures the exact live pixels behind targetRect while our window stays WDA_NONE
        /// (100% visible in screenshots, OBS, and Discord): starts with the clean desktop wallpaper,
        /// then composites whatever is directly behind the notch — whether a foreground app window
        /// (Opera, Chrome, VS Code, etc.) OR a live wallpaper renderer (Wallpaper Engine, Lively Wallpaper) —
        /// using non-blocking background PrintWindow(PW_RENDERFULLCONTENT) so the UI thread never stutters.
        /// </summary>
        private bool CaptureWindowSync(IntPtr targetHwnd, Rectangle targetBounds)
        {
            int capW = Math.Clamp(targetBounds.Width, 16, 3840);
            int capH = Math.Clamp(targetBounds.Height, 16, 2160);
            Bitmap compact = null;
            try
            {
                using (var raw = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb))
                {
                    bool printed;
                    using (var wg = Graphics.FromImage(raw))
                    {
                        IntPtr wHdc = wg.GetHdc();
                        try
                        {
                            printed = PrintWindow(targetHwnd, wHdc, 0x00000002); // PW_RENDERFULLCONTENT
                        }
                        finally { wg.ReleaseHdc(wHdc); }
                    }
                    if (!printed) return false;

                    float scale = MathF.Min(1.0f, MathF.Min(960.0f / capW, 540.0f / capH));
                    int dw = Math.Max(16, (int)MathF.Round(capW * scale));
                    int dh = Math.Max(16, (int)MathF.Round(capH * scale));
                    compact = new Bitmap(dw, dh, PixelFormat.Format32bppPArgb);
                    using (var dg = Graphics.FromImage(compact))
                    {
                        dg.InterpolationMode = InterpolationMode.Bilinear;
                        dg.DrawImage(raw, 0, 0, dw, dh);
                    }
                }

                Bitmap oldBmp;
                lock (_printLock)
                {
                    oldBmp = _printWinBmp;
                    _printWinBmp = compact;
                    _printWinRect = targetBounds;
                    _lastPrintHwnd = targetHwnd;
                    _lastPrintMs = Environment.TickCount64;
                    compact = null;
                }
                oldBmp?.Dispose();
                Interlocked.Increment(ref _printVersion);
                return true;
            }
            catch { return false; }
            finally { compact?.Dispose(); }
        }

        private static bool IsIgnoredGlassClass(string cName)
        {
            return cName.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("SysShadow", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("ForegroundStaging", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("ApplicationManager_DesktopShellWindow", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("Shell_Input_Sink", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("IME", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                   cName.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryGetExtendedWindowBounds(IntPtr hwnd, out Rectangle bounds)
        {
            if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out Win32Layered.RECT dwmRc, Marshal.SizeOf<Win32Layered.RECT>()) == 0)
            {
                bounds = Rectangle.FromLTRB(dwmRc.left, dwmRc.top, dwmRc.right, dwmRc.bottom);
                if (bounds.Width > 0 && bounds.Height > 0) return true;
            }
            if (Win32Layered.GetWindowRect(hwnd, out var wr))
            {
                bounds = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
                return bounds.Width > 0 && bounds.Height > 0;
            }
            bounds = Rectangle.Empty;
            return false;
        }

        private bool EnsureWinCapBuffer(IntPtr screenDc, int w, int h)
        {
            if (_winCapDc != IntPtr.Zero && _winCapBmp != IntPtr.Zero && _winCapBits != IntPtr.Zero && _winCapBufW == w && _winCapBufH == h)
                return true;

            ReleaseWinCapBuffer();
            _winCapDc = Win32Layered.CreateCompatibleDC(screenDc);
            if (_winCapDc == IntPtr.Zero) return false;

            var bmi = new Win32Layered.BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf<Win32Layered.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;

            _winCapBmp = Win32Layered.CreateDIBSection(screenDc, ref bmi, 0, out _winCapBits, IntPtr.Zero, 0);
            if (_winCapBmp == IntPtr.Zero || _winCapBits == IntPtr.Zero)
            {
                ReleaseWinCapBuffer();
                return false;
            }
            _winCapOldBmp = Win32Layered.SelectObject(_winCapDc, _winCapBmp);
            _winCapBufW = w;
            _winCapBufH = h;
            return true;
        }

        private static bool BufferHasNonEmptyPixels(IntPtr bits, int w, int h)
        {
            if (bits == IntPtr.Zero || w <= 0 || h <= 0) return false;
            int total = w * h;
            int step = Math.Max(1, total / 24);
            for (int i = 0; i < total; i += step)
            {
                if ((Marshal.ReadInt32(bits, i * 4) & 0x00FFFFFF) != 0 || ((uint)Marshal.ReadInt32(bits, i * 4) >> 24) > 8)
                    return true;
            }
            return false;
        }

        private void KickAsyncBehindCapture(Rectangle targetRect, Rectangle probeRect, uint ownPid, int capW, int capH, bool isCandy)
        {
            if (Interlocked.CompareExchange(ref _behindInFlight, 1, 0) != 0)
                return;

            Task.Run(() =>
            {
                Bitmap nextBmp = null;
                try
                {
                    nextBmp = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
                    IntPtr topHwnd = IntPtr.Zero;
                    int foundCount = 0;

                    using (var g = Graphics.FromImage(nextBmp))
                    {
                        // Seed clean wallpaper behind windows
                        Rectangle mon = Screen.FromPoint(new Point(targetRect.Left + targetRect.Width / 2, targetRect.Top + targetRect.Height / 2)).Bounds;
                        Bitmap wp = GetCachedWallpaperBitmap(mon);
                        if (wp != null)
                        {
                            float sx = (float)wp.Width / Math.Max(1, mon.Width);
                            float sy = (float)wp.Height / Math.Max(1, mon.Height);
                            int relX = Math.Clamp((int)((targetRect.Left - mon.Left) * sx), 0, Math.Max(0, wp.Width - 1));
                            int relY = Math.Clamp((int)((targetRect.Top - mon.Top) * sy), 0, Math.Max(0, wp.Height - 1));
                            int relW = Math.Clamp((int)MathF.Ceiling(targetRect.Width * sx), 1, Math.Max(1, wp.Width - relX));
                            int relH = Math.Clamp((int)MathF.Ceiling(targetRect.Height * sy), 1, Math.Max(1, wp.Height - relY));
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(wp, new Rectangle(0, 0, capW, capH), new Rectangle(relX, relY, relW, relH), GraphicsUnit.Pixel);
                        }
                        else
                        {
                            using var br = new LinearGradientBrush(
                                new Rectangle(0, 0, Math.Max(1, capW), Math.Max(1, capH)),
                                isCandy ? Color.FromArgb(255, 68, 28, 62) : Color.FromArgb(255, 8, 10, 14),
                                isCandy ? Color.FromArgb(255, 36, 20, 56) : Color.FromArgb(255, 2, 3, 6),
                                LinearGradientMode.ForwardDiagonal);
                            g.FillRectangle(br, 0, 0, capW, capH);
                        }

                        var found = new System.Collections.Generic.List<(IntPtr Hwnd, Rectangle Rect)>(6);
                        IntPtr cur = GetTopWindow(IntPtr.Zero);
                        int guard = 0;
                        while (cur != IntPtr.Zero && ++guard < 600 && found.Count < 6)
                        {
                            if (Win32Layered.IsWindowVisible(cur) && !IsIconic(cur) && !IsWindowCloaked(cur))
                            {
                                Win32Layered.GetWindowThreadProcessId(cur, out uint pid);
                                if (pid != ownPid && pid != 0)
                                {
                                    long exSt = Win32Layered.GetWindowLongPtr(cur, -20).ToInt64();
                                    if ((exSt & 0x00000080L) == 0 && (exSt & 0x00000020L) == 0)
                                    {
                                        var cls = new StringBuilder(64);
                                        Win32Layered.GetClassNameW(cur, cls, cls.Capacity);
                                        string cName = cls.ToString();
                                        if (!IsIgnoredGlassClass(cName) && TryGetExtendedWindowBounds(cur, out var r))
                                        {
                                            if (r.Width >= 140 && r.Height >= 80 && r.IntersectsWith(targetRect))
                                            {
                                                var titleSb = new StringBuilder(24);
                                                Win32Layered.GetWindowTextW(cur, titleSb, titleSb.Capacity);
                                                if (!string.Equals(titleSb.ToString(), "OpenPlayer", StringComparison.Ordinal))
                                                {
                                                    found.Add((cur, r));
                                                    if (r.Contains(targetRect)) break;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            cur = Win32Layered.GetWindow(cur, 2);
                        }

                        foundCount = found.Count;
                        if (foundCount > 0)
                        {
                            topHwnd = found[0].Hwnd;
                            float sx = (float)capW / Math.Max(1, targetRect.Width);
                            float sy = (float)capH / Math.Max(1, targetRect.Height);

                            IntPtr dstDc = g.GetHdc();
                            try
                            {
                                Win32Layered.SetStretchBltMode(dstDc, 4); // HALFTONE
                                for (int i = foundCount - 1; i >= 0; --i)
                                {
                                    var (hwnd, wr) = found[i];
                                    int ww = Math.Clamp(wr.Width, 16, 3840);
                                    int wh = Math.Clamp(wr.Height, 16, 2160);
                                    using var winBmp = new Bitmap(ww, wh, PixelFormat.Format32bppPArgb);
                                    bool printed;
                                    using (var wg = Graphics.FromImage(winBmp))
                                    {
                                        IntPtr wHdc = wg.GetHdc();
                                        try
                                        {
                                            printed = PrintWindow(hwnd, wHdc, 0x00000002);
                                            if (!printed) printed = PrintWindow(hwnd, wHdc, 0);
                                        }
                                        finally { wg.ReleaseHdc(wHdc); }
                                    }
                                    if (!printed) continue;

                                    bool hasPixels = false;
                                    var bdCheck = winBmp.LockBits(new Rectangle(0, 0, ww, wh), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                                    try { hasPixels = BufferHasNonEmptyPixels(bdCheck.Scan0, ww, wh); }
                                    finally { winBmp.UnlockBits(bdCheck); }
                                    if (!hasPixels) continue;

                                    Rectangle inter = Rectangle.Intersect(targetRect, wr);
                                    if (inter.Width <= 0 || inter.Height <= 0) continue;

                                    int srcX = Math.Clamp(inter.Left - wr.Left, 0, Math.Max(0, ww - 1));
                                    int srcY = Math.Clamp(inter.Top - wr.Top, 0, Math.Max(0, wh - 1));
                                    int srcW = Math.Clamp(inter.Width, 1, ww - srcX);
                                    int srcH = Math.Clamp(inter.Height, 1, wh - srcY);
                                    int dstX = (int)MathF.Round((inter.Left - targetRect.Left) * sx);
                                    int dstY = (int)MathF.Round((inter.Top - targetRect.Top) * sy);
                                    int dstW = Math.Max(1, (int)MathF.Ceiling(inter.Width * sx));
                                    int dstH = Math.Max(1, (int)MathF.Ceiling(inter.Height * sy));

                                    using var srcG = Graphics.FromImage(winBmp);
                                    IntPtr srcWinDc = srcG.GetHdc();
                                    try
                                    {
                                        Win32Layered.StretchBlt(dstDc, dstX, dstY, dstW, dstH, srcWinDc, srcX, srcY, srcW, srcH, 0x00CC0020);
                                    }
                                    finally { srcG.ReleaseHdc(srcWinDc); }
                                }
                            }
                            finally { g.ReleaseHdc(dstDc); }
                        }
                    }

                    Bitmap oldBmp;
                    lock (_behindLock)
                    {
                        oldBmp = _behindBmp;
                        _behindBmp = nextBmp;
                        _behindTargetRect = targetRect;
                        _behindTopHwnd = foundCount > 0 ? topHwnd : IntPtr.Zero;
                        _behindCapMs = Environment.TickCount64;
                        nextBmp = null;
                    }
                    oldBmp?.Dispose();
                    Interlocked.Increment(ref _printVersion);
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                    try { OpenPixel.UI.AuxiliaryWindows.RequestTaskbarGlassWake(); } catch { }
                }
                catch { }
                finally
                {
                    nextBmp?.Dispose();
                    Volatile.Write(ref _behindInFlight, 0);
                }
            });
        }

        private bool TryCaptureLiveBehindToCapBits(
            Rectangle targetRect, int capW, int capH, bool isCandy,
            Rectangle? hitCheckRect = null, bool deferPrintToWorker = true)
        {
            if (_capDc == IntPtr.Zero || targetRect.Width <= 0 || targetRect.Height <= 0) return false;

            try
            {
                uint ownPid = (uint)Environment.ProcessId;
                Rectangle probeRect = hitCheckRect ?? targetRect;
                bool sceneChanged = SceneEpoch != _renderedSceneEpoch;

                // Always seed clean Desktop wallpaper first so transparent regions & desktop background are exact 1:1.
                if (!TryCropWallpaperToCapBits(targetRect, capW, capH))
                    FillAmbientFallbackToCapBits(capW, capH, isCandy);

                // Quick lightweight Z-order scan (no GDI PrintWindow on UI thread!)
                var found = new System.Collections.Generic.List<(IntPtr Hwnd, Rectangle Rect)>(6);
                IntPtr cur = GetTopWindow(IntPtr.Zero);
                int guard = 0;
                while (cur != IntPtr.Zero && ++guard < 600 && found.Count < 6)
                {
                    if (Win32Layered.IsWindowVisible(cur) && !IsIconic(cur) && !IsWindowCloaked(cur))
                    {
                        Win32Layered.GetWindowThreadProcessId(cur, out uint pid);
                        if (pid != ownPid && pid != 0)
                        {
                            long exSt = Win32Layered.GetWindowLongPtr(cur, -20).ToInt64();
                            if ((exSt & 0x00000080L) == 0 && (exSt & 0x00000020L) == 0)
                            {
                                var cls = new StringBuilder(64);
                                Win32Layered.GetClassNameW(cur, cls, cls.Capacity);
                                string cName = cls.ToString();
                                if (!IsIgnoredGlassClass(cName) && TryGetExtendedWindowBounds(cur, out var r))
                                {
                                    if (r.Width >= 140 && r.Height >= 80 && r.IntersectsWith(targetRect))
                                    {
                                        var titleSb = new StringBuilder(24);
                                        Win32Layered.GetWindowTextW(cur, titleSb, titleSb.Capacity);
                                        if (!string.Equals(titleSb.ToString(), "OpenPlayer", StringComparison.Ordinal))
                                        {
                                            found.Add((cur, r));
                                            if (r.Contains(targetRect)) break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    cur = Win32Layered.GetWindow(cur, 2); // GW_HWNDNEXT
                }

                if (found.Count == 0)
                {
                    _lastCaptureTopHwnd = IntPtr.Zero;
                    lock (_behindLock)
                    {
                        _behindBmp?.Dispose();
                        _behindBmp = null;
                        _behindTopHwnd = IntPtr.Zero;
                    }
                    lock (_printLock)
                    {
                        _printWinBmp?.Dispose();
                        _printWinBmp = null;
                        _lastPrintHwnd = IntPtr.Zero;
                    }
                    IntPtr liveWall = FindLiveWallpaperHwnd(targetRect, out Rectangle liveRect);
                    if (liveWall != IntPtr.Zero && CaptureWindowSync(liveWall, liveRect))
                        BlitPrintWinBmpToCap(targetRect, capW, capH, liveRect);
                    return true;
                }

                IntPtr topHwnd = found[0].Hwnd;
                bool topWindowChanged = topHwnd != _lastCaptureTopHwnd;
                _lastCaptureTopHwnd = topHwnd;
                long nowMs = Environment.TickCount64;

                bool drewCachedBehind = false;
                bool needAsyncRefresh = false;
                lock (_behindLock)
                {
                    if (_behindBmp != null && _behindTopHwnd == topHwnd && _behindTargetRect == targetRect)
                    {
                        using var cg = Graphics.FromHdc(_capDc);
                        cg.InterpolationMode = InterpolationMode.Bilinear;
                        cg.DrawImage(_behindBmp, new Rectangle(0, 0, capW, capH), new Rectangle(0, 0, _behindBmp.Width, _behindBmp.Height), GraphicsUnit.Pixel);
                        drewCachedBehind = true;
                        if (sceneChanged || (nowMs - _behindCapMs) >= 150)
                            needAsyncRefresh = true;
                    }
                    else
                    {
                        needAsyncRefresh = true;
                    }
                }

                if (needAsyncRefresh)
                {
                    if (!deferPrintToWorker && !drewCachedBehind)
                    {
                        if (RustNativeBridge.TryCaptureBehindRect(
                                targetRect, probeRect, ownPid, _capDc, capW, capH,
                                out int rustFound, out int rustDrawn, out _))
                        {
                            if (rustFound > 0 && rustDrawn > 0) return true;
                        }
                    }
                    KickAsyncBehindCapture(targetRect, probeRect, ownPid, capW, capH, isCandy);
                }

                return true;
            }
            catch
            {
                return true;
            }
        }

        private void BlitPrintWinBmpToCap(Rectangle targetRect, int capW, int capH, Rectangle useRect)
        {
            lock (_printLock)
            {
                if (_printWinBmp == null) return;
                Rectangle inter = Rectangle.Intersect(targetRect, useRect);
                if (inter.Width <= 0 || inter.Height <= 0) return;

                float bx = (float)_printWinBmp.Width / Math.Max(1, useRect.Width);
                float by = (float)_printWinBmp.Height / Math.Max(1, useRect.Height);
                int srcX = Math.Clamp((int)MathF.Round((inter.Left - useRect.Left) * bx), 0, Math.Max(0, _printWinBmp.Width - 1));
                int srcY = Math.Clamp((int)MathF.Round((inter.Top - useRect.Top) * by), 0, Math.Max(0, _printWinBmp.Height - 1));
                int srcW = Math.Clamp((int)MathF.Ceiling(inter.Width * bx), 1, Math.Max(1, _printWinBmp.Width - srcX));
                int srcH = Math.Clamp((int)MathF.Ceiling(inter.Height * by), 1, Math.Max(1, _printWinBmp.Height - srcY));

                float sx = (float)capW / Math.Max(1, targetRect.Width);
                float sy = (float)capH / Math.Max(1, targetRect.Height);
                int dstX = (int)MathF.Round((inter.Left - targetRect.Left) * sx);
                int dstY = (int)MathF.Round((inter.Top - targetRect.Top) * sy);
                int dstW = Math.Max(1, (int)MathF.Ceiling(inter.Width * sx));
                int dstH = Math.Max(1, (int)MathF.Ceiling(inter.Height * sy));

                using var cg = Graphics.FromHdc(_capDc);
                cg.InterpolationMode = InterpolationMode.Bilinear;
                cg.DrawImage(_printWinBmp, new Rectangle(dstX, dstY, dstW, dstH), new Rectangle(srcX, srcY, srcW, srcH), GraphicsUnit.Pixel);
            }
        }

        // Reusable zero-copy GDI DIB capture surface
        private IntPtr _capDc;
        private IntPtr _capBmp;
        private IntPtr _capOldBmp;
        private IntPtr _capBits;
        private int _capBufW;
        private int _capBufH;

        private IntPtr _winCapDc;
        private IntPtr _winCapBmp;
        private IntPtr _winCapOldBmp;
        private IntPtr _winCapBits;
        private int _winCapBufW;
        private int _winCapBufH;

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
                SurfaceTheme.LiquidGlass => new SKColor(12, 16, 24, (byte)MathF.Round(16 + 38 * blur01)),
                SurfaceTheme.CandyGlass => new SKColor(48, 16, 52, (byte)MathF.Round(34 + 46 * blur01)),
                SurfaceTheme.Acrylic => new SKColor(14, 17, 24, (byte)MathF.Round(68 + 64 * blur01)),
                SurfaceTheme.Rose => new SKColor(58, 23, 43, 196),
                SurfaceTheme.Lavender => new SKColor(39, 29, 64, 196),
                SurfaceTheme.Peach => new SKColor(58, 34, 28, 196),
                SurfaceTheme.Sakura => new SKColor(44, 21, 34, 196),
                _ => new SKColor(12, 16, 24, (byte)MathF.Round(16 + 38 * blur01))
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

        private void ReleaseWinCapBuffer()
        {
            if (_winCapDc != IntPtr.Zero)
            {
                if (_winCapOldBmp != IntPtr.Zero) Win32Layered.SelectObject(_winCapDc, _winCapOldBmp);
                if (_winCapBmp != IntPtr.Zero) Win32Layered.DeleteObject(_winCapBmp);
                Win32Layered.DeleteDC(_winCapDc);
            }
            _winCapDc = IntPtr.Zero;
            _winCapBmp = IntPtr.Zero;
            _winCapOldBmp = IntPtr.Zero;
            _winCapBits = IntPtr.Zero;
            _winCapBufW = 0;
            _winCapBufH = 0;
        }

        private void ReleaseCaptureBuffer()
        {
            ReleaseWinCapBuffer();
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
            lock (WallpaperSync)
            {
                _lastWallpaperCheckMs = 0;
                _wallpaperCachedPath = "";
                _wallpaperCachedMtime = DateTime.MinValue;
            }
            System.Threading.Interlocked.Increment(ref _wallpaperGeneration);
        }

        private static Bitmap GetCachedWallpaperBitmap(Rectangle monitorBounds)
        {
            long now = Environment.TickCount64;
            bool liveWpOn = OpenPixel.Core.GlobalAppState.Instance.Settings.LiveVideoWallpaperEnabled;
            long checkIntervalMs = liveWpOn ? 1000 : 4000;
            lock (WallpaperSync)
            {
                if (_wallpaperFullCache != null &&
                    _wallpaperCachedBounds == monitorBounds &&
                    now - _lastWallpaperCheckMs < checkIntervalMs)
                {
                    return _wallpaperFullCache;
                }
                _lastWallpaperCheckMs = now;

                try
                {
                    string path = "";
                    // When OpenPlayer live video wallpaper is active, prefer its live GPU-captured frame
                    // so EVERY widget, the Notch, Settings, and Taskbar blur the real live video!
                    if (liveWpOn)
                    {
                        string liveFrame = Path.Combine(ConfigManager.GetAppDataDirectory(), "live_wallpaper_frame.jpg");
                        if (File.Exists(liveFrame))
                            path = liveFrame;
                    }
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        var sb = new StringBuilder(520);
                        if (SystemParametersInfoW(0x0073, (uint)sb.Capacity, sb, 0))
                            path = sb.ToString().TrimEnd('\0');
                    }
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    {
                        string transcoded = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
                        if (File.Exists(transcoded)) path = transcoded;
                    }
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return _wallpaperFullCache;

                    DateTime mtime = File.GetLastWriteTimeUtc(path);
                    if (_wallpaperFullCache != null &&
                        string.Equals(_wallpaperCachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                        _wallpaperCachedMtime == mtime &&
                        _wallpaperCachedBounds == monitorBounds)
                    {
                        return _wallpaperFullCache;
                    }

                    byte[] bytes = File.ReadAllBytes(path);
                    using var ms = new MemoryStream(bytes);
                    using var raw = Image.FromStream(ms);
                    // Cap wallpaper cache at 960x540 to keep idle RAM low (~2 MB instead of 16-32 MB)
                    float down = MathF.Min(1.0f, MathF.Min(960.0f / Math.Max(1, monitorBounds.Width), 540.0f / Math.Max(1, monitorBounds.Height)));
                    int w = Math.Max(64, (int)MathF.Round(monitorBounds.Width * down));
                    int h = Math.Max(64, (int)MathF.Round(monitorBounds.Height * down));
                    var scaled = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        float scale = MathF.Max((float)w / Math.Max(1, raw.Width), (float)h / Math.Max(1, raw.Height));
                        float dw = raw.Width * scale;
                        float dh = raw.Height * scale;
                        g.DrawImage(raw, (w - dw) * 0.5f, (h - dh) * 0.5f, dw, dh);
                    }
                    _wallpaperFullCache?.Dispose();
                    _wallpaperFullCache = scaled;
                    _wallpaperCachedPath = path;
                    _wallpaperCachedMtime = mtime;
                    _wallpaperCachedBounds = monitorBounds;
                    System.Threading.Interlocked.Increment(ref _wallpaperGeneration);
                    return _wallpaperFullCache;
                }
                catch
                {
                    return _wallpaperFullCache;
                }
            }
        }

        private bool TryCropWallpaperToCapBits(Rectangle screenRect, int capW, int capH)
        {
            try
            {
                Rectangle mon = Screen.FromPoint(new Point(screenRect.Left + screenRect.Width / 2, screenRect.Top + screenRect.Height / 2)).Bounds;
                Bitmap wp = GetCachedWallpaperBitmap(mon);
                if (wp == null || _capDc == IntPtr.Zero) return false;

                float sx = (float)wp.Width / Math.Max(1, mon.Width);
                float sy = (float)wp.Height / Math.Max(1, mon.Height);
                int relX = Math.Clamp((int)((screenRect.Left - mon.Left) * sx), 0, Math.Max(0, wp.Width - 1));
                int relY = Math.Clamp((int)((screenRect.Top - mon.Top) * sy), 0, Math.Max(0, wp.Height - 1));
                int relW = Math.Clamp((int)MathF.Ceiling(screenRect.Width * sx), 1, Math.Max(1, wp.Width - relX));
                int relH = Math.Clamp((int)MathF.Ceiling(screenRect.Height * sy), 1, Math.Max(1, wp.Height - relY));

                using var g = Graphics.FromHdc(_capDc);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(wp, new Rectangle(0, 0, capW, capH), new Rectangle(relX, relY, relW, relH), GraphicsUnit.Pixel);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void FillAmbientFallbackToCapBits(int capW, int capH, bool isCandy)
        {
            if (_capDc == IntPtr.Zero) return;
            using var g = Graphics.FromHdc(_capDc);
            using var br = new LinearGradientBrush(
                new Rectangle(0, 0, Math.Max(1, capW), Math.Max(1, capH)),
                isCandy ? Color.FromArgb(255, 68, 28, 62) : Color.FromArgb(255, 6, 7, 10),
                isCandy ? Color.FromArgb(255, 36, 20, 56) : Color.FromArgb(255, 2, 2, 4),
                LinearGradientMode.ForwardDiagonal);
            g.FillRectangle(br, 0, 0, capW, capH);
        }

        private bool CaptureBackdropZeroCopy(Rectangle screenRect, int capW, int capH, bool isCandy, out ulong inputHash)
        {
            inputHash = 0;
            IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;
            try
            {
                if (!EnsureCaptureBuffer(screenDc, capW, capH)) return false;

                bool bltOk = Win32Layered.StretchBlt(
                    _capDc, 0, 0, capW, capH,
                    screenDc, screenRect.Left, screenRect.Top, screenRect.Width, screenRect.Height,
                    0x00CC0020);

                // Trust genuine dark/black desktop captures whenever StretchBlt succeeds!
                // Previously, meanL < 6 rejected pure black wallpapers and replaced them with a grey fallback.
                if (!bltOk)
                {
                    if (!TryCropWallpaperToCapBits(screenRect, capW, capH))
                        FillAmbientFallbackToCapBits(capW, capH, isCandy);
                }

                inputHash = ComputeCapHashAndLuminance(capW, capH);
                return true;
            }
            finally
            {
                Win32Layered.ReleaseDC(IntPtr.Zero, screenDc);
            }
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

            try
            {
                float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
                // Half-res capture for large panels (like Settings) gives 4x faster Gaussian blur with identical frosted look
                float scale = (screenRect.Width * screenRect.Height > 300000) ? 0.5f : 1.0f;
                int capW = Math.Clamp((int)MathF.Round(screenRect.Width * scale), 16, 1280);
                int capH = Math.Clamp((int)MathF.Round(screenRect.Height * scale), 12, 720);
                bool isPinkTint = tintOverlay.R > tintOverlay.G + 14;
                int tintKey = tintOverlay.ToArgb();

                long now = Environment.TickCount64;
                if (FreezeBackdropCapture)
                {
                    // Screenshot mode switches every OpenPixel window to WDA_NONE so
                    // the notch/widgets can be captured. A fresh screen capture here
                    // therefore also includes our own glass rims, which then bake a
                    // white edge into the backdrop. Reuse only the pre-freeze cache;
                    // otherwise report no glass and let the caller draw its solid fill.
                    if (_outputBitmap != null && screenRect == _lastScreenRect)
                    {
                        DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                        return true;
                    }
                    return false;
                }

                // When the panel hasn't moved or resized, hold the cached frosted backdrop
                // for 1.2s so hovering/scrolling in Settings runs at zero blur CPU cost.
                int curPrintVer = Volatile.Read(ref _printVersion);
                long curSceneEpoch = SceneEpoch;
                bool sceneChanged = curSceneEpoch != _renderedSceneEpoch;
                bool moved = screenRect != _lastScreenRect;
                long reuseMs = 1200;
                if (!moved &&
                    !sceneChanged &&
                    _outputBitmap != null &&
                    curPrintVer == _lastRenderedPrintVersion &&
                    tintKey == _lastTintKey &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    _lastRadius < 0.0f &&
                    now - _lastRecomputeMs < reuseMs)
                {
                    DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                    return true;
                }
                _lastRenderedPrintVersion = curPrintVer;
                if (sceneChanged) _lastHash = 0;

                bool selfCapturable = !OpenPixel.Services.WindowsSystemHooks.ShouldExcludeFromCapture(OpenPixel.Core.GlobalAppState.Instance);
                ulong hash;
                if (selfCapturable)
                {
                    IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
                    if (screenDc == IntPtr.Zero) return false;
                    try
                    {
                        if (!EnsureCaptureBuffer(screenDc, capW, capH)) return false;
                        TryCaptureLiveBehindToCapBits(screenRect, capW, capH, isPinkTint, deferPrintToWorker: false);
                        hash = ComputeCapHashAndLuminance(capW, capH);
                    }
                    finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDc); }
                }
                else
                {
                    if (!CaptureBackdropZeroCopy(screenRect, capW, capH, isPinkTint, out hash))
                        return false;
                }

                bool cacheHit = (hash == _lastHash &&
                                 capW == _lastW &&
                                 capH == _lastH &&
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

                    if (_outputBitmap == null || _outputBitmap.Width != capW || _outputBitmap.Height != capH)
                    {
                        _outputBitmap?.Dispose();
                        _outputBitmap = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
                    }

                    float sigma = safeBlur <= 0.35f ? 0.0f : Math.Clamp(safeBlur * 0.75f, 0.3f, 30.0f);
                    BitmapData bd = _outputBitmap.LockBits(new Rectangle(0, 0, capW, capH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        // Fast native Rust 3-pass separable blur + premultiplied tint; falls back to SkiaSharp when sigma <= 0.25 or DLL absent
                        if (sigma <= 0.25f || bd.Stride != capW * 4 || !RustNativeBridge.TryGlassBlurAndTint(_capBits, bd.Scan0, capW, capH, sigma, tintOverlay))
                        {
                            var rawInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                            var outInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Premul);
                            using SKImage rawImg = SKImage.FromPixels(rawInfo, _capBits, capW * 4);
                            if (rawImg == null) return false;

                            using SKSurface outSurf = SKSurface.Create(outInfo, bd.Scan0, bd.Stride);
                            outSurf.Canvas.Clear(SKColors.Black);
                            if (sigma > 0.25f)
                            {
                                SKSurface blurSurf = EnsureBlurSurface(outInfo);
                                if (blurSurf == null) return false;
                                blurSurf.Canvas.Clear(SKColors.Transparent);
                                _blurPaint.ImageFilter = GetOrCreateBlurFilter(sigma);
                                _blurPaint.ColorFilter = null;
                                blurSurf.Canvas.DrawImage(rawImg, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), _blurPaint);
                                blurSurf.Flush();
                                using SKImage blurred = blurSurf.Snapshot();
                                outSurf.Canvas.DrawImage(blurred, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), _compositePaint);
                            }
                            else
                            {
                                outSurf.Canvas.DrawImage(rawImg, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), _compositePaint);
                            }
                            _tintPaint.Color = new SKColor(tintOverlay.R, tintOverlay.G, tintOverlay.B, tintOverlay.A);
                            outSurf.Canvas.DrawRect(0, 0, capW, capH, _tintPaint);
                            outSurf.Flush();
                        }
                    }
                    finally
                    {
                        _outputBitmap.UnlockBits(bd);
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

            try
            {
                float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
                long now = Environment.TickCount64;

                bool zoneCovers = _zoneBitmap != null &&
                                  _zoneRect.Left <= screenRect.Left &&
                                  _zoneRect.Top <= screenRect.Top &&
                                  _zoneRect.Right >= screenRect.Right &&
                                  _zoneRect.Bottom >= screenRect.Bottom;

                if (FreezeBackdropCapture)
                {
                    // Never take a new capture while frozen (screenshot mode). The
                    // WDA_NONE windows would capture their own white rim/refraction.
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

                // Zero-cooldown fast path: slice directly from the persistent pre-blurred
                // full-zone backdrop during hover-on / hover-off / spring motion!
                int curZonePrintVer = Volatile.Read(ref _printVersion);
                long curSceneEpoch = SceneEpoch;
                bool sceneChanged = curSceneEpoch != _renderedSceneEpoch;
                bool animatingSkipRecapture = reuseWithoutCaptureMs >= 400.0f && zoneCovers;
                if (zoneCovers &&
                    (animatingSkipRecapture ||
                     (!sceneChanged &&
                      curZonePrintVer == _lastRenderedPrintVersion &&
                      now - _lastRecomputeMs < windowMs)) &&
                    surfaceTheme == _lastTheme &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    MathF.Abs(cornerSheen - _lastSheen) < 0.01f)
                {
                    DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH);
                    return true;
                }
                _lastRenderedPrintVersion = curZonePrintVer;
                if (sceneChanged) _lastHash = 0;

                int rawCenterX = screenRect.Left + screenRect.Width / 2;
                Rectangle mon = Screen.FromPoint(new Point(rawCenterX, Math.Max(0, screenRect.Top))).Bounds;
                int monCenterX = mon.Left + mon.Width / 2;
                int centerX = Math.Abs(rawCenterX - monCenterX) <= 64 ? monCenterX : rawCenterX;
                int zoneW = Math.Clamp(Math.Max(screenRect.Width + 64, 960), 64, 1920);
                int zoneH = Math.Clamp(Math.Max(screenRect.Height + 48, 560), 32, 1080);
                if (_zoneBitmap != null && _zoneRect.Width > zoneW) zoneW = Math.Min(_zoneRect.Width, 1920);
                if (_zoneBitmap != null && _zoneRect.Height > zoneH) zoneH = Math.Min(_zoneRect.Height, 1080);
                int zx = Math.Clamp(centerX - zoneW / 2, mon.Left, Math.Max(mon.Left, mon.Right - zoneW));
                int zy = (screenRect.Top <= mon.Top + 64)
                    ? mon.Top
                    : Math.Clamp(screenRect.Top, mon.Top, Math.Max(mon.Top, mon.Bottom - zoneH));
                zoneW = Math.Min(zoneW, mon.Right - zx);
                zoneH = Math.Min(zoneH, mon.Bottom - zy);
                var targetZone = new Rectangle(zx, zy, zoneW, zoneH);

                // Crisp 0.65x internal blur/refraction scale
                int capW = Math.Clamp((int)MathF.Round(targetZone.Width * 0.65f), 48, 1280);
                int capH = Math.Clamp((int)MathF.Round(targetZone.Height * 0.65f), 24, 720);
                int totalPixels = capW * capH;

                bool selfCapturable = !OpenPixel.Services.WindowsSystemHooks.ShouldExcludeFromCapture(OpenPixel.Core.GlobalAppState.Instance);
                ulong hash;
                if (selfCapturable)
                {
                    IntPtr screenDc = Win32Layered.GetDC(IntPtr.Zero);
                    if (screenDc == IntPtr.Zero) return false;
                    try
                    {
                        if (!EnsureCaptureBuffer(screenDc, capW, capH)) return false;
                        if (!TryCaptureLiveBehindToCapBits(targetZone, capW, capH, surfaceTheme == SurfaceTheme.CandyGlass, screenRect, deferPrintToWorker: true))
                        {
                            if (_zoneBitmap != null)
                            {
                                DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH);
                                return true;
                            }
                            return false;
                        }
                        hash = ComputeCapHashAndLuminance(capW, capH);
                    }
                    finally { Win32Layered.ReleaseDC(IntPtr.Zero, screenDc); }
                }
                else if (!CaptureBackdropZeroCopy(targetZone, capW, capH, surfaceTheme == SurfaceTheme.CandyGlass, out hash))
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
                                 MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                                 MathF.Abs(cornerSheen - _lastSheen) < 0.01f &&
                                 surfaceTheme == _lastTheme &&
                                 _zoneBitmap != null);

                if (!cacheHit)
                {
                    long lensStart = Stopwatch.GetTimestamp();
                    _lastHash = hash;
                    _lastW = capW;
                    _lastH = capH;
                    _lastBlur = safeBlur;
                    _lastRadius = Math.Max(0.0f, cornerRadiusPx);
                    _lastFlare = topNotchFlarePx;
                    _lastSheen = cornerSheen;
                    _lastScreenRect = screenRect;
                    _zoneRect = targetZone;
                    _lastDipW = dipW;
                    _lastDipH = dipH;
                    _lastTheme = surfaceTheme;
                    _lastTintKey = 0;
                    _lastRecomputeMs = now;
                    _renderedSceneEpoch = curSceneEpoch;

                    var rawInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    var premulInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using SKImage rawImg = SKImage.FromPixels(rawInfo, _capBits, capW * 4);
                    if (rawImg == null)
                    {
                        if (_zoneBitmap != null) { DrawZoneSlice(targetGraphics, screenRect, dipX, dipY, dipW, dipH); return true; }
                        return false;
                    }

                    float sigma = safeBlur <= 0.35f
                        ? 0.0f
                        : (surfaceTheme == SurfaceTheme.Acrylic
                            ? Math.Clamp(safeBlur * 0.75f, 0.4f, 30.0f)
                            : Math.Clamp(safeBlur * 0.72f, 0.3f, 30.0f));

                    var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                    SKImage blurImg = null;
                    SKShader blurShader = null;
                    try
                    {
                        if (_zoneBitmap == null || _zoneBitmap.Width != capW || _zoneBitmap.Height != capH)
                        {
                            var nextBmp = new Bitmap(capW, capH, PixelFormat.Format32bppPArgb);
                            _zoneBitmap?.Dispose();
                            _zoneBitmap = nextBmp;
                        }

                        if (sigma > 0.2f)
                        {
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
                        }

                        BitmapData bd = _zoneBitmap.LockBits(new Rectangle(0, 0, capW, capH), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
                        try
                        {
                            using SKSurface outSurf = SKSurface.Create(premulInfo, bd.Scan0, bd.Stride);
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
                                    using var children = new SKRuntimeEffectChildren(optEff);
                                    using SKShader imgSh = srcForShader.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
                                    children["u_blur"] = imgSh;
                                    blurShader = optEff.ToShader(uniforms, children);
                                    if (blurShader != null)
                                    {
                                        _compositePaint.Shader = blurShader;
                                        _compositePaint.ColorFilter = null;
                                        canvas.DrawRect(0, 0, capW, capH, _compositePaint);
                                        _compositePaint.Shader = null;
                                        drewOptShader = true;
                                    }
                                }
                                catch { _compositePaint.Shader = null; }
                            }
                            if (!drewOptShader)
                            {
                                if (blurImg != null)
                                {
                                    canvas.DrawImage(blurImg, 0, 0, sampling);
                                }
                                else
                                {
                                    _compositePaint.ColorFilter = GetOrCreateSatFilter();
                                    canvas.DrawImage(rawImg, 0, 0, sampling, _compositePaint);
                                    _compositePaint.ColorFilter = null;
                                }
                            }
                            _tintPaint.Color = GetBackdropTint(surfaceTheme, safeBlur);
                            canvas.DrawRect(0, 0, capW, capH, _tintPaint);

                            outSurf.Flush();

                            double lumaSum = 0, lumaSqSum = 0;
                            int sampleCount = 0;
                            ulong outHash = 14695981039346656037UL;
                            int sampleStep = Math.Max(1, totalPixels / 32);
                            for (int idx = 0; idx < totalPixels; idx += sampleStep)
                            {
                                uint px = unchecked((uint)Marshal.ReadInt32(bd.Scan0, idx * 4));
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
                                LastVariance = Math.Max(0.0, lumaSqSum / sampleCount - mean * mean);
                            }
                            LastOutputHash = outHash;
                        }
                        finally
                        {
                            _zoneBitmap.UnlockBits(bd);
                        }
                    }
                    finally
                    {
                        LensComputeMs += Stopwatch.GetElapsedTime(lensStart).TotalMilliseconds;
                        ++LensComputeCount;
                        blurShader?.Dispose();
                        blurImg?.Dispose();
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

                long wpGen = System.Threading.Volatile.Read(ref _wallpaperGeneration);
                bool openPlayerLive = OpenPixel.Core.GlobalAppState.Instance.Settings.LiveVideoWallpaperEnabled;
                Rectangle liveWallRect = Rectangle.Empty;
                IntPtr liveWallHwnd = openPlayerLive ? IntPtr.Zero : FindLiveWallpaperHwnd(screenRect, out liveWallRect);
                long nowWidgetMs = Environment.TickCount64;
                if (!openPlayerLive && liveWallHwnd == IntPtr.Zero &&
                    _outputBitmap != null &&
                    _lastWallpaperGen == wpGen &&
                    _lastScreenRect == screenRect &&
                    _lastW == capW && _lastH == capH &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    _lastTheme == SurfaceTheme.LiquidGlass)
                {
                    DrawOutput(targetGraphics, dipX, dipY, dipW, dipH);
                    return true;
                }
                if ((openPlayerLive || liveWallHwnd != IntPtr.Zero) &&
                    _outputBitmap != null &&
                    _lastScreenRect == screenRect &&
                    _lastW == capW && _lastH == capH &&
                    MathF.Abs(safeBlur - _lastBlur) < 0.4f &&
                    (nowWidgetMs - _lastRecomputeMs) < (openPlayerLive ? 1050 : 350))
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
                    // Prefer live video wallpaper (OpenPixel wallpaper process, Wallpaper Engine, Lively)
                    // when active, falling back cleanly to the static desktop wallpaper.
                    captured = TryCropWallpaperToCapBits(screenRect, capW, capH);
                    if (liveWallHwnd != IntPtr.Zero)
                    {
                        bool needLivePrint;
                        lock (_printLock)
                        {
                            needLivePrint = _printWinBmp == null || _lastPrintHwnd != liveWallHwnd || (nowWidgetMs - _lastPrintMs) >= 350;
                        }
                        if (needLivePrint) KickAsyncPrintWindow(liveWallHwnd, liveWallRect);
                        lock (_printLock)
                        {
                            if (_printWinBmp != null && _lastPrintHwnd == liveWallHwnd)
                            {
                                Rectangle useR = _printWinRect.IsEmpty ? liveWallRect : _printWinRect;
                                Rectangle inter = Rectangle.Intersect(screenRect, useR);
                                if (inter.Width > 0 && inter.Height > 0)
                                {
                                    float bx = (float)_printWinBmp.Width / Math.Max(1, useR.Width);
                                    float by = (float)_printWinBmp.Height / Math.Max(1, useR.Height);
                                    int srcX = Math.Clamp((int)MathF.Round((inter.Left - useR.Left) * bx), 0, Math.Max(0, _printWinBmp.Width - 1));
                                    int srcY = Math.Clamp((int)MathF.Round((inter.Top - useR.Top) * by), 0, Math.Max(0, _printWinBmp.Height - 1));
                                    int srcW = Math.Clamp((int)MathF.Ceiling(inter.Width * bx), 1, Math.Max(1, _printWinBmp.Width - srcX));
                                    int srcH = Math.Clamp((int)MathF.Ceiling(inter.Height * by), 1, Math.Max(1, _printWinBmp.Height - srcY));
                                    using var cg = Graphics.FromHdc(_capDc);
                                    cg.InterpolationMode = InterpolationMode.Bilinear;
                                    cg.DrawImage(_printWinBmp, new Rectangle(0, 0, capW, capH), new Rectangle(srcX, srcY, srcW, srcH), GraphicsUnit.Pixel);
                                    captured = true;
                                }
                            }
                        }
                    }
                    if (!captured)
                    {
                        captured = Win32Layered.StretchBlt(
                            _capDc, 0, 0, capW, capH,
                            screenDc, screenRect.Left, screenRect.Top, screenRect.Width, screenRect.Height,
                            0x00CC0020);
                    }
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
                _lastWallpaperGen = System.Threading.Volatile.Read(ref _wallpaperGeneration);
                _lastRecomputeMs = nowWidgetMs;

                var rawInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                var premulInfo = new SKImageInfo(capW, capH, SKColorType.Bgra8888, SKAlphaType.Premul);
                using SKImage rawImg = SKImage.FromPixels(rawInfo, _capBits, capW * 4);
                if (rawImg == null) return false;

                // Crystal-clear optical glass blur (wallpaper curves refract visibly around all 4 edges, never muddy grey)
                float sigma = Math.Clamp(safeBlur * 0.14f, 0.8f, 4.5f);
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
            ReleaseCaptureBuffer();
            _blurSurface?.Dispose();
            _blurSurface = null;
            _blurSurfW = 0;
            _blurSurfH = 0;
            _outputBitmap?.Dispose();
            _outputBitmap = null;
            _zoneBitmap?.Dispose();
            _zoneBitmap = null;
            _renderedSceneEpoch = -1;
            _lastCaptureTopHwnd = IntPtr.Zero;
            lock (_behindLock)
            {
                _behindBmp?.Dispose();
                _behindBmp = null;
                _behindTopHwnd = IntPtr.Zero;
                _behindCapMs = 0;
            }
            lock (_printLock)
            {
                _printWinBmp?.Dispose();
                _printWinBmp = null;
                _lastPrintHwnd = IntPtr.Zero;
            }
            lock (WallpaperSync)
            {
                _wallpaperFullCache?.Dispose();
                _wallpaperFullCache = null;
                _wallpaperCachedPath = "";
                _lastWallpaperCheckMs = 0;
            }
            _lastHash = 0;
            _lastW = 0;
            _lastH = 0;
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
            _outputBitmap?.Dispose();
            _outputBitmap = null;
            _zoneBitmap?.Dispose();
            _zoneBitmap = null;
            lock (_behindLock)
            {
                _behindBmp?.Dispose();
                _behindBmp = null;
                _behindTopHwnd = IntPtr.Zero;
                _behindCapMs = 0;
            }
            lock (_printLock)
            {
                _printWinBmp?.Dispose();
                _printWinBmp = null;
                _lastPrintHwnd = IntPtr.Zero;
            }
            lock (WallpaperSync)
            {
                _wallpaperFullCache?.Dispose();
                _wallpaperFullCache = null;
                _wallpaperCachedPath = "";
                _lastWallpaperCheckMs = 0;
            }
        }
    }
}
