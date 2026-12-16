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
        private static double _sumUiTickMs;
        private static int _uiTickCount;
        private static readonly double[] _uiTickRing = new double[128];
        private static int _uiTickRingPos;
        private static int _uiTickRingCount;
        private static readonly object TickSync = new();
        private static int _tbSlideRedrawCount;
        private static bool _notchBackdropNonNull;
        private static byte _notchBackdropAlpha;
        private static bool _taskbarBackdropNonNull;

        private static long _cpuSampleLastTs;
        private static TimeSpan _cpuSampleLastTime;
        private static double _restingIdleCpuPct;
        private static double _restingMediaCpuPct;
        private static double _musicTabOpenCpuPct;
        private static double _trayOpenCpuPct;
        private static int _taskbarDesktopShownY;
        private static int _taskbarEdgeRevealShownY;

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
            lock (TickSync)
            {
                if (ms > _maxUiTickMs) _maxUiTickMs = ms;
                _sumUiTickMs += ms;
                ++_uiTickCount;
                _uiTickRing[_uiTickRingPos] = ms;
                _uiTickRingPos = (_uiTickRingPos + 1) % _uiTickRing.Length;
                if (_uiTickRingCount < _uiTickRing.Length) ++_uiTickRingCount;
            }
            if (ms > 50.0 && Interlocked.Increment(ref _slowTickWarnings) <= 8)
            {
                string line = $"[{DateTime.Now:HH:mm:ss.fff}] [SlowUiTick] UiTickMs={ms:F2}\r\n";
                AppendAsync(line, resetFile: false);
            }
        }

        private static void ComputeTickStats(out double avgMs, out double p95Ms, out double maxMs)
        {
            lock (TickSync)
            {
                maxMs = _maxUiTickMs;
                avgMs = _uiTickCount > 0 ? (_sumUiTickMs / _uiTickCount) : 0.0;
                if (_uiTickRingCount == 0)
                {
                    p95Ms = 0.0;
                    return;
                }
                double[] copy = new double[_uiTickRingCount];
                Array.Copy(_uiTickRing, copy, _uiTickRingCount);
                Array.Sort(copy);
                int idx = Math.Clamp((int)Math.Ceiling(copy.Length * 0.95) - 1, 0, copy.Length - 1);
                p95Ms = copy[idx];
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
            Volatile.Write(ref _tbSlideRedrawCount, 0);
        }

        public static void OnTaskbarSlideFrame()
        {
            if (_tbTrackingSlide) Interlocked.Increment(ref _tbSlideFrames);
        }

        public static void OnTaskbarSlideRedraw()
        {
            if (_tbTrackingSlide) Interlocked.Increment(ref _tbSlideRedrawCount);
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

        public static void ReportTaskbarShownY(bool isEdgeReveal, int shownY)
        {
            if (isEdgeReveal) Volatile.Write(ref _taskbarEdgeRevealShownY, shownY);
            else Volatile.Write(ref _taskbarDesktopShownY, shownY);
        }

        public static void SampleCpuUsage(GlobalAppState state)
        {
            try
            {
                long nowTs = Stopwatch.GetTimestamp();
                using var proc = Process.GetCurrentProcess();
                TimeSpan cpuTime = proc.TotalProcessorTime;
                if (_cpuSampleLastTs > 0)
                {
                    double wallSec = Stopwatch.GetElapsedTime(_cpuSampleLastTs, nowTs).TotalSeconds;
                    if (wallSec < 0.25) return;
                    double deltaCpu = (cpuTime - _cpuSampleLastTime).TotalSeconds;
                    double pct = Math.Clamp((deltaCpu / Math.Max(0.1, wallSec)) / Math.Max(1, Environment.ProcessorCount) * 100.0, 0.0, 100.0);
                    if (state != null)
                    {
                        if (OpenPixel.UI.AuxiliaryWindows.IsTrayOverflowOpen)
                            _trayOpenCpuPct = pct;
                        else if (state.IslandOpen && state.ShownPanel == PanelId.Music)
                            _musicTabOpenCpuPct = pct;
                        else if (!state.IslandOpen)
                        {
                            if (state.Media.HasSession && state.Media.IsPlaying)
                                _restingMediaCpuPct = pct;
                            else
                                _restingIdleCpuPct = pct;
                        }
                    }
                }
                _cpuSampleLastTs = nowTs;
                _cpuSampleLastTime = cpuTime;
            }
            catch { }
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

            float monHz = state != null && state.CurrentRefreshHz >= 24.0f
                ? state.CurrentRefreshHz
                : DisplayRefreshProfile.GetMonitorHz(IntPtr.Zero);
            ComputeTickStats(out double avgMs, out double p95Ms, out double maxMs);
            double achievedFps = 0.0;
            if (notchFrames > 0 && notchDurMs > 1.0)
                achievedFps = notchFrames / (notchDurMs / 1000.0);
            else if (tbFrames > 0 && tbDurMs > 1.0)
                achievedFps = tbFrames / (tbDurMs / 1000.0);
            int slideRedraws = Volatile.Read(ref _tbSlideRedrawCount);
            SampleCpuUsage(state);
            double wsMb = 0.0, privMb = 0.0, managedMb = 0.0, skiaMb = 0.0;
            try
            {
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
                managedMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                skiaMb = SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed() / (1024.0 * 1024.0);
            }
            catch { }

            var sb = new StringBuilder();
            sb.AppendLine($"=== [{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {stage} ===");
            sb.AppendLine($"RunningExePath: {Environment.ProcessPath ?? ""}");
            sb.AppendLine($"Version: {AppVersion.Value} · #{AppVersion.GitHash}");
            sb.AppendLine($"WorkingSetMB: {wsMb:F1}");
            sb.AppendLine($"PrivateMemoryMB: {privMb:F1}");
            sb.AppendLine($"ManagedHeapMB: {managedMb:F1}");
            sb.AppendLine($"SkiaCacheMB: {skiaMb:F2}");
            sb.AppendLine($"RestingIdleCpuPct: {_restingIdleCpuPct:F2}");
            sb.AppendLine($"RestingMediaCpuPct: {_restingMediaCpuPct:F2}");
            sb.AppendLine($"MusicTabOpenCpuPct: {_musicTabOpenCpuPct:F2}");
            sb.AppendLine($"TrayOpenCpuPct: {_trayOpenCpuPct:F2}");
            sb.AppendLine($"TaskbarDesktopShownY: {Volatile.Read(ref _taskbarDesktopShownY)}");
            sb.AppendLine($"TaskbarEdgeRevealShownY: {Volatile.Read(ref _taskbarEdgeRevealShownY)}");
            sb.AppendLine($"ActiveAnimAvgTickMs: {avgMs:F2}");
            sb.AppendLine($"DesktopOccludedPaused: {WindowsSystemHooks.LastDesktopOccluded}");
            sb.AppendLine($"LiveBehindWindowBlur: {s?.LiveBehindWindowBlur ?? false}");
            sb.AppendLine($"ShowActiveCallIndicator: {s?.ShowActiveCallIndicator ?? true}");
            sb.AppendLine($"ActiveCallDetected: {state?.Sensors.MicActive ?? false} ({state?.Sensors.MicAppName ?? ""})");
            sb.AppendLine($"DetectedMonitorHz: {monHz:F2}");
            sb.AppendLine($"ResolvedWallpaperPath: {wpPath}");
            sb.AppendLine($"WallpaperLastWriteUtc: {(wpMtime == DateTime.MinValue ? "unknown" : wpMtime.ToString("O"))}");
            sb.AppendLine("PrintWindowCallsCount: 0");
            sb.AppendLine($"AvgUiTickMs: {avgMs:F2}");
            sb.AppendLine($"P95UiTickMs: {p95Ms:F2}");
            sb.AppendLine($"MaxUiTickMs: {maxMs:F2}");
            sb.AppendLine($"AchievedAnimFps: {achievedFps:F1}");
            sb.AppendLine($"TaskbarSlideRedrawCount: {slideRedraws}");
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
