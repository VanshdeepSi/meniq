using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;
using SkiaSharp;

namespace OpenPixel.UI
{
    // ========================================================================
    // Auxiliary window manager.
    //   1. Desktop widgets (desktop-layer hosted, per-type renderers)
    //   2. Live .mp4/.mkv video wallpaper (Media Foundation decode)
    //   3. Bottom notch taskbar (real icons, tray, status cluster)
    //   4. Detachable drawers (lyrics, stream chat, no-focus web)
    // ========================================================================
    public static class AuxiliaryWindows
    {
        private static readonly List<DesktopWidgetForm> _widgets = new();
        private static LiveVideoWallpaperForm _wallpaperForm;
        private static BottomTaskbarForm _taskbarForm;
        private static DrawerForm _lyricsDrawer;
        private static DrawerForm _chatDrawer;
        private static WebViewWindow _webWindow;
        private static string _lastWallpaperKey = "";
        private static string _lastWallpaperStamp = "";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, System.Text.StringBuilder pvParam, uint fWinIni);

        public static IReadOnlyList<DesktopWidgetForm> ActiveWidgets => _widgets;
        public static LiveVideoWallpaperForm WallpaperForm => _wallpaperForm;

        public static bool TryGetWallpaperColor(out Color color)
        {
            color = Color.Black;
            LiveVideoWallpaperForm form = _wallpaperForm;
            if (form == null || form.IsDisposed) return false;
            return form.TryGetAverageColor(out color);
        }

        public static bool IsDesktopWidgetPinned(GlobalAppState state, WidgetType type)
        {
            if (_widgets.Exists(w => !w.IsDisposed && w.WidgetType == type)) return true;
            return state?.Settings?.PinnedWidgets != null && state.Settings.PinnedWidgets.Exists(p => p != null && p.Type == (int)type);
        }

        public static void ApplyDayClockSettings(GlobalAppState state)
        {
            if (state == null) return;
            int scale = Math.Clamp(state.Settings.DayClockScalePercent, 50, 200);
            var rec = state.Settings.PinnedWidgets?.Find(p => p != null && p.Type == (int)WidgetType.DayClock);
            if (rec != null) rec.ScalePercent = scale;
            Color widgetCol = Color.FromArgb(state.Settings.DayClockAccentColorArgb);
            foreach (var form in _widgets)
            {
                if (form == null || form.IsDisposed) continue;
                form.CustomAccent = widgetCol;
                if (form.WidgetType == WidgetType.DayClock && form.ScalePercent != scale)
                    form.ApplyScale(scale);
                form.RenderNow();
            }
        }

        private static readonly Dictionary<WidgetType, WidgetPinRecord> _lastWidgetLayout = new();

        public static bool HasDesktopWidget(WidgetType type) => _widgets.Exists(w => !w.IsDisposed && w.WidgetType == type);

        public static void ToggleDesktopWidget(GlobalAppState state, WidgetType type)
        {
            DesktopWidgetForm existing = _widgets.Find(w => w.WidgetType == type);
            if (existing != null)
            {
                // Remember exact position, scale, style & per-widget color so re-enabling restores its spot!
                _lastWidgetLayout[type] = new WidgetPinRecord
                {
                    Type = (int)type,
                    X = existing.ScreenX,
                    Y = existing.ScreenY,
                    ScalePercent = existing.ScalePercent,
                    StyleMode = existing.StyleMode,
                    CustomAccentArgb = existing.CustomColorArgb != 0 ? existing.CustomColorArgb : existing.CustomAccent.ToArgb()
                };
                _widgets.Remove(existing);
                existing.Close();
                existing.Dispose();
                state.Settings.PinnedWidgets.RemoveAll(p => p.Type == (int)type);
                SaveCurrentWallpaperLayout(state);
                ConfigManager.SaveAtomic(state);
                return;
            }

            int x = 48 + _widgets.Count * 40;
            int y = 96 + _widgets.Count * 30;
            WidgetPinRecord saved = _lastWidgetLayout.TryGetValue(type, out var rec) ? rec : null;
            if (saved != null)
            {
                x = saved.X;
                y = saved.Y;
            }

            var form = new DesktopWidgetForm(state, type, x, y);
            if (saved != null)
            {
                if (saved.StyleMode != 0) form.StyleMode = saved.StyleMode;
                if (saved.ScalePercent != 100 && saved.ScalePercent >= 50) form.ApplyScale(saved.ScalePercent, keepTopLeft: true);
            }
            _widgets.Add(form);
            form.Show();
            form.AttachAndRender();
            state.Settings.PinnedWidgets.RemoveAll(p => p.Type == (int)type);
            state.Settings.PinnedWidgets.Add(new WidgetPinRecord
            {
                Type = (int)type,
                X = form.ScreenX,
                Y = form.ScreenY,
                ScalePercent = form.ScalePercent,
                StyleMode = form.StyleMode
            });
            SaveCurrentWallpaperLayout(state);
            ConfigManager.SaveAtomic(state);
        }

        // Re-creates the desktop widgets recorded in settings on launch.
        public static void RestorePinnedWidgets(GlobalAppState state)
        {
            foreach (WidgetPinRecord pin in new List<WidgetPinRecord>(state.Settings.PinnedWidgets))
            {
                if (pin == null || !Enum.IsDefined(typeof(WidgetType), pin.Type)) continue;
                WidgetType type = (WidgetType)pin.Type;
                if (_widgets.Exists(w => w.WidgetType == type)) continue;

                var form = new DesktopWidgetForm(state, type, pin.X, pin.Y);
                if (pin.StyleMode != 0) form.StyleMode = pin.StyleMode;
                if (pin.CustomAccentArgb != 0) form.CustomAccent = Color.FromArgb(pin.CustomAccentArgb);
                if (pin.ScalePercent != 100) form.ApplyScale(pin.ScalePercent, keepTopLeft: true);
                _widgets.Add(form);
                form.Show();
                form.AttachAndRender();
            }
        }

        public static void NotifyWidgetLayoutChanged(GlobalAppState state, DesktopWidgetForm form)
        {
            WidgetPinRecord record = state.Settings.PinnedWidgets.Find(p => p.Type == (int)form.WidgetType);
            if (record == null)
            {
                record = new WidgetPinRecord { Type = (int)form.WidgetType };
                state.Settings.PinnedWidgets.Add(record);
            }
            record.X = form.ScreenX;
            record.Y = form.ScreenY;
            record.ScalePercent = form.ScalePercent;
            record.StyleMode = form.StyleMode;
            record.CustomAccentArgb = form.CustomAccent.ToArgb();
            SaveCurrentWallpaperLayout(state);
        }

        public static void ForceRepaintAllWidgets(GlobalAppState state = null)
        {
            if (state != null) SaveCurrentWallpaperLayout(state);
            for (int i = _widgets.Count - 1; i >= 0; --i)
            {
                DesktopWidgetForm w = _widgets[i];
                if (w.IsDisposed) { _widgets.RemoveAt(i); continue; }
                if (w.Visible) w.ForceRenderNow();
            }
            if (_taskbarForm != null && !_taskbarForm.IsDisposed && _taskbarForm.Visible)
                _taskbarForm.RenderNow();
        }

        private static (string Key, string Stamp) GetCurrentWallpaperIdentity(GlobalAppState state)
        {
            if (state?.Settings?.LiveVideoWallpaperEnabled == true && !string.IsNullOrWhiteSpace(state.Settings.LiveVideoWallpaperPath))
            {
                string vp = state.Settings.LiveVideoWallpaperPath.Trim();
                return ("video:" + vp, "video:" + vp);
            }
            string path = "";
            try
            {
                var sb = new System.Text.StringBuilder(520);
                if (SystemParametersInfoW(0x0073, (uint)sb.Capacity, sb, 0))
                    path = sb.ToString().TrimEnd('\0');
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    string transcoded = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
                    if (File.Exists(transcoded)) path = transcoded;
                }
            }
            catch { }
            if (string.IsNullOrWhiteSpace(path)) return ("", "");
            long ticks = 0;
            try { if (File.Exists(path)) ticks = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
            // Key distinguishes distinct wallpaper files; if Windows only exposes TranscodedWallpaper, include ticks
            string key = path.EndsWith("TranscodedWallpaper", StringComparison.OrdinalIgnoreCase)
                ? path + "#" + ticks
                : path;
            return (key, path + "#" + ticks);
        }

        private static void SaveCurrentWallpaperLayout(GlobalAppState state)
        {
            if (state == null || !state.Settings.PerWallpaperWidgetLayouts) return;
            var (key, _) = GetCurrentWallpaperIdentity(state);
            if (string.IsNullOrWhiteSpace(key)) return;
            state.Settings.WallpaperLayouts ??= new Dictionary<string, WallpaperLayoutProfile>(StringComparer.OrdinalIgnoreCase);
            var copy = new List<WidgetPinRecord>();
            foreach (var p in state.Settings.PinnedWidgets)
            {
                if (p == null) continue;
                copy.Add(new WidgetPinRecord
                {
                    Type = p.Type,
                    X = p.X,
                    Y = p.Y,
                    ScalePercent = p.ScalePercent,
                    StyleMode = p.StyleMode,
                    CustomAccentArgb = p.CustomAccentArgb
                });
            }
            state.Settings.WallpaperLayouts[key] = new WallpaperLayoutProfile
            {
                Theme = state.Settings.Theme,
                PinnedWidgets = copy
            };
        }

        public static void SyncWallpaperChangeIfNeeded(GlobalAppState state, bool force = false)
        {
            if (state == null) return;
            var (key, stamp) = GetCurrentWallpaperIdentity(state);
            if (string.IsNullOrEmpty(stamp)) return;

            if (string.IsNullOrEmpty(_lastWallpaperStamp))
            {
                _lastWallpaperKey = key;
                _lastWallpaperStamp = stamp;
                return;
            }

            bool stampChanged = !string.Equals(stamp, _lastWallpaperStamp, StringComparison.OrdinalIgnoreCase);
            if (!stampChanged && !force) return;

            string prevKey = _lastWallpaperKey;
            _lastWallpaperKey = key;
            _lastWallpaperStamp = stamp;

            // Always invalidate Skia wallpaper glass cache so every widget re-syncs immediately
            SkiaLiquidGlass.InvalidateWallpaperCache();

            // Per-wallpaper widget positions & theme
            if (state.Settings.PerWallpaperWidgetLayouts &&
                !string.IsNullOrEmpty(prevKey) &&
                !string.Equals(prevKey, key, StringComparison.OrdinalIgnoreCase))
            {
                state.Settings.WallpaperLayouts ??= new Dictionary<string, WallpaperLayoutProfile>(StringComparer.OrdinalIgnoreCase);
                // Save outgoing wallpaper layout
                var outCopy = new List<WidgetPinRecord>();
                foreach (var p in state.Settings.PinnedWidgets)
                {
                    if (p == null) continue;
                    outCopy.Add(new WidgetPinRecord
                    {
                        Type = p.Type,
                        X = p.X,
                        Y = p.Y,
                        ScalePercent = p.ScalePercent,
                        StyleMode = p.StyleMode,
                        CustomAccentArgb = p.CustomAccentArgb
                    });
                }
                state.Settings.WallpaperLayouts[prevKey] = new WallpaperLayoutProfile
                {
                    Theme = state.Settings.Theme,
                    PinnedWidgets = outCopy
                };

                // Restore incoming wallpaper layout if previously saved
                if (state.Settings.WallpaperLayouts.TryGetValue(key, out WallpaperLayoutProfile saved) && saved != null)
                {
                    state.Settings.Theme = saved.Theme;
                    state.SnapThemeBlend(saved.Theme);
                    if (saved.PinnedWidgets != null)
                    {
                        ApplySavedWidgetRecords(state, saved.PinnedWidgets);
                    }
                }
                ConfigManager.SaveAtomic(state);
            }

            ForceRepaintAllWidgets();
            WindowsSystemHooks.RequestUiWake();
        }

        private static void ApplySavedWidgetRecords(GlobalAppState state, List<WidgetPinRecord> records)
        {
            var wantedTypes = new HashSet<int>();
            foreach (var r in records) if (r != null) wantedTypes.Add(r.Type);

            // Remove widgets not in the saved layout
            for (int i = _widgets.Count - 1; i >= 0; --i)
            {
                var w = _widgets[i];
                if (w.IsDisposed || !wantedTypes.Contains((int)w.WidgetType))
                {
                    _widgets.RemoveAt(i);
                    try { w.Close(); w.Dispose(); } catch { }
                }
            }

            state.Settings.PinnedWidgets.Clear();
            foreach (var rec in records)
            {
                if (rec == null || !Enum.IsDefined(typeof(WidgetType), rec.Type)) continue;
                WidgetType wt = (WidgetType)rec.Type;
                state.Settings.PinnedWidgets.Add(new WidgetPinRecord
                {
                    Type = rec.Type,
                    X = rec.X,
                    Y = rec.Y,
                    ScalePercent = rec.ScalePercent,
                    StyleMode = rec.StyleMode,
                    CustomAccentArgb = rec.CustomAccentArgb
                });

                var existing = _widgets.Find(w => !w.IsDisposed && w.WidgetType == wt);
                if (existing != null)
                {
                    existing.StyleMode = rec.StyleMode;
                    if (rec.CustomAccentArgb != 0) existing.CustomAccent = Color.FromArgb(rec.CustomAccentArgb);
                    existing.MoveAndScale(rec.X, rec.Y, rec.ScalePercent);
                }
                else
                {
                    var form = new DesktopWidgetForm(state, wt, rec.X, rec.Y);
                    form.StyleMode = rec.StyleMode;
                    if (rec.CustomAccentArgb != 0) form.CustomAccent = Color.FromArgb(rec.CustomAccentArgb);
                    if (rec.ScalePercent != 100) form.ApplyScale(rec.ScalePercent);
                    _widgets.Add(form);
                    form.Show();
                    form.AttachAndRender();
                }
            }
        }

        // Display mode / DPI changes re-clamp every desktop surface instead of
        // leaving widgets at stale coordinates.
        public static void HookDisplayReclamp(GlobalAppState state)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
            {
                try
                {
                    foreach (DesktopWidgetForm w in _widgets)
                    {
                        if (!w.IsDisposed) w.RenderNow();
                    }
                    UpdateBottomTaskbar(state);
                }
                catch { }
            };
        }

        public static void RefreshAllDesktopWidgets(GlobalAppState state)
        {
            TelemetryHistory.Sample(state.Telemetry);
            StockQuotes.Refresh(state.Settings.StockSymbols);
            WeatherService.EnsureFresh(state);
            SyncWallpaperChangeIfNeeded(state);

            for (int i = _widgets.Count - 1; i >= 0; --i)
            {
                DesktopWidgetForm w = _widgets[i];
                if (w.IsDisposed) { _widgets.RemoveAt(i); continue; }
                if (w.Visible) w.RefreshIfStale();
            }
        }

        public static void ClearPerWidgetColorOverrides()
        {
            foreach (DesktopWidgetForm w in _widgets)
            {
                if (!w.IsDisposed)
                {
                    w.CustomColorArgb = 0;
                    w.ForceRenderNow();
                }
            }
        }

        private static Process _wallpaperProc;
        private static string _wallpaperProcPath = "";
        private static readonly object _wallpaperLock = new();

        public static void UpdateLiveVideoWallpaper(GlobalAppState state)
        {
            if (state.Settings.LiveVideoWallpaperEnabled)
            {
                string path = state.Settings.LiveVideoWallpaperPath ?? "";
                bool hasPerMonitor = state.Settings.MonitorVideoWallpapers != null &&
                                     state.Settings.MonitorVideoWallpapers.Values.Any(v => !string.IsNullOrWhiteSpace(v) && File.Exists(v));
                bool hasDefault = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
                if (!hasDefault && !hasPerMonitor) return;

                string sig = path + "|" + (state.Settings.MonitorVideoWallpapers == null
                    ? ""
                    : string.Join(";", state.Settings.MonitorVideoWallpapers.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}")));
                lock (_wallpaperLock)
                {
                    if (_wallpaperProc != null && !_wallpaperProc.HasExited &&
                        string.Equals(_wallpaperProcPath, sig, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
                StopLiveVideoWallpaper();

                // Launch Live Video Wallpaper as a completely separate "OpenPlayer" process in Task Manager
                // ("OpenPlayer.exe --wallpaper <parentPid> <path>") hosting ALL active monitors cleanly!
                try
                {
                    string exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                    {
                        string exeDir = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory;
                        string playerExe = Path.Combine(exeDir, "OpenPlayer.exe");
                        try
                        {
                            var srcInfo = new FileInfo(exe);
                            var dstInfo = File.Exists(playerExe) ? new FileInfo(playerExe) : null;
                            if (dstInfo == null || dstInfo.Length != srcInfo.Length || dstInfo.LastWriteTimeUtc != srcInfo.LastWriteTimeUtc)
                            {
                                File.Copy(exe, playerExe, overwrite: true);
                            }
                        }
                        catch
                        {
                            playerExe = exe;
                        }

                        var psi = new ProcessStartInfo(playerExe)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = false,
                            WorkingDirectory = exeDir
                        };
                        psi.ArgumentList.Add("--wallpaper");
                        psi.ArgumentList.Add(Environment.ProcessId.ToString());
                        psi.ArgumentList.Add(hasDefault ? path : state.Settings.MonitorVideoWallpapers.Values.First(v => !string.IsNullOrWhiteSpace(v) && File.Exists(v)));
                        Process proc = Process.Start(psi);
                        lock (_wallpaperLock)
                        {
                            _wallpaperProc = proc;
                            _wallpaperProcPath = sig;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ConfigManager.LogDiagnostic("live-wallpaper spawn failed: " + ex.Message);
                }
            }
            else
            {
                StopLiveVideoWallpaper();
            }
        }

        public static void StopLiveVideoWallpaper()
        {
            Process proc;
            lock (_wallpaperLock)
            {
                proc = _wallpaperProc;
                _wallpaperProc = null;
                _wallpaperProcPath = "";
            }
            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited) proc.Kill();
                    proc.Dispose();
                }
                catch { }
            }
            DesktopLayer.RestoreStaticWallpaper();
            try
            {
                string frameFile = Path.Combine(ConfigManager.GetAppDataDirectory(), "live_wallpaper_frame.jpg");
                if (File.Exists(frameFile)) File.Delete(frameFile);
            }
            catch { }
            SkiaLiquidGlass.InvalidateWallpaperCache();
        }

        public static void HideWindowsNativeTaskbar()
        {
            IntPtr hTray = Win32Layered.FindWindowW("Shell_TrayWnd", null);
            if (hTray != IntPtr.Zero) Win32Layered.ShowWindow(hTray, 0); // SW_HIDE
            IntPtr hSec = Win32Layered.FindWindowW("Shell_SecondaryTrayWnd", null);
            while (hSec != IntPtr.Zero)
            {
                Win32Layered.ShowWindow(hSec, 0);
                hSec = Win32Layered.FindWindowExW(IntPtr.Zero, hSec, "Shell_SecondaryTrayWnd", null);
            }
        }

        public static void UpdateBottomTaskbar(GlobalAppState state)
        {
            if (state.Settings.BottomTaskbarEnabled)
            {
                if (_taskbarForm == null || _taskbarForm.IsDisposed)
                {
                    _taskbarForm = new BottomTaskbarForm(state);
                    SpawnTaskbarWatchdogProcess();
                }
                HideWindowsNativeTaskbar();
                _taskbarForm.Show();
                _taskbarForm.RenderNow();
            }
            else
            {
                if (_taskbarForm != null && !_taskbarForm.IsDisposed)
                {
                    _taskbarForm.Close();
                    _taskbarForm.Dispose();
                    _taskbarForm = null;
                }
                RestoreWindowsNativeTaskbar();
            }
        }

        public static void RestoreWindowsNativeTaskbar()
        {
            IntPtr hTray = Win32Layered.FindWindowW("Shell_TrayWnd", null);
            if (hTray != IntPtr.Zero) Win32Layered.ShowWindow(hTray, 5); // SW_SHOW
            IntPtr hSec = Win32Layered.FindWindowW("Shell_SecondaryTrayWnd", null);
            while (hSec != IntPtr.Zero)
            {
                Win32Layered.ShowWindow(hSec, 5);
                hSec = Win32Layered.FindWindowExW(IntPtr.Zero, hSec, "Shell_SecondaryTrayWnd", null);
            }
        }

        private static bool _watchdogSpawned;

        public static void SpawnTaskbarWatchdogProcess()
        {
            // Spawn a detached watchdog outside OpenPixel's process tree so even if
            // OpenPixel is killed via Task Manager ("End task" / "End process tree"),
            // the original Windows taskbar is immediately restored.
            if (_watchdogSpawned) return;
            _watchdogSpawned = true;
            try
            {
                string exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    int pid = Environment.ProcessId;
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"\" /b \"{exe}\" --watchdog {pid}")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
            }
            catch { }
        }

        public static bool HasResidentWebView2 =>
            (_webWindow != null && !_webWindow.IsDisposed) || (_wallpaperForm != null && !_wallpaperForm.IsDisposed);

        public static void UpdateDrawers(GlobalAppState state)
        {
            if (state.LyricsDrawerVisible)
            {
                _lyricsDrawer ??= new DrawerForm(state, 0);
                _lyricsDrawer.Show();
                _lyricsDrawer.RenderNow();
            }
            else if (_lyricsDrawer != null) _lyricsDrawer.Hide();

            if (state.ChatDrawerVisible)
            {
                _chatDrawer ??= new DrawerForm(state, 1);
                _chatDrawer.Show();
                _chatDrawer.RenderNow();
            }
            else if (_chatDrawer != null) _chatDrawer.Hide();

            if (state.WebDrawerVisible)
            {
                if (_webWindow == null || _webWindow.IsDisposed) _webWindow = new WebViewWindow(state);
                _webWindow.Navigate(state.CurrentWebDrawerUrl, state.CurrentWebDrawerTitle);
                _webWindow.Present();
            }
            else if (_webWindow != null)
            {
                // Stay completely dormant (and free) when closed.
                _webWindow.Close();
                _webWindow.Dispose();
                _webWindow = null;
            }
        }

        public static void CloseAll(GlobalAppState state)
        {
            foreach (DesktopWidgetForm w in _widgets) { try { w.Close(); w.Dispose(); } catch { } }
            _widgets.Clear();
            StopLiveVideoWallpaper();
            LyricsWindowManager.CloseAll();
            try { _taskbarForm?.Close(); _taskbarForm?.Dispose(); } catch { }
            try { _lyricsDrawer?.Close(); _lyricsDrawer?.Dispose(); } catch { }
            try { _chatDrawer?.Close(); _chatDrawer?.Dispose(); } catch { }
            try { _webWindow?.Close(); _webWindow?.Dispose(); } catch { }
            _wallpaperForm = null;
            _taskbarForm = null;
            _lyricsDrawer = null;
            _chatDrawer = null;
            _webWindow = null;
            RestoreWindowsNativeTaskbar();
        }
    }

    // ========================================================================
    // Live video wallpaper — WebView2 Hardware Direct3D11 / DirectComposition
    // (Same GPU swapchain architecture Lively Wallpaper uses on Windows 11 24H2+
    //  so DWM composites live video reliably inside Progman behind desktop icons!)
    // ========================================================================
    public sealed class LiveVideoWallpaperForm : Form
    {
        [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);

        private readonly GlobalAppState _state;
        private readonly WebView2 _webView;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
        private readonly int _monitorIndex;
        private string _path = "";
        private string _loadedPath = "";
        private Rectangle _lastAttachedScreen;
        private bool _webReady;
        private bool _webInitStarted;
        private bool _paused;
        private bool _lastSentPaused;

        private Screen ResolveTargetScreen()
        {
            Screen[] all = Screen.AllScreens;
            if (_monitorIndex >= 0 && _monitorIndex < all.Length) return all[_monitorIndex];
            return Screen.PrimaryScreen ?? (all.Length > 0 ? all[0] : null);
        }

        public LiveVideoWallpaperForm(GlobalAppState state, int monitorIndex = -1)
        {
            _state = state;
            _monitorIndex = monitorIndex;
            Text = "OpenPlayer";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Rectangle scr = ResolveTargetScreen()?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            Bounds = new Rectangle(scr.Left, scr.Top, scr.Width, scr.Height);

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.Black,
                Enabled = false // strictly click-through to desktop icons
            };
            Controls.Add(_webView);

            _timer.Tick += (_, _) => StepAndRenderFrame();
            _timer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // Non-layered WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE:
                // Chromium WebView2 creates its own native Direct3D11/DirectComposition visual!
                cp.ExStyle |= 0x00000020 | 0x00000080 | 0x08000000;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) // WM_NCHITTEST -> HTTRANSPARENT so desktop icons stay 100% clickable
            {
                m.Result = new IntPtr(-1);
                return;
            }
            if (m.Msg == 0x007E || m.Msg == 0x001A)
            {
                DesktopLayer.Reset();
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed) DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: ResolveTargetScreen()?.Bounds);
                }));
            }
            base.WndProc(ref m);
        }

        private async void EnsureWebViewInitializedAsync()
        {
            if (_webInitStarted || IsDisposed) return;
            _webInitStarted = true;
            try
            {
                string dataFolder = Path.Combine(ConfigManager.GetAppDataDirectory(), "WebView2Wallpaper");
                Directory.CreateDirectory(dataFolder);
                // Lean Chromium flags: hardware GPU video decode only, no background networking/extensions/sync/audio
                var opts = new CoreWebView2EnvironmentOptions(
                    "--autoplay-policy=no-user-gesture-required " +
                    "--disable-features=PreloadMediaEngagementData,MediaEngagementBypassAutoplayPolicies,Translate,OptimizationHints,MediaRouter " +
                    "--disable-extensions --disable-background-networking --disable-sync --disable-default-apps " +
                    "--disable-component-update --renderer-process-limit=1 --mute-audio");
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataFolder, opts);
                if (IsDisposed) return;
                await _webView.EnsureCoreWebView2Async(env);
                if (IsDisposed || _webView.CoreWebView2 == null) return;

                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
                _webView.CoreWebView2.IsMuted = true;
                try { _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; } catch { }
                _webView.CoreWebView2.WebMessageReceived += OnLiveFrameMessage;
                _webReady = true;
                ConfigManager.LogDiagnostic("live-wallpaper WebView2 DirectComposition ready");

                if (!string.IsNullOrEmpty(_path))
                    LoadVideoIntoWebView(_path);
            }
            catch (Exception ex)
            {
                ConfigManager.LogDiagnostic("live-wallpaper WebView2 init failed: " + ex.Message);
            }
        }

        public void UpdateSource(string path)
        {
            path ??= "";
            _path = path;
            if (!_webInitStarted && IsHandleCreated)
                EnsureWebViewInitializedAsync();
            if (_webReady && !string.Equals(_loadedPath, _path, StringComparison.OrdinalIgnoreCase))
                LoadVideoIntoWebView(_path);
        }

        private void LoadVideoIntoWebView(string path)
        {
            if (!_webReady || _webView.CoreWebView2 == null || IsDisposed) return;
            _loadedPath = path;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                _webView.CoreWebView2.NavigateToString("<html><body style='margin:0;background:#000'></body></html>");
                return;
            }
            try
            {
                string dir = Path.GetDirectoryName(path) ?? "";
                string file = Path.GetFileName(path);
                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "openpixel.wallpaper", dir, CoreWebView2HostResourceAccessKind.Allow);

                string url = "https://openpixel.wallpaper/" + Uri.EscapeDataString(file);
                var s = _state.Settings;
                float hue = ((s.WallpaperHue % 360.0f) + 360.0f) % 360.0f;
                float sat = Math.Clamp(s.WallpaperSaturation, 0.0f, 200.0f);
                float bright = Math.Clamp(s.WallpaperBrightness, 20.0f, 200.0f);
                float contrast = Math.Clamp(s.WallpaperContrast, 20.0f, 200.0f);
                string filter = $"hue-rotate({hue:F0}deg) saturate({sat:F0}%) brightness({bright:F0}%) contrast({contrast:F0}%)";

                // Dual-video ping-pong buffer: standby video sits pre-decoded at t=0 in GPU VRAM and
                // crossfades seamlessly 0.14s before the active video ends -> 100% gapless infinite loop!
                string html =
                    "<!DOCTYPE html><html><head><style>" +
                    "html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#000;}" +
                    $"video{{position:fixed;inset:0;width:100vw;height:100vh;object-fit:cover;display:block;filter:{filter};transition:opacity 90ms linear;}}" +
                    "#v1{z-index:2;opacity:1;}#v2{z-index:1;opacity:0;}" +
                    "</style></head><body>" +
                    $"<video id='v1' src='{url}' autoplay muted playsinline preload='auto'></video>" +
                    $"<video id='v2' src='{url}' muted playsinline preload='auto'></video>" +
                    "<script>" +
                    "let a=document.getElementById('v1'),b=document.getElementById('v2'),paused=false,swapping=false;" +
                    "a.muted=true;b.muted=true;a.play().catch(()=>{});" +
                    "function tick(){" +
                    "  if(!paused&&!swapping&&a.duration&&isFinite(a.duration)&&a.duration>0.5&&a.currentTime>=a.duration-0.14){" +
                    "    swapping=true;b.currentTime=0;b.play().catch(()=>{});" +
                    "    b.style.zIndex='3';b.style.opacity='1';" +
                    "    const prev=a;a=b;b=prev;" +
                    "    setTimeout(()=>{b.style.zIndex='1';b.style.opacity='0';b.pause();b.currentTime=0;a.style.zIndex='2';swapping=false;},110);" +
                    "  }" +
                    "  requestAnimationFrame(tick);" +
                    "}" +
                    "requestAnimationFrame(tick);" +
                    "window.__opSetPaused=function(p){paused=!!p;if(paused){a.pause();b.pause();}else{a.play().catch(()=>{});}};" +
                    "const cv=document.createElement('canvas');cv.width=480;cv.height=270;const cx=cv.getContext('2d');" +
                    "function snap(){try{if(!paused&&a.readyState>=2){cx.filter=getComputedStyle(a).filter||'none';cx.drawImage(a,0,0,480,270);const d=cv.toDataURL('image/jpeg',0.68);if(window.chrome&&window.chrome.webview)window.chrome.webview.postMessage(d);}}catch(e){}}" +
                    "setTimeout(snap,450);setInterval(snap,1200);" +
                    "</script></body></html>";

                _webView.CoreWebView2.NavigateToString(html);
                ConfigManager.LogDiagnostic($"live-wallpaper WebView2 playing: {file}");
            }
            catch (Exception ex)
            {
                ConfigManager.LogDiagnostic("live-wallpaper WebView2 load error: " + ex.Message);
            }
        }

        private void OnLiveFrameMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (string.IsNullOrEmpty(msg) || !msg.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)) return;
                byte[] jpg = Convert.FromBase64String(msg.Substring("data:image/jpeg;base64,".Length));
                string dir = ConfigManager.GetAppDataDirectory();
                string tmp = Path.Combine(dir, "live_wallpaper_frame.tmp");
                string dst = Path.Combine(dir, "live_wallpaper_frame.jpg");
                File.WriteAllBytes(tmp, jpg);
                File.Move(tmp, dst, overwrite: true);
            }
            catch { }
        }

        public bool TryGetAverageColor(out Color color)
        {
            color = Color.Black;
            return false;
        }

        private bool ShouldPause()
        {
            if (_state.IsFullscreenGameActive) return true;
            if (_state.Settings.PauseVideoWallpaperWhenCovered && IsCoveredByMaximizedWindow()) return true;
            if (ExternalWallpaperToolRunning()) return true;
            return false;
        }

        private bool IsCoveredByMaximizedWindow()
        {
            try
            {
                Rectangle wallMon = ResolveTargetScreen()?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
                long monArea = (long)Math.Max(1, wallMon.Width) * Math.Max(1, wallMon.Height);
                uint ownPid = (uint)Environment.ProcessId;
                IntPtr cur = GetTopWindow(IntPtr.Zero);
                int guard = 0;
                while (cur != IntPtr.Zero && ++guard < 60)
                {
                    if (Win32Layered.IsWindowVisible(cur) && !IsIconic(cur))
                    {
                        bool cloaked = DwmGetWindowAttribute(cur, 14, out int cVal, sizeof(int)) == 0 && cVal != 0;
                        if (!cloaked)
                        {
                            Win32Layered.GetWindowThreadProcessId(cur, out uint pid);
                            if (pid != ownPid && pid != 0)
                            {
                                var cls = new System.Text.StringBuilder(64);
                                Win32Layered.GetClassNameW(cur, cls, cls.Capacity);
                                string cn = cls.ToString();
                                if (!cn.Equals("Progman", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) &&
                                    !cn.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (Win32Layered.GetWindowRect(cur, out var wr))
                                    {
                                        var r = Rectangle.FromLTRB(wr.left, wr.top, wr.right, wr.bottom);
                                        var inter = Rectangle.Intersect(wallMon, r);
                                        if (inter.Width > 0 && inter.Height > 0 &&
                                            (long)inter.Width * inter.Height >= (long)(monArea * 0.90))
                                            return true;
                                    }
                                }
                            }
                        }
                    }
                    cur = Win32Layered.GetWindow(cur, 2);
                }
            }
            catch { }
            return false;
        }

        private static long _externalCheckMs;
        private static bool _externalRunning;

        private static bool ExternalWallpaperToolRunning()
        {
            if (Environment.TickCount64 - _externalCheckMs < 10000) return _externalRunning;
            _externalCheckMs = Environment.TickCount64;
            _externalRunning = false;
            foreach (string name in new[] { "Lively", "livelywpf", "wallpaper32", "wallpaper64" })
            {
                try
                {
                    if (Process.GetProcessesByName(name).Length > 0) { _externalRunning = true; break; }
                }
                catch { }
            }
            return _externalRunning;
        }

        public void StepAndRenderFrame()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_webInitStarted) EnsureWebViewInitializedAsync();

            Rectangle scr = ResolveTargetScreen()?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            if (!Visible)
            {
                Show();
                DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: scr);
                _lastAttachedScreen = scr;
            }
            else if (scr != _lastAttachedScreen || Width != scr.Width || Height != scr.Height)
            {
                DesktopLayer.Attach(Handle, asWallpaper: true, targetBounds: scr);
                _lastAttachedScreen = scr;
            }

            _paused = ShouldPause();
            if (_webReady && _webView.CoreWebView2 != null && _paused != _lastSentPaused)
            {
                _lastSentPaused = _paused;
                try
                {
                    _ = _webView.CoreWebView2.ExecuteScriptAsync(_paused
                        ? "window.__opSetPaused && window.__opSetPaused(true);"
                        : "window.__opSetPaused && window.__opSetPaused(false);");
                }
                catch { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                try { if (IsHandleCreated) DesktopLayer.Detach(Handle); } catch { }
                DesktopLayer.RestoreStaticWallpaper();
                try { _webView?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Bottom notch taskbar
    // ========================================================================
    public sealed class BottomTaskbarForm : Form
    {
        private const int BarHeight = 56;
        private const int BottomMargin = 0;
        private const int FlarePad = 18;

        private const uint ABM_NEW = 0x00000000;
        private const uint ABM_REMOVE = 0x00000001;
        private const uint ABM_QUERYPOS = 0x00000002;
        private const uint ABM_SETPOS = 0x00000003;
        private const uint ABE_BOTTOM = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public Win32Layered.RECT rc;
            public int lParam;
        }

        [DllImport("shell32.dll")]
        private static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private bool _appBarRegistered;
        private Rectangle _appBarMonitor = Rectangle.Empty;
        private float _hideSlide01;       // 0 = docked visible, 1 = slid down off-screen
        private const float TopWavePad = 8.0f;
        private float _tbScale = 1.0f;
        private float _waveX = -1000.0f;
        private float _waveAmp = 0.0f;
        private float _waveTargetAmp = 0.0f;
        private float _hideSlideTarget;

        private readonly GlobalAppState _state;
        private readonly LiquidGlassRenderer _renderer = new();
        private float _mouseX = -1000;
        private float _mouseY = -1000;

        private readonly Dictionary<string, float> _animValues = new();
        private readonly Dictionary<string, float> _animTargets = new();
        private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 12 };
        private readonly System.Windows.Forms.Timer _visibilityTimer = new() { Interval = 120 };
        private readonly System.Windows.Forms.Timer _dragHoverTimer = new() { Interval = 450 };
        private List<TaskbarApp> _cachedDockApps = new();
        private IReadOnlyList<TrayEntry> _cachedTray = Array.Empty<TrayEntry>();
        private long _lastAppsRefreshMs;
        private readonly List<(RectangleF Rect, TaskbarApp App, bool IsShowDesktop)> _dragZones = new();
        private readonly List<(RectangleF Rect, string Label, TaskbarApp App, bool IsBattery)> _hoverZones = new();
        private TaskbarApp _dragHoverApp;
        private bool _dragHoverShowDesktop;
        private StartMenuForm _startMenu;
        private TaskbarHoverPopupForm _hoverPopup;
        private TrayOverflowPopupForm _trayOverflowPopup;
        private int _chevronScreenX;
        private string _lastHoverKey = "";
        private bool _trayExpanded;
        private long _lastPaintMs;
        private bool _paintPending;
        private int _clockMinute = -1;
        private bool _forceHidden;
        private int _dockScrollOffset = 0;
        private RectangleF _dockAreaRect = RectangleF.Empty;
        private int _dockMaxVisibleApps = 64;
        private int _dockTotalApps = 0;
        private float _lastBatterySlotW = 26.0f;
        private float _lastClockW = 84.0f;
        private int _activeHoverScreenX = 0;
        private System.Windows.Forms.Timer _hoverHideGraceTimer;
        private int _uiRefreshPending;
        private IntPtr _tbFgHook = IntPtr.Zero;
        private IntPtr _tbMinHook = IntPtr.Zero;
        private WinEventProc _tbWinEventProc;
        private readonly SKPathBuilder _dockPathBuilder = new();
        private SKPath _cachedDockSkPath;
        private float _dockPathX = float.NaN, _dockPathY, _dockPathW, _dockPathH, _dockPathR, _dockPathWaveX, _dockPathWaveAmp;

        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;

        private static long _netCheckMs;
        private static bool _netWired;
        private static bool _netWireless;
        private static bool _netAvailable;

        public BottomTaskbarForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            AllowDrop = true;
            StartPosition = FormStartPosition.Manual;
            Rectangle mon = TargetMonitor().Bounds;
            int initW = 560;
            Bounds = new Rectangle(mon.Left + (mon.Width - initW) / 2, mon.Bottom - BarHeight - BottomMargin, initW, BarHeight);

            _animTimer.Tick += (_, _) => StepTaskbarAnimations();
            _visibilityTimer.Tick += (_, _) => TickVisibility();
            _visibilityTimer.Start();
            _dragHoverTimer.Tick += (_, _) =>
            {
                _dragHoverTimer.Stop();
                if (_dragHoverShowDesktop)
                {
                    TriggerShowDesktop();
                    _dragHoverShowDesktop = false;
                }
                else if (_dragHoverApp != null)
                {
                    TaskbarApps.Activate(_dragHoverApp);
                    _dragHoverApp = null;
                }
            };

            _tbWinEventProc = (_, _, _, idObject, _, _, _) =>
            {
                if (idObject != 0 || IsDisposed || !IsHandleCreated) return;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
            };
            try
            {
                _tbFgHook = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, _tbWinEventProc, 0, 0, 0x0000);
                _tbMinHook = SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, _tbWinEventProc, 0, 0, 0x0000);
            }
            catch { }
        }

        private void NotifyAppsUpdated()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (Interlocked.Exchange(ref _uiRefreshPending, 1) == 1) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _uiRefreshPending, 0);
                    if (IsDisposed || !IsHandleCreated) return;
                    _cachedTray = TrayIcons.SnapshotEntries();
                    _cachedDockApps = TaskbarApps.DockItems(64);
                    _paintPending = true;
                    if (!_animTimer.Enabled) RenderNow();
                    else WakeTaskbarAnimation();
                }));
            }
            catch
            {
                Interlocked.Exchange(ref _uiRefreshPending, 0);
            }
        }

        private MonitorInfo TargetMonitor()
        {
            Screen[] screens = Screen.AllScreens;
            int idx = Math.Clamp(_state.Settings.MonitorIndex, 0, Math.Max(0, screens.Length - 1));
            Rectangle b = screens.Length > 0 ? screens[idx].Bounds : new Rectangle(0, 0, 1920, 1080);
            return new MonitorInfo { Bounds = b };
        }

        private struct MonitorInfo { public Rectangle Bounds; }

        private float Animate(string key, float target)
        {
            _animTargets[key] = target;
            if (!_animValues.TryGetValue(key, out float value))
            {
                _animValues[key] = target;
                return target;
            }
            if (MathF.Abs(value - target) > 0.002f) WakeTaskbarAnimation();
            return value;
        }

        private int _visTickCounter = 0;

        private void WakeTaskbarAnimation()
        {
            if (IsDisposed || _animTimer.Enabled) return;
            _lastAnimTicks = Stopwatch.GetTimestamp();
            _animTimer.Start();
        }

        private bool AreTaskbarAnimationsSettled()
        {
            if (_paintPending) return false;
            if (MathF.Abs(_hideSlide01 - _hideSlideTarget) >= 0.004f) return false;
            if (MathF.Abs(_waveAmp - _waveTargetAmp) >= 0.02f) return false;
            if (_mouseX > 0.0f && MathF.Abs(_mouseX - _waveX) > 0.25f) return false;
            foreach (KeyValuePair<string, float> pair in _animTargets)
            {
                _animValues.TryGetValue(pair.Key, out float cur);
                if (MathF.Abs(cur - pair.Value) >= 0.004f) return false;
            }
            return true;
        }

        private long _lastAnimTicks;
        private System.Windows.Forms.Timer _hoverDwellTimer;
        private string _pendingHoverKey = "";
        private string _pendingHoverLabel = "";
        private TaskbarApp _pendingHoverApp;
        private int _pendingHoverX;
        private int _pendingHoverTop;

        private void StepTaskbarAnimations()
        {
            if (IsDisposed) { _animTimer.Stop(); return; }
            long nowTicks = Stopwatch.GetTimestamp();
            float dt = _lastAnimTicks > 0
                ? Math.Clamp((float)Stopwatch.GetElapsedTime(_lastAnimTicks, nowTicks).TotalSeconds, 0.001f, 0.033f)
                : 0.016f;
            _lastAnimTicks = nowTicks;

            bool moved = false;
            // Match island.js exponential easing: v + (t - v) * (1 - exp(-dt * rate))
            float hoverAlpha = 1.0f - MathF.Exp(-dt * 14.0f);
            foreach (KeyValuePair<string, float> pair in _animTargets)
            {
                _animValues.TryGetValue(pair.Key, out float current);
                float next = current + (pair.Value - current) * hoverAlpha;
                if (MathF.Abs(next - pair.Value) < 0.004f)
                {
                    next = pair.Value;
                    if (MathF.Abs(current - pair.Value) > 0.001f) moved = true;
                }
                else moved = true;
                _animValues[pair.Key] = next;
            }

            float slideAlpha = 1.0f - MathF.Exp(-dt * 16.0f);
            float slideNext = _hideSlide01 + (_hideSlideTarget - _hideSlide01) * slideAlpha;
            if (MathF.Abs(slideNext - _hideSlideTarget) < 0.004f)
            {
                if (MathF.Abs(_hideSlide01 - _hideSlideTarget) > 0.001f) moved = true;
                slideNext = _hideSlideTarget;
            }
            else moved = true;
            _hideSlide01 = slideNext;

            // Smooth macOS dock-style top-edge wave lift & glide
            float waveAlpha = 1.0f - MathF.Exp(-dt * 14.0f);
            float nextAmp = _waveAmp + (_waveTargetAmp - _waveAmp) * waveAlpha;
            if (MathF.Abs(nextAmp - _waveTargetAmp) < 0.02f)
            {
                if (MathF.Abs(_waveAmp - _waveTargetAmp) > 0.01f) moved = true;
                nextAmp = _waveTargetAmp;
            }
            else moved = true;
            _waveAmp = nextAmp;
            if (_mouseX > 0.0f)
            {
                if (_waveX < 0.0f) _waveX = _mouseX;
                else
                {
                    float nextWx = _waveX + (_mouseX - _waveX) * (1.0f - MathF.Exp(-dt * 18.0f));
                    if (MathF.Abs(nextWx - _waveX) > 0.15f) moved = true;
                    _waveX = nextWx;
                }
            }

            int minute = DateTime.Now.Minute;
            if (minute != _clockMinute) { _clockMinute = minute; moved = true; }

            if ((moved || _paintPending) && Stopwatch.GetElapsedTime(_lastPaintMs, nowTicks).TotalMilliseconds >= 8.0)
                RenderNow();

            if (!moved && AreTaskbarAnimationsSettled())
                _animTimer.Stop();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt32() == PBT_APMPOWERSTATUSCHANGE)
            {
                WindowsSystemHooks.RefreshBatteryState(_state, allowToast: true);
                _paintPending = true;
                WakeTaskbarAnimation();
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() =>
                    {
                        RenderNow();
                        if (_hoverPopup != null && _hoverPopup.Visible && _hoverPopup.IsBatteryMode)
                            _hoverPopup.RefreshBattery(_state);
                    }));
                }
            }
            base.WndProc(ref m);
        }

        private void SyncAppBarReservation(bool shouldReserve)
        {
            if (!IsHandleCreated) return;
            Rectangle mon = TargetMonitor().Bounds;
            if (!shouldReserve)
            {
                if (_appBarRegistered)
                {
                    var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Handle };
                    try { SHAppBarMessage(ABM_REMOVE, ref abd); } catch { }
                    _appBarRegistered = false;
                    _appBarMonitor = Rectangle.Empty;
                }
                return;
            }

            if (_appBarRegistered && _appBarMonitor == mon) return;

            // If Windows' native taskbar is NOT auto-hidden, Windows already reserves bottom WorkingArea.
            // Registering a second AppBar on top of it stacks 48px + 56px = 104px and pushes maximized
            // windows/browser tabs way too high! Skip double-reserving when WorkingArea is already trimmed.
            Rectangle wa = (Screen.PrimaryScreen ?? Screen.FromPoint(new Point(mon.Left + 10, mon.Top + 10))).WorkingArea;
            if (!_appBarRegistered && (mon.Bottom - wa.Bottom) >= 36)
            {
                return;
            }

            var data = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = Handle,
                uCallbackMessage = 0x8000 + 42,
                uEdge = ABE_BOTTOM,
                rc = new Win32Layered.RECT
                {
                    left = mon.Left,
                    right = mon.Right,
                    top = mon.Bottom - BarHeight,
                    bottom = mon.Bottom
                }
            };
            try
            {
                if (!_appBarRegistered)
                {
                    SHAppBarMessage(ABM_NEW, ref data);
                    _appBarRegistered = true;
                }
                SHAppBarMessage(ABM_QUERYPOS, ref data);
                data.rc.bottom = mon.Bottom;
                data.rc.top = mon.Bottom - BarHeight;
                SHAppBarMessage(ABM_SETPOS, ref data);
                _appBarMonitor = mon;
            }
            catch { }
        }

        private bool _autoHideRevealed = false;
        private long _autoHideLeaveMs = 0;

        private void TickVisibility()
        {
            if (IsDisposed) { _visibilityTimer.Stop(); return; }

            ++_visTickCounter;
            if (_state.Settings.BottomTaskbarEnabled && (_visTickCounter % 4 == 1))
            {
                AuxiliaryWindows.HideWindowsNativeTaskbar();
            }

            int curMinute = DateTime.Now.Minute;
            if (_clockMinute >= 0 && curMinute != _clockMinute)
            {
                _clockMinute = curMinute;
                _paintPending = true;
                WakeTaskbarAnimation();
            }
            else if (_clockMinute < 0)
            {
                _clockMinute = curMinute;
            }

            if (_state.IsFullscreenGameActive || _state.IsAnyFullscreenApp)
            {
                SyncAppBarReservation(false);
                _hoverPopup?.HidePopup();
                if (Visible) Hide();
                _forceHidden = true;
                _autoHideRevealed = false;
                return;
            }

            _forceHidden = false;
            bool autoHideSetting = _state.Settings.TaskbarAutoHideMaximized;
            SyncAppBarReservation(!autoHideSetting);

            bool maximized = autoHideSetting && IsForegroundMaximized();
            if (!maximized)
            {
                _autoHideRevealed = false;
                _autoHideLeaveMs = 0;
                _hideSlideTarget = 0.0f;
                if (!Visible)
                {
                    Show();
                    RenderNow();
                }
                return;
            }

            // Debounced bottom-edge reveal: trigger at bottom 4px, hold while pointer
            // stays inside taskbar + popup zone, and wait 340ms after leaving before sliding down.
            Rectangle mon = TargetMonitor().Bounds;
            int cy = Cursor.Position.Y;
            long nowMs = Environment.TickCount64;
            bool inTrigger = cy >= mon.Bottom - 4;
            bool inKeepZone = cy >= mon.Bottom - (BarHeight + 24);

            if (inTrigger)
            {
                _autoHideRevealed = true;
                _autoHideLeaveMs = 0;
            }
            else if (_autoHideRevealed)
            {
                if (inKeepZone)
                {
                    _autoHideLeaveMs = 0;
                }
                else
                {
                    if (_autoHideLeaveMs == 0) _autoHideLeaveMs = nowMs;
                    else if (nowMs - _autoHideLeaveMs >= 340)
                    {
                        _autoHideRevealed = false;
                        _autoHideLeaveMs = 0;
                    }
                }
            }

            _hideSlideTarget = _autoHideRevealed ? 0.0f : 1.0f;
            if (MathF.Abs(_hideSlideTarget - _hideSlide01) >= 0.004f)
                WakeTaskbarAnimation();
            if (!Visible && _hideSlide01 < 0.98f)
            {
                Show();
                RenderNow();
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private bool IsForegroundMaximized()
        {
            Screen mon = Screen.FromRectangle(TargetMonitor().Bounds);
            // Auto-hide when tiled/snapped windows collectively cover the taskbar's monitor
            if (WindowsSystemHooks.IsScreenCoveredByAppWindows(mon.WorkingArea)) return true;

            IntPtr fg = Win32Layered.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle || !IsWindowVisible(fg) || WindowsSystemHooks.IsCloaked(fg)) return false;
            Win32Layered.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;
            var cls = new System.Text.StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            string cname = cls.ToString();
            if (cname == "Progman" || cname == "WorkerW" || cname == "Shell_TrayWnd" ||
                cname == "Shell_SecondaryTrayWnd" || cname == "NotifyIconOverflowWindow" ||
                cname == "tooltips_class32" || cname == "Windows.UI.Core.CoreWindow")
                return false;
            // Ignore windows maximized on a DIFFERENT monitor
            Screen fgScreen = Screen.FromHandle(fg);
            if (fgScreen != null && !string.Equals(fgScreen.DeviceName, mon.DeviceName, StringComparison.OrdinalIgnoreCase))
                return false;
            if (IsZoomed(fg)) return true;
            if (!Win32Layered.GetWindowRect(fg, out Win32Layered.RECT r)) return false;
            Rectangle b = mon.Bounds;
            return r.left <= b.Left + 4 && r.top <= b.Top + 4 && r.right >= b.Right - 4 && r.bottom >= b.Bottom - 4;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        internal bool SaveSnapshotPng(string path) => _renderer.SaveSurfacePng(path);

        private int MeasureFixedWidth(int tray, float batterySlotW, float clockW)
        {
            int width = FlarePad * 2 + 24;          // concave shoulder pads + left/right inner padding
            width += 40 + 8;                        // start button
            if (_state.Media.HasSession) width += 62; // inline mini album art + play/pause
            width += 8 + 1 + 8;                     // divider
            width += tray * 26;                     // tray icons
            width += 24;                            // overflow chevron
            width += 24 + 24 + (int)MathF.Ceiling(batterySlotW); // wifi + volume + battery (+ optional %)
            width += 8 + (int)MathF.Ceiling(clockW);             // auto-sized clock & date block
            width += 8 + 1 + 8;                     // divider
            width += 34 + 18;                       // bell + show desktop strip + right padding
            return width;
        }

        private SKPath GetOrCreateWavyBottomTaskbarSkPath(float x, float y, float w, float h, float r, float waveX, float waveAmp)
        {
            if (_cachedDockSkPath != null &&
                !float.IsNaN(_dockPathX) &&
                MathF.Abs(_dockPathX - x) < 0.01f &&
                MathF.Abs(_dockPathY - y) < 0.01f &&
                MathF.Abs(_dockPathW - w) < 0.01f &&
                MathF.Abs(_dockPathH - h) < 0.01f &&
                MathF.Abs(_dockPathR - r) < 0.01f &&
                MathF.Abs(_dockPathWaveX - waveX) < 0.05f &&
                MathF.Abs(_dockPathWaveAmp - waveAmp) < 0.01f)
            {
                return _cachedDockSkPath;
            }

            _dockPathX = x; _dockPathY = y; _dockPathW = w; _dockPathH = h;
            _dockPathR = r; _dockPathWaveX = waveX; _dockPathWaveAmp = waveAmp;
            SKPathBuilder path = _dockPathBuilder;
            path.Reset();
            float right = x + w;
            float bottom = y + h;
            float flare = Math.Clamp(FlarePad, 8.0f, 18.0f);
            float rr = Math.Clamp(r, 4.0f, MathF.Min(w * 0.25f, h * 0.45f));

            // Left outer concave shoulder -> left side -> top-left rounded corner
            path.MoveTo(x - flare, bottom);
            path.CubicTo(x - flare * 0.35f, bottom, x, bottom - flare * 0.35f, x, bottom - flare);
            path.LineTo(x, y + rr);
            path.ArcTo(new SKRect(x, y, x + rr * 2.0f, y + rr * 2.0f), 180.0f, 90.0f, false);

            // Top edge: mathematically continuous C1-smooth cubic Bezier macOS bell-curve lift under cursor
            float topStart = x + rr;
            float topEnd = right - rr;
            if (waveAmp > 0.05f && topEnd > topStart + 18.0f)
            {
                float halfSpan = MathF.Min(132.0f, (topEnd - topStart) * 0.48f);
                float clampedPeakX = Math.Clamp(waveX, topStart + 20.0f, topEnd - 20.0f);
                float wL = Math.Max(topStart, clampedPeakX - halfSpan);
                float wR = Math.Min(topEnd, clampedPeakX + halfSpan);
                float leftSpan = clampedPeakX - wL;
                float rightSpan = wR - clampedPeakX;

                // Softly taper amplitude near left/right corners so corner tangents remain seamless
                float edgeRatio = MathF.Min(leftSpan, rightSpan) / MathF.Max(1.0f, halfSpan * 0.55f);
                float amp = waveAmp * Math.Clamp(edgeRatio, 0.25f, 1.0f);
                float peakY = y - amp;

                if (wL > topStart + 0.25f)
                    path.LineTo(wL, y);

                // Smooth rising & descending cubic Beziers with horizontal tangents at base & crest
                path.CubicTo(
                    wL + leftSpan * 0.50f, y,
                    clampedPeakX - leftSpan * 0.48f, peakY,
                    clampedPeakX, peakY);
                path.CubicTo(
                    clampedPeakX + rightSpan * 0.48f, peakY,
                    wR - rightSpan * 0.50f, y,
                    wR, y);

                if (wR < topEnd - 0.25f)
                    path.LineTo(topEnd, y);
            }
            else
            {
                path.LineTo(topEnd, y);
            }

            // Top-right corner -> right side -> right outer concave shoulder -> bottom
            path.ArcTo(new SKRect(right - rr * 2.0f, y, right, y + rr * 2.0f), 270.0f, 90.0f, false);
            path.LineTo(right, bottom - flare);
            path.CubicTo(right, bottom - flare * 0.35f, right + flare * 0.35f, bottom, right + flare, bottom);
            path.Close();
            _cachedDockSkPath?.Dispose();
            _cachedDockSkPath = path.Detach();
            return _cachedDockSkPath;
        }

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            _lastPaintMs = Stopwatch.GetTimestamp();
            _paintPending = false;

            if (_state.IsFullscreenGameActive || _forceHidden)
            {
                _hoverPopup?.HidePopup();
                if (Visible) Hide();
                return;
            }

            // Sync taskbar size automatically with Notch Size (PillSizePercent) and guarantee it fits the monitor!
            float tbScale = Math.Clamp(_state.Settings.PillSizePercent / 100.0f, 0.72f, 1.25f);
            _tbScale = tbScale;

            Rectangle monitor = TargetMonitor().Bounds;
            long nowTick = Environment.TickCount64;
            int maxLogicalW = (int)MathF.Floor((monitor.Width - 16) / tbScale);
            _cachedTray = TrayIcons.SnapshotEntries();
            _cachedDockApps = TaskbarApps.DockItems(64);
            if (nowTick - _lastAppsRefreshMs >= 650 || _cachedDockApps.Count == 0)
            {
                _lastAppsRefreshMs = nowTick;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: _cachedDockApps.Count == 0);
            }
            IReadOnlyList<TrayEntry> tray = _cachedTray;
            int trayCount = _trayExpanded ? Math.Min(tray.Count, 12) : Math.Min(tray.Count, 4);
            List<TaskbarApp> allApps = _cachedDockApps;

            DateTime nowClock = DateTime.Now;
            FormatClockStrings(nowClock, out string preTimeText, out string preDateText);
            float preClockW = MeasureClockBoxWidth(_renderer, preTimeText, preDateText);
            float preBattW = MeasureBatterySlotWidth(_renderer);
            _lastClockW = preClockW;
            _lastBatterySlotW = preBattW;

            int fixedW = MeasureFixedWidth(trayCount, preBattW, preClockW);
            int availAppsW = Math.Max(92, maxLogicalW - fixedW);
            _dockTotalApps = allApps.Count;

            float appStride = 46.0f;
            float slotW = 42.0f;
            float iconBase = 27.0f;
            bool needDockScroll = false;
            int visibleAppCount = allApps.Count;

            if (allApps.Count > 0 && allApps.Count * 46 > availAppsW)
            {
                if (allApps.Count * 35 <= availAppsW)
                {
                    appStride = MathF.Floor(availAppsW / (float)allApps.Count);
                    slotW = Math.Max(31.0f, appStride - 3.0f);
                    iconBase = Math.Clamp(slotW - 10.0f, 22.0f, 27.0f);
                    visibleAppCount = allApps.Count;
                }
                else
                {
                    needDockScroll = true;
                    appStride = 36.0f;
                    slotW = 33.0f;
                    iconBase = 23.0f;
                    visibleAppCount = Math.Max(2, (availAppsW - 36) / 36);
                }
            }

            _dockMaxVisibleApps = Math.Max(1, visibleAppCount);
            int maxDockScroll = Math.Max(0, allApps.Count - visibleAppCount);
            _dockScrollOffset = needDockScroll ? Math.Clamp(_dockScrollOffset, 0, maxDockScroll) : 0;

            int scrollChromeW = needDockScroll ? 36 : 0;
            int logicalW = Math.Min(maxLogicalW, fixedW + visibleAppCount * (int)MathF.Ceiling(appStride) + scrollChromeW);
            float logicalH = BarHeight + TopWavePad;
            int physW = Math.Min(monitor.Width - 8, (int)MathF.Round(logicalW * tbScale));
            int physH = (int)MathF.Round(logicalH * tbScale);
            int x = monitor.Left + (monitor.Width - physW) / 2;
            int slideOffset = (int)MathF.Round(_hideSlide01 * (physH + 2));
            int y = monitor.Bottom - physH - BottomMargin + slideOffset;
            var target = new Rectangle(x, y, physW, physH);
            if (Bounds != target) Bounds = target;

            if (_hideSlide01 >= 0.99f && _hideSlideTarget >= 0.99f)
            {
                if (Visible) Hide();
                return;
            }

            if (!Visible) Show();
            if (!_renderer.BeginLayeredFrame(Width, Height, tbScale)) return;
            _renderer.ClearHitRegions();
            _dragZones.Clear();
            _hoverZones.Clear();

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            var barRect = new RectangleF(FlarePad, TopWavePad, logicalW - FlarePad * 2, BarHeight);
            float notchR = Math.Min((BarHeight - 4) * 0.45f, 18.0f * Math.Clamp(_state.Settings.CornerRadiusScale, 0.4f, 1.4f));
            bool dockHovered = _mouseX >= barRect.X && _mouseX <= barRect.Right && _mouseY >= 0 && _mouseY <= logicalH;
            _waveTargetAmp = dockHovered ? 6.5f : 0.0f;

            // Flush bottom-docked upside-down notch with sub-pixel 256-level antialiased macOS top wave curve
            SKPath skPath = GetOrCreateWavyBottomTaskbarSkPath(barRect.X, barRect.Y, barRect.Width, barRect.Height, notchR, _waveX, _waveAmp);
            Graphics g = _renderer.G;

            bool drewGlass = false;
            if (theme.IsGlass || _state.Settings.Theme == SurfaceTheme.Acrylic)
            {
                // Hold backdrop capture while hovered so dock magnification never stutters mid-animation
                drewGlass = _renderer.RenderLiquidGlassBackdrop(
                    Bounds, 0, 0, logicalW, logicalH,
                    MathF.Max(8.0f, _state.Settings.GlassBlurRadius),
                    _state.Settings.Theme,
                    notchR, FlarePad,
                    reuseWithoutCaptureMs: dockHovered ? 2000.0f : 250.0f,
                    minRefreshIntervalMs: dockHovered ? 1200.0f : 180.0f);
            }
            if (!drewGlass)
            {
                Color solidFill = _state.Settings.Theme == SurfaceTheme.CandyGlass
                    ? Color.FromArgb(240, 34, 18, 36)
                    : (theme.IsGlass ? Color.FromArgb(236, 14, 15, 20) : theme.Fill);
                using var fillBrush = new SolidBrush(solidFill);
                g.FillRectangle(fillBrush, 0, 0, logicalW, logicalH);
            }
            else if (!theme.IsLight)
            {
                // Adaptive Apple-style Liquid Glass legibility scrim over dark & bright/white windows
                _renderer.ApplyAdaptiveGlassLegibilityScrim(
                    new RectangleF(0, 0, logicalW, logicalH), 1.0f, _state.Settings.Theme, minAlpha: 96, maxAlpha: 188);
            }
            // Apply razor-smooth 256-level Skia DstIn alpha mask (zero jagged GDI+ SetClip pixels!)
            _renderer.ApplyAntialiasedSkiaPathMask(skPath);
            Color tbInk = theme.IsLight ? theme.TextPrimary : Color.FromArgb(255, 246, 246, 250);
            Color tbMuted = theme.IsLight ? theme.TextMuted : Color.FromArgb(210, 214, 218, 228);

            // Keep bar baseline steady (only icons magnify/lift so clock text & dividers never hop pixels)
            float cy = barRect.Y + barRect.Height * 0.5f;
            float cursor = FlarePad + 12.0f;

            // Start button
            var startBtn = new RectangleF(cursor, cy - 20, 40, 40);
            _hoverZones.Add((startBtn, "Start", null, false));
            float startHover = Animate("tb-start", _renderer.IsHovered(startBtn, _mouseX, _mouseY) ? 1.0f : 0.0f);
            if (startHover > 0.01f)
                _renderer.FillRoundedRect(startBtn, 10, Color.FromArgb((int)(40 * startHover), 255, 255, 255));
            _renderer.DrawLucideIcon("layout-grid", startBtn.X + 20, cy, 19, theme.TextPrimary);
            _renderer.AddHitRegion("tb-start", startBtn, OpenStartMenu);
            cursor += 40 + 8;

            // Pinned + running apps (all pinned apps + UWP + running, dynamic stride / scroll chevrons when crowded)
            float appsStartX = cursor;
            if (needDockScroll)
            {
                var prevBtn = new RectangleF(cursor, cy - 14, 16, 28);
                bool canPrev = _dockScrollOffset > 0;
                float pHov = canPrev ? Animate("tb-dprev", _renderer.IsHovered(prevBtn, _mouseX, _mouseY) ? 1.0f : 0.0f) : 0.0f;
                if (pHov > 0.01f) _renderer.FillRoundedRect(prevBtn, 6, Color.FromArgb((int)(36 * pHov), 255, 255, 255));
                _renderer.DrawLucideIcon("chevron-left", prevBtn.X + 8, cy, 12.0f,
                    canPrev ? tbInk : Color.FromArgb(65, tbInk.R, tbInk.G, tbInk.B), 1.8f);
                if (canPrev) _renderer.AddHitRegion("tb-dprev", prevBtn, () => { _dockScrollOffset = Math.Max(0, _dockScrollOffset - 1); _paintPending = true; });
                cursor += 18.0f;
            }

            const float macRadius = 112.0f;
            for (int vi = 0; vi < visibleAppCount && (_dockScrollOffset + vi) < allApps.Count; ++vi)
            {
                int i = _dockScrollOffset + vi;
                TaskbarApp app = allApps[i];
                var slot = new RectangleF(cursor, cy - 21, slotW, 42);
                _dragZones.Add((slot, app, false));
                float iconCenterX = slot.X + slot.Width * 0.5f;
                float signedDx = iconCenterX - _mouseX;
                float dist = dockHovered ? MathF.Abs(signedDx) : 999.0f;
                float cosT = Math.Clamp(dist / macRadius, 0.0f, 1.0f);
                float proximity = dockHovered ? 0.5f * (1.0f + MathF.Cos(MathF.PI * cosT)) : 0.0f;
                float hover = Animate($"dock-{i}", proximity);
                float mag = (_state.Settings.TaskbarDockMagnification ? 10.5f : 3.5f) * hover;
                float nudge = (_state.Settings.TaskbarDockMagnification && dockHovered && dist > 1.0f && dist < macRadius)
                    ? MathF.Sign(signedDx) * MathF.Sin(MathF.PI * cosT) * 3.8f * Math.Clamp(_waveAmp / 6.5f, 0.0f, 1.0f)
                    : 0.0f;
                float liftY = mag * 0.72f;

                Bitmap icon = AppIcons.ForTaskbarAppCached(app, NotifyAppsUpdated);
                if (icon != null)
                {
                    float side = iconBase + mag * 1.15f;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(icon, slot.X + nudge + (slot.Width - side) * 0.5f, slot.Y + (slot.Height - side) * 0.5f - liftY - 1.0f, side, side);
                }
                else
                {
                    _renderer.FillCircle(slot.X + nudge + slot.Width * 0.5f, slot.Y + 20 - liftY, 9.0f + mag * 0.35f,
                        Color.FromArgb(180, app.Accent.R, app.Accent.G, app.Accent.B));
                    _renderer.DrawTextStr(app.Initial, new RectangleF(slot.X + nudge, slot.Y + 11 - liftY, slot.Width, 18),
                        10.5f, true, Color.White, hAlign: StringAlignment.Center);
                }

                if (app.Running)
                {
                    float pillW = app.IsActive ? 14.0f : 5.0f;
                    Color indCol = app.IsActive ? tbInk : Color.FromArgb(200, tbInk.R, tbInk.G, tbInk.B);
                    if (app.Windows.Count > 1)
                    {
                        float dotW = 3.5f;
                        float gap = 2.5f;
                        float totalW = pillW + gap + dotW;
                        float startX = slot.X + (slot.Width - totalW) * 0.5f;
                        _renderer.FillRoundedRect(new RectangleF(startX, slot.Bottom - 3.0f, pillW, 2.8f), 1.4f, indCol);
                        _renderer.FillRoundedRect(new RectangleF(startX + pillW + gap, slot.Bottom - 3.0f, dotW, 2.8f), 1.4f,
                            Color.FromArgb(150, tbInk.R, tbInk.G, tbInk.B));
                    }
                    else
                    {
                        _renderer.FillRoundedRect(new RectangleF(slot.X + (slot.Width - pillW) * 0.5f, slot.Bottom - 3.0f, pillW, 2.8f), 1.4f, indCol);
                    }
                }

                if (app.UnreadCount > 0)
                {
                    string badge = app.UnreadCount > 9 ? "9+" : app.UnreadCount.ToString();
                    var bRect = new RectangleF(slot.Right - 15, slot.Top + 1, 15, 15);
                    _renderer.FillRoundedRect(bRect, 7.5f, Color.FromArgb(255, 255, 69, 58));
                    _renderer.DrawTextStr(badge, bRect, 8.2f, true, Color.White, mono: true, hAlign: StringAlignment.Center);
                }

                TaskbarApp captured = app;
                _hoverZones.Add((slot, string.IsNullOrWhiteSpace(app.Label) ? "App" : app.Label, app, false));
                _renderer.AddHitRegion($"tb-p-{i}", slot, () =>
                {
                    bool shift = (Control.ModifierKeys & Keys.Shift) != 0;
                    TaskbarApps.Activate(captured, forceNewInstance: shift);
                    _lastAppsRefreshMs = 0;
                    TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
                });
                cursor += appStride;
            }

            if (needDockScroll)
            {
                var nextBtn = new RectangleF(cursor, cy - 14, 16, 28);
                bool canNext = _dockScrollOffset < maxDockScroll;
                float nHov = canNext ? Animate("tb-dnext", _renderer.IsHovered(nextBtn, _mouseX, _mouseY) ? 1.0f : 0.0f) : 0.0f;
                if (nHov > 0.01f) _renderer.FillRoundedRect(nextBtn, 6, Color.FromArgb((int)(36 * nHov), 255, 255, 255));
                _renderer.DrawLucideIcon("chevron-right", nextBtn.X + 8, cy, 12.0f,
                    canNext ? tbInk : Color.FromArgb(65, tbInk.R, tbInk.G, tbInk.B), 1.8f);
                if (canNext) _renderer.AddHitRegion("tb-dnext", nextBtn, () => { _dockScrollOffset = Math.Min(maxDockScroll, _dockScrollOffset + 1); _paintPending = true; });
                cursor += 18.0f;
            }
            _dockAreaRect = new RectangleF(appsStartX, 0, Math.Max(40.0f, cursor - appsStartX), logicalH);

            // Inline mini music widget (album art + play/pause glyph)
            if (_state.Media.HasSession)
            {
                var mediaZone = new RectangleF(cursor, cy - 17, 58, 34);
                float medHover = Animate("tb-media", _renderer.IsHovered(mediaZone, _mouseX, _mouseY) ? 1.0f : 0.0f);
                if (medHover > 0.01f)
                    _renderer.FillRoundedRect(mediaZone, 9, Color.FromArgb((int)(36 * medHover), 255, 255, 255));
                var artRect = new RectangleF(cursor + 3, cy - 14, 28, 28);
                if (_state.Media.AlbumArt != null)
                {
                    using var artClip = _renderer.CreateIslandOrNotchPath(artRect.X, artRect.Y, artRect.Width, artRect.Height, 7, 0, EdgePlacement.TopCenter);
                    Region prevArt = g.Clip;
                    g.SetClip(artClip, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    try { g.DrawImage(_state.Media.AlbumArt, artRect); } catch { }
                    g.Clip = prevArt;
                }
                else
                {
                    _renderer.FillRoundedRect(artRect, 7, _state.Media.DominantColor);
                }
                var ppBtn = new RectangleF(cursor + 34, cy - 12, 22, 24);
                _renderer.DrawLucideIcon(_state.Media.IsPlaying ? "pause" : "play", ppBtn.X + 11, cy, 13.5f, theme.TextPrimary);
                string songLabel = string.IsNullOrWhiteSpace(_state.Media.Artist)
                    ? _state.Media.Title
                    : $"{_state.Media.Title} \u2013 {_state.Media.Artist}";
                _hoverZones.Add((mediaZone, string.IsNullOrWhiteSpace(songLabel) ? "Now Playing" : songLabel, null, false));
                _renderer.AddHitRegion("tb-media-toggle", mediaZone, () =>
                {
                    WindowsSystemHooks.MediaTogglePlayPause(_state);
                    RenderNow();
                });
                cursor += 62;
            }

            // Divider
            cursor += 8;
            _renderer.DrawLine(cursor, cy - 12, cursor, cy + 12, Color.FromArgb(40, 255, 255, 255), 1.0f);
            cursor += 1 + 8;

            // Real notification-area icons + overflow chevron
            for (int i = 0; i < trayCount; ++i)
            {
                TrayEntry entry = tray[i];
                var traySlot = new RectangleF(cursor, cy - 13, 24, 26);
                float tHov = Animate($"tb-tray-{i}", _renderer.IsHovered(traySlot, _mouseX, _mouseY) ? 1.0f : 0.0f);
                if (tHov > 0.01f)
                    _renderer.FillRoundedRect(traySlot, 6, Color.FromArgb((int)(34 * tHov), 255, 255, 255));
                try
                {
                    if (entry.Icon != null)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(entry.Icon, cursor + 2, cy - 10, 20, 20);
                    }
                }
                catch { }
                if (!string.IsNullOrWhiteSpace(entry.Tooltip))
                    _hoverZones.Add((traySlot, entry.Tooltip, null, false));
                TrayEntry capturedEntry = entry;
                float clickScreenX = Left + traySlot.X + traySlot.Width * 0.5f;
                float clickScreenY = Top + traySlot.Y + traySlot.Height * 0.5f;
                _renderer.AddHitRegion($"tb-tray-{i}", traySlot, () =>
                    TrayIcons.InvokeClick(capturedEntry, rightClick: false, (int)clickScreenX, (int)clickScreenY));
                cursor += 26;
            }

            var chevron = new RectangleF(cursor, cy - 12, 22, 24);
            _chevronScreenX = Left + (int)((chevron.X + chevron.Width * 0.5f) * tbScale);
            float chevHov = Animate("tb-chev", _renderer.IsHovered(chevron, _mouseX, _mouseY) ? 1.0f : 0.0f);
            if (chevHov > 0.01f || _trayExpanded)
                _renderer.FillRoundedRect(chevron, 7, Color.FromArgb((int)(_trayExpanded ? 46 : 34 * chevHov), 255, 255, 255));
            _hoverZones.Add((chevron, _trayExpanded ? "Hide hidden icons" : "Show hidden icons", null, false));
            _renderer.DrawLucideIcon(_trayExpanded ? "chevron-down" : "chevron-up", chevron.X + chevron.Width * 0.5f, cy, 13.5f,
                _trayExpanded ? theme.TextPrimary : theme.TextMuted, 1.85f);
            _renderer.AddHitRegion("tb-overflow", chevron, ToggleTrayOverflow);
            cursor += 24;

            // Status cluster: Wi-Fi / Ethernet, volume, battery (+ optional inline %) -> Native Windows Quick Settings (Win+A)
            RefreshNetworkState();
            float clusterW = 24.0f + 24.0f + preBattW;
            var quickCluster = new RectangleF(cursor, cy - 16, clusterW, 32);
            float qsHover = Animate("tb-qs", _renderer.IsHovered(quickCluster, _mouseX, _mouseY) ? 1.0f : 0.0f);
            if (qsHover > 0.01f) _renderer.FillRoundedRect(quickCluster, 9, Color.FromArgb((int)(36 * qsHover), 255, 255, 255));

            var wifi = new RectangleF(cursor + 2, cy - 10, 20, 20);
            _hoverZones.Add((new RectangleF(cursor, cy - 16, 24, 32),
                _netWireless ? "Wi-Fi connected · Quick Settings" : (_netWired ? "Ethernet connected · Quick Settings" : "Network disconnected"),
                null, false));
            DrawNetworkIcon(wifi, theme.TextPrimary);
            _renderer.AddHitRegion("tb-network", wifi, OpenQuickSettings);
            cursor += 24;

            var volume = new RectangleF(cursor + 2, cy - 10, 20, 20);
            _hoverZones.Add((new RectangleF(cursor, cy - 16, 24, 32),
                _state.MasterOutputMuted ? "Audio muted · Quick Settings" : $"Speakers: {Math.Round(_state.MasterVolume)}% · Quick Settings",
                null, false));
            DrawVolumeIcon(volume, theme.TextPrimary, _state.MasterOutputMuted ? 0 : _state.MasterVolume);
            _renderer.AddHitRegion("tb-volume", volume, OpenQuickSettings);
            cursor += 24;

            if (_state.Telemetry.HasBattery)
            {
                var battZone = new RectangleF(cursor, cy - 16, preBattW, 32);
                var battIconRect = new RectangleF(cursor + 2, cy - 8, 22, 16);
                DrawBatteryIcon(battIconRect, theme.TextPrimary, _state.Telemetry.BatteryPercent, _state.Telemetry.IsCharging);
                if (_state.Settings.ShowBatteryPercentOnTaskbar)
                {
                    string pctText = $"{_state.Telemetry.BatteryPercent}%";
                    _renderer.DrawTextStr(pctText, new RectangleF(battIconRect.Right + 3, cy - 9, preBattW - 25, 18),
                        10.0f, true, tbInk, hAlign: StringAlignment.Near);
                }
                _hoverZones.Add((battZone, $"Battery: {_state.Telemetry.BatteryPercent}%", null, true));
                _renderer.AddHitRegion("tb-battery", battZone, OpenQuickSettings);
            }
            else
            {
                _hoverZones.Add((new RectangleF(cursor, cy - 16, preBattW, 32), "Quick Settings (Win+A)", null, false));
            }
            cursor += preBattW;

            // Clock & Date: auto-sized from actual measured width so dates like "12-14-2026" NEVER truncate
            cursor += 8;
            var clockZone = new RectangleF(cursor, cy - 18, preClockW, 36);
            _hoverZones.Add((clockZone, nowClock.ToString("dddd, MMMM d, yyyy"), null, false));
            float clkHover = Animate("tb-clock", _renderer.IsHovered(clockZone, _mouseX, _mouseY) ? 1.0f : 0.0f);
            if (clkHover > 0.01f) _renderer.FillRoundedRect(clockZone, 9, Color.FromArgb((int)(36 * clkHover), 255, 255, 255));
            if (string.IsNullOrEmpty(preDateText))
            {
                _renderer.DrawTextStr(preTimeText, new RectangleF(cursor, cy - 10, preClockW, 20), 12.0f, true, tbInk, mono: false, hAlign: StringAlignment.Center);
            }
            else
            {
                _renderer.DrawTextStr(preTimeText, new RectangleF(cursor, cy - 17, preClockW, 18), 11.8f, true, tbInk, mono: false, hAlign: StringAlignment.Center);
                _renderer.DrawTextStr(preDateText, new RectangleF(cursor, cy + 2, preClockW, 15), 9.6f, false, tbMuted, mono: false, hAlign: StringAlignment.Center);
            }
            _renderer.AddHitRegion("tb-clock", clockZone, OpenNotificationCenter);
            cursor += preClockW;

            cursor += 8;
            _renderer.DrawLine(cursor, cy - 12, cursor, cy + 12, Color.FromArgb(40, 255, 255, 255), 1.0f);
            cursor += 1 + 8;

            var bell = new RectangleF(cursor, cy - 17, 34, 34);
            _hoverZones.Add((bell, "Notifications & Calendar", null, false));
            float bellHover = Animate("tb-bell", _renderer.IsHovered(bell, _mouseX, _mouseY) ? 1.0f : 0.0f);
            if (bellHover > 0.01f) _renderer.FillRoundedRect(bell, 9, Color.FromArgb((int)(38 * bellHover), 255, 255, 255));
            _renderer.DrawLucideIcon("bell", bell.X + 17, cy, 16.5f, theme.TextPrimary);
            if (_state.Notifications.Count > 0)
                _renderer.FillCircle(bell.Right - 7, bell.Y + 6, 3.5f, Color.FromArgb(255, 255, 69, 58));
            _renderer.AddHitRegion("tb-bell", bell, OpenNotificationCenter);
            cursor += 34;

            // Show Desktop edge strip (click or drag-over reveals desktop)
            var showDesk = new RectangleF(cursor, cy - 15, 12, 30);
            _hoverZones.Add((showDesk, "Show desktop", null, false));
            _dragZones.Add((showDesk, null, true));
            _renderer.DrawLine(showDesk.X + 5, cy - 8, showDesk.X + 5, cy + 8, Color.FromArgb(46, 255, 255, 255), 1.2f);
            _renderer.AddHitRegion("tb-showdesktop", showDesk, TriggerShowDesktop);

            // macOS Liquid Glass Dock dual-stroke rim: subtle dark outer edge + crisp overhead specular top highlight (sub-pixel Skia AA)
            Color outerRim = theme.IsLight ? Color.FromArgb(32, 0, 0, 0) : Color.FromArgb(84, 0, 0, 0);
            _renderer.StrokeAntialiasedSkiaPath(skPath, 1.8f, outerRim, Color.FromArgb(12, 0, 0, 0), barRect.Y - _waveAmp, barRect.Bottom);

            Color rimTop = theme.IsLight ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(drewGlass ? 132 : 86, 255, 255, 255);
            Color rimBot = theme.IsLight ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(14, theme.Edge.R, theme.Edge.G, theme.Edge.B);
            _renderer.StrokeAntialiasedSkiaPath(skPath, 1.15f, rimTop, rimBot, barRect.Y - _waveAmp, barRect.Bottom);
            _renderer.EndLayeredFrame(Handle, Location, 254);
        }

        private void OpenStartMenu()
        {
            // Trigger the real native Windows Start Menu via VK_LWIN.
            try
            {
                Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero); // VK_LWIN down
                Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero); // VK_LWIN up
            }
            catch { }
        }

        private void ToggleTrayOverflow()
        {
            if (_trayExpanded && _trayOverflowPopup != null && _trayOverflowPopup.Visible)
            {
                _trayOverflowPopup.HidePopup();
                return;
            }
            if (_trayOverflowPopup != null && Environment.TickCount64 - _trayOverflowPopup.LastHiddenMs < 240)
            {
                return;
            }

            _trayExpanded = true;
            RenderNow();

            try
            {
                if (_trayOverflowPopup == null || _trayOverflowPopup.IsDisposed)
                {
                    _trayOverflowPopup = new TrayOverflowPopupForm(_state, () =>
                    {
                        if (_trayExpanded)
                        {
                            _trayExpanded = false;
                            if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(RenderNow));
                        }
                    });
                }
                Rectangle monitor = TargetMonitor().Bounds;
                int anchorX = _chevronScreenX > 0 ? _chevronScreenX : (Left + Width - 180);
                _trayOverflowPopup.ShowAt(anchorX, Top, monitor);
            }
            catch { }
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static void OpenQuickSettings()
        {
            // Native Windows 11 Quick Settings flyout (Wi-Fi, Bluetooth, Volume, Brightness, Battery)
            try
            {
                Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero); // LWIN down
                Win32Layered.keybd_event(0x41, 0, 0, UIntPtr.Zero); // A down
                Win32Layered.keybd_event(0x41, 0, 2, UIntPtr.Zero); // A up
                Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero); // LWIN up
            }
            catch { }
        }

        private static void OpenNotificationCenter()
        {
            // Native Windows 11 Notification Center & Calendar (Win + N)
            try
            {
                Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero); // LWIN down
                Win32Layered.keybd_event(0x4E, 0, 0, UIntPtr.Zero); // N down
                Win32Layered.keybd_event(0x4E, 0, 2, UIntPtr.Zero); // N up
                Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero); // LWIN up
            }
            catch { }
        }

        private static void OpenUri(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch { }
        }

        private static void RefreshNetworkState()
        {
            if (Environment.TickCount64 - _netCheckMs < 5000) return;
            _netCheckMs = Environment.TickCount64;
            try
            {
                _netAvailable = NetworkInterface.GetIsNetworkAvailable();
                _netWired = false;
                _netWireless = false;
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) _netWireless = true;
                    else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                             ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) _netWired = true;
                }
            }
            catch { }
        }

        private void DrawNetworkIcon(RectangleF r, Color color)
        {
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            if (_netWireless)
            {
                _renderer.DrawLucideIcon("wifi", cx, cy, 15.5f, color);
            }
            else
            {
                // Ethernet: crisp RJ45/monitor plug silhouette
                _renderer.DrawRoundedRect(new RectangleF(cx - 6.5f, cy - 4.5f, 13, 8.5f), 2.0f, color, 1.35f);
                _renderer.DrawLine(cx - 3.0f, cy + 4.0f, cx - 3.0f, cy + 6.5f, color, 1.35f);
                _renderer.DrawLine(cx + 3.0f, cy + 4.0f, cx + 3.0f, cy + 6.5f, color, 1.35f);
                _renderer.DrawLine(cx - 5.5f, cy + 6.5f, cx + 5.5f, cy + 6.5f, color, 1.35f);
            }
        }

        private void DrawVolumeIcon(RectangleF r, Color color, float volumePercent)
        {
            float cx = r.X + r.Width * 0.5f;
            float cy = r.Y + r.Height * 0.5f;
            string icon = volumePercent <= 0.5f ? "volume-x"
                        : volumePercent > 55.0f ? "volume-2"
                        : "volume1";
            _renderer.DrawLucideIcon(icon, cx, cy, 15.5f, color);
        }

        private void DrawBatteryIcon(RectangleF r, Color color, int percent, bool charging)
        {
            var body = new RectangleF(r.X, r.Y + 2.0f, r.Width - 2.5f, r.Height - 4.0f);
            _renderer.DrawRoundedRect(body, 2.8f, Color.FromArgb(215, color), 1.25f);
            _renderer.FillRoundedRect(new RectangleF(body.Right + 0.8f, body.Y + body.Height * 0.28f, 1.9f, body.Height * 0.44f), 0.9f, Color.FromArgb(200, color));
            float pct01 = Math.Clamp(percent, 0, 100) / 100.0f;
            float innerW = Math.Max(0, (body.Width - 3.6f) * pct01);
            Color fillCol = charging
                ? Color.FromArgb(255, 82, 214, 128)
                : (percent <= 15 ? Color.FromArgb(255, 255, 92, 88) : color);
            if (innerW > 1.0f)
                _renderer.FillRoundedRect(new RectangleF(body.X + 1.8f, body.Y + 1.8f, innerW, body.Height - 3.6f), 1.4f, fillCol);
            if (charging)
            {
                float bx = body.X + body.Width * 0.5f;
                float by = body.Y + body.Height * 0.5f;
                using var boltBrush = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
                _renderer.G.FillPolygon(boltBrush, new[]
                {
                    new PointF(bx + 1.0f, by - 4.0f),
                    new PointF(bx - 2.4f, by + 0.4f),
                    new PointF(bx + 0.1f, by + 0.4f),
                    new PointF(bx - 1.0f, by + 4.0f),
                    new PointF(bx + 2.4f, by - 0.4f),
                    new PointF(bx - 0.1f, by - 0.4f)
                });
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float sc = Math.Max(0.5f, _tbScale);
            _mouseX = e.X / sc;
            _mouseY = e.Y / sc;
            _paintPending = true;
            WakeTaskbarAnimation();
            UpdateHoverPopup(_mouseX, _mouseY);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mouseX = -1000;
            _mouseY = -1000;
            _waveTargetAmp = 0.0f;
            _paintPending = true;
            WakeTaskbarAnimation();
            ScheduleHideHoverPopup();
        }

        private void FormatClockStrings(DateTime now, out string timeText, out string dateText)
        {
            timeText = _state.Settings.Use24HourClock ? now.ToString("HH:mm") : now.ToString("h:mm tt");
            string mode = (_state.Settings.TaskbarDateFormat ?? "short").Trim().ToLowerInvariant();
            dateText = mode switch
            {
                "compact" => now.ToString("d MMM"),
                "hidden" => "",
                _ => now.ToShortDateString()
            };
        }

        private static float MeasureClockBoxWidth(LiquidGlassRenderer renderer, string timeText, string dateText)
        {
            float tW = renderer.MeasureTextWidth(timeText ?? "12:00 PM", 11.8f, true);
            float dW = string.IsNullOrEmpty(dateText) ? 0.0f : renderer.MeasureTextWidth(dateText, 9.6f, false);
            return Math.Clamp(MathF.Ceiling(MathF.Max(tW, dW)) + 18.0f, 64.0f, 158.0f);
        }

        private float MeasureBatterySlotWidth(LiquidGlassRenderer renderer)
        {
            if (!_state.Telemetry.HasBattery || !_state.Settings.ShowBatteryPercentOnTaskbar)
                return 26.0f;
            float tw = renderer.MeasureTextWidth($"{_state.Telemetry.BatteryPercent}%", 10.0f, true);
            return 30.0f + MathF.Ceiling(tw);
        }

        private bool _pendingHoverIsBattery;

        private void EnsureHoverPopupCreated()
        {
            if (_hoverPopup != null && !_hoverPopup.IsDisposed) return;
            _hoverPopup = new TaskbarHoverPopupForm(_state);
            _hoverPopup.MouseEnteredPopup += () => _hoverHideGraceTimer?.Stop();
            _hoverPopup.MouseLeftPopup += () => ScheduleHideHoverPopup();
            _hoverPopup.WindowClosedFromPopup += () =>
            {
                _lastAppsRefreshMs = 0;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
            };
            _hoverPopup.AllCardsDismissed += () =>
            {
                _lastHoverKey = "";
                _pendingHoverKey = "";
                _lastAppsRefreshMs = 0;
                TaskbarApps.RequestRefreshAsync(NotifyAppsUpdated, force: true);
            };
        }

        private void UpdateHoverPopup(float mx, float my)
        {
            foreach (var z in _hoverZones)
            {
                if (!z.Rect.Contains(mx, my)) continue;
                string key = z.IsBattery
                    ? "battery"
                    : (z.App != null
                        ? $"app:{z.App.Label}:{z.App.AppUserModelId}:{z.App.Window}:{z.App.Windows.Count}"
                        : $"lbl:{z.Label}");
                if (key == _lastHoverKey && _hoverPopup != null && _hoverPopup.Visible)
                {
                    _hoverHideGraceTimer?.Stop();
                    return;
                }
                if (key == _pendingHoverKey && _hoverDwellTimer != null && _hoverDwellTimer.Enabled)
                {
                    _hoverHideGraceTimer?.Stop();
                    return;
                }

                _hoverHideGraceTimer?.Stop();
                _pendingHoverKey = key;
                _pendingHoverLabel = z.Label;
                _pendingHoverIsBattery = z.IsBattery;
                _pendingHoverApp = (_state.Settings.TaskbarLiveHoverPreviews && z.App != null && z.App.Running && z.App.Window != IntPtr.Zero) ? z.App : null;
                _pendingHoverX = Left + (int)((z.Rect.X + z.Rect.Width * 0.5f) * _tbScale);
                _pendingHoverTop = Top + (int)(TopWavePad * _tbScale) - 6;

                if (_hoverDwellTimer == null)
                {
                    _hoverDwellTimer = new System.Windows.Forms.Timer { Interval = 200 };
                    _hoverDwellTimer.Tick += (_, _) =>
                    {
                        _hoverDwellTimer.Stop();
                        if (IsDisposed || string.IsNullOrEmpty(_pendingHoverKey)) return;
                        _lastHoverKey = _pendingHoverKey;
                        _activeHoverScreenX = _pendingHoverX;
                        EnsureHoverPopupCreated();
                        if (_pendingHoverIsBattery)
                            _hoverPopup.ShowBattery(_state, _pendingHoverX, _pendingHoverTop, _tbScale);
                        else
                            _hoverPopup.ShowFor(_pendingHoverLabel, _pendingHoverApp, _pendingHoverX, _pendingHoverTop, _tbScale);
                    };
                }

                // Instant switching (~20ms) when already browsing dock hover previews; ~200ms initial dwell
                bool alreadyShowing = _hoverPopup != null && _hoverPopup.Visible;
                _hoverDwellTimer.Stop();
                _hoverDwellTimer.Interval = alreadyShowing ? 20 : (_pendingHoverApp != null ? 200 : (_pendingHoverIsBattery ? 90 : 120));
                _hoverDwellTimer.Start();
                return;
            }
            ScheduleHideHoverPopup();
        }

        private void ScheduleHideHoverPopup()
        {
            _hoverDwellTimer?.Stop();
            _pendingHoverKey = "";
            if (_hoverPopup == null || !_hoverPopup.Visible)
            {
                _lastHoverKey = "";
                return;
            }

            if (_hoverHideGraceTimer == null)
            {
                _hoverHideGraceTimer = new System.Windows.Forms.Timer { Interval = 250 };
                _hoverHideGraceTimer.Tick += (_, _) =>
                {
                    if (IsDisposed || _hoverPopup == null || !_hoverPopup.Visible)
                    {
                        _hoverHideGraceTimer.Stop();
                        _lastHoverKey = "";
                        return;
                    }

                    Point pt = Cursor.Position;
                    // Invisible bridge corridor spanning from popup down into the dock icon prevents premature flicker/dismiss
                    Rectangle bridge = Rectangle.FromLTRB(
                        Math.Min(_hoverPopup.Left, _activeHoverScreenX - 30) - 10,
                        _hoverPopup.Top - 4,
                        Math.Max(_hoverPopup.Right, _activeHoverScreenX + 30) + 10,
                        Bottom + 4);

                    if (_hoverPopup.Bounds.Contains(pt) ||
                        (Bounds.Contains(pt) && !string.IsNullOrEmpty(_pendingHoverKey)) ||
                        bridge.Contains(pt) && _hoverPopup.ContainsBridgeZone(pt, Top))
                    {
                        return;
                    }

                    _hoverHideGraceTimer.Stop();
                    _lastHoverKey = "";
                    _hoverPopup.HidePopup();
                };
            }
            _hoverHideGraceTimer.Stop();
            _hoverHideGraceTimer.Start();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float sc = Math.Max(0.5f, _tbScale);
            float lx = e.X / sc;
            float ly = e.Y / sc;
            if (_dockTotalApps > _dockMaxVisibleApps && _dockAreaRect.Contains(lx, ly))
            {
                int maxScroll = Math.Max(0, _dockTotalApps - _dockMaxVisibleApps);
                int deltaSteps = e.Delta > 0 ? -1 : 1;
                int next = Math.Clamp(_dockScrollOffset + deltaSteps, 0, maxScroll);
                if (next != _dockScrollOffset)
                {
                    _dockScrollOffset = next;
                    _paintPending = true;
                    WakeTaskbarAnimation();
                    RenderNow();
                }
            }
        }

        private static void TriggerShowDesktop()
        {
            try
            {
                Win32Layered.keybd_event(0x5B, 0, 0, UIntPtr.Zero); // LWIN down
                Win32Layered.keybd_event(0x44, 0, 0, UIntPtr.Zero); // D down
                Win32Layered.keybd_event(0x44, 0, 2, UIntPtr.Zero); // D up
                Win32Layered.keybd_event(0x5B, 0, 2, UIntPtr.Zero); // LWIN up
            }
            catch { }
        }

        protected override void OnDragOver(DragEventArgs drgevent)
        {
            base.OnDragOver(drgevent);
            drgevent.Effect = DragDropEffects.Move;
            Point client = PointToClient(new Point(drgevent.X, drgevent.Y));
            foreach (var z in _dragZones)
            {
                if (!z.Rect.Contains(client.X, client.Y)) continue;
                if (z.IsShowDesktop)
                {
                    if (!_dragHoverShowDesktop)
                    {
                        _dragHoverShowDesktop = true;
                        _dragHoverApp = null;
                        _dragHoverTimer.Stop();
                        _dragHoverTimer.Start();
                    }
                    return;
                }
                if (z.App != null && !ReferenceEquals(_dragHoverApp, z.App))
                {
                    _dragHoverApp = z.App;
                    _dragHoverShowDesktop = false;
                    _dragHoverTimer.Stop();
                    _dragHoverTimer.Start();
                }
                return;
            }
            _dragHoverTimer.Stop();
            _dragHoverApp = null;
            _dragHoverShowDesktop = false;
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            _dragHoverTimer.Stop();
            _dragHoverApp = null;
            _dragHoverShowDesktop = false;
        }

        protected override void OnDragDrop(DragEventArgs drgevent)
        {
            base.OnDragDrop(drgevent);
            _dragHoverTimer.Stop();
            _dragHoverApp = null;
            _dragHoverShowDesktop = false;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_hoverPopup != null && _hoverPopup.Visible) _hoverPopup.HidePopup();
            float sc = Math.Max(0.5f, _tbScale);
            int lx = (int)MathF.Round(e.X / sc);
            int ly = (int)MathF.Round(e.Y / sc);

            if (e.Button == MouseButtons.Right)
            {
                ShowContextMenuAt(lx, ly);
                return;
            }
            _renderer.DispatchClick(lx, ly);
            RenderNow();
        }

        private void ShowContextMenuAt(int x, int y)
        {
            TaskbarApp hitApp = null;
            foreach (var z in _hoverZones)
            {
                if (z.App != null && z.Rect.Contains(x, y))
                {
                    hitApp = z.App;
                    break;
                }
            }

            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                BackColor = Color.FromArgb(255, 20, 20, 22),
                ForeColor = Color.FromArgb(255, 240, 240, 244),
                Font = UiFonts.Get(9.5f, false),
                Renderer = new DarkTaskbarMenuRenderer()
            };

            if (hitApp != null)
            {
                string title = string.IsNullOrWhiteSpace(hitApp.Label) ? "Application" : hitApp.Label;
                var hdr = new ToolStripMenuItem(title)
                {
                    Enabled = false,
                    Font = UiFonts.Get(9.5f, true)
                };
                menu.Items.Add(hdr);
                menu.Items.Add(new ToolStripSeparator());

                var openItem = new ToolStripMenuItem(hitApp.Running ? "Bring to front" : "Open");
                openItem.Click += (_, _) => TaskbarApps.Activate(hitApp);
                menu.Items.Add(openItem);

                if (!string.IsNullOrWhiteSpace(hitApp.LaunchPath) || !string.IsNullOrWhiteSpace(hitApp.AppUserModelId) || !string.IsNullOrWhiteSpace(hitApp.ExePath))
                {
                    var newWin = new ToolStripMenuItem("New window");
                    newWin.Click += (_, _) => TaskbarApps.LaunchApp(hitApp);
                    menu.Items.Add(newWin);
                }

                if (hitApp.Running && hitApp.Window != IntPtr.Zero)
                {
                    if (hitApp.Windows.Count > 1)
                    {
                        menu.Items.Add(new ToolStripSeparator());
                        foreach (IntPtr winHwnd in hitApp.Windows)
                        {
                            IntPtr wCopy = winHwnd;
                            var sb = new System.Text.StringBuilder(96);
                            Win32Layered.GetWindowTextW(wCopy, sb, sb.Capacity);
                            string wTitle = sb.ToString();
                            if (string.IsNullOrWhiteSpace(wTitle)) wTitle = title;
                            if (wTitle.Length > 34) wTitle = wTitle.Substring(0, 31) + "...";
                            var winItem = new ToolStripMenuItem(wTitle);
                            winItem.Click += (_, _) => TaskbarApps.ActivateWindow(wCopy);
                            menu.Items.Add(winItem);
                        }
                    }

                    menu.Items.Add(new ToolStripSeparator());
                    var closeItem = new ToolStripMenuItem(hitApp.Windows.Count > 1 ? $"Close all windows ({hitApp.Windows.Count})" : "Close window");
                    closeItem.Click += (_, _) =>
                    {
                        if (hitApp.Windows.Count > 1)
                        {
                            foreach (IntPtr w in hitApp.Windows)
                            {
                                try { PostMessageW(w, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero); } catch { }
                            }
                        }
                        else
                        {
                            try { PostMessageW(hitApp.Window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero); } catch { }
                        }
                    };
                    menu.Items.Add(closeItem);

                    var endTask = new ToolStripMenuItem("End task");
                    endTask.ForeColor = Color.FromArgb(255, 255, 96, 92);
                    endTask.Click += (_, _) =>
                    {
                        try
                        {
                            Win32Layered.GetWindowThreadProcessId(hitApp.Window, out uint pid);
                            if (pid > 0 && pid != (uint)Environment.ProcessId)
                            {
                                using var p = Process.GetProcessById((int)pid);
                                p.Kill(entireProcessTree: true);
                            }
                        }
                        catch { }
                    };
                    menu.Items.Add(endTask);
                }
            }
            else
            {
                var tbSettings = new ToolStripMenuItem("Taskbar settings");
                tbSettings.Click += (_, _) =>
                {
                    _state.ActiveSettingsCat = SettingsCategory.Taskbar;
                    try { Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true }); } catch { }
                };
                menu.Items.Add(tbSettings);

                var taskMgr = new ToolStripMenuItem("Task Manager");
                taskMgr.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); } catch { }
                };
                menu.Items.Add(taskMgr);

                var quickSettings = new ToolStripMenuItem("Quick Settings");
                quickSettings.Click += (_, _) => OpenQuickSettings();
                menu.Items.Add(quickSettings);

                menu.Items.Add(new ToolStripSeparator());
                var showDesk = new ToolStripMenuItem("Show desktop");
                showDesk.Click += (_, _) => TriggerShowDesktop();
                menu.Items.Add(showDesk);
            }

            menu.Closed += (_, _) => BeginInvoke(new Action(() => menu.Dispose()));
            menu.Show(this, new Point(x, Math.Max(0, y - 4)), ToolStripDropDownDirection.AboveRight);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tbFgHook != IntPtr.Zero) { try { UnhookWinEvent(_tbFgHook); } catch { } _tbFgHook = IntPtr.Zero; }
                if (_tbMinHook != IntPtr.Zero) { try { UnhookWinEvent(_tbMinHook); } catch { } _tbMinHook = IntPtr.Zero; }
                _tbWinEventProc = null;
                SyncAppBarReservation(false);
                _animTimer.Dispose();
                _visibilityTimer.Dispose();
                _dragHoverTimer.Dispose();
                _hoverDwellTimer?.Dispose();
                _hoverHideGraceTimer?.Dispose();
                _hoverPopup?.Dispose();
                _trayOverflowPopup?.Dispose();
                _startMenu?.Dispose();
                _cachedDockSkPath?.Dispose();
                _cachedDockSkPath = null;
                _dockPathBuilder.Dispose();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class DarkTaskbarMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkTaskbarMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            if (e.Item.Selected && e.Item.Enabled)
            {
                using var br = new SolidBrush(Color.FromArgb(255, 42, 42, 46));
                e.Graphics.FillRectangle(br, r);
            }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Color.FromArgb(255, 20, 20, 22);
            public override Color MenuBorder => Color.FromArgb(255, 48, 48, 54);
            public override Color SeparatorDark => Color.FromArgb(255, 44, 44, 48);
            public override Color SeparatorLight => Color.FromArgb(255, 44, 44, 48);
        }
    }

    // ========================================================================
    // Floating Taskbar Tooltip, Live Multi-Window DWM Preview & Battery Popover
    // ========================================================================
    public sealed class TaskbarHoverPopupForm : Form
    {
        private enum PopupMode { Label, Windows, Battery }

        private sealed class WindowCard
        {
            public IntPtr Hwnd;
            public string Title = "";
            public RectangleF CardRect;
            public RectangleF CloseRect;
            public RectangleF ThumbRect;
            public IntPtr DwmThumbId;
            public Bitmap FallbackThumb;
            public bool IsMinimized;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public Win32Layered.RECT rcDestination;
            public Win32Layered.RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PSIZE
        {
            public int cx;
            public int cy;
        }

        private const uint DWM_TNP_RECTDESTINATION = 0x00000001;
        private const uint DWM_TNP_OPACITY = 0x00000004;
        private const uint DWM_TNP_VISIBLE = 0x00000008;
        private const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;
        private const uint WM_CLOSE = 0x0010;

        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr hwndDestination, IntPtr hwndSource, out IntPtr phThumbnailId);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr hThumbnailId);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr hThumbnailId, out PSIZE pSize);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly GlobalAppState _state;
        private readonly LiquidGlassRenderer _renderer = new();
        private readonly List<WindowCard> _cards = new();
        private PopupMode _mode = PopupMode.Label;
        private string _label = "";
        private TaskbarApp _app;
        private float _scale = 1.0f;
        private int _anchorCenterX;
        private int _anchorBottomY;
        private int _hoverCardIdx = -1;
        private int _hoverCloseIdx = -1;

        public event Action MouseEnteredPopup;
        public event Action MouseLeftPopup;
        public event Action WindowClosedFromPopup;
        public event Action AllCardsDismissed;

        public bool IsBatteryMode => _mode == PopupMode.Battery;
        public int RegisteredThumbnailCount
        {
            get
            {
                int c = 0;
                foreach (var card in _cards) if (card.DwmThumbId != IntPtr.Zero) ++c;
                return c;
            }
        }

        public TaskbarHoverPopupForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // LAYERED | TOOLWINDOW | NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        public bool ContainsBridgeZone(Point cursorScreen, int taskbarTopY)
        {
            if (!Visible) return false;
            var corridor = Rectangle.FromLTRB(Left - 8, Top - 4, Right + 8, Math.Max(Bottom, taskbarTopY + 12));
            return corridor.Contains(cursorScreen);
        }

        public void ShowFor(string label, TaskbarApp previewApp, int anchorCenterX, int anchorBottomY, float scale = 1.0f)
        {
            UnregisterAllThumbnails();
            _cards.Clear();
            _hoverCardIdx = -1;
            _hoverCloseIdx = -1;
            _label = label ?? "";
            _app = previewApp;
            _scale = Math.Clamp(scale, 0.72f, 2.5f);
            _anchorCenterX = anchorCenterX;
            _anchorBottomY = anchorBottomY;

            if (_app != null)
            {
                var seenHwnds = new HashSet<IntPtr>();
                void AddIfValid(IntPtr hwnd)
                {
                    if (hwnd == IntPtr.Zero || !seenHwnds.Add(hwnd)) return;
                    if (!IsWindow(hwnd)) return;
                    if (_cards.Count >= 6) return;
                    var sb = new System.Text.StringBuilder(160);
                    Win32Layered.GetWindowTextW(hwnd, sb, sb.Capacity);
                    string wTitle = sb.ToString();
                    if (string.IsNullOrWhiteSpace(wTitle)) wTitle = _label;
                    _cards.Add(new WindowCard
                    {
                        Hwnd = hwnd,
                        Title = wTitle,
                        IsMinimized = Win32Layered.IsIconic(hwnd)
                    });
                }

                for (int i = 0; i < _app.Windows.Count; ++i) AddIfValid(_app.Windows[i]);
                if (_cards.Count == 0 && _app.Window != IntPtr.Zero) AddIfValid(_app.Window);
            }

            if (_cards.Count > 0)
            {
                _mode = PopupMode.Windows;
                LayoutAndPositionWindowCards();
                if (!Visible) Show();
                AttachWindowThumbnails();
            }
            else
            {
                _mode = PopupMode.Label;
                float textW = Math.Clamp(MathF.Ceiling(_renderer.MeasureTextWidth(_label, 9.2f, true)) + 26.0f, 64.0f, 320.0f);
                ApplyPopupBounds(textW, 30.0f);
                if (!Visible) Show();
            }

            RenderNow();
        }

        public void ShowBattery(GlobalAppState state, int anchorCenterX, int anchorBottomY, float scale = 1.0f)
        {
            UnregisterAllThumbnails();
            _cards.Clear();
            _app = null;
            _hoverCardIdx = -1;
            _hoverCloseIdx = -1;
            _mode = PopupMode.Battery;
            _scale = Math.Clamp(scale, 0.72f, 2.5f);
            _anchorCenterX = anchorCenterX;
            _anchorBottomY = anchorBottomY;
            RefreshBattery(state);
        }

        public void RefreshBattery(GlobalAppState state)
        {
            if (_mode != PopupMode.Battery) return;
            WindowsSystemHooks.RefreshBatteryState(state, allowToast: false);
            WindowsSystemHooks.FormatBatteryStatus(state.Telemetry, out string statusLine, out string timeLine);
            string pctText = $"{state.Telemetry.BatteryPercent}%";

            float w1 = _renderer.MeasureTextWidth(pctText, 14.5f, true) + 34.0f;
            float w2 = _renderer.MeasureTextWidth(statusLine, 9.6f, false);
            float w3 = string.IsNullOrEmpty(timeLine) ? 0.0f : _renderer.MeasureTextWidth(timeLine, 9.0f, false);
            float logicalW = Math.Clamp(MathF.Ceiling(Math.Max(w1, Math.Max(w2, w3))) + 28.0f, 152.0f, 290.0f);
            float logicalH = string.IsNullOrEmpty(timeLine) ? 56.0f : 74.0f;

            ApplyPopupBounds(logicalW, logicalH);
            if (!Visible) Show();
            RenderNow();
        }

        public void HidePopup()
        {
            UnregisterAllThumbnails();
            _cards.Clear();
            _app = null;
            _hoverCardIdx = -1;
            _hoverCloseIdx = -1;
            if (Visible) Hide();
        }

        internal bool SaveSnapshotPng(string path) => _renderer.SaveSurfacePng(path);

        private void LayoutAndPositionWindowCards()
        {
            Rectangle mon = Screen.FromPoint(new Point(_anchorCenterX, _anchorBottomY)).Bounds;
            int maxMonDipW = (int)MathF.Floor((mon.Width - 24) / _scale);
            int n = _cards.Count;
            float pad = 8.0f;
            float gap = 8.0f;
            float cardW = n <= 3 ? 216.0f : (n == 4 ? 190.0f : 168.0f);
            float cardH = n <= 3 ? 150.0f : (n == 4 ? 138.0f : 128.0f);

            int maxCols = Math.Max(1, (int)((maxMonDipW - pad * 2 + gap) / (cardW + gap)));
            int cols = Math.Min(n, maxCols);
            int rows = (int)Math.Ceiling(n / (float)cols);

            float logicalW = pad * 2 + cols * cardW + (cols - 1) * gap;
            float logicalH = pad * 2 + rows * cardH + (rows - 1) * gap;

            for (int i = 0; i < n; ++i)
            {
                int col = i % cols;
                int row = i / cols;
                float cx = pad + col * (cardW + gap);
                float cy = pad + row * (cardH + gap);
                WindowCard card = _cards[i];
                card.CardRect = new RectangleF(cx, cy, cardW, cardH);
                card.CloseRect = new RectangleF(cx + cardW - 23.0f, cy + 4.0f, 18.0f, 18.0f);
                card.ThumbRect = new RectangleF(cx + 6.0f, cy + 26.0f, cardW - 12.0f, cardH - 32.0f);
            }

            ApplyPopupBounds(logicalW, logicalH);
        }

        private void ApplyPopupBounds(float logicalW, float logicalH)
        {
            int physW = Math.Max(40, (int)MathF.Ceiling(logicalW * _scale));
            int physH = Math.Max(28, (int)MathF.Ceiling(logicalH * _scale));
            Rectangle mon = Screen.FromPoint(new Point(_anchorCenterX, _anchorBottomY)).Bounds;
            int x = Math.Clamp(_anchorCenterX - physW / 2, mon.Left + 8, Math.Max(mon.Left + 8, mon.Right - physW - 8));
            int y = Math.Max(mon.Top + 8, _anchorBottomY - physH);
            Bounds = new Rectangle(x, y, physW, physH);
        }

        private void AttachWindowThumbnails()
        {
            if (IsDisposed || !IsHandleCreated) return;
            foreach (WindowCard card in _cards)
            {
                if (!card.IsMinimized && DwmRegisterThumbnail(Handle, card.Hwnd, out IntPtr tid) == 0 && tid != IntPtr.Zero)
                {
                    try
                    {
                        if (DwmQueryThumbnailSourceSize(tid, out PSIZE srcSz) == 0 && srcSz.cx > 2 && srcSz.cy > 2)
                        {
                            card.DwmThumbId = tid;
                            UpdateCardThumbnailRect(card, srcSz);
                            continue;
                        }
                    }
                    finally
                    {
                        if (card.DwmThumbId != tid)
                            try { DwmUnregisterThumbnail(tid); } catch { }
                    }
                }

                // Fallback capture when minimized or when DWM has no composition texture
                int pw = Math.Max(40, (int)MathF.Round(card.ThumbRect.Width * _scale));
                int ph = Math.Max(40, (int)MathF.Round(card.ThumbRect.Height * _scale));
                card.FallbackThumb = CaptureWindowThumb(card.Hwnd, pw, ph);
            }
        }

        private void UpdateCardThumbnailRect(WindowCard card, PSIZE srcSz)
        {
            if (card.DwmThumbId == IntPtr.Zero) return;
            float availW = card.ThumbRect.Width * _scale;
            float availH = card.ThumbRect.Height * _scale;
            float fit = Math.Min(availW / Math.Max(1, srcSz.cx), availH / Math.Max(1, srcSz.cy));
            float dw = Math.Max(8.0f, srcSz.cx * fit);
            float dh = Math.Max(8.0f, srcSz.cy * fit);
            int left = (int)MathF.Round(card.ThumbRect.X * _scale + (availW - dw) * 0.5f);
            int top = (int)MathF.Round(card.ThumbRect.Y * _scale + (availH - dh) * 0.5f);

            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new Win32Layered.RECT
                {
                    left = left,
                    top = top,
                    right = left + (int)MathF.Round(dw),
                    bottom = top + (int)MathF.Round(dh)
                },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false
            };
            DwmUpdateThumbnailProperties(card.DwmThumbId, ref props);
        }

        private void UnregisterAllThumbnails()
        {
            foreach (WindowCard card in _cards)
            {
                if (card.DwmThumbId != IntPtr.Zero)
                {
                    try { DwmUnregisterThumbnail(card.DwmThumbId); } catch { }
                    card.DwmThumbId = IntPtr.Zero;
                }
                card.FallbackThumb?.Dispose();
                card.FallbackThumb = null;
            }
        }

        private static Bitmap CaptureWindowThumb(IntPtr hwnd, int dstW, int dstH)
        {
            try
            {
                if (Win32Layered.IsIconic(hwnd)) return null;
                if (!Win32Layered.GetWindowRect(hwnd, out Win32Layered.RECT wr)) return null;
                int sw = wr.right - wr.left;
                int sh = wr.bottom - wr.top;
                if (sw < 40 || sh < 40 || sw > 4096 || sh > 4096) return null;

                using var full = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(full))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */);
                    g.ReleaseHdc(hdc);
                    if (!ok) return null;
                }
                var thumb = new Bitmap(dstW, dstH, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(full, 0, 0, dstW, dstH);
                }
                return thumb;
            }
            catch { return null; }
        }

        private void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, _scale)) return;

            float lw = Width / _scale;
            float lh = Height / _scale;
            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            Color outerBg = theme.IsLight ? Color.FromArgb(244, 242, 244, 248) : Color.FromArgb(242, 16, 17, 21);
            Color outerRim = theme.IsLight ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(56, 255, 255, 255);
            Color ink = theme.IsLight ? Color.FromArgb(255, 22, 24, 30) : Color.FromArgb(255, 242, 244, 248);
            Color muted = theme.IsLight ? Color.FromArgb(210, 72, 76, 86) : Color.FromArgb(205, 178, 184, 198);

            var box = new RectangleF(1, 1, lw - 2, lh - 2);
            float r = _mode == PopupMode.Windows ? 13.0f : (_mode == PopupMode.Battery ? 12.0f : 10.0f);
            _renderer.FillRoundedRect(box, r, outerBg);
            _renderer.DrawRoundedRect(box, r, outerRim, 1.0f);

            if (_mode == PopupMode.Windows)
            {
                Bitmap appIcon = _app != null
                    ? AppIcons.ForTaskbarAppCached(_app, () =>
                    {
                        if (IsHandleCreated && !IsDisposed)
                        {
                            try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RenderNow(); })); }
                            catch { }
                        }
                    })
                    : null;
                for (int i = 0; i < _cards.Count; ++i)
                {
                    WindowCard card = _cards[i];
                    bool cardHover = _hoverCardIdx == i;
                    bool closeHover = _hoverCloseIdx == i;

                    Color cardBg = theme.IsLight
                        ? Color.FromArgb(cardHover ? 250 : 230, 232, 236, 242)
                        : Color.FromArgb(cardHover ? 245 : 225, 24, 25, 31);
                    _renderer.FillRoundedRect(card.CardRect, 10.0f, cardBg);
                    if (cardHover)
                        _renderer.DrawRoundedRect(card.CardRect, 10.0f, Color.FromArgb(95, 255, 255, 255), 1.1f);

                    float titleX = card.CardRect.X + 7.0f;
                    if (appIcon != null)
                    {
                        _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        _renderer.G.DrawImage(appIcon, card.CardRect.X + 7.0f, card.CardRect.Y + 6.0f, 14.0f, 14.0f);
                        titleX = card.CardRect.X + 25.0f;
                    }
                    float titleW = Math.Max(30.0f, card.CloseRect.X - titleX - 4.0f);
                    _renderer.DrawTextStr(card.Title, new RectangleF(titleX, card.CardRect.Y + 5.0f, titleW, 17.0f),
                        9.0f, true, ink);

                    // Top-right Close button (reveals bright crimson glass on hover)
                    Color closeBg = closeHover
                        ? Color.FromArgb(230, 226, 56, 68)
                        : Color.FromArgb(cardHover ? 58 : 26, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255, theme.IsLight ? 0 : 255);
                    _renderer.FillRoundedRect(card.CloseRect, 5.0f, closeBg);
                    _renderer.DrawTextStr("\u00D7", card.CloseRect, 10.8f, true,
                        closeHover ? Color.White : (cardHover ? ink : muted), hAlign: StringAlignment.Center);

                    // Preview frame surface
                    Color thumbBg = card.DwmThumbId != IntPtr.Zero
                        ? Color.FromArgb(255, 16, 17, 22)
                        : Color.FromArgb(255, 26, 28, 34);
                    _renderer.FillRoundedRect(card.ThumbRect, 7.0f, thumbBg);
                    if (card.DwmThumbId == IntPtr.Zero)
                    {
                        if (card.FallbackThumb != null)
                        {
                            using var clipPath = _renderer.CreateIslandOrNotchPath(card.ThumbRect.X, card.ThumbRect.Y, card.ThumbRect.Width, card.ThumbRect.Height, 7, 0, EdgePlacement.TopCenter);
                            Region prev = _renderer.G.Clip;
                            _renderer.G.SetClip(clipPath, CombineMode.Replace);
                            _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            _renderer.G.DrawImage(card.FallbackThumb, card.ThumbRect);
                            _renderer.G.Clip = prev;
                        }
                        else
                        {
                            float cx = card.ThumbRect.X + card.ThumbRect.Width * 0.5f;
                            float cy = card.ThumbRect.Y + card.ThumbRect.Height * 0.5f - 8.0f;
                            if (appIcon != null)
                            {
                                _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                _renderer.G.DrawImage(appIcon, cx - 18.0f, cy - 18.0f, 36.0f, 36.0f);
                            }
                            string hint = card.IsMinimized ? "Minimized \u00B7 Click to restore" : "Click to focus";
                            _renderer.DrawTextStr(hint, new RectangleF(card.ThumbRect.X + 4, card.ThumbRect.Bottom - 24.0f, card.ThumbRect.Width - 8, 16),
                                8.2f, false, muted, hAlign: StringAlignment.Center);
                        }
                    }
                    _renderer.DrawRoundedRect(card.ThumbRect, 7.0f, Color.FromArgb(36, 255, 255, 255), 0.9f);
                }
            }
            else if (_mode == PopupMode.Battery)
            {
                HardwareTelemetry tel = _state.Telemetry;
                WindowsSystemHooks.FormatBatteryStatus(tel, out string statusLine, out string timeLine);
                string pctStr = $"{tel.BatteryPercent}%";

                Color pillCol = tel.IsCharging
                    ? Color.FromArgb(255, 52, 211, 122)
                    : (tel.BatteryPercent <= 15 ? Color.FromArgb(255, 255, 82, 74) : theme.Accent);
                _renderer.FillRoundedRect(new RectangleF(13, 14, 18, 11), 3.0f, Color.FromArgb(46, ink.R, ink.G, ink.B));
                float fillW = Math.Max(2.0f, 14.0f * (Math.Clamp(tel.BatteryPercent, 0, 100) / 100.0f));
                _renderer.FillRoundedRect(new RectangleF(15, 16, fillW, 7), 1.8f, pillCol);
                _renderer.FillRoundedRect(new RectangleF(31.5f, 17, 1.8f, 5), 0.8f, Color.FromArgb(180, ink.R, ink.G, ink.B));

                _renderer.DrawTextStr(pctStr, new RectangleF(39, 9, lw - 52, 21), 14.2f, true, ink);
                _renderer.DrawTextStr(statusLine, new RectangleF(13, 30, lw - 26, 17), 9.6f, false, ink);
                if (!string.IsNullOrEmpty(timeLine))
                    _renderer.DrawTextStr(timeLine, new RectangleF(13, 47, lw - 26, 16), 9.0f, false, muted);
            }
            else
            {
                _renderer.DrawTextStr(_label, new RectangleF(8, 5, lw - 16, lh - 10), 9.2f, false, ink, hAlign: StringAlignment.Center);
            }

            _renderer.EndLayeredFrame(Handle, Location, 255);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            MouseEnteredPopup?.Invoke();
            if (_mode != PopupMode.Windows) return;

            float lx = e.X / _scale;
            float ly = e.Y / _scale;
            int nextCard = -1;
            int nextClose = -1;
            for (int i = 0; i < _cards.Count; ++i)
            {
                if (_cards[i].CardRect.Contains(lx, ly))
                {
                    nextCard = i;
                    if (_cards[i].CloseRect.Contains(lx, ly)) nextClose = i;
                    break;
                }
            }
            if (nextCard != _hoverCardIdx || nextClose != _hoverCloseIdx)
            {
                _hoverCardIdx = nextCard;
                _hoverCloseIdx = nextClose;
                RenderNow();
            }
        }

        private void CloseCardAt(int index)
        {
            if (index < 0 || index >= _cards.Count) return;
            WindowCard card = _cards[index];
            if (card.DwmThumbId != IntPtr.Zero)
            {
                try { DwmUnregisterThumbnail(card.DwmThumbId); } catch { }
                card.DwmThumbId = IntPtr.Zero;
            }
            card.FallbackThumb?.Dispose();
            card.FallbackThumb = null;

            try { PostMessageW(card.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
            _app?.Windows.Remove(card.Hwnd);
            if (_app != null && _app.Window == card.Hwnd)
                _app.Window = _app.Windows.Count > 0 ? _app.Windows[0] : IntPtr.Zero;
            _cards.RemoveAt(index);

            _hoverCardIdx = -1;
            _hoverCloseIdx = -1;
            WindowClosedFromPopup?.Invoke();

            if (_cards.Count == 0)
            {
                HidePopup();
                AllCardsDismissed?.Invoke();
                return;
            }

            LayoutAndPositionWindowCards();
            for (int i = 0; i < _cards.Count; ++i)
            {
                WindowCard c = _cards[i];
                if (c.DwmThumbId != IntPtr.Zero && DwmQueryThumbnailSourceSize(c.DwmThumbId, out PSIZE sz) == 0)
                    UpdateCardThumbnailRect(c, sz);
            }
            RenderNow();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_mode != PopupMode.Windows || _cards.Count == 0)
            {
                HidePopup();
                AllCardsDismissed?.Invoke();
                return;
            }

            float lx = e.X / _scale;
            float ly = e.Y / _scale;
            for (int i = 0; i < _cards.Count; ++i)
            {
                WindowCard card = _cards[i];
                if (!card.CardRect.Contains(lx, ly)) continue;

                if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && card.CloseRect.Contains(lx, ly)))
                {
                    CloseCardAt(i);
                    return;
                }

                if (e.Button == MouseButtons.Left)
                {
                    IntPtr target = card.Hwnd;
                    HidePopup();
                    AllCardsDismissed?.Invoke();
                    TaskbarApps.ActivateWindow(target);
                    return;
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverCardIdx != -1 || _hoverCloseIdx != -1)
            {
                _hoverCardIdx = -1;
                _hoverCloseIdx = -1;
                if (Visible && _mode == PopupMode.Windows) RenderNow();
            }
            MouseLeftPopup?.Invoke();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UnregisterAllThumbnails();
                _cards.Clear();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Start panel, anchored above the notch so no window is pushed around.
    // ========================================================================
    public sealed class StartMenuForm : Form
    {
        private const float PanelW = 680.0f;
        private const float PanelH = 520.0f;

        private sealed class StartAppEntry
        {
            public string Name = "";
            public string LaunchPath = "";
            public TaskbarApp RunningApp;
            public bool IsPinnedOrRunning;
            public Color Accent = Color.FromArgb(255, 10, 132, 255);
        }

        private readonly GlobalAppState _state;
        private readonly LiquidGlassRenderer _renderer = new();
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
        private readonly Dictionary<string, float> _hover = new();
        private readonly Dictionary<string, float> _hoverTarget = new();
        private readonly List<StartAppEntry> _allApps = new();
        private readonly List<StartAppEntry> _filtered = new();
        private string _searchQuery = "";
        private float _scrollY = 0.0f;
        private long _openedMs;
        private long _lastMs;
        private float _mouseX = -1000.0f;
        private float _mouseY = -1000.0f;

        public StartMenuForm(GlobalAppState state)
        {
            _state = state;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, (int)PanelW, (int)PanelH);

            LoadAllInstalledApps();
            ApplyFilter();
            _openedMs = Environment.TickCount64;
            _timer.Tick += (_, _) => Step();
            _timer.Start();
            Shown += (_, _) => RenderNow();
        }

        private void LoadAllInstalledApps()
        {
            _allApps.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Pinned & running taskbar apps first
            TaskbarApps.Refresh();
            foreach (var app in TaskbarApps.All(24))
            {
                if (string.IsNullOrWhiteSpace(app.Label)) continue;
                if (seen.Add(app.Label))
                {
                    _allApps.Add(new StartAppEntry
                    {
                        Name = app.Label,
                        LaunchPath = app.LaunchPath ?? "",
                        RunningApp = app,
                        IsPinnedOrRunning = true,
                        Accent = app.Accent
                    });
                }
            }

            // 2. Every installed application shortcut from Windows Start Menu (All Users + Current User)
            var installed = new List<StartAppEntry>();
            string[] roots =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            };
            Color[] palette =
            {
                Color.FromArgb(255, 10, 132, 255), Color.FromArgb(255, 48, 209, 88),
                Color.FromArgb(255, 255, 159, 10), Color.FromArgb(255, 191, 90, 242),
                Color.FromArgb(255, 255, 69, 58),  Color.FromArgb(255, 100, 210, 255)
            };

            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(lnk);
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string lower = name.ToLowerInvariant();
                        if (lower.Contains("uninstall") || lower.Contains("readme") || lower.Contains("help") ||
                            lower.Contains("license") || lower.Contains("website") || lower.Contains("manual"))
                            continue;
                        if (!seen.Add(name)) continue;
                        installed.Add(new StartAppEntry
                        {
                            Name = name,
                            LaunchPath = lnk,
                            IsPinnedOrRunning = false,
                            Accent = palette[Math.Abs(name.GetHashCode()) % palette.Length]
                        });
                    }
                }
                catch { }
            }

            installed.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            _allApps.AddRange(installed);
        }

        private void ApplyFilter()
        {
            _filtered.Clear();
            string q = _searchQuery.Trim();
            foreach (var app in _allApps)
            {
                if (string.IsNullOrEmpty(q) || app.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                    _filtered.Add(app);
            }
            _scrollY = 0.0f;
        }

        public void ShowAt(Point location)
        {
            Rectangle wa = Screen.FromPoint(location).WorkingArea;
            int x = Math.Clamp(location.X, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - 8));
            int y = Math.Clamp(location.Y, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - Height - 8));
            Location = new Point(x, y);
            Show();
            Activate();
            RenderNow();
        }

        private float OpenProgress
        {
            get
            {
                float raw = Math.Clamp((Environment.TickCount64 - _openedMs) / 200.0f, 0.0f, 1.0f);
                return SpringPresets.CubicEaseOut(raw);
            }
        }

        private void Step()
        {
            if (IsDisposed || !Visible) { _timer.Stop(); return; }
            long now = Environment.TickCount64;
            float dt = _lastMs > 0 ? Math.Clamp((now - _lastMs) / 1000.0f, 0.001f, 0.08f) : 0.016f;
            _lastMs = now;

            bool moved = OpenProgress < 1.0f;
            foreach (KeyValuePair<string, float> pair in _hoverTarget)
            {
                _hover.TryGetValue(pair.Key, out float current);
                float next = current + (pair.Value - current) * Math.Min(1.0f, dt * 15.0f);
                if (MathF.Abs(next - pair.Value) < 0.004f) { next = pair.Value; if (MathF.Abs(current - pair.Value) > 0.001f) moved = true; }
                else moved = true;
                _hover[pair.Key] = next;
            }
            if (moved) RenderNow();
        }

        private float Hover(string key, bool hovered)
        {
            _hoverTarget[key] = hovered ? 1.0f : 0.0f;
            if (!_hover.ContainsKey(key)) _hover[key] = 0.0f;
            return _hover[key];
        }

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;
            _renderer.ClearHitRegions();

            ThemeSpec theme = _state.CurrentTheme;
            float t = OpenProgress;
            float offsetY = (1.0f - t) * 14.0f;
            var bgView = new ThemeSpec
            {
                Name = theme.Name,
                Fill = Color.FromArgb(0, 0, 0, 0),
                Edge = Color.FromArgb(0, 0, 0, 0),
                Accent = Color.FromArgb(0, 0, 0, 0),
                TextPrimary = Color.FromArgb(0, 0, 0, 0),
                TextMuted = Color.FromArgb(0, 0, 0, 0),
                TextFaint = Color.FromArgb(0, 0, 0, 0),
                DefaultBar = theme.DefaultBar,
                IsGlass = theme.IsGlass,
                IsLight = theme.IsLight
            };
            ThemeSpec fx = ThemeSpec.Lerp(bgView, theme, t);

            var panel = new RectangleF(4, offsetY + 4, Width - 8, Height - 12);
            bool glass = false;
            if (!_state.Settings.DrawWithProcessor && theme.IsGlass)
                glass = _renderer.RenderLiquidGlassBackdrop(Bounds, 4, 4, Width - 8, Height - 12,
                    _state.Settings.GlassBlurRadius, _state.Settings.Theme == SurfaceTheme.CandyGlass);
            if (!glass) _renderer.FillRoundedRect(panel, 20, theme.IsGlass ? Color.FromArgb(246, 14, 15, 20) : theme.Fill);
            _renderer.DrawRoundedRect(panel, 20, fx.Edge, 1.0f);

            // Header + Live Search bar
            var searchBox = new RectangleF(24, offsetY + 20, Width - 48, 36);
            _renderer.FillRoundedRect(searchBox, 12, Color.FromArgb(24, 255, 255, 255));
            _renderer.DrawRoundedRect(searchBox, 12, Color.FromArgb(40, 255, 255, 255), 1.0f);
            _renderer.DrawLucideIcon("search", searchBox.X + 18, searchBox.Y + 18, 14, fx.TextMuted);
            string searchDisplay = string.IsNullOrEmpty(_searchQuery)
                ? $"Search {_allApps.Count} installed apps..."
                : _searchQuery + "|";
            _renderer.DrawTextStr(searchDisplay, new RectangleF(searchBox.X + 36, searchBox.Y + 7, searchBox.Width - 48, 22),
                11.5f, false, string.IsNullOrEmpty(_searchQuery) ? fx.TextFaint : fx.TextPrimary);

            _renderer.DrawTextStr(string.IsNullOrEmpty(_searchQuery) ? "All Apps" : $"Results ({_filtered.Count})",
                new RectangleF(24, offsetY + 66, 260, 20), 11.5f, true, fx.TextMuted);
            _renderer.DrawTextStr("Scroll to browse  \u00B7  Esc to close",
                new RectangleF(Width - 260, offsetY + 67, 236, 18), 9.0f, false, fx.TextFaint, hAlign: StringAlignment.Far);

            // Scrollable 5-column All-Apps grid
            float gridTop = offsetY + 94;
            float gridBottom = Height - 20;
            float gridH = Math.Max(60.0f, gridBottom - gridTop);
            int cols = 5;
            float tileW = 118.0f;
            float tileH = 76.0f;
            float gap = 10.0f;
            int totalRows = (_filtered.Count + cols - 1) / cols;
            float contentH = totalRows * (tileH + gap);
            float maxScroll = Math.Max(0.0f, contentH - gridH);
            _scrollY = Math.Clamp(_scrollY, 0.0f, maxScroll);

            Region prevClip = _renderer.G.Clip;
            _renderer.G.SetClip(new RectangleF(20, gridTop, Width - 40, gridH), CombineMode.Replace);

            for (int i = 0; i < _filtered.Count; ++i)
            {
                int col = i % cols;
                int row = i / cols;
                float tx = 24 + col * (tileW + gap);
                float ty = gridTop + row * (tileH + gap) - _scrollY;
                if (ty + tileH < gridTop - 8 || ty > gridBottom + 8) continue;

                StartAppEntry entry = _filtered[i];
                var tile = new RectangleF(tx, ty, tileW, tileH);
                float hover = Hover($"tile-{i}", _renderer.IsHovered(tile, _mouseX, _mouseY));
                _renderer.FillRoundedRect(tile, 12, Color.FromArgb((int)(12 + 22 * hover), 255, 255, 255));

                Bitmap icon = entry.RunningApp != null
                    ? AppIcons.ForTaskbarApp(entry.RunningApp)
                    : AppIcons.ForPinnedShortcut(entry.LaunchPath, IntPtr.Zero);
                if (icon != null)
                {
                    _renderer.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    _renderer.G.DrawImage(icon, tx + (tileW - 30) * 0.5f, ty + 10, 30, 30);
                }
                else
                {
                    _renderer.FillCircle(tx + tileW * 0.5f, ty + 25, 14, entry.Accent);
                    string ini = entry.Name.Length > 0 ? entry.Name.Substring(0, 1).ToUpperInvariant() : "?";
                    _renderer.DrawTextStr(ini, new RectangleF(tx + tileW * 0.5f - 14, ty + 13, 28, 24), 11.5f, true, Color.White, hAlign: StringAlignment.Center);
                }

                string label = entry.Name.Length > 15 ? entry.Name.Substring(0, 14) + "\u2026" : entry.Name;
                _renderer.DrawTextStr(label, new RectangleF(tx + 4, ty + 46, tileW - 8, 20), 9.5f, false, fx.TextPrimary, hAlign: StringAlignment.Center);

                StartAppEntry captured = entry;
                _renderer.AddHitRegion($"start-{i}", tile, () =>
                {
                    if (captured.RunningApp != null)
                    {
                        TaskbarApps.Activate(captured.RunningApp);
                    }
                    else if (!string.IsNullOrWhiteSpace(captured.LaunchPath))
                    {
                        try { Process.Start(new ProcessStartInfo(captured.LaunchPath) { UseShellExecute = true }); } catch { }
                    }
                    Close();
                });
            }

            _renderer.G.Clip = prevClip;

            if (_filtered.Count == 0)
            {
                _renderer.DrawTextStr("No matching apps found", new RectangleF(24, gridTop + 20, Width - 48, 24), 11.5f, false, fx.TextMuted, hAlign: StringAlignment.Center);
            }

            // Subtle vertical scroll indicator
            if (maxScroll > 1.0f)
            {
                float barH = Math.Max(28.0f, gridH * (gridH / contentH));
                float barY = gridTop + (_scrollY / maxScroll) * (gridH - barH);
                _renderer.FillRoundedRect(new RectangleF(Width - 14, barY, 4, barH), 2, Color.FromArgb(95, 255, 255, 255));
            }

            _renderer.EndLayeredFrame(Handle, Location, 254);
        }

        protected override bool ShowWithoutActivation => false;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                return cp;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { Close(); return; }
            if (e.KeyCode == Keys.Back && _searchQuery.Length > 0)
            {
                _searchQuery = _searchQuery.Substring(0, _searchQuery.Length - 1);
                ApplyFilter();
                RenderNow();
            }
            else if (e.KeyCode == Keys.Enter && _filtered.Count > 0)
            {
                var first = _filtered[0];
                if (first.RunningApp != null) TaskbarApps.Activate(first.RunningApp);
                else if (!string.IsNullOrWhiteSpace(first.LaunchPath))
                    try { Process.Start(new ProcessStartInfo(first.LaunchPath) { UseShellExecute = true }); } catch { }
                Close();
            }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!char.IsControl(e.KeyChar) && _searchQuery.Length < 48)
            {
                _searchQuery += e.KeyChar;
                ApplyFilter();
                RenderNow();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scrollY = Math.Max(0.0f, _scrollY - e.Delta * 0.5f);
            RenderNow();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouseX = e.X;
            _mouseY = e.Y;
            RenderNow();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _mouseX = e.X;
            _mouseY = e.Y;
            bool handled = false;
            try { handled = _renderer.DispatchClick(e.X, e.Y); } catch { }
            if (!handled) Close();
            else RenderNow();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ========================================================================
    // Detachable drawers: synced lyrics, movable stream chat
    // ========================================================================
    public sealed class DrawerForm : Form
    {
        private readonly GlobalAppState _state;
        private readonly int _kind;
        private readonly LiquidGlassRenderer _renderer = new();
        private bool _dragging;
        private int _offX, _offY;

        public DrawerForm(GlobalAppState state, int kind)
        {
            _state = state;
            _kind = kind;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            int scrW = Screen.PrimaryScreen?.Bounds.Width ?? 1920;
            Bounds = kind == 1
                ? new Rectangle(scrW - 340, 90, 310, 210)
                : new Rectangle((scrW - 400) / 2, 244, 400, 210);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; // NOACTIVATE: never steals game focus
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        public void RenderNow()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (!_renderer.BeginLayeredFrame(Width, Height, 1.0f)) return;

            ThemeSpec theme = ThemeSpec.Get(_state.Settings.Theme);
            var box = new RectangleF(2, 2, Width - 4, Height - 4);
            _renderer.FillRoundedRect(box, 18, theme.IsGlass ? Color.FromArgb(238, 14, 16, 22) : theme.Fill);
            _renderer.DrawRoundedRect(box, 18, theme.Edge, 1.0f);

            if (_kind == 0)
            {
                _renderer.DrawTextStr("Synced Lyrics (LRCLIB)", new RectangleF(16, 12, Width - 32, 22), 12.5f, true, theme.Accent, hAlign: StringAlignment.Center);
                string body = _state.Media.HasSession
                    ? $"Playing: {_state.Media.Title} - {_state.Media.Artist}"
                    : "Play a track to display synchronized time-coded lyrics.";
                _renderer.DrawTextStr(body, new RectangleF(16, 48, Width - 32, Height - 64), 12.0f, false, theme.TextMuted, hAlign: StringAlignment.Center, noWrap: false);
            }
            else
            {
                string title = "LIVE CHAT DRAWER";
                float titleW = title.Length * 7.6f;
                float groupX = (Width - (12.0f + 8.0f + titleW)) * 0.5f;
                _renderer.FillCircle(groupX + 5.0f, 22.0f, 4.5f, Color.FromArgb(255, 255, 69, 58));
                _renderer.DrawTextStr(title, new RectangleF(groupX + 16.0f, 11.0f, titleW + 24.0f, 22.0f), 11.5f, true, Color.FromArgb(255, 255, 69, 58));
                string msg = _state.ChatMessages.Count > 0
                    ? $"{_state.ChatMessages[0].Username}: {_state.ChatMessages[0].Message}"
                    : "Connected \u00B7 Waiting for new Twitch / YouTube messages...";
                _renderer.DrawTextStr(msg, new RectangleF(18, 48, Width - 36, Height - 64), 11.5f, false, theme.TextMuted, hAlign: StringAlignment.Center, noWrap: false);
            }

            _renderer.EndLayeredFrame(Handle, Location, 248);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Point pt = Cursor.Position;
                _offX = pt.X - Left;
                _offY = pt.Y - Top;
                _dragging = true;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Point pt = Cursor.Position;
                Location = new Point(pt.X - _offX, pt.Y - _offY);
                RenderNow();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
            Capture = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _renderer.Dispose();
            base.Dispose(disposing);
        }
    }
}
