using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;

namespace OpenPixel.Services
{
    /// <summary>
    /// Windows 11 EcoQoS opt-out, integrated-GPU affinity, AC/Battery power profile,
    /// and live monitor refresh-rate adaptation (60Hz battery <-> 144Hz+ AC).
    /// </summary>
    public static class PowerAndDisplayProfile
    {
        private const int ProcessPowerThrottlingClass = 4;
        private const uint ProcessPowerThrottlingCurrentVersion = 1;
        private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
        private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

        private const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODEW
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UNSIGNED_RATIO
        {
            public uint uiNumerator;
            public uint uiDenominator;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_TIMING_INFO_MINI
        {
            public uint cbSize;
            public UNSIGNED_RATIO rateRefresh;
            public ulong qpcRefreshPeriod;
            public UNSIGNED_RATIO rateCompose;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(
            IntPtr hProcess,
            int ProcessInformationClass,
            ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
            int ProcessInformationSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessInformation(
            IntPtr hProcess,
            int ProcessInformationClass,
            ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
            int ProcessInformationSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsExW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEXW
        {
            public uint cbSize;
            public int rcLeft, rcTop, rcRight, rcBottom;
            public int rcWorkLeft, rcWorkTop, rcWorkRight, rcWorkBottom;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref byte pTimingInfo);

        /// <summary>
        /// Allows automated tests to verify battery vs AC rendering paths cleanly.
        /// </summary>
        public static bool? SimulateBatteryOverrideForTest { get; set; }

        /// <summary>
        /// Suppresses battery smoked-glass fallback inside Glass Variance --self-test probe.
        /// </summary>
        public static bool BypassBatteryProfileForGlassProbe { get; set; }

        /// <summary>
        /// Opts meniq out of Windows 11 EcoQoS / Efficiency Mode throttling so non-foreground
        /// overlay windows (WS_EX_NOACTIVATE) are never starved onto throttled E-cores on battery.
        /// </summary>
        public static bool EnsureZeroEcoQoSThrottling()
        {
            try
            {
                var ppt = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = ProcessPowerThrottlingCurrentVersion,
                    ControlMask = ProcessPowerThrottlingExecutionSpeed | ProcessPowerThrottlingIgnoreTimerResolution,
                    StateMask = 0u
                };
                return SetProcessInformation(
                    GetCurrentProcess(),
                    ProcessPowerThrottlingClass,
                    ref ppt,
                    Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            }
            catch
            {
                return false;
            }
        }

        public static bool TryQueryPowerThrottlingState(IntPtr processHandle, out uint controlMask, out uint stateMask)
        {
            controlMask = 0;
            stateMask = 0;
            try
            {
                IntPtr h = processHandle == IntPtr.Zero ? GetCurrentProcess() : processHandle;
                var info = new PROCESS_POWER_THROTTLING_STATE { Version = ProcessPowerThrottlingCurrentVersion };
                if (GetProcessInformation(h, ProcessPowerThrottlingClass, ref info, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>()))
                {
                    controlMask = info.ControlMask;
                    stateMask = info.StateMask;
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static bool TryQueryPowerThrottlingState(out uint controlMask, out uint stateMask)
            => TryQueryPowerThrottlingState(IntPtr.Zero, out controlMask, out stateMask);

        /// <summary>
        /// Forces DirectX/Windows adapter selection for meniq.exe onto Power Saving (iGPU)
        /// so hovering taskbar/notch never wakes a sleeping discrete GPU on battery.
        /// </summary>
        public static void EnsureIntegratedGpuPreference()
        {
            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                    exe = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exe)) return;

                using RegistryKey key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\DirectX\UserGpuPreferences");
                if (key == null) return;
                object cur = key.GetValue(exe);
                if (cur is not string s || !s.Contains("GpuPreference=1", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(exe, "GpuPreference=1;");
            }
            catch { }
        }

        public static bool IsBatteryLowPowerActive(GlobalAppState state)
        {
            if (BypassBatteryProfileForGlassProbe) return false;
            if (SimulateBatteryOverrideForTest.HasValue)
                return SimulateBatteryOverrideForTest.Value;
            if (state?.Telemetry == null) return false;
            return state.Telemetry.HasBattery && !state.Telemetry.IsCharging;
        }

        /// <summary>
        /// True only when Windows Battery Saver is actually enabled (or under test override),
        /// so normal unplugged battery mode keeps crystal-clear cached Liquid Glass at ~0% idle GPU.
        /// </summary>
        public static bool IsBatterySaverActiveForEffects(GlobalAppState state)
        {
            if (BypassBatteryProfileForGlassProbe) return false;
            if (SimulateBatteryOverrideForTest.HasValue)
                return SimulateBatteryOverrideForTest.Value;
            return state?.Settings?.PauseEffectsOnBattery == true && IsWindowsBatterySaverActive();
        }

        public static float QueryMonitorRefreshHz(IntPtr hwnd, Screen fallbackScreen = null)
        {
            float hz = 0.0f;
            try
            {
                string devName = null;
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr hMon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
                    if (hMon != IntPtr.Zero)
                    {
                        var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
                        if (GetMonitorInfoW(hMon, ref mi) && !string.IsNullOrWhiteSpace(mi.szDevice))
                            devName = mi.szDevice;
                    }
                }
                if (string.IsNullOrWhiteSpace(devName))
                    devName = (fallbackScreen ?? Screen.PrimaryScreen)?.DeviceName;

                if (!string.IsNullOrWhiteSpace(devName))
                {
                    var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                    if ((EnumDisplaySettingsExW(devName, ENUM_CURRENT_SETTINGS, ref dm, 0) ||
                         EnumDisplaySettingsW(devName, ENUM_CURRENT_SETTINGS, ref dm)) &&
                        dm.dmDisplayFrequency >= 24)
                    {
                        hz = dm.dmDisplayFrequency;
                    }
                }

                // Prefer DWM exact fractional rate (e.g. 143.998Hz / 239.96Hz) when matching integer display frequency.
                byte[] raw = new byte[292];
                BitConverter.TryWriteBytes(raw, 292);
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref raw[0]) == 0)
                {
                    uint num = BitConverter.ToUInt32(raw, 4);
                    uint den = BitConverter.ToUInt32(raw, 8);
                    if (den > 0 && num > 0)
                    {
                        float dwmHz = (float)num / den;
                        if (hz <= 0.0f || MathF.Abs(dwmHz - hz) <= 3.0f)
                            hz = dwmHz;
                    }
                }
            }
            catch { }

            return Math.Clamp(hz > 24.0f ? hz : 60.0f, 30.0f, 360.0f);
        }

        public static float RefreshDisplayRefreshRate(GlobalAppState state, Screen targetScreen = null, IntPtr hwnd = default)
        {
            float hz = QueryMonitorRefreshHz(hwnd, targetScreen);
            if (state != null)
            {
                state.CurrentRefreshHz = hz;
                state.IsOnBattery = IsBatteryLowPowerActive(state);
            }
            return hz;
        }

        public static int GetAdaptiveTimerIntervalMs(GlobalAppState state)
        {
            float hz = state != null && state.CurrentRefreshHz >= 30.0f ? state.CurrentRefreshHz : 60.0f;
            bool onBattery = IsBatteryLowPowerActive(state);
            if (onBattery)
                hz = Math.Min(hz, 60.0f);
            return Math.Clamp((int)MathF.Floor(1000.0f / hz) - 1, 2, 16);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS_EX
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS_EX lpSystemPowerStatus);

        public static bool IsWindowsBatterySaverActive()
        {
            try
            {
                return GetSystemPowerStatus(out var s) && (s.SystemStatusFlag & 1) != 0;
            }
            catch { return false; }
        }
    }

    public static class DisplayRefreshProfile
    {
        public static float GetMonitorHz(IntPtr hwnd, Screen fallbackScreen = null)
            => PowerAndDisplayProfile.QueryMonitorRefreshHz(hwnd, fallbackScreen);

        public static double GetTargetFrameMs(float hz)
            => 1000.0 / Math.Clamp(hz, 30.0f, 360.0f);
    }

    /// <summary>
    /// Precision DwmFlush() VBlank pacer with VRR / early-return Stopwatch guard.
    /// Sleeps at 0% CPU when idle; locks cleanly from 60Hz through 360Hz while waking.
    /// </summary>
    public sealed class DwmVSyncPacer : IDisposable
    {
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private readonly string _threadName;
        private readonly uint _messageId;
        private readonly Func<float> _getRefreshHz;
        private readonly ManualResetEventSlim _wake = new(false);
        private Thread _thread;
        private IntPtr _hwnd;
        private int _queued;
        private bool _highResHeld;
        private volatile bool _disposed;

        public DwmVSyncPacer(string threadName, uint messageId, Func<float> getRefreshHz)
        {
            _threadName = threadName;
            _messageId = messageId;
            _getRefreshHz = getRefreshHz ?? (() => 60.0f);
        }

        public bool IsAwake => _wake.IsSet && !_disposed;

        public void SetHwnd(IntPtr hwnd) => Volatile.Write(ref _hwnd, hwnd);

        public void Wake(IntPtr hwnd)
        {
            if (_disposed) return;
            if (hwnd != IntPtr.Zero) Volatile.Write(ref _hwnd, hwnd);
            EnsureThreadStarted();
            if (!_highResHeld)
            {
                _highResHeld = true;
                Win32Layered.BeginHighResolutionTimer();
            }
            _wake.Set();
        }

        public void Sleep()
        {
            _wake.Reset();
            if (_highResHeld)
            {
                _highResHeld = false;
                Win32Layered.EndHighResolutionTimer();
            }
        }

        public void AckTick() => Interlocked.Exchange(ref _queued, 0);

        private void EnsureThreadStarted()
        {
            if (_thread != null || _disposed) return;
            _thread = new Thread(PumpLoop)
            {
                IsBackground = true,
                Name = _threadName,
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }

        private void PumpLoop()
        {
            long nextTargetTs = 0;
            while (!_disposed)
            {
                try { _wake.Wait(); }
                catch { break; }
                if (_disposed) break;

                float hz = Math.Clamp(_getRefreshHz(), 30.0f, 360.0f);
                double targetMs = 1000.0 / hz;
                long targetTicks = Math.Max(1L, (long)Math.Round(Stopwatch.Frequency / (double)hz));

                long t0 = Stopwatch.GetTimestamp();
                int hr = DwmFlush();
                long t1 = Stopwatch.GetTimestamp();
                double elapsedMs = (t1 - t0) * 1000.0 / Stopwatch.Frequency;

                if (hr < 0 || elapsedMs < targetMs * 0.60)
                {
                    if (nextTargetTs == 0 || (t1 - nextTargetTs) > targetTicks * 2)
                        nextTargetTs = t0 + targetTicks;
                    else
                        nextTargetTs += targetTicks;

                    while (!_disposed && _wake.IsSet)
                    {
                        long nowTs = Stopwatch.GetTimestamp();
                        if (nowTs >= nextTargetTs) break;
                        double remMs = (nextTargetTs - nowTs) * 1000.0 / Stopwatch.Frequency;
                        if (remMs > 2.2) Thread.Sleep((int)(remMs - 1.2));
                        else Thread.SpinWait(24);
                    }
                }
                else
                {
                    nextTargetTs = t1;
                }

                if (_disposed || !_wake.IsSet)
                {
                    nextTargetTs = 0;
                    continue;
                }

                IntPtr hwnd = Volatile.Read(ref _hwnd);
                if (hwnd != IntPtr.Zero && Interlocked.CompareExchange(ref _queued, 1, 0) == 0)
                {
                    if (!PostMessageW(hwnd, _messageId, IntPtr.Zero, IntPtr.Zero))
                        Interlocked.Exchange(ref _queued, 0);
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Sleep();
            try { _wake.Set(); } catch { }
        }
    }
}
