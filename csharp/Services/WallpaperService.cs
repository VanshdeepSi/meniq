using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.UI;
using SkiaSharp;

namespace OpenPixel.Services
{
    // Static desktop wallpaper manager. It keeps the existing live-video wallpaper
    // untouched; applying a still image simply turns the video layer off.
    public static class WallpaperService
    {
        public static readonly string[] Fits = { "Fill", "Fit", "Span", "Center", "Tile" };
        private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".heic", ".heif" };
        private static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov", ".webm", ".avi", ".wmv" };
        private static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".heic", ".heif", ".mp4", ".mkv", ".mov", ".webm", ".avi", ".wmv" };

        public static bool IsVideoFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string ext = Path.GetExtension(path);
            return VideoExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsImageFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string ext = Path.GetExtension(path);
            return ImageExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsSupportedMediaFile(string path) => IsImageFile(path) || IsVideoFile(path);

        public static void RecordRecentWallpaper(GlobalAppState state, string path)
        {
            if (state?.Settings == null || string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.GetFullPath(path.Trim());
                if (!File.Exists(full)) return;
                lock (state.SyncRoot)
                {
                    state.Settings.RecentWallpapers ??= new List<string>();
                    state.Settings.RecentWallpapers.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                    state.Settings.RecentWallpapers.Insert(0, full);
                    if (state.Settings.RecentWallpapers.Count > 10)
                        state.Settings.RecentWallpapers.RemoveRange(10, state.Settings.RecentWallpapers.Count - 10);
                }
            }
            catch { }
        }

        public static bool ApplyLocalMediaFile(GlobalAppState state, string filePath)
        {
            if (state == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
            if (IsVideoFile(filePath))
            {
                try
                {
                    lock (state.SyncRoot)
                    {
                        state.Settings.ProceduralWallpaperTheme = 0;
                        state.Settings.LiveShaderId = "";
                        state.Settings.ActiveBuiltInWallpaper = "";
                        state.Settings.ActiveDesktopTemplateId = "";
                        state.Settings.MonitorVideoWallpapers?.Clear();
                        state.Settings.LiveVideoWallpaperPath = filePath;
                        state.Settings.LiveVideoWallpaperEnabled = true;
                        state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
                        state.WallpaperError = "";
                    }
                    RecordRecentWallpaper(state, filePath);
                    ConfigManager.SaveAtomic(state);
                    try { AuxiliaryWindows.UpdateLiveVideoWallpaper(state); } catch { }
                    try { AuxiliaryWindows.UpdateProceduralWallpaper(state); } catch { }
                    WallpaperSyncService.NotifyWallpaperChanged(filePath);
                    SkiaLiquidGlass.InvalidateWallpaperCache();
                    WindowsSystemHooks.RequestUiWake();
                    return true;
                }
                catch { return false; }
            }

            if (IsImageFile(filePath))
            {
                lock (state.SyncRoot)
                {
                    state.Settings.ActiveBuiltInWallpaper = "";
                    state.Settings.ActiveDesktopTemplateId = "";
                }
                RecordRecentWallpaper(state, filePath);
                return ApplyImageFile(state, filePath);
            }
            return false;
        }
        private static readonly object ScanGate = new();

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIni);

        public static void EnsureFiles(GlobalAppState state, bool force = false)
        {
            if (state == null) return;
            long now = ConfigManager.GetTickMs();
            string folder = CurrentFolder(state);
            lock (state.SyncRoot)
            {
                if (!force && state.WallpaperFiles.Count > 0 && now - state.WallpaperScanMs < 30000) return;
            }
            lock (ScanGate)
            {
                var files = new List<string>();
                try
                {
                    if (Directory.Exists(folder))
                    {
                        foreach (string file in Directory.EnumerateFiles(folder))
                        {
                            string ext = Path.GetExtension(file);
                            if (Extensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
                                files.Add(file);
                            if (files.Count >= 300) break;
                        }
                    }
                }
                catch { }
                files.Sort(StringComparer.OrdinalIgnoreCase);
                lock (state.SyncRoot)
                {
                    state.WallpaperFiles.Clear();
                    state.WallpaperFiles.AddRange(files);
                    state.Settings.WallpaperIndex = files.Count == 0 ? 0 : Math.Clamp(state.Settings.WallpaperIndex, 0, files.Count - 1);
                    state.WallpaperScanMs = now;
                }
            }
        }

        public static string CurrentFolder(GlobalAppState state)
        {
            string folder = state?.Settings?.WallpaperFolder;
            if (string.IsNullOrWhiteSpace(folder))
                folder = ConfigManager.GetTemplatesDirectory(state?.Settings);
            return folder ?? "";
        }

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

        private static bool TrySetMonitorWallpaper(int monitorIndex, string imagePath)
        {
            try
            {
                var dw = (IDesktopWallpaper)new DesktopWallpaperCom();
                uint count = dw.GetMonitorDevicePathCount();
                if (monitorIndex >= 0 && (uint)monitorIndex < count)
                {
                    string monId = dw.GetMonitorDevicePathAt((uint)monitorIndex);
                    if (!string.IsNullOrEmpty(monId))
                    {
                        dw.SetWallpaper(monId, imagePath);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static void Apply(GlobalAppState state, int index, int targetMonitor = -1)
        {
            if (state == null) return;
            EnsureFiles(state, force: true);
            string path;
            lock (state.SyncRoot)
            {
                if (state.WallpaperFiles.Count == 0) return;
                index = ((index % state.WallpaperFiles.Count) + state.WallpaperFiles.Count) % state.WallpaperFiles.Count;
                path = state.WallpaperFiles[index];
            }
            if (!File.Exists(path)) return;

            try
            {
                if (IsVideoFile(path))
                {
                    lock (state.SyncRoot)
                    {
                        state.Settings.WallpaperIndex = index;
                        state.WallpaperPage = index / 6;
                        state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
                        state.WallpaperError = "";
                        state.Settings.MonitorVideoWallpapers ??= new Dictionary<int, string>();
                        if (targetMonitor < 0)
                        {
                            // All monitors play this video
                            state.Settings.MonitorVideoWallpapers.Clear();
                            state.Settings.LiveVideoWallpaperPath = path;
                        }
                        else
                        {
                            // Specific monitor plays this video
                            state.Settings.MonitorVideoWallpapers[targetMonitor] = path;
                            if (string.IsNullOrWhiteSpace(state.Settings.LiveVideoWallpaperPath))
                                state.Settings.LiveVideoWallpaperPath = path;
                        }
                        state.Settings.LiveVideoWallpaperEnabled = true;
                    }
                    ConfigManager.SaveAtomic(state);
                    try { AuxiliaryWindows.UpdateLiveVideoWallpaper(state); } catch { }
                    WallpaperSyncService.NotifyWallpaperChanged(path);
                    SkiaLiquidGlass.InvalidateWallpaperCache();
                    WindowsSystemHooks.RequestUiWake();
                    return;
                }

                string usable = PrepareForWindows(path);
                ApplyStyle(state.Settings.WallpaperFit);
                bool ok = targetMonitor >= 0
                    ? (TrySetMonitorWallpaper(targetMonitor, usable) || SystemParametersInfo(0x0014, 0, usable, 0x01 | 0x02))
                    : SystemParametersInfo(0x0014, 0, usable, 0x01 | 0x02);
                if (!ok) throw new InvalidOperationException("Windows rejected the wallpaper.");

                bool updateVideo;
                lock (state.SyncRoot)
                {
                    state.Settings.WallpaperIndex = index;
                    state.WallpaperPage = index / 6;
                    state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
                    state.WallpaperError = "";
                    state.Settings.MonitorVideoWallpapers ??= new Dictionary<int, string>();
                    if (targetMonitor < 0)
                    {
                        updateVideo = state.Settings.LiveVideoWallpaperEnabled;
                        state.Settings.LiveVideoWallpaperEnabled = false;
                        state.Settings.MonitorVideoWallpapers.Clear();
                    }
                    else
                    {
                        // Remove video from just this monitor (keep video running on other monitors if any!)
                        state.Settings.MonitorVideoWallpapers.Remove(targetMonitor);
                        bool anyVideoLeft = state.Settings.MonitorVideoWallpapers.Values.Any(v => !string.IsNullOrWhiteSpace(v) && File.Exists(v));
                        updateVideo = state.Settings.LiveVideoWallpaperEnabled;
                        if (!anyVideoLeft) state.Settings.LiveVideoWallpaperEnabled = false;
                    }
                }
                ConfigManager.SaveAtomic(state);
                if (updateVideo)
                {
                    try { AuxiliaryWindows.UpdateLiveVideoWallpaper(state); } catch { }
                }
                WallpaperSyncService.NotifyWallpaperChanged(usable);
                SkiaLiquidGlass.InvalidateWallpaperCache();
                try { AuxiliaryWindows.SyncWallpaperChangeIfNeeded(state, force: true); } catch { }
                WindowsSystemHooks.RequestUiWake();
            }
            catch (Exception ex)
            {
                lock (state.SyncRoot) state.WallpaperError = "Wallpaper: " + ex.Message;
                WindowsSystemHooks.RequestUiWake();
            }
        }

        public static string EnsureNativeWallpaperFormat(string imagePath, string preferredOutDir = null)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return "";
            string ext = Path.GetExtension(imagePath).ToLowerInvariant();
            if (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp")
                return imagePath;

            try
            {
                string convDir = !string.IsNullOrWhiteSpace(preferredOutDir)
                    ? preferredOutDir
                    : Path.Combine(ConfigManager.GetAppDataDirectory(), "wallpapers");
                Directory.CreateDirectory(convDir);
                string jpgOut = Path.Combine(convDir, Path.GetFileNameWithoutExtension(imagePath) + "_native.jpg");
                if (!File.Exists(jpgOut))
                {
                    using var img = SKImage.FromEncodedData(imagePath);
                    if (img != null)
                    {
                        using SKData jpgData = img.Encode(SKEncodedImageFormat.Jpeg, 98);
                        if (jpgData != null)
                        {
                            using var fs = File.Create(jpgOut);
                            jpgData.SaveTo(fs);
                            fs.Flush(flushToDisk: true);
                        }
                    }
                    else
                    {
                        using var wicBmp = ShelfThumbCacheService.TryDecodeWithWicAsync(imagePath, 3840).GetAwaiter().GetResult();
                        if (wicBmp != null)
                        {
                            using var wicImg = SKImage.FromBitmap(wicBmp);
                            using SKData jpgData = wicImg?.Encode(SKEncodedImageFormat.Jpeg, 96);
                            if (jpgData != null)
                            {
                                using var fs = File.Create(jpgOut);
                                jpgData.SaveTo(fs);
                                fs.Flush(flushToDisk: true);
                            }
                        }
                    }
                }
                bool hasValidJpg = File.Exists(jpgOut) && new FileInfo(jpgOut).Length > 2048;
                if (!hasValidJpg)
                {
                    try { if (File.Exists(jpgOut)) File.Delete(jpgOut); } catch { }
                    return "";
                }
                return jpgOut;
            }
            catch { return ""; }
        }

        public static string GetTempWallpaperDir() => Path.Combine(Path.GetTempPath(), "meniq");

        public static string SaveAsRotatingTempWallpaperJpg(byte[] rawBytes, string templateId)
        {
            if (rawBytes == null || rawBytes.Length < 512) return "";
            try
            {
                string dir = GetTempWallpaperDir();
                Directory.CreateDirectory(dir);
                var cleanSlugSb = new System.Text.StringBuilder();
                foreach (char c in (templateId ?? "wall").ToLowerInvariant())
                    cleanSlugSb.Append(char.IsLetterOrDigit(c) ? c : '-');
                string slug = cleanSlugSb.ToString().Trim('-');
                if (string.IsNullOrEmpty(slug)) slug = "wall";

                string outPath = Path.Combine(dir, $"active_wall_{slug}_{DateTime.UtcNow.Ticks}.jpg");
                bool encoded = false;
                try
                {
                    using var img = SKImage.FromEncodedData(rawBytes);
                    if (img != null)
                    {
                        using SKData jpg = img.Encode(SKEncodedImageFormat.Jpeg, 96);
                        if (jpg != null)
                        {
                            using var fs = File.Create(outPath);
                            jpg.SaveTo(fs);
                            fs.Flush(true);
                            encoded = true;
                        }
                    }
                    else
                    {
                        // WIC fallback (handles HEIC/AVIF/progressive formats SKImage may reject)
                        string probeTmp = Path.Combine(dir, $"probe_{Guid.NewGuid():N}.img");
                        try
                        {
                            File.WriteAllBytes(probeTmp, rawBytes);
                            using var wicBmp = ShelfThumbCacheService.TryDecodeWithWicAsync(probeTmp, 3840).GetAwaiter().GetResult();
                            if (wicBmp != null)
                            {
                                using var wicImg = SKImage.FromBitmap(wicBmp);
                                using SKData jpg = wicImg?.Encode(SKEncodedImageFormat.Jpeg, 96);
                                if (jpg != null)
                                {
                                    using var fs = File.Create(outPath);
                                    jpg.SaveTo(fs);
                                    fs.Flush(true);
                                    encoded = true;
                                }
                            }
                        }
                        finally { try { if (File.Exists(probeTmp)) File.Delete(probeTmp); } catch { } }
                    }
                }
                catch { encoded = false; }

                if (!encoded || !File.Exists(outPath) || new FileInfo(outPath).Length <= 2048)
                {
                    try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                    return "";
                }
                return outPath;
            }
            catch { return ""; }
        }

        public static string SaveAsRotatingTempLiveVideo(byte[] rawBytes, string templateId, string ext = ".mp4")
        {
            if (rawBytes == null || rawBytes.Length < 1024) return "";
            try
            {
                string dir = GetTempWallpaperDir();
                Directory.CreateDirectory(dir);
                var cleanSlugSb = new System.Text.StringBuilder();
                foreach (char c in (templateId ?? "live").ToLowerInvariant())
                    cleanSlugSb.Append(char.IsLetterOrDigit(c) ? c : '-');
                string slug = cleanSlugSb.ToString().Trim('-');
                if (string.IsNullOrEmpty(slug)) slug = "live";
                string safeExt = string.IsNullOrWhiteSpace(ext) ? ".mp4" : (ext.StartsWith(".") ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant());
                if (safeExt != ".mp4" && safeExt != ".webm" && safeExt != ".mov") safeExt = ".mp4";

                string outPath = Path.Combine(dir, $"active_live_{slug}_{DateTime.UtcNow.Ticks}{safeExt}");
                File.WriteAllBytes(outPath, rawBytes);
                return File.Exists(outPath) ? outPath : "";
            }
            catch { return ""; }
        }

        public static void CleanupOldTempLiveVideos(string keepFilePath = "")
        {
            try
            {
                string dir = GetTempWallpaperDir();
                if (!Directory.Exists(dir)) return;
                string keepNorm = string.IsNullOrWhiteSpace(keepFilePath) ? "" : Path.GetFullPath(keepFilePath);
                foreach (string f in Directory.GetFiles(dir, "active_live_*.*"))
                {
                    try
                    {
                        if (!string.Equals(Path.GetFullPath(f), keepNorm, StringComparison.OrdinalIgnoreCase))
                            File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void CleanupOldTempWallpapers(string keepFilePath)
        {
            try
            {
                string dir = GetTempWallpaperDir();
                if (!Directory.Exists(dir)) return;
                string keepNorm = string.IsNullOrWhiteSpace(keepFilePath) ? "" : Path.GetFullPath(keepFilePath);
                foreach (string f in Directory.GetFiles(dir, "active_wall_*.*"))
                {
                    try
                    {
                        if (!string.Equals(Path.GetFullPath(f), keepNorm, StringComparison.OrdinalIgnoreCase))
                            File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static bool ApplyImageFile(GlobalAppState state, string imagePath, int targetMonitor = -1, bool clearLiveModes = true)
        {
            if (state == null || string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return false;
            try
            {
                string resolved = EnsureNativeWallpaperFormat(imagePath);
                if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
                {
                    lock (state.SyncRoot) { state.WallpaperError = "Wallpaper file could not be decoded."; }
                    return false;
                }

                ApplyStyle(string.IsNullOrWhiteSpace(state.Settings.WallpaperFit) ? "fill" : state.Settings.WallpaperFit);
                bool appliedCom = false;
                if (targetMonitor >= 0)
                {
                    appliedCom = TrySetMonitorWallpaper(targetMonitor, resolved);
                }
                else
                {
                    try
                    {
                        var dw = (IDesktopWallpaper)new DesktopWallpaperCom();
                        uint count = dw.GetMonitorDevicePathCount();
                        for (uint i = 0; i < count; ++i)
                        {
                            string monId = dw.GetMonitorDevicePathAt(i);
                            if (!string.IsNullOrEmpty(monId))
                            {
                                dw.SetWallpaper(monId, resolved);
                                appliedCom = true;
                            }
                        }
                    }
                    catch { appliedCom = false; }
                }
                if (!appliedCom)
                    SystemParametersInfo(0x0014, 0, resolved, 0x01 | 0x02);

                // Delete all prior temp active_wall_* files so local disk stays spotless (zero buildup!)
                CleanupOldTempWallpapers(resolved);

                if (clearLiveModes)
                {
                    lock (state.SyncRoot)
                    {
                        state.Settings.LiveVideoWallpaperEnabled = false;
                        state.Settings.ProceduralWallpaperTheme = 0;
                        state.Settings.LiveShaderId = "";
                        state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
                        state.WallpaperError = "";
                    }
                    ConfigManager.SaveAtomic(state);
                    try { AuxiliaryWindows.UpdateLiveVideoWallpaper(state); } catch { }
                    try { AuxiliaryWindows.UpdateProceduralWallpaper(state); } catch { }
                }
                else
                {
                    lock (state.SyncRoot)
                    {
                        state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
                        state.WallpaperError = "";
                    }
                }
                WallpaperSyncService.NotifyWallpaperChanged(resolved);
                SkiaLiquidGlass.InvalidateWallpaperCache();
                try { AuxiliaryWindows.SyncWallpaperChangeIfNeeded(state, force: true); } catch { }
                WindowsSystemHooks.RequestUiWake();
                return true;
            }
            catch { return false; }
        }

        public static void Next(GlobalAppState state)
        {
            int next;
            lock (state.SyncRoot) next = state.Settings.WallpaperIndex + 1;
            Apply(state, next);
        }

        public static void SetFit(GlobalAppState state, string fit)
        {
            if (state == null) return;
            string clean = Fits.Contains(fit, StringComparer.OrdinalIgnoreCase)
                ? Fits.First(f => f.Equals(fit, StringComparison.OrdinalIgnoreCase))
                : "Fill";
            state.Settings.WallpaperFit = clean;
            ApplyStyle(clean);
            if (state.WallpaperFiles.Count > 0)
                Apply(state, state.Settings.WallpaperIndex);
            ConfigManager.SaveAtomic(state);
        }

        public static void Tick(GlobalAppState state)
        {
            if (state == null) return;
            int minutes = state.Settings.WallpaperRotationMinutes;
            if (minutes <= 0 || state.Settings.LiveVideoWallpaperEnabled) return;
            EnsureFiles(state);
            if (state.WallpaperFiles.Count < 2) return;
            long last = state.Settings.WallpaperLastChangeMs;
            if (last <= 0)
            {
                state.Settings.WallpaperLastChangeMs = ConfigManager.GetTickMs();
                return;
            }
            if (ConfigManager.GetTickMs() - last < minutes * 60_000L) return;
            Next(state);
        }

        private static void ApplyStyle(string fit)
        {
            string style = "10", tile = "0";
            switch ((fit ?? "").ToLowerInvariant())
            {
                case "fit": style = "6"; break;
                case "stretch": style = "2"; break;
                case "center": style = "0"; break;
                case "tile": style = "0"; tile = "1"; break;
                case "span": style = "22"; break;
                default: style = "10"; break;
            }
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true);
                key?.SetValue("WallpaperStyle", style, RegistryValueKind.String);
                key?.SetValue("TileWallpaper", tile, RegistryValueKind.String);
            }
            catch { }
        }

        private static string PrepareForWindows(string path)
        {
            string ext = Path.GetExtension(path);
            if (!ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".gif", StringComparison.OrdinalIgnoreCase))
                return path;

            string cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "meniq", "wallpaper-cache");
            Directory.CreateDirectory(cacheDir);
            string stamp = File.GetLastWriteTimeUtc(path).Ticks.ToString();
            string output = Path.Combine(cacheDir, "wp-" + Math.Abs((long)(path + stamp).GetHashCode()) + ".png");
            if (File.Exists(output)) return output;

            if (ext.Equals(".gif", StringComparison.OrdinalIgnoreCase))
            {
                using var gifImage = Image.FromFile(path);
                using var frame = new Bitmap(gifImage.Width, gifImage.Height);
                using (var g = Graphics.FromImage(frame)) g.DrawImage(gifImage, 0, 0, gifImage.Width, gifImage.Height);
                frame.Save(output, ImageFormat.Png);
                return output;
            }

            using var input = File.OpenRead(path);
            using var bitmap = SKBitmap.Decode(input);
            if (bitmap == null) return path;
            using var image = SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(output);
            png.SaveTo(fs);
            return output;
        }
    }
}
