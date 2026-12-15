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
        private static long _lastStatCheckMs;
        private static long _lastForcedInvalidateMs;
        private static int _reloadInFlight;
        private static int _watcherInitialized;
        private static FileSystemWatcher _themesWatcher;

        public static string LastResolvedWallpaperPath => Volatile.Read(ref _currentSnapshot)?.ResolvedPath ?? "";
        public static DateTime LastResolvedWallpaperUtc => Volatile.Read(ref _currentSnapshot)?.LastWriteUtc ?? DateTime.MinValue;

        public static void EnsureInitialized()
        {
            if (Interlocked.Exchange(ref _watcherInitialized, 1) == 1) return;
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

                    float down = MathF.Min(1.0f, MathF.Min(960.0f / Math.Max(1, monitorBounds.Width), 540.0f / Math.Max(1, monitorBounds.Height)));
                    int w = Math.Max(64, (int)MathF.Round(monitorBounds.Width * down));
                    int h = Math.Max(64, (int)MathF.Round(monitorBounds.Height * down));
                    byte[] pixels = new byte[w * h * 4];

                    using (var scaled = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                    {
                        using (var g = Graphics.FromImage(scaled))
                        {
                            g.Clear(Color.Black);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.HighQuality;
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
                            {
                                Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), pixels, y * rowBytes, rowBytes);
                            }
                        }
                        finally
                        {
                            scaled.UnlockBits(bd);
                        }
                    }

                    // Force Alpha = 0xFF cleanly so Skia never sees A=0 on any decoded pixel
                    for (int i = 3; i < pixels.Length; i += 4)
                        pixels[i] = 0xFF;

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
    }
}
