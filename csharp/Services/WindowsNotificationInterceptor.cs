using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OpenPixel.Core;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace OpenPixel.Services
{
    /// <summary>
    /// Captures all Windows 10/11 app & system toast notifications into the meniq Alerts tab
    /// via WinRT UserNotificationListener (when available) + an event-driven FileSystemWatcher
    /// reading Windows wpndatabase.db via built-in winsqlite3.dll (zero NuGet dependencies),
    /// while optionally suppressing default Windows visual popup banners via Quiet Hours WNF.
    /// </summary>
    public static class WindowsNotificationInterceptor
    {
        [DllImport("ntdll.dll")]
        private static extern int RtlPublishWnfStateData(
            ulong stateName, IntPtr typeId, ref int buffer, int length, IntPtr explicitScope);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr zVfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr pzTail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int col);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr db);

        private const ulong WnfQuietHoursProfile = 0xD83063EA3BC1035UL; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
        private const int SqliteRow = 100;
        private const int SqliteOpenReadOnly = 1;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        private delegate void WinEventProc(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        private static readonly object Gate = new();
        private static readonly HashSet<uint> SeenWinRtIds = new();
        private static long _lastSeenOrder = -1;
        private static bool _started;
        private static bool _suppressedWindowsPopups;
        private static GlobalAppState _state;
        private static UserNotificationListener _winRtListener;
        private static FileSystemWatcher _dbWatcher;
        private static System.Threading.Timer _coalesceTimer;
        private static IntPtr _showWinEventHook;
        private static WinEventProc _showWinEventDelegate;

        public static void Start(GlobalAppState state)
        {
            if (state == null) return;
            lock (Gate)
            {
                if (_started) return;
                _started = true;
                _state = state;
            }

            SyncSuppression(state.Settings, state);
            InstallToastPopupShowHook();

            _ = Task.Run(async () =>
            {
                await TryInitWinRtListenerAsync(state).ConfigureAwait(false);
                StartWpnDbWatcher(state);
            });
        }

        private static void InstallToastPopupShowHook()
        {
            try
            {
                if (_showWinEventHook != IntPtr.Zero) return;
                _showWinEventDelegate = OnObjectShowWinEvent;
                _showWinEventHook = SetWinEventHook(
                    EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
                    IntPtr.Zero, _showWinEventDelegate, 0, 0, WINEVENT_OUTOFCONTEXT);
            }
            catch { }
        }

        private static void OnObjectShowWinEvent(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
            GlobalAppState st = _state;
            if (!_started || st?.Settings == null || !st.Settings.NotificationsInIsland || !st.Settings.SuppressWindowsDefaultToasts)
                return;
            try
            {
                var clsSb = new StringBuilder(48);
                if (GetClassName(hwnd, clsSb, clsSb.Capacity) <= 0) return;
                string cls = clsSb.ToString();
                if (!string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.Ordinal)) return;

                var titleSb = new StringBuilder(96);
                if (GetWindowText(hwnd, titleSb, titleSb.Capacity) <= 0) return;
                string title = titleSb.ToString();
                // Match Windows 10/11 native toast banner popup ("New notification") while sparing Action Center / Quick Settings
                bool isToastPopup = title.IndexOf("New notification", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    title.IndexOf("notification toast", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isToastPopup) return;
                if (title.IndexOf("Notification Center", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Quick settings", StringComparison.OrdinalIgnoreCase) >= 0)
                    return;

                ShowWindowAsync(hwnd, 0); // SW_HIDE without cross-process deadlock
                try { _coalesceTimer?.Change(20, Timeout.Infinite); } catch { }
            }
            catch { }
        }

        public static void Stop(GlobalAppState state)
        {
            lock (Gate)
            {
                if (!_started) return;
                _started = false;
                try { _coalesceTimer?.Dispose(); } catch { }
                _coalesceTimer = null;
                try
                {
                    if (_dbWatcher != null)
                    {
                        _dbWatcher.EnableRaisingEvents = false;
                        _dbWatcher.Dispose();
                        _dbWatcher = null;
                    }
                }
                catch { }
                if (_winRtListener != null)
                {
                    try { _winRtListener.NotificationChanged -= OnWinRtNotificationChanged; } catch { }
                    _winRtListener = null;
                }
                if (_showWinEventHook != IntPtr.Zero)
                {
                    try { UnhookWinEvent(_showWinEventHook); } catch { }
                    _showWinEventHook = IntPtr.Zero;
                    _showWinEventDelegate = null;
                }
            }

            RestoreSuppressionIfApplied(state);
        }

        public static void SyncSuppression(AppSettings settings, GlobalAppState state)
        {
            if (settings == null) return;
            bool wantSuppress = settings.NotificationsInIsland && settings.CaptureWindowsNotifications && settings.SuppressWindowsDefaultToasts;
            try
            {
                if (wantSuppress)
                {
                    int profile = 2; // Alarms Only -> suppresses default Windows bottom-right toast popups while delivering to listener/DB
                    RtlPublishWnfStateData(WnfQuietHoursProfile, IntPtr.Zero, ref profile, 4, IntPtr.Zero);
                    _suppressedWindowsPopups = true;
                }
                else
                {
                    RestoreSuppressionIfApplied(state);
                }
            }
            catch { }
        }

        private static void RestoreSuppressionIfApplied(GlobalAppState state)
        {
            if (!_suppressedWindowsPopups) return;
            _suppressedWindowsPopups = false;
            try
            {
                if (state != null && state.FocusModeEnabled) return;
                int profile = 0; // Off
                RtlPublishWnfStateData(WnfQuietHoursProfile, IntPtr.Zero, ref profile, 4, IntPtr.Zero);
            }
            catch { }
        }

        private static async Task TryInitWinRtListenerAsync(GlobalAppState state)
        {
            try
            {
                var listener = UserNotificationListener.Current;
                var access = await listener.RequestAccessAsync().AsTask().ConfigureAwait(false);
                if (access != UserNotificationListenerAccessStatus.Allowed)
                    return;

                // Seed existing IDs silently so startup does not replay historical banners as live popups
                var existing = await listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask().ConfigureAwait(false);
                if (existing != null)
                {
                    int maxSeed = Math.Max(0, existing.Count - 4);
                    for (int i = 0; i < existing.Count; ++i)
                    {
                        var n = existing[i];
                        lock (Gate) SeenWinRtIds.Add(n.Id);
                        if (i >= maxSeed)
                            PushWinRtNotification(state, n, showNotchToast: false);
                    }
                }

                lock (Gate)
                {
                    if (!_started) return;
                    _winRtListener = listener;
                    listener.NotificationChanged += OnWinRtNotificationChanged;
                }
            }
            catch
            {
                // Unpackaged desktop fallback handled seamlessly by StartWpnDbWatcher
            }
        }

        private static void OnWinRtNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
        {
            GlobalAppState st = _state;
            if (!_started || st == null || st.Settings == null || !st.Settings.NotificationsInIsland || !st.Settings.CaptureWindowsNotifications)
                return;
            if (args.ChangeKind != UserNotificationChangedKind.Added) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    var list = await sender.GetNotificationsAsync(NotificationKinds.Toast).AsTask().ConfigureAwait(false);
                    if (list == null) return;
                    foreach (var n in list)
                    {
                        bool isNew;
                        lock (Gate) isNew = SeenWinRtIds.Add(n.Id);
                        if (!isNew) continue;
                        PushWinRtNotification(st, n, showNotchToast: true);
                        if (st.Settings.SuppressWindowsDefaultToasts)
                        {
                            try { sender.RemoveNotification(n.Id); } catch { }
                        }
                    }
                }
                catch { }
            });
        }

        private static void PushWinRtNotification(GlobalAppState state, UserNotification n, bool showNotchToast)
        {
            try
            {
                string appName = n.AppInfo?.DisplayInfo?.DisplayName ?? "Windows";
                var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                var elems = binding?.GetTextElements();
                string title = "";
                string body = "";
                if (elems != null)
                {
                    var parts = new List<string>();
                    foreach (var el in elems)
                    {
                        string t = (el?.Text ?? "").Trim();
                        if (!string.IsNullOrEmpty(t)) parts.Add(t);
                    }
                    if (parts.Count > 0) title = parts[0];
                    if (parts.Count > 1) body = string.Join(" \u00B7 ", parts.GetRange(1, parts.Count - 1));
                }
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)) return;
                WindowsSystemHooks.PushNotification(
                    state, appName, title, body, ResolveAppAccent(appName), showNotchToast: showNotchToast);
            }
            catch { }
        }

        private static string GetWpnDir()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications");

        private static void StartWpnDbWatcher(GlobalAppState state)
        {
            string dir = GetWpnDir();
            string dbPath = Path.Combine(dir, "wpndatabase.db");
            if (!Directory.Exists(dir) || !File.Exists(dbPath)) return;

            // Seed current max Order so boot doesn't flood historical alerts
            SeedLatestOrder(dbPath);

            try
            {
                var w = new FileSystemWatcher(dir, "wpndatabase.db*")
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    InternalBufferSize = 16384
                };
                FileSystemEventHandler onChanged = (_, _) =>
                {
                    if (!_started) return;
                    _coalesceTimer?.Change(65, Timeout.Infinite);
                };
                w.Changed += onChanged;
                w.Created += onChanged;
                _coalesceTimer = new System.Threading.Timer(_ => PollNewWpnRows(state), null, Timeout.Infinite, Timeout.Infinite);
                w.EnableRaisingEvents = true;
                lock (Gate)
                {
                    if (!_started)
                    {
                        w.Dispose();
                        _coalesceTimer.Dispose();
                        _coalesceTimer = null;
                        return;
                    }
                    _dbWatcher = w;
                }
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("WindowsNotificationInterceptor.StartWpnDbWatcher", ex);
            }
        }

        private static void SeedLatestOrder(string dbPath)
        {
            WithDbSnapshot(dbPath, snapDb =>
            {
                IntPtr db = IntPtr.Zero;
                try
                {
                    if (sqlite3_open_v2(Encoding.UTF8.GetBytes(snapDb + "\0"), out db, SqliteOpenReadOnly, IntPtr.Zero) != 0)
                        return;
                    if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes("SELECT COALESCE(MAX([Order]), 0) FROM Notification;"), -1, out IntPtr stmt, IntPtr.Zero) == 0)
                    {
                        try
                        {
                            if (sqlite3_step(stmt) == SqliteRow)
                                _lastSeenOrder = sqlite3_column_int64(stmt, 0);
                        }
                        finally { sqlite3_finalize(stmt); }
                    }
                }
                finally
                {
                    if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
                }
            });
        }

        private static void PollNewWpnRows(GlobalAppState state)
        {
            if (!_started || state == null || state.Settings == null) return;
            if (!state.Settings.NotificationsInIsland || !state.Settings.CaptureWindowsNotifications) return;
            if (state.Settings.SuppressWindowsDefaultToasts)
            {
                try
                {
                    int profile = 2;
                    RtlPublishWnfStateData(WnfQuietHoursProfile, IntPtr.Zero, ref profile, 4, IntPtr.Zero);
                    _suppressedWindowsPopups = true;
                }
                catch { }
            }

            string dbPath = Path.Combine(GetWpnDir(), "wpndatabase.db");
            if (!File.Exists(dbPath)) return;

            long prevOrder = Interlocked.Read(ref _lastSeenOrder);
            if (prevOrder < 0) prevOrder = 0;

            WithDbSnapshot(dbPath, snapDb =>
            {
                IntPtr db = IntPtr.Zero;
                try
                {
                    if (sqlite3_open_v2(Encoding.UTF8.GetBytes(snapDb + "\0"), out db, SqliteOpenReadOnly, IntPtr.Zero) != 0)
                        return;

                    string sql =
                        $"SELECT n.[Order], COALESCE(h.PrimaryId, ''), CAST(n.Payload AS TEXT) " +
                        $"FROM Notification n LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                        $"WHERE n.[Order] > {prevOrder} AND LOWER(n.Type) = 'toast' " +
                        $"ORDER BY n.[Order] ASC LIMIT 12;";

                    if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql), -1, out IntPtr stmt, IntPtr.Zero) != 0)
                        return;

                    long maxOrder = prevOrder;
                    try
                    {
                        while (sqlite3_step(stmt) == SqliteRow)
                        {
                            long ord = sqlite3_column_int64(stmt, 0);
                            if (ord > maxOrder) maxOrder = ord;
                            string primaryId = ReadColUtf8(stmt, 1);
                            string xml = ReadColUtf8(stmt, 2);
                            if (string.IsNullOrWhiteSpace(xml)) continue;

                            if (TryParseToastXml(xml, out string title, out string body))
                            {
                                string appName = FriendlyAppName(primaryId);
                                WindowsSystemHooks.PushNotification(
                                    state, appName, title, body, ResolveAppAccent(appName), showNotchToast: true);
                            }
                        }
                    }
                    finally { sqlite3_finalize(stmt); }

                    if (maxOrder > prevOrder)
                        Interlocked.Exchange(ref _lastSeenOrder, maxOrder);
                }
                finally
                {
                    if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
                }
            });
        }

        private static string ReadColUtf8(IntPtr stmt, int col)
        {
            IntPtr p = sqlite3_column_text(stmt, col);
            return p == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(p) ?? "");
        }

        private static void WithDbSnapshot(string dbPath, Action<string> run)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "meniq");
            string snap = Path.Combine(tempDir, $"wpn_{Guid.NewGuid():N}.db");
            try
            {
                Directory.CreateDirectory(tempDir);
                CopyShared(dbPath, snap);
                CopyShared(dbPath + "-wal", snap + "-wal");
                CopyShared(dbPath + "-shm", snap + "-shm");
                run(snap);
            }
            catch { }
            finally
            {
                try { if (File.Exists(snap)) File.Delete(snap); } catch { }
                try { if (File.Exists(snap + "-wal")) File.Delete(snap + "-wal"); } catch { }
                try { if (File.Exists(snap + "-shm")) File.Delete(snap + "-shm"); } catch { }
            }
        }

        private static void CopyShared(string src, string dst)
        {
            if (!File.Exists(src)) return;
            using var inFs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var outFs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
            inFs.CopyTo(outFs);
        }

        private static bool TryParseToastXml(string xml, out string title, out string body)
        {
            title = "";
            body = "";
            try
            {
                int start = xml.IndexOf('<');
                if (start < 0) return false;
                string trimmed = xml.Substring(start);
                var doc = XDocument.Parse(trimmed, LoadOptions.None);
                var texts = new List<string>();
                foreach (var el in doc.Descendants())
                {
                    if (!el.Name.LocalName.Equals("text", StringComparison.OrdinalIgnoreCase)) continue;
                    string v = (el.Value ?? "").Trim();
                    if (!string.IsNullOrEmpty(v)) texts.Add(v);
                }
                if (texts.Count == 0) return false;
                title = texts[0];
                if (texts.Count > 1)
                    body = string.Join(" \u00B7 ", texts.GetRange(1, texts.Count - 1));
                return !string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(body);
            }
            catch { return false; }
        }

        private static string FriendlyAppName(string primaryId)
        {
            if (string.IsNullOrWhiteSpace(primaryId)) return "Windows";
            string s = primaryId.Trim();
            if (s.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase)) return "WhatsApp";
            if (s.Contains("Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
            if (s.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
            if (s.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "Edge";
            if (s.Contains("Slack", StringComparison.OrdinalIgnoreCase)) return "Slack";
            if (s.Contains("Telegram", StringComparison.OrdinalIgnoreCase)) return "Telegram";
            if (s.Contains("Outlook", StringComparison.OrdinalIgnoreCase) || s.Contains("officehub", StringComparison.OrdinalIgnoreCase)) return "Outlook";
            if (s.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
            if (s.Contains("VisualStudioCode", StringComparison.OrdinalIgnoreCase) || s.Contains("VSCode", StringComparison.OrdinalIgnoreCase)) return "VS Code";
            if (s.Contains("SecHealthUI", StringComparison.OrdinalIgnoreCase) || s.Contains("Windows.Defender", StringComparison.OrdinalIgnoreCase)) return "Windows Security";
            if (s.Contains("ScreenSketch", StringComparison.OrdinalIgnoreCase)) return "Snipping Tool";
            if (s.Contains("Explorer", StringComparison.OrdinalIgnoreCase)) return "File Explorer";
            int excl = s.IndexOf('!');
            if (excl > 0) s = s.Substring(0, excl);
            int und = s.IndexOf('_');
            if (und > 0) s = s.Substring(0, und);
            int dot = s.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < s.Length) s = s.Substring(dot + 1);
            return string.IsNullOrWhiteSpace(s) ? "Windows" : s;
        }

        private static Color ResolveAppAccent(string appName)
        {
            string a = (appName ?? "").ToLowerInvariant();
            if (a.Contains("whatsapp") || a.Contains("spotify")) return Color.FromArgb(255, 48, 209, 88);
            if (a.Contains("discord")) return Color.FromArgb(255, 114, 137, 218);
            if (a.Contains("chrome") || a.Contains("edge") || a.Contains("outlook")) return Color.FromArgb(255, 10, 132, 255);
            if (a.Contains("security")) return Color.FromArgb(255, 255, 159, 10);
            return Color.FromArgb(255, 120, 180, 255);
        }
    }
}
