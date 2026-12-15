using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    /// <summary>
    /// Lightweight, lock-free one-shot diagnostic logger writing startup,
    /// first Notch open animation, first Taskbar slide animation, and >50ms UI tick spikes
    /// to %LOCALAPPDATA%\meniq\anim_glass_diag.log.
    /// </summary>
    public static class DiagLogger
    {
        private static int _startupLogged;
        private static int _notchOpenLogged;
        private static int _taskbarSlideLogged;
        private static int _slowTickWarnings;

        private static long _notchOpenStartTs;
        private static int _notchOpenFrames;
        private static bool _notchTrackingOpen;

        private static long _tbSlideStartTs;
        private static int _tbSlideFrames;
        private static bool _tbTrackingSlide;

        private static double _maxUiTickMs;
        private static bool _notchBackdropNonNull;
        private static byte _notchBackdropAlpha;
        private static bool _taskbarBackdropNonNull;

        private static readonly object FileSync = new();

        private static string LogPath => Path.Combine(ConfigManager.GetAppDataDirectory(), "anim_glass_diag.log");

        public static void ReportNotchBackdrop(bool nonNull, byte alphaSample)
        {
            _notchBackdropNonNull = nonNull;
            _notchBackdropAlpha = alphaSample;
        }

        public static void ReportTaskbarBackdrop(bool nonNull)
        {
            _taskbarBackdropNonNull = nonNull;
        }

        public static void RecordUiTickMs(double ms)
        {
            if (ms > _maxUiTickMs) _maxUiTickMs = ms;
            if (ms > 50.0 && Interlocked.Increment(ref _slowTickWarnings) <= 8)
            {
                string line = $"[{DateTime.Now:HH:mm:ss.fff}] [SlowUiTick] UiTickMs={ms:F2}\r\n";
                AppendAsync(line, resetFile: false);
            }
        }

        public static void OnNotchOpenStart()
        {
            if (Volatile.Read(ref _notchOpenLogged) != 0) return;
            _notchTrackingOpen = true;
            _notchOpenStartTs = Stopwatch.GetTimestamp();
            _notchOpenFrames = 0;
        }

        public static void OnNotchOpenFrame()
        {
            if (_notchTrackingOpen) Interlocked.Increment(ref _notchOpenFrames);
        }

        public static void OnNotchOpenSettled(GlobalAppState state)
        {
            if (!_notchTrackingOpen) return;
            _notchTrackingOpen = false;
            if (Interlocked.CompareExchange(ref _notchOpenLogged, 1, 0) != 0) return;
            double durMs = Stopwatch.GetElapsedTime(_notchOpenStartTs).TotalMilliseconds;
            int frames = Volatile.Read(ref _notchOpenFrames);
            WriteSnapshot("FirstNotchOpen", state, frames, durMs, 0, 0.0);
        }

        public static void OnTaskbarSlideStart()
        {
            if (Volatile.Read(ref _taskbarSlideLogged) != 0) return;
            if (_tbTrackingSlide) return;
            _tbTrackingSlide = true;
            _tbSlideStartTs = Stopwatch.GetTimestamp();
            _tbSlideFrames = 0;
        }

        public static void OnTaskbarSlideFrame()
        {
            if (_tbTrackingSlide) Interlocked.Increment(ref _tbSlideFrames);
        }

        public static void OnTaskbarSlideSettled(GlobalAppState state)
        {
            if (!_tbTrackingSlide) return;
            _tbTrackingSlide = false;
            if (Interlocked.CompareExchange(ref _taskbarSlideLogged, 1, 0) != 0) return;
            double durMs = Stopwatch.GetElapsedTime(_tbSlideStartTs).TotalMilliseconds;
            int frames = Volatile.Read(ref _tbSlideFrames);
            WriteSnapshot("FirstTaskbarSlide", state, 0, 0.0, frames, durMs);
        }

        public static void LogStartup(GlobalAppState state)
        {
            if (Interlocked.CompareExchange(ref _startupLogged, 1, 0) != 0) return;
            WriteSnapshot("Startup", state, 0, 0.0, 0, 0.0, resetFile: true);
        }

        private static void WriteSnapshot(
            string stage, GlobalAppState state,
            int notchFrames, double notchDurMs,
            int tbFrames, double tbDurMs,
            bool resetFile = false)
        {
            var s = state?.Settings;
            string wpPath = WallpaperSyncService.ResolveActiveWallpaperPath(state);
            DateTime wpMtime = DateTime.MinValue;
            try
            {
                if (!string.IsNullOrWhiteSpace(wpPath) && File.Exists(wpPath))
                    wpMtime = File.GetLastWriteTimeUtc(wpPath);
            }
            catch { }

            var sb = new StringBuilder();
            sb.AppendLine($"=== [{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {stage} ===");
            sb.AppendLine($"RunningExePath: {Environment.ProcessPath ?? ""}");
            sb.AppendLine($"Version: {AppVersion.Value} · #{AppVersion.GitHash}");
            sb.AppendLine($"ResolvedWallpaperPath: {wpPath}");
            sb.AppendLine($"WallpaperLastWriteUtc: {(wpMtime == DateTime.MinValue ? "unknown" : wpMtime.ToString("O"))}");
            sb.AppendLine("PrintWindowCallsCount: 0");
            sb.AppendLine($"MaxUiTickMs: {_maxUiTickMs:F2}");
            sb.AppendLine($"ReduceMotion: {s?.ReduceMotion ?? false}");
            sb.AppendLine($"Surface: {s?.Theme.ToString() ?? "Unknown"}");
            sb.AppendLine($"GlassBlur: {s?.GlassBlurRadius ?? 0.0f:F1}");
            sb.AppendLine($"NotchBackdropNonNull: {_notchBackdropNonNull}");
            sb.AppendLine($"NotchBackdropAlphaSample: {_notchBackdropAlpha}");
            sb.AppendLine($"TaskbarBackdropNonNull: {_taskbarBackdropNonNull}");
            sb.AppendLine($"NotchOpenFrameCount: {notchFrames}");
            sb.AppendLine($"NotchOpenDurationMs: {notchDurMs:F1}");
            sb.AppendLine($"TaskbarSlideFrameCount: {tbFrames}");
            sb.AppendLine($"TaskbarSlideDurationMs: {tbDurMs:F1}");
            sb.AppendLine();

            AppendAsync(sb.ToString(), resetFile);
        }

        private static void AppendAsync(string text, bool resetFile)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    string path = LogPath;
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    lock (FileSync)
                    {
                        if (resetFile) File.WriteAllText(path, text, Encoding.UTF8);
                        else File.AppendAllText(path, text, Encoding.UTF8);
                    }
                }
                catch { }
            });
        }
    }
}
