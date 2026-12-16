using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.UI;
using SkiaSharp;

namespace OpenPixel.Services
{
    public sealed class WallpaperSnapshot
    {
        public string ResolvedPath { get; init; } = "";
        public DateTime LastWriteUtc { get; init; } = DateTime.MinValue;
        public long FileLength { get; init; }
        public Rectangle MonitorBounds { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public byte[] BgraOpaque { get; init; } = Array.Empty<byte>();
        public long Generation { get; init; }
    }

    /// <summary>
    /// Event-driven, lock-free live Windows wallpaper tracker.
    /// Resolves via IDesktopWallpaper.GetWallpaper -> SPI_GETDESKWALLPAPER -> TranscodedWallpaper,
    /// watches TranscodedWallpaper via FileSystemWatcher + WM_SETTINGCHANGE + 5s metadata stat,
    /// and publishes immutable BGRA (forced Alpha=255) snapshots via Volatile/Interlocked.
    /// </summary>
    public static class WallpaperSyncService
    {
        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDesktopWallpaper
        {
            void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
            uint GetMonitorDevicePathCount();
        }

        [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
        private class DesktopWallpaperCom { }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

        private static WallpaperSnapshot _currentSnapshot;
        private static long _generation = 1;
        public static long CurrentGeneration => Volatile.Read(ref _generation);
        private static long _lastStatCheckMs;
        private static long _lastForcedInvalidateMs;
        private static int _reloadInFlight;
        private static int _watcherInitialized;
        private static FileSystemWatcher _themesWatcher;
        private static readonly string ActiveRecordPath = Path.Combine(ConfigManager.GetAppDataDirectory(), "active_wallpaper.json");

        // ONE shared immutable pre-blurred wallpaper SKImage (<= 480x270, ~0.5 MB RAM) shared by
        // Notch, Taskbar, and Settings. Maintained cleanly on the single WinForms UI thread so it
        // is never disposed mid-draw and never re-blurred per animation frame.
        private static SKImage _sharedBlurredWallpaperImg;
        private static Bitmap _sharedBlurredWallpaperBmp;
        private static SKImage _pendingBlurredWallpaperImg;
        private static long _sharedBlurredGen = -1;
        private static int _sharedBlurredBlurKey = -1;
        private static long _pendingBlurGen = -1;
        private static int _pendingBlurKey = -1;
        private static int _blurBakeInFlight;
        private static Rectangle _sharedBlurredMonitorBounds;

        private sealed class ActiveWallpaperRecord
        {
            public string Path { get; set; } = "";
            public long UpdatedUtcTicks { get; set; }
        }

        private static void SaveActiveWallpaperRecord(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try
            {
                string dir = Path.GetDirectoryName(ActiveRecordPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = System.Text.Json.JsonSerializer.Serialize(new ActiveWallpaperRecord
                {
                    Path = path,
                    UpdatedUtcTicks = DateTime.UtcNow.Ticks
                });
                File.WriteAllText(ActiveRecordPath, json);
            }
            catch { }
        }

        private static bool TryReadActiveWallpaperRecord(out string path, out long ticks)
        {
            path = "";
            ticks = 0;
            try
            {
                if (!File.Exists(ActiveRecordPath)) return false;
                var rec = System.Text.Json.JsonSerializer.Deserialize<ActiveWallpaperRecord>(File.ReadAllText(ActiveRecordPath));
                if (rec != null && !string.IsNullOrWhiteSpace(rec.Path) && File.Exists(rec.Path))
                {
                    path = rec.Path;
                    ticks = rec.UpdatedUtcTicks;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static string TryQueryDesktopWallpaperCom(int monitorIndex)
        {
            string QueryOnce()
            {
                try
                {
                    var dw = (IDesktopWallpaper)new DesktopWallpaperCom();
                    uint count = dw.GetMonitorDevicePathCount();
                    if (count > 0)
                    {
                        uint idx = (uint)Math.Clamp(monitorIndex, 0, (int)count - 1);
                        string monId = dw.GetMonitorDevicePathAt(idx);
                        if (!string.IsNullOrEmpty(monId))
                        {
                            string p = dw.GetWallpaper(monId);
                            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                                return p;
                        }
                    }
                }
                catch { }
                return null;
            }

            string direct = QueryOnce();
            if (direct != null) return direct;

            // Background ThreadPool workers are MTA; if COM activation requires STA, query quickly on a short-lived STA thread.
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            {
                string staResult = "";
                try
                {
                    var th = new Thread(() => { staResult = QueryOnce() ?? ""; })
                    {
                        IsBackground = true,
                        Name = "MeniqWallpaperComProbe"
                    };
                    th.SetApartmentState(ApartmentState.STA);
                    th.Start();
                    th.Join(250);
                }
                catch { }
                if (!string.IsNullOrWhiteSpace(staResult) && File.Exists(staResult))
                    return staResult;
            }
            return "";
        }

        public static void PruneStaleWallpaperCaches()
        {
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "meniq");
                if (Directory.Exists(tempDir))
                {
                    string[] files = Directory.GetFiles(tempDir, "active_wall_*");
                    if (files.Length > 1)
                    {
                        Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
                        for (int i = 1; i < files.Length; ++i)
                        {
                            try { File.Delete(files[i]); } catch { }
                        }
                    }
                }
            }
            catch { }
            try
            {
                string cacheDir = Path.Combine(ConfigManager.GetAppDataDirectory(), "cache");
                if (Directory.Exists(cacheDir))
                {
                    foreach (string f in Directory.GetFiles(cacheDir, "*wall*"))
                    {
                        try
                        {
                            if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours >= 6)
                                File.Delete(f);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        public static void RequestFreshCheckIfStale()
        {
            Volatile.Write(ref _lastStatCheckMs, 0L);
            var snap = Volatile.Read(ref _currentSnapshot);
            Rectangle mon = snap != null && !snap.MonitorBounds.IsEmpty
                ? snap.MonitorBounds
                : (System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));
            KickAsyncReload(mon, force: false);
        }

        public static string LastResolvedWallpaperPath => Volatile.Read(ref _currentSnapshot)?.ResolvedPath ?? "";
        public static DateTime LastResolvedWallpaperUtc => Volatile.Read(ref _currentSnapshot)?.LastWriteUtc ?? DateTime.MinValue;

        public static void EnsureInitialized()
        {
            if (Interlocked.Exchange(ref _watcherInitialized, 1) == 1) return;
            PruneStaleWallpaperCaches();
            try
            {
                string themesDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "Themes");
                if (Directory.Exists(themesDir))
                {
                    _themesWatcher = new FileSystemWatcher(themesDir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                        EnableRaisingEvents = true
                    };
                    _themesWatcher.Changed += (_, e) =>
                    {
                        if (string.IsNullOrEmpty(e.Name) ||
                            e.Name.Contains("Transcoded", StringComparison.OrdinalIgnoreCase))
                        {
                            NotifyWallpaperChanged("");
                        }
                    };
                    _themesWatcher.Created += (_, _) => NotifyWallpaperChanged("");
                    _themesWatcher.Renamed += (_, _) => NotifyWallpaperChanged("");
                }
            }
            catch { }
        }

        public static void NotifyWallpaperChanged(string newPath = "")
        {
            if (!string.IsNullOrWhiteSpace(newPath) && File.Exists(newPath))
                SaveActiveWallpaperRecord(newPath);
            Volatile.Write(ref _lastForcedInvalidateMs, Environment.TickCount64);
            Volatile.Write(ref _lastStatCheckMs, 0L);
            Interlocked.Increment(ref _generation);
            var snap = Volatile.Read(ref _currentSnapshot);
            Rectangle mon = snap != null && !snap.MonitorBounds.IsEmpty
                ? snap.MonitorBounds
                : (System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080));
            KickAsyncReload(mon, force: true);
        }

        public static string ResolveActiveWallpaperPath(GlobalAppState state, int monitorIndex = 0)
        {
            try
            {
                if (state?.Settings?.LiveVideoWallpaperEnabled == true)
                {
                    string liveFrame = Path.Combine(ConfigManager.GetAppDataDirectory(), "live_wallpaper_frame.jpg");
                    if (File.Exists(liveFrame))
                    {
                        DateTime utc = File.GetLastWriteTimeUtc(liveFrame);
                        if ((DateTime.UtcNow - utc).TotalSeconds <= 60)
                            return liveFrame;
                    }
                }
            }
            catch { }

            string comPath = TryQueryDesktopWallpaperCom(monitorIndex);
            if (!string.IsNullOrWhiteSpace(comPath) && File.Exists(comPath))
                return comPath;

            try
            {
                if (TryReadActiveWallpaperRecord(out string recPath, out long recTicks))
                {
                    string transcodedCheck = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
                    long tcTicks = File.Exists(transcodedCheck) ? File.GetLastWriteTimeUtc(transcodedCheck).Ticks : 0;
                    if (recTicks >= tcTicks - TimeSpan.FromSeconds(3).Ticks)
                        return recPath;
                }
            }
            catch { }

            try
            {
                using var deskKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                string regPath = deskKey?.GetValue("WallPaper") as string;
                if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath))
                    return regPath;
            }
            catch { }

            try
            {
                var sb = new StringBuilder(520);
                if (SystemParametersInfoW(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0))
                {
                    string p = sb.ToString().TrimEnd('\0');
                    if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                        return p;
                }
            }
            catch { }

            try
            {
                string transcoded = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
                if (File.Exists(transcoded)) return transcoded;
            }
            catch { }

            return "";
        }

        /// <summary>
        /// Non-blocking snapshot getter for UI/render threads. Never waits on a lock or performs disk I/O
        /// synchronously if a cached snapshot exists; triggers async stat/reload every 5s.
        /// </summary>
        public static WallpaperSnapshot GetSnapshotNonBlocking(Rectangle monitorBounds)
        {
            EnsureInitialized();
            WallpaperSnapshot snap = Volatile.Read(ref _currentSnapshot);
            long now = Environment.TickCount64;
            bool liveWp = GlobalAppState.Instance?.Settings?.LiveVideoWallpaperEnabled == true;
            long statIntervalMs = liveWp ? 1000 : 5000;
            long lastCheck = Volatile.Read(ref _lastStatCheckMs);

            if (snap == null || snap.MonitorBounds != monitorBounds || (now - lastCheck) >= statIntervalMs)
            {
                Volatile.Write(ref _lastStatCheckMs, now);
                KickAsyncReload(monitorBounds, force: snap == null || snap.MonitorBounds != monitorBounds);
            }
            return Volatile.Read(ref _currentSnapshot);
        }

        private static void KickAsyncReload(Rectangle monitorBounds, bool force)
        {
            if (Interlocked.CompareExchange(ref _reloadInFlight, 1, 0) != 0)
                return;

            Task.Run(() =>
            {
                try
                {
                    GlobalAppState st = GlobalAppState.Instance;
                    int monIdx = st?.Settings?.MonitorIndex ?? 0;
                    string path = ResolveActiveWallpaperPath(st, monIdx);
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

                    var fi = new FileInfo(path);
                    DateTime mtime = fi.LastWriteTimeUtc;
                    long fLen = fi.Length;

                    WallpaperSnapshot existing = Volatile.Read(ref _currentSnapshot);
                    if (!force &&
                        existing != null &&
                        string.Equals(existing.ResolvedPath, path, StringComparison.OrdinalIgnoreCase) &&
                        existing.LastWriteUtc == mtime &&
                        existing.FileLength == fLen &&
                        existing.MonitorBounds == monitorBounds)
                    {
                        return;
                    }

                    byte[] bytes = File.ReadAllBytes(path);
                    using var ms = new MemoryStream(bytes);
                    using var raw = Image.FromStream(ms);

                    const int maxW = 480;
                    const int maxH = 270;
                    float down = MathF.Min(1.0f, MathF.Min((float)maxW / Math.Max(1, monitorBounds.Width), (float)maxH / Math.Max(1, monitorBounds.Height)));
                    int w = Math.Max(64, (int)MathF.Round(monitorBounds.Width * down));
                    int h = Math.Max(64, (int)MathF.Round(monitorBounds.Height * down));
                    byte[] pixels = DecodeScaledOpaqueWallpaperBgra(path, w, h);
                    if (pixels == null || pixels.Length != w * h * 4) return;

                    long nextGen = Interlocked.Increment(ref _generation);
                    var nextSnap = new WallpaperSnapshot
                    {
                        ResolvedPath = path,
                        LastWriteUtc = mtime,
                        FileLength = fLen,
                        MonitorBounds = monitorBounds,
                        Width = w,
                        Height = h,
                        BgraOpaque = pixels,
                        Generation = nextGen
                    };
                    Volatile.Write(ref _currentSnapshot, nextSnap);
                    float curBlur = GlobalAppState.Instance?.Settings?.GlassBlurRadius ?? 20.0f;
                    PrebakeSharedBlurredWallpaperSync(nextSnap, curBlur);
                    SkiaLiquidGlass.NotifySceneChanged();
                    try { WindowsSystemHooks.RequestUiWake(); } catch { }
                    try { AuxiliaryWindows.RequestTaskbarGlassWake(); } catch { }
                }
                catch { }
                finally
                {
                    Volatile.Write(ref _reloadInFlight, 0);
                }
            });
        }

        private static unsafe byte[] DecodeScaledOpaqueWallpaperBgra(string path, int w, int h)
        {
            byte[] pixels = new byte[w * h * 4];
            try
            {
                using var stream = File.OpenRead(path);
                using var codec = SKCodec.Create(stream);
                if (codec != null)
                {
                    SKImageInfo origInfo = codec.Info;
                    float ratio = MathF.Max((float)w / Math.Max(1, origInfo.Width), (float)h / Math.Max(1, origInfo.Height));
                    SKSizeI scaledDim = codec.GetScaledDimensions(Math.Clamp(ratio * 1.25f, 0.05f, 1.0f));
                    var decodeInfo = new SKImageInfo(Math.Max(1, scaledDim.Width), Math.Max(1, scaledDim.Height), SKColorType.Bgra8888, SKAlphaType.Premul);
                    using var decoded = new SKBitmap(decodeInfo);
                    if (codec.GetPixels(decodeInfo, decoded.GetPixels()) is SKCodecResult.Success or SKCodecResult.IncompleteInput)
                    {
                        using var rawImg = SKImage.FromBitmap(decoded);
                        using var targetSurf = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
                        if (rawImg != null && targetSurf != null)
                        {
                            float scale = MathF.Max((float)w / Math.Max(1, decodeInfo.Width), (float)h / Math.Max(1, decodeInfo.Height));
                            float dw = decodeInfo.Width * scale;
                            float dh = decodeInfo.Height * scale;
                            float dx = (w - dw) * 0.5f;
                            float dy = (h - dh) * 0.5f;
                            targetSurf.Canvas.Clear(SKColors.Black);
                            targetSurf.Canvas.DrawImage(rawImg, new SKRect(dx, dy, dx + dw, dy + dh), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                            targetSurf.Flush();

                            var pmInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                            fixed (byte* dst = pixels)
                            {
                                targetSurf.ReadPixels(pmInfo, (IntPtr)dst, w * 4, 0, 0);
                            }
                            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 0xFF;
                            return pixels;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var raw = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
                using var scaled = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(scaled))
                {
                    g.Clear(Color.Black);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    float scale = MathF.Max((float)w / Math.Max(1, raw.Width), (float)h / Math.Max(1, raw.Height));
                    float dw = raw.Width * scale;
                    float dh = raw.Height * scale;
                    g.DrawImage(raw, (w - dw) * 0.5f, (h - dh) * 0.5f, dw, dh);
                }
                var bd = scaled.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int rowBytes = w * 4;
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), pixels, y * rowBytes, rowBytes);
                }
                finally { scaled.UnlockBits(bd); }
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 0xFF;
                return pixels;
            }
            catch { return null; }
        }

        private static unsafe SKImage BuildBlurredWallpaperImageCore(WallpaperSnapshot snap, float blurRadiusPx)
        {
            if (snap == null || snap.BgraOpaque == null || snap.Width <= 0 || snap.Height <= 0) return null;
            int w = snap.Width;
            int h = snap.Height;
            float safeBlur = Math.Clamp(blurRadiusPx, 0.0f, 40.0f);
            float sigma = safeBlur <= 0.25f ? 0.0f : Math.Clamp((safeBlur / 40.0f) * 11.0f, 0.35f, 11.0f);

            var rawInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var outInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            fixed (byte* p = snap.BgraOpaque)
            {
                using SKImage rawImg = SKImage.FromPixels(rawInfo, (IntPtr)p, w * 4);
                if (rawImg == null) return null;
                using SKSurface surf = SKSurface.Create(outInfo);
                if (surf == null) return null;
                surf.Canvas.Clear(SKColors.Black);
                using var paint = new SKPaint { IsAntialias = false };
                float[] sat =
                {
                    1.28f, -0.24f, -0.04f, 0f, 0f,
                   -0.08f,  1.12f, -0.04f, 0f, 0f,
                   -0.08f, -0.24f,  1.32f, 0f, 0f,
                    0f,     0f,     0f,    1f, 0f
                };
                using SKColorFilter cf = SKColorFilter.CreateColorMatrix(sat);
                using SKImageFilter bf = sigma > 0.25f ? SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp) : null;
                paint.ColorFilter = cf;
                paint.ImageFilter = bf;
                surf.Canvas.DrawImage(rawImg, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
                surf.Flush();
                return surf.Snapshot();
            }
        }

        private static void PrebakeSharedBlurredWallpaperSync(WallpaperSnapshot snap, float blurRadiusPx)
        {
            int bKey = (int)MathF.Round(Math.Clamp(blurRadiusPx, 0.0f, 40.0f) * 2.0f);
            SKImage baked = BuildBlurredWallpaperImageCore(snap, blurRadiusPx);
            if (baked == null) return;
            Volatile.Write(ref _pendingBlurGen, snap.Generation);
            Volatile.Write(ref _pendingBlurKey, bKey);
            Interlocked.Exchange(ref _pendingBlurredWallpaperImg, baked)?.Dispose();
        }

        /// <summary>
        /// UI-thread accessor returning ONE shared immutable 480x270 pre-blurred wallpaper SKImage (~0.5 MB).
        /// Recomputes asynchronously ONLY when wallpaper changes or GlassBlurRadius moves; old images are disposed cleanly.
        /// </summary>
        public static SKImage AcquireSharedBlurredWallpaperUi(Rectangle monitorBounds, float blurRadiusPx, out Rectangle snapshotMonitorBounds)
        {
            WallpaperSnapshot snap = GetSnapshotNonBlocking(monitorBounds);
            int blurKey = (int)MathF.Round(Math.Clamp(blurRadiusPx, 0.0f, 40.0f) * 2.0f);

            // Consume any completed background pre-bake cleanly on the UI thread
            SKImage ready = Interlocked.Exchange(ref _pendingBlurredWallpaperImg, null);
            if (ready != null)
            {
                _sharedBlurredWallpaperImg?.Dispose();
                _sharedBlurredWallpaperImg = ready;
                _sharedBlurredWallpaperBmp?.Dispose();
                _sharedBlurredWallpaperBmp = null;
                _sharedBlurredGen = Volatile.Read(ref _pendingBlurGen);
                _sharedBlurredBlurKey = Volatile.Read(ref _pendingBlurKey);
                if (snap != null) _sharedBlurredMonitorBounds = snap.MonitorBounds;
            }

            if (snap != null && (_sharedBlurredWallpaperImg == null || _sharedBlurredGen != snap.Generation || _sharedBlurredBlurKey != blurKey))
            {
                if (_sharedBlurredWallpaperImg == null)
                {
                    // First paint: bake immediately (~0.5ms for 480x270) so frame 1 is glass-ready
                    SKImage first = BuildBlurredWallpaperImageCore(snap, blurRadiusPx);
                    if (first != null)
                    {
                        _sharedBlurredWallpaperImg = first;
                        _sharedBlurredWallpaperBmp?.Dispose();
                        _sharedBlurredWallpaperBmp = null;
                        _sharedBlurredGen = snap.Generation;
                        _sharedBlurredBlurKey = blurKey;
                        _sharedBlurredMonitorBounds = snap.MonitorBounds;
                    }
                }
                else if (Interlocked.CompareExchange(ref _blurBakeInFlight, 1, 0) == 0)
                {
                    WallpaperSnapshot capSnap = snap;
                    float capBlur = blurRadiusPx;
                    int capKey = blurKey;
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            SKImage next = BuildBlurredWallpaperImageCore(capSnap, capBlur);
                            if (next != null)
                            {
                                Volatile.Write(ref _pendingBlurGen, capSnap.Generation);
                                Volatile.Write(ref _pendingBlurKey, capKey);
                                Interlocked.Exchange(ref _pendingBlurredWallpaperImg, next)?.Dispose();
                                try { WindowsSystemHooks.RequestUiWake(); } catch { }
                                try { AuxiliaryWindows.RequestTaskbarGlassWake(); } catch { }
                            }
                        }
                        catch { }
                        finally { Volatile.Write(ref _blurBakeInFlight, 0); }
                    });
                }
            }

            snapshotMonitorBounds = _sharedBlurredMonitorBounds.IsEmpty ? monitorBounds : _sharedBlurredMonitorBounds;
            return _sharedBlurredWallpaperImg;
        }

        public static unsafe Bitmap AcquireSharedBlurredWallpaperBitmapUi(Rectangle monitorBounds, float blurRadiusPx, out Rectangle snapshotMonitorBounds)
        {
            SKImage skImg = AcquireSharedBlurredWallpaperUi(monitorBounds, blurRadiusPx, out snapshotMonitorBounds);
            if (skImg == null) return null;
            if (_sharedBlurredWallpaperBmp != null &&
                _sharedBlurredWallpaperBmp.Width == skImg.Width &&
                _sharedBlurredWallpaperBmp.Height == skImg.Height)
            {
                return _sharedBlurredWallpaperBmp;
            }
            _sharedBlurredWallpaperBmp?.Dispose();
            _sharedBlurredWallpaperBmp = null;
            try
            {
                var bmp = new Bitmap(skImg.Width, skImg.Height, PixelFormat.Format32bppPArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var pm = new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    skImg.ReadPixels(pm, bd.Scan0, bd.Stride, 0, 0);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                _sharedBlurredWallpaperBmp = bmp;
            }
            catch { }
            return _sharedBlurredWallpaperBmp;
        }

        public static float SampleRegionLuminance(Rectangle screenRect, Rectangle monBounds)
        {
            WallpaperSnapshot snap = Volatile.Read(ref _currentSnapshot);
            if (snap == null || snap.BgraOpaque == null || snap.Width <= 0 || snap.Height <= 0 || monBounds.Width <= 0 || monBounds.Height <= 0)
                return 0.16f;
            float u0 = Math.Clamp((float)(screenRect.Left - monBounds.Left) / monBounds.Width, 0.0f, 1.0f);
            float u1 = Math.Clamp((float)(screenRect.Right - monBounds.Left) / monBounds.Width, 0.0f, 1.0f);
            float v0 = Math.Clamp((float)(screenRect.Top - monBounds.Top) / monBounds.Height, 0.0f, 1.0f);
            float v1 = Math.Clamp((float)(screenRect.Bottom - monBounds.Top) / monBounds.Height, 0.0f, 1.0f);
            int x0 = Math.Clamp((int)(u0 * (snap.Width - 1)), 0, snap.Width - 1);
            int x1 = Math.Clamp((int)(u1 * (snap.Width - 1)), x0, snap.Width - 1);
            int y0 = Math.Clamp((int)(v0 * (snap.Height - 1)), 0, snap.Height - 1);
            int y1 = Math.Clamp((int)(v1 * (snap.Height - 1)), y0, snap.Height - 1);
            double sum = 0.0;
            int n = 0;
            byte[] buf = snap.BgraOpaque;
            for (int sy = 0; sy < 3; ++sy)
            {
                int y = y0 + (y1 - y0) * sy / 2;
                int row = y * snap.Width * 4;
                for (int sx = 0; sx < 4; ++sx)
                {
                    int x = x0 + (x1 - x0) * sx / 3;
                    int idx = row + x * 4;
                    if (idx + 2 < buf.Length)
                    {
                        sum += (0.2126 * buf[idx + 2] + 0.7152 * buf[idx + 1] + 0.0722 * buf[idx]) / 255.0;
                        ++n;
                    }
                }
            }
            return n > 0 ? Math.Clamp((float)(sum / n), 0.0f, 1.0f) : 0.16f;
        }
    }
}
