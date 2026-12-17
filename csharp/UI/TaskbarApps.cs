using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.Services;

namespace OpenPixel.UI
{
    public sealed class TaskbarApp
    {
        public string Label = "";
        public string LaunchPath = "";
        public string AppUserModelId = "";
        public string ExePath = "";
        public string ProcessName = "";
        public string Arguments = "";
        public IntPtr Window = IntPtr.Zero;
        public readonly List<IntPtr> Windows = new();
        public uint ProcessId = 0;
        public bool IsActive = false;
        public int UnreadCount = 0;
        public int PinnedIndex = -1;
        public Color Accent = Color.FromArgb(255, 78, 179, 255);

        public bool Running => Window != IntPtr.Zero;
        public bool IsPinned => PinnedIndex >= 0 || !string.IsNullOrEmpty(LaunchPath) || !string.IsNullOrEmpty(AppUserModelId);
        public string Initial => string.IsNullOrEmpty(Label) ? "?" : Label.Substring(0, 1).ToUpperInvariant();
    }

    // ========================================================================
    // Mirrors the real Windows 11 taskbar: reads HKCU\...\Taskband\Favorites
    // PIDLs (Win32 .lnk shortcuts + UWP/Store/MSIX/PWA AppUserModelIDs in exact
    // user-pinned order) merged with all live visible top-level app windows
    // (including ApplicationFrameHost UWP child CoreWindow ownership).
    // ========================================================================
    public static class TaskbarApps
    {
        private static readonly Color[] Palette =
        {
            Color.FromArgb(255, 78, 179, 255),
            Color.FromArgb(255, 114, 137, 218),
            Color.FromArgb(255, 250, 189, 47),
            Color.FromArgb(255, 46, 204, 113),
            Color.FromArgb(255, 255, 143, 177),
            Color.FromArgb(255, 195, 166, 255),
            Color.FromArgb(255, 255, 179, 138)
        };

        private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        private static readonly Guid IID_IPropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
        private static PROPERTYKEY PKEY_AppUserModel_ID = new()
        {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            pid = 5
        };

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr p1;
            public IntPtr p2;
        }

        [DllImport("shell32.dll")]
        private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid, out IShellItem ppv);

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore ppv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetPropertyStoreFromParsingName(string pszPath, IntPtr pbc, int flags, ref Guid riid, out IPropertyStore ppv);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint applicationUserModelIdLength, StringBuilder applicationUserModelId);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint SIGDN_NORMALDISPLAY = 0x00000000;
        private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
        private const uint SIGDN_FILESYSPATH = 0x80058000;

        private static readonly List<TaskbarApp> Cached = new();
        private static readonly List<TaskbarApp> PinnedCache = new();
        private static readonly object RefreshLock = new();
        private static readonly object IdentityLock = new();
        private static readonly Dictionary<uint, (string ExePath, string Aumid, long CachedMs)> PidCache = new();
        private static readonly Dictionary<IntPtr, (uint HostPid, uint EffPid, string ExePath, string ProcName, string Aumid, long CachedMs)> HwndIdentityCache = new();
        private static long _lastRefreshMs;
        private static long _lastPinnedCheckMs;
        private static string _lastFavoritesSig = "";
        private static int _asyncRunning;
        private static int _asyncQueued;
        private static Action _pendingCallback;
        private static string _lastFingerprint = "";
        private static long _lastForcedRefreshMs;

        public static void Invalidate()
        {
            _lastRefreshMs = 0;
            _lastForcedRefreshMs = 0;
        }

        public static void InvalidatePinned()
        {
            _lastPinnedCheckMs = 0;
            _lastRefreshMs = 0;
            _lastForcedRefreshMs = 0;
        }

        public static bool HasTrackedWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            lock (RefreshLock)
            {
                for (int i = 0; i < Cached.Count; ++i)
                {
                    TaskbarApp a = Cached[i];
                    if (a.Window == hwnd) return true;
                    if (a.Windows != null && a.Windows.Contains(hwnd)) return true;
                }
            }
            return false;
        }

        private static string BuildFingerprint(List<TaskbarApp> items)
        {
            if (items == null || items.Count == 0) return "";
            var sb = new StringBuilder(items.Count * 24);
            for (int i = 0; i < items.Count; ++i)
            {
                TaskbarApp a = items[i];
                sb.Append(a.PinnedIndex).Append(':')
                  .Append(a.Window.ToInt64()).Append(':')
                  .Append(a.Windows?.Count ?? 0).Append(':')
                  .Append(a.IsActive ? '1' : '0')
                  .Append(a.Running ? '1' : '0').Append(':')
                  .Append(a.UnreadCount).Append(':')
                  .Append(GetCanonicalPinKey(a)).Append('|');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Coalesced off-thread refresh for the taskbar UI: never blocks the render loop
        /// on EnumWindows, registry parsing, OpenProcess, or COM shell property queries.
        /// Invokes onUpdated ONLY when dock state or active/window counts actually change.
        /// </summary>
        public static void RequestRefreshAsync(Action onUpdated = null, bool force = false)
        {
            long now = Environment.TickCount64;
            if (force && (now - _lastForcedRefreshMs >= 90 || Cached.Count == 0))
            {
                _lastRefreshMs = 0;
                _lastForcedRefreshMs = now;
            }
            if (onUpdated != null)
            {
                lock (RefreshLock)
                {
                    _pendingCallback = onUpdated;
                }
            }

            if (Interlocked.Exchange(ref _asyncQueued, 1) == 1 && Volatile.Read(ref _asyncRunning) == 1)
                return;

            if (Interlocked.CompareExchange(ref _asyncRunning, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    while (Interlocked.Exchange(ref _asyncQueued, 0) == 1)
                    {
                        bool hadCached;
                        lock (RefreshLock) { hadCached = Cached.Count > 0; }
                        bool allow = force || (Environment.TickCount64 - _lastRefreshMs >= 450);
                        force = false;
                        bool changed = false;
                        if (allow || !hadCached)
                        {
                            changed = RefreshWithChangeCheck(force: true);
                        }

                        List<TaskbarApp> snap = DockItems(64);
                        Action cb;
                        lock (RefreshLock) { cb = _pendingCallback; }
                        AppIcons.QueuePreload(snap, cb);
                        if (changed || !hadCached) cb?.Invoke();
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _asyncRunning, 0);
                    if (Volatile.Read(ref _asyncQueued) == 1)
                    {
                        Action cb;
                        lock (RefreshLock) { cb = _pendingCallback; }
                        RequestRefreshAsync(cb);
                    }
                }
            });
        }

        public static IReadOnlyList<TaskbarApp> Pinned()
        {
            long now = Environment.TickCount64;
            lock (RefreshLock)
            {
                GlobalAppState state = GlobalAppState.Instance;
                AppSettings s = state.Settings;
                if (s.TaskbarPinsMigratedFromWindows)
                {
                    if (PinnedCache.Count != (s.TaskbarPinnedItems?.Count ?? 0) || _lastPinnedCheckMs == 0)
                    {
                        RebuildPinnedCacheFromSettingsLocked(s);
                        _lastPinnedCheckMs = now;
                    }
                    return ClonePinned(PinnedCache);
                }

                if (PinnedCache.Count > 0 && now - _lastPinnedCheckMs < 3500)
                    return ClonePinned(PinnedCache);

                _lastPinnedCheckMs = now;
                var list = LoadWindowsTaskbandPins();
                if (list.Count > 0)
                {
                    s.TaskbarPinnedItems ??= new List<PinnedTaskbarItemConfig>();
                    s.TaskbarPinnedItems.Clear();
                    for (int i = 0; i < list.Count; ++i)
                    {
                        s.TaskbarPinnedItems.Add(ToPinnedConfig(list[i]));
                    }
                    s.TaskbarPinsMigratedFromWindows = true;
                    _ = Task.Run(() => { try { ConfigManager.SaveAtomic(state); } catch { } });
                }

                PinnedCache.Clear();
                PinnedCache.AddRange(list);
                return ClonePinned(PinnedCache);
            }
        }

        private static List<TaskbarApp> LoadWindowsTaskbandPins()
        {
            var list = new List<TaskbarApp>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using RegistryKey rk = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
                byte[] favBytes = rk?.GetValue("Favorites") as byte[];
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

                _lastFavoritesSig = ComputeFavoritesSignature(favBytes, dir);
                if (favBytes != null && favBytes.Length > 8)
                {
                    ParseTaskbandFavorites(favBytes, list, seenKeys);
                }

                if (Directory.Exists(dir))
                {
                    foreach (string file in Directory.GetFiles(dir, "*.lnk"))
                    {
                        string label = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrWhiteSpace(label)) continue;
                        if (seenKeys.Contains("path:" + file)) continue;

                        TryReadShortcutDetails(file, out string exePath, out string args, out string lnkAumid);
                        if (!string.IsNullOrEmpty(lnkAumid) && seenKeys.Contains("aumid:" + lnkAumid)) continue;
                        if (!string.IsNullOrEmpty(exePath) && string.IsNullOrEmpty(args) && seenKeys.Contains("exe:" + exePath)) continue;

                        seenKeys.Add("path:" + file);
                        if (!string.IsNullOrEmpty(lnkAumid)) seenKeys.Add("aumid:" + lnkAumid);

                        list.Add(new TaskbarApp
                        {
                            Label = label,
                            LaunchPath = file,
                            AppUserModelId = lnkAumid,
                            ExePath = exePath,
                            Arguments = args,
                            ProcessName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : "",
                            PinnedIndex = list.Count,
                            Accent = AccentFor(label)
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        private static void RebuildPinnedCacheFromSettingsLocked(AppSettings s)
        {
            PinnedCache.Clear();
            if (s.TaskbarPinnedItems == null) return;
            for (int i = 0; i < s.TaskbarPinnedItems.Count; ++i)
            {
                PinnedTaskbarItemConfig cfg = s.TaskbarPinnedItems[i];
                if (cfg == null) continue;
                string label = string.IsNullOrWhiteSpace(cfg.Label) ? "App" : cfg.Label;
                PinnedCache.Add(new TaskbarApp
                {
                    Label = label,
                    LaunchPath = cfg.LaunchPath ?? "",
                    AppUserModelId = cfg.AppUserModelId ?? "",
                    ExePath = cfg.ExePath ?? "",
                    Arguments = cfg.Arguments ?? "",
                    ProcessName = !string.IsNullOrEmpty(cfg.ExePath) ? Path.GetFileNameWithoutExtension(cfg.ExePath) : "",
                    PinnedIndex = i,
                    Accent = AccentFor(label)
                });
            }
        }

        public static string GetCanonicalPinKey(TaskbarApp app)
        {
            if (app == null) return "";
            bool preferAumid = !string.IsNullOrWhiteSpace(app.AppUserModelId) &&
                               (string.IsNullOrWhiteSpace(app.LaunchPath) ||
                                app.AppUserModelId.Contains('!') ||
                                app.AppUserModelId.Contains("._crx_", StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrWhiteSpace(app.Arguments) &&
                                 (app.Arguments.Contains("--app-id=", StringComparison.OrdinalIgnoreCase) ||
                                  app.Arguments.Contains("--app=", StringComparison.OrdinalIgnoreCase))));
            if (preferAumid)
                return "aumid:" + app.AppUserModelId.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(app.ExePath))
                return "exe:" + app.ExePath.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(app.LaunchPath))
                return "lnk:" + app.LaunchPath.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(app.AppUserModelId))
                return "aumid:" + app.AppUserModelId.Trim().ToLowerInvariant();
            return "";
        }

        private static PinnedTaskbarItemConfig ToPinnedConfig(TaskbarApp app)
        {
            string label = app.Label;
            if (app.PinnedIndex < 0 && !string.IsNullOrEmpty(app.AppUserModelId))
                label = ExtractFriendlyFromAumid(app.AppUserModelId);
            else if (app.PinnedIndex < 0 && !string.IsNullOrEmpty(app.ExePath))
                label = Path.GetFileNameWithoutExtension(app.ExePath);
            if (string.IsNullOrWhiteSpace(label)) label = app.Label ?? "App";
            if (label.Length > 28) label = label.Substring(0, 28);
            return new PinnedTaskbarItemConfig
            {
                Key = GetCanonicalPinKey(app),
                Label = label,
                LaunchPath = app.LaunchPath ?? "",
                AppUserModelId = app.AppUserModelId ?? "",
                ExePath = app.ExePath ?? "",
                Arguments = app.Arguments ?? ""
            };
        }

        private static bool ConfigMatchesApp(PinnedTaskbarItemConfig cfg, TaskbarApp app, string appKey)
        {
            if (cfg == null || app == null) return false;
            if (!string.IsNullOrEmpty(appKey) && string.Equals(cfg.Key, appKey, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(app.LaunchPath) && !string.IsNullOrEmpty(cfg.LaunchPath) &&
                string.Equals(cfg.LaunchPath, app.LaunchPath, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(app.AppUserModelId) && !string.IsNullOrEmpty(cfg.AppUserModelId) &&
                string.Equals(cfg.AppUserModelId, app.AppUserModelId, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(app.ExePath) && !string.IsNullOrEmpty(cfg.ExePath) &&
                string.Equals(cfg.ExePath, app.ExePath, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        public static bool CanPinOrUnpin(TaskbarApp app) => !string.IsNullOrEmpty(GetCanonicalPinKey(app));
        public static bool IsPinnedApp(TaskbarApp app) => app != null && app.PinnedIndex >= 0;

        public static bool PinApp(GlobalAppState state, TaskbarApp app)
        {
            if (state == null || app == null) return false;
            string key = GetCanonicalPinKey(app);
            if (string.IsNullOrEmpty(key)) return false;

            lock (RefreshLock)
            {
                if (!state.Settings.TaskbarPinsMigratedFromWindows && (state.Settings.TaskbarPinnedItems?.Count ?? 0) == 0)
                {
                    var seeded = LoadWindowsTaskbandPins();
                    state.Settings.TaskbarPinnedItems = new List<PinnedTaskbarItemConfig>(seeded.Count);
                    for (int i = 0; i < seeded.Count; ++i)
                        state.Settings.TaskbarPinnedItems.Add(ToPinnedConfig(seeded[i]));
                }
                state.Settings.TaskbarPinnedItems ??= new List<PinnedTaskbarItemConfig>();
                state.Settings.TaskbarPinsMigratedFromWindows = true;

                if (state.Settings.TaskbarPinnedItems.Exists(c => ConfigMatchesApp(c, app, key)))
                    return false;

                var cfg = ToPinnedConfig(app);
                int newIdx = state.Settings.TaskbarPinnedItems.Count;
                state.Settings.TaskbarPinnedItems.Add(cfg);
                RebuildPinnedCacheFromSettingsLocked(state.Settings);

                app.PinnedIndex = newIdx;
                app.Label = cfg.Label;
                if (!Cached.Contains(app))
                    Cached.Add(app);
                SortDockCachedLocked();
            }

            _ = Task.Run(() => { try { ConfigManager.SaveAtomic(state); } catch { } });
            return true;
        }

        public static bool UnpinApp(GlobalAppState state, TaskbarApp app)
        {
            if (state == null || app == null) return false;
            string key = GetCanonicalPinKey(app);
            bool removed = false;

            lock (RefreshLock)
            {
                if (!state.Settings.TaskbarPinsMigratedFromWindows && (state.Settings.TaskbarPinnedItems?.Count ?? 0) == 0)
                {
                    var seeded = LoadWindowsTaskbandPins();
                    state.Settings.TaskbarPinnedItems = new List<PinnedTaskbarItemConfig>(seeded.Count);
                    for (int i = 0; i < seeded.Count; ++i)
                        state.Settings.TaskbarPinnedItems.Add(ToPinnedConfig(seeded[i]));
                }
                state.Settings.TaskbarPinnedItems ??= new List<PinnedTaskbarItemConfig>();
                state.Settings.TaskbarPinsMigratedFromWindows = true;

                for (int i = state.Settings.TaskbarPinnedItems.Count - 1; i >= 0; --i)
                {
                    if (ConfigMatchesApp(state.Settings.TaskbarPinnedItems[i], app, key) || i == app.PinnedIndex)
                    {
                        state.Settings.TaskbarPinnedItems.RemoveAt(i);
                        removed = true;
                        break;
                    }
                }
                if (!removed) return false;

                RebuildPinnedCacheFromSettingsLocked(state.Settings);
                app.PinnedIndex = -1;
                if (!app.Running) Cached.Remove(app);
                for (int i = 0; i < Cached.Count; ++i)
                {
                    TaskbarApp c = Cached[i];
                    if (c.PinnedIndex >= 0)
                    {
                        string ck = GetCanonicalPinKey(c);
                        c.PinnedIndex = state.Settings.TaskbarPinnedItems.FindIndex(p => ConfigMatchesApp(p, c, ck));
                    }
                }
                SortDockCachedLocked();
            }

            _ = Task.Run(() => { try { ConfigManager.SaveAtomic(state); } catch { } });
            return true;
        }

        public static bool ReorderPinned(GlobalAppState state, int fromPinnedIndex, int toPinnedIndex)
        {
            if (state == null || fromPinnedIndex == toPinnedIndex || fromPinnedIndex < 0 || toPinnedIndex < 0)
                return false;

            lock (RefreshLock)
            {
                if (!state.Settings.TaskbarPinsMigratedFromWindows && (state.Settings.TaskbarPinnedItems?.Count ?? 0) == 0)
                {
                    var seeded = LoadWindowsTaskbandPins();
                    state.Settings.TaskbarPinnedItems = new List<PinnedTaskbarItemConfig>(seeded.Count);
                    for (int i = 0; i < seeded.Count; ++i)
                        state.Settings.TaskbarPinnedItems.Add(ToPinnedConfig(seeded[i]));
                    state.Settings.TaskbarPinsMigratedFromWindows = true;
                }
                var list = state.Settings.TaskbarPinnedItems;
                if (list == null || fromPinnedIndex >= list.Count || toPinnedIndex >= list.Count)
                    return false;

                PinnedTaskbarItemConfig moved = list[fromPinnedIndex];
                list.RemoveAt(fromPinnedIndex);
                list.Insert(toPinnedIndex, moved);
                RebuildPinnedCacheFromSettingsLocked(state.Settings);

                for (int i = 0; i < Cached.Count; ++i)
                {
                    TaskbarApp c = Cached[i];
                    if (c.PinnedIndex >= 0)
                    {
                        string ck = GetCanonicalPinKey(c);
                        c.PinnedIndex = list.FindIndex(p => ConfigMatchesApp(p, c, ck));
                    }
                }
                SortDockCachedLocked();
            }

            _ = Task.Run(() => { try { ConfigManager.SaveAtomic(state); } catch { } });
            return true;
        }

        private static void SortDockCachedLocked()
        {
            Cached.Sort((a, b) =>
            {
                if (a.PinnedIndex >= 0 && b.PinnedIndex >= 0) return a.PinnedIndex.CompareTo(b.PinnedIndex);
                if (a.PinnedIndex >= 0) return -1;
                if (b.PinnedIndex >= 0) return 1;
                return 0;
            });
        }

        private static List<TaskbarApp> ClonePinned(List<TaskbarApp> src)
        {
            var outList = new List<TaskbarApp>(src.Count);
            for (int i = 0; i < src.Count; ++i)
            {
                var p = src[i];
                outList.Add(new TaskbarApp
                {
                    Label = p.Label,
                    LaunchPath = p.LaunchPath,
                    AppUserModelId = p.AppUserModelId,
                    ExePath = p.ExePath,
                    Arguments = p.Arguments,
                    ProcessName = p.ProcessName,
                    PinnedIndex = p.PinnedIndex,
                    Accent = p.Accent
                });
            }
            return outList;
        }

        private static string ComputeFavoritesSignature(byte[] favBytes, string lnkDir)
        {
            unchecked
            {
                int h = favBytes?.Length ?? 0;
                if (favBytes != null)
                {
                    int step = Math.Max(1, favBytes.Length / 64);
                    for (int i = 0; i < favBytes.Length; i += step)
                        h = h * 31 + favBytes[i];
                }
                try
                {
                    if (Directory.Exists(lnkDir))
                    {
                        foreach (string f in Directory.GetFiles(lnkDir, "*.lnk"))
                            h = h * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(f);
                    }
                }
                catch { }
                return h.ToString();
            }
        }

        private static void ParseTaskbandFavorites(byte[] b, List<TaskbarApp> list, HashSet<string> seenKeys)
        {
            int pos = 0;
            while (pos < b.Length)
            {
                byte tag = b[pos];
                if (tag == 0xFF) break;
                pos++;
                if (pos + 4 > b.Length) break;
                uint len = BitConverter.ToUInt32(b, pos);
                pos += 4;
                if (len == 0 || pos + len > b.Length) break;

                // Tag 0/1 entries wrap valid shell PIDL records
                if (tag <= 1 && TryDecodePidlRecord(b, pos, (int)len, out TaskbarApp item))
                {
                    string keyA = !string.IsNullOrEmpty(item.AppUserModelId) ? "aumid:" + item.AppUserModelId : "";
                    string keyP = !string.IsNullOrEmpty(item.LaunchPath) ? "path:" + item.LaunchPath : "";
                    bool dup = (!string.IsNullOrEmpty(keyA) && seenKeys.Contains(keyA)) ||
                               (!string.IsNullOrEmpty(keyP) && seenKeys.Contains(keyP));
                    if (!dup)
                    {
                        if (!string.IsNullOrEmpty(keyA)) seenKeys.Add(keyA);
                        if (!string.IsNullOrEmpty(keyP)) seenKeys.Add(keyP);
                        if (!string.IsNullOrEmpty(item.ExePath) && string.IsNullOrEmpty(item.Arguments))
                            seenKeys.Add("exe:" + item.ExePath);
                        item.PinnedIndex = list.Count;
                        list.Add(item);
                    }
                }
                pos += (int)len;
            }
        }

        private static bool TryDecodePidlRecord(byte[] bytes, int offset, int len, out TaskbarApp app)
        {
            app = null;
            IntPtr pidl = Marshal.AllocCoTaskMem(len);
            try
            {
                Marshal.Copy(bytes, offset, pidl, len);
                Guid iid = IID_IShellItem;
                if (SHCreateItemFromIDList(pidl, ref iid, out IShellItem si) != 0 || si == null)
                    return false;

                try
                {
                    string disp = GetShellItemName(si, SIGDN_NORMALDISPLAY);
                    string fsPath = GetShellItemName(si, SIGDN_FILESYSPATH);
                    string parsePath = GetShellItemName(si, SIGDN_DESKTOPABSOLUTEPARSING);

                    string aumid = "";
                    string launchPath = "";
                    string exePath = "";
                    string args = "";

                    if (!string.IsNullOrWhiteSpace(fsPath) && File.Exists(fsPath))
                    {
                        launchPath = fsPath;
                        if (fsPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                        {
                            TryReadShortcutDetails(fsPath, out exePath, out args, out aumid);
                        }
                        else if (fsPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            exePath = fsPath;
                        }
                    }

                    // UWP / MSIX / Store / AppsFolder pinned PIDLs have no filesystem path;
                    // SIGDN_DESKTOPABSOLUTEPARSING is their AppUserModelID (e.g. "SpotifyAB...!Spotify").
                    if (string.IsNullOrEmpty(launchPath) && !string.IsNullOrWhiteSpace(parsePath))
                    {
                        aumid = parsePath.Trim();
                    }
                    else if (string.IsNullOrEmpty(aumid) && !string.IsNullOrWhiteSpace(parsePath) &&
                             !Path.IsPathRooted(parsePath) && parsePath.Contains('!'))
                    {
                        aumid = parsePath.Trim();
                    }

                    // Chrome / Edge PWAs pinned via .lnk often wrap --app-id=... with their own AUMID
                    if (string.IsNullOrWhiteSpace(disp) && !string.IsNullOrWhiteSpace(launchPath))
                        disp = Path.GetFileNameWithoutExtension(launchPath);
                    if (string.IsNullOrWhiteSpace(disp) && !string.IsNullOrWhiteSpace(aumid))
                        disp = ExtractFriendlyFromAumid(aumid);
                    if (string.IsNullOrWhiteSpace(disp)) return false;

                    // Skip deleted broken .lnk shortcuts whose target does not exist unless AUMID present
                    if (!string.IsNullOrEmpty(launchPath) && launchPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
                        string.IsNullOrEmpty(exePath) && string.IsNullOrEmpty(aumid))
                    {
                        return false;
                    }

                    string procName = !string.IsNullOrEmpty(exePath)
                        ? Path.GetFileNameWithoutExtension(exePath)
                        : (!string.IsNullOrEmpty(launchPath) && launchPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                            ? "" : "");

                    app = new TaskbarApp
                    {
                        Label = disp.Trim(),
                        LaunchPath = launchPath,
                        AppUserModelId = aumid,
                        ExePath = exePath,
                        Arguments = args,
                        ProcessName = procName,
                        Accent = AccentFor(disp)
                    };
                    return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(si);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.FreeCoTaskMem(pidl);
            }
        }

        private static string GetShellItemName(IShellItem si, uint sigdn)
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (si.GetDisplayName(sigdn, out p) == 0 && p != IntPtr.Zero)
                    return Marshal.PtrToStringUni(p) ?? "";
            }
            catch { }
            finally
            {
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            }
            return "";
        }

        private static string ExtractFriendlyFromAumid(string aumid)
        {
            int under = aumid.IndexOf('_');
            string core = under > 0 ? aumid.Substring(0, under) : aumid;
            int dot = core.LastIndexOf('.');
            return dot >= 0 && dot + 1 < core.Length ? core.Substring(dot + 1) : core;
        }

        private static void TryReadShortcutDetails(string lnkPath, out string exePath, out string args, out string aumid)
        {
            exePath = "";
            args = "";
            aumid = "";
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t != null)
                {
                    dynamic shell = Activator.CreateInstance(t);
                    dynamic sc = null;
                    try
                    {
                        sc = shell.CreateShortcut(lnkPath);
                        string target = (string)sc.TargetPath ?? "";
                        args = (string)sc.Arguments ?? "";
                        if (!string.IsNullOrWhiteSpace(target))
                        {
                            exePath = Environment.ExpandEnvironmentVariables(target.Trim());
                        }
                    }
                    finally
                    {
                        if (sc != null) try { Marshal.ReleaseComObject(sc); } catch { }
                        if (shell != null) try { Marshal.ReleaseComObject(shell); } catch { }
                    }
                }
            }
            catch { }

            try
            {
                Guid iid = IID_IPropertyStore;
                if (SHGetPropertyStoreFromParsingName(lnkPath, IntPtr.Zero, 0, ref iid, out IPropertyStore store) == 0 && store != null)
                {
                    try
                    {
                        aumid = ReadPropertyString(store, ref PKEY_AppUserModel_ID);
                    }
                    finally { Marshal.ReleaseComObject(store); }
                }
            }
            catch { }
        }

        private static string ReadPropertyString(IPropertyStore store, ref PROPERTYKEY key)
        {
            var pv = new PROPVARIANT();
            try
            {
                if (store.GetValue(ref key, out pv) == 0 && pv.vt == 31 /* VT_LPWSTR */ && pv.p1 != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pv.p1) ?? "";
            }
            catch { }
            finally { PropVariantClear(ref pv); }
            return "";
        }

        private static string TryGetWindowAppUserModelId(IntPtr hwnd)
        {
            try
            {
                Guid iid = IID_IPropertyStore;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out IPropertyStore store) == 0 && store != null)
                {
                    try
                    {
                        return ReadPropertyString(store, ref PKEY_AppUserModel_ID);
                    }
                    finally { Marshal.ReleaseComObject(store); }
                }
            }
            catch { }
            return "";
        }

        private static string TryGetProcessExePath(uint pid)
        {
            if (pid == 0) return "";
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (int)pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(512);
                int len = sb.Capacity;
                return QueryFullProcessImageNameW(hProc, 0, sb, ref len) ? sb.ToString(0, len) : "";
            }
            catch { return ""; }
            finally { CloseHandle(hProc); }
        }

        private static string TryGetProcessAumid(uint pid)
        {
            if (pid == 0) return "";
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (int)pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                uint len = 260;
                var sb = new StringBuilder((int)len);
                int rc = GetApplicationUserModelId(hProc, ref len, sb);
                return rc == 0 ? sb.ToString() : "";
            }
            catch { return ""; }
            finally { CloseHandle(hProc); }
        }

        private static (string ExePath, string Aumid) QueryProcessCached(uint pid, bool needAumid)
        {
            if (pid == 0) return ("", "");
            long now = Environment.TickCount64;
            lock (IdentityLock)
            {
                if (PidCache.TryGetValue(pid, out var c) && (now - c.CachedMs) < 30_000 && (!needAumid || !string.IsNullOrEmpty(c.Aumid)))
                    return (c.ExePath, c.Aumid);
            }
            string exe = TryGetProcessExePath(pid);
            string aumid = needAumid ? TryGetProcessAumid(pid) : "";
            lock (IdentityLock)
            {
                if (PidCache.Count > 256)
                {
                    PidCache.Clear();
                }
                if (PidCache.TryGetValue(pid, out var prev) && !string.IsNullOrEmpty(prev.Aumid) && string.IsNullOrEmpty(aumid))
                    aumid = prev.Aumid;
                PidCache[pid] = (exe, aumid, now);
            }
            return (exe, aumid);
        }

        private static void ResolveRealWindowIdentity(IntPtr hwnd, uint hostPid, out uint effectivePid, out string exePath, out string procName, out string aumid)
        {
            long now = Environment.TickCount64;
            lock (IdentityLock)
            {
                if (HwndIdentityCache.TryGetValue(hwnd, out var cached) &&
                    cached.HostPid == hostPid &&
                    (now - cached.CachedMs) < 20_000)
                {
                    effectivePid = cached.EffPid;
                    exePath = cached.ExePath;
                    procName = cached.ProcName;
                    aumid = cached.Aumid;
                    return;
                }
            }

            effectivePid = hostPid;
            (exePath, _) = QueryProcessCached(hostPid, needAumid: false);
            procName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : "";
            aumid = TryGetWindowAppUserModelId(hwnd);

            bool isUwpHost = procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
            if (isUwpHost)
            {
                uint foundChildPid = 0;
                EnumChildWindows(hwnd, (child, _) =>
                {
                    Win32Layered.GetWindowThreadProcessId(child, out uint cpid);
                    if (cpid != 0 && cpid != hostPid)
                    {
                        var cls = new StringBuilder(64);
                        GetClassNameW(child, cls, cls.Capacity);
                        string cname = cls.ToString();
                        if (cname.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                        {
                            foundChildPid = cpid;
                            return false;
                        }
                        if (foundChildPid == 0) foundChildPid = cpid;
                    }
                    return true;
                }, IntPtr.Zero);

                if (foundChildPid != 0)
                {
                    effectivePid = foundChildPid;
                    (string childExe, _) = QueryProcessCached(foundChildPid, needAumid: false);
                    if (!string.IsNullOrEmpty(childExe))
                    {
                        exePath = childExe;
                        procName = Path.GetFileNameWithoutExtension(childExe);
                    }
                }
            }

            if (string.IsNullOrEmpty(aumid) && effectivePid != 0)
            {
                (_, aumid) = QueryProcessCached(effectivePid, needAumid: true);
            }

            lock (IdentityLock)
            {
                if (HwndIdentityCache.Count > 256)
                {
                    var dead = new List<IntPtr>();
                    foreach (var k in HwndIdentityCache.Keys)
                    {
                        if (!Win32Layered.IsWindow(k)) dead.Add(k);
                    }
                    foreach (var d in dead) HwndIdentityCache.Remove(d);
                    if (HwndIdentityCache.Count > 256) HwndIdentityCache.Clear();
                }
                HwndIdentityCache[hwnd] = (hostPid, effectivePid, exePath, procName, aumid, now);
            }
        }

        private static bool MatchesPinned(TaskbarApp pinned, string aumid, string exePath, string procName, string winTitle)
        {
            if (pinned == null) return false;

            bool isPwaOrUwpPin = (!string.IsNullOrEmpty(pinned.AppUserModelId) &&
                                  (pinned.AppUserModelId.Contains('!') ||
                                   pinned.AppUserModelId.Contains("._crx_", StringComparison.OrdinalIgnoreCase))) ||
                                 (!string.IsNullOrEmpty(pinned.Arguments) &&
                                  (pinned.Arguments.Contains("--app-id=", StringComparison.OrdinalIgnoreCase) ||
                                   pinned.Arguments.Contains("--app=", StringComparison.OrdinalIgnoreCase)));

            // 1. AppUserModelID match (UWP/MSIX exact or package-prefix, plus browser profile AUMID e.g. "Chrome" == "Chrome.UserData.Profile1")
            if (!string.IsNullOrEmpty(pinned.AppUserModelId) && !string.IsNullOrEmpty(aumid))
            {
                if (pinned.AppUserModelId.Equals(aumid, StringComparison.OrdinalIgnoreCase))
                    return true;

                int pBang = pinned.AppUserModelId.IndexOf('!');
                int wBang = aumid.IndexOf('!');
                if (pBang > 0 && wBang > 0 &&
                    pinned.AppUserModelId.Substring(0, pBang).Equals(aumid.Substring(0, wBang), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!isPwaOrUwpPin && aumid.StartsWith(pinned.AppUserModelId + ".", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (isPwaOrUwpPin || wBang > 0 || aumid.Contains("._crx_", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            // 2. Executable path match (skip if pinned shortcut is a dedicated PWA --app-id= wrapper)
            if (!isPwaOrUwpPin && !string.IsNullOrEmpty(pinned.ExePath) && !string.IsNullOrEmpty(exePath))
            {
                if (pinned.ExePath.Equals(exePath, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (pinned.ExePath.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase) &&
                    exePath.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // 3. Fallback UWP/Win32 name match (when AUMID/path unavailable)
            string pLabel = pinned.Label ?? "";
            if (!string.IsNullOrEmpty(procName) && !procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                if (pLabel.Equals(procName, StringComparison.OrdinalIgnoreCase)) return true;
                string compact = pLabel.Replace(" ", "");
                if (!string.IsNullOrEmpty(compact) &&
                    (procName.Equals(compact, StringComparison.OrdinalIgnoreCase) ||
                     (compact.Length >= 4 && procName.Contains(compact, StringComparison.OrdinalIgnoreCase))))
                    return true;
            }

            // Last resort title match ONLY when pinned is a UWP host app or no exe mismatch
            if (!string.IsNullOrEmpty(winTitle) && !string.IsNullOrEmpty(pLabel) && pLabel.Length >= 4)
            {
                if (winTitle.Equals(pLabel, StringComparison.OrdinalIgnoreCase) ||
                    (string.IsNullOrEmpty(pinned.ExePath) && winTitle.Contains(pLabel, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }

            return false;
        }

        private static int CountUnreadNotifications(string label, string procName)
        {
            var state = GlobalAppState.Instance;
            int count = 0;
            lock (state.SyncRoot)
            {
                foreach (var n in state.Notifications)
                {
                    if (string.IsNullOrEmpty(n.AppName)) continue;
                    if ((!string.IsNullOrEmpty(label) && n.AppName.Contains(label, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(procName) && n.AppName.Contains(procName, StringComparison.OrdinalIgnoreCase)))
                    {
                        ++count;
                    }
                }
            }
            return count;
        }

        public static void Refresh(bool force = false) => _ = RefreshWithChangeCheck(force);

        private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "RuntimeBroker", "SearchHost", "SearchApp", "StartMenuExperienceHost",
            "ShellExperienceHost", "SystemSettingsBroker", "TextInputHost", "LockApp",
            "backgroundTaskHost", "CrossDeviceResume", "CredentialUIBroker", "smartscreen",
            "WidgetBoard", "Widgets", "ShellHost", "ctfmon", "sihost", "fontdrvhost",
            "WUDFHost", "PickerHost", "UserOOBEBroker", "SecurityHealthSystray", "NVIDIA Overlay"
        };

        private static readonly HashSet<string> ExcludedWindowClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow", "ApplicationManager_DesktopShellWindow",
            "LiveDesktopOverlay", "CEF-OSC-WIDGET"
        };

        public static bool RefreshWithChangeCheck(bool force = false)
        {
            if (!force && Environment.TickCount64 - _lastRefreshMs < 900) return false;
            _lastRefreshMs = Environment.TickCount64;

            var pinnedList = new List<TaskbarApp>(Pinned());
            var nextCached = new List<TaskbarApp>(pinnedList);
            var groups = new Dictionary<string, TaskbarApp>(StringComparer.OrdinalIgnoreCase);
            IntPtr fg = Win32Layered.GetForegroundWindow();

            try
            {
                int ownPid = Environment.ProcessId;
                Win32Layered.EnumWindows((hwnd, _) =>
                {
                    try
                    {
                        if (!Win32Layered.IsWindowVisible(hwnd)) return true;
                        if (WindowsSystemHooks.IsCloaked(hwnd)) return true;
                        if (Win32Layered.GetWindowTextLengthW(hwnd) <= 0) return true;

                        long exStyle = Win32Layered.GetWindowLongPtr(hwnd, -20).ToInt64();
                        bool isAppWindow = (exStyle & 0x00040000L) != 0; // WS_EX_APPWINDOW
                        if ((exStyle & 0x80L) != 0) return true;        // WS_EX_TOOLWINDOW
                        if ((exStyle & 0x08000000L) != 0) return true;  // WS_EX_NOACTIVATE
                        if (!isAppWindow && GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return true;

                        if (!Win32Layered.GetWindowRect(hwnd, out Win32Layered.RECT rc)) return true;
                        int rw = rc.right - rc.left, rh = rc.bottom - rc.top;
                        bool isMinimized = Win32Layered.IsIconic(hwnd);
                        if (!isMinimized && (rw < 24 || rh < 24 || rc.left <= -3000 || rc.top <= -3000)) return true;

                        var clsBuf = new StringBuilder(96);
                        GetClassNameW(hwnd, clsBuf, clsBuf.Capacity);
                        string clsName = clsBuf.ToString();
                        if (ExcludedWindowClasses.Contains(clsName)) return true;

                        Win32Layered.GetWindowThreadProcessId(hwnd, out uint hostPid);
                        if (hostPid == 0 || (int)hostPid == ownPid) return true;

                        var title = new StringBuilder(192);
                        Win32Layered.GetWindowTextW(hwnd, title, title.Capacity);
                        string label = title.ToString();
                        if (string.IsNullOrWhiteSpace(label)) return true;

                        ResolveRealWindowIdentity(hwnd, hostPid, out uint pid, out string exePath, out string procName, out string aumid);

                        if (!string.IsNullOrEmpty(procName) && ExcludedProcessNames.Contains(procName))
                        {
                            // Suppress stray phantom white RuntimeBroker helper boxes on the desktop.
                            if (procName.Equals("RuntimeBroker", StringComparison.OrdinalIgnoreCase) && rw <= 340 && rh <= 160)
                            {
                                try { Win32Layered.ShowWindow(hwnd, 0); } catch { }
                            }
                            return true;
                        }

                        // Group key merges multiple windows of the same app cleanly
                        bool isUwpHost = procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                        if (isUwpHost && string.IsNullOrEmpty(aumid)) return true;
                        string groupKey = !string.IsNullOrEmpty(aumid)
                            ? $"aumid:{aumid}"
                            : (isUwpHost
                                ? $"uwp:{label}"
                                : (!string.IsNullOrEmpty(exePath)
                                    ? $"exe:{exePath}"
                                    : (!string.IsNullOrEmpty(procName) ? $"proc:{procName}" : $"pid:{pid}")));

                        bool isFg = hwnd == fg;

                        // 1. Check pinned apps first so matching windows bind directly to their pinned button
                        TaskbarApp match = pinnedList.Find(p => MatchesPinned(p, aumid, exePath, procName, label));
                        if (match != null)
                        {
                            if (!match.Windows.Contains(hwnd)) match.Windows.Add(hwnd);
                            if (match.Window == IntPtr.Zero || isFg)
                            {
                                match.Window = hwnd;
                                match.ProcessId = pid;
                                if (!string.IsNullOrEmpty(procName)) match.ProcessName = procName;
                                if (string.IsNullOrEmpty(match.ExePath) && !string.IsNullOrEmpty(exePath)) match.ExePath = exePath;
                                if (string.IsNullOrEmpty(match.AppUserModelId) && !string.IsNullOrEmpty(aumid)) match.AppUserModelId = aumid;
                            }
                            if (isFg) match.IsActive = true;
                            return true;
                        }

                        // 2. Existing unpinned running group
                        if (groups.TryGetValue(groupKey, out TaskbarApp existing))
                        {
                            if (!existing.Windows.Contains(hwnd)) existing.Windows.Add(hwnd);
                            if (isFg)
                            {
                                existing.Window = hwnd;
                                existing.ProcessId = pid;
                                existing.IsActive = true;
                            }
                            return true;
                        }

                        // 3. New unpinned running app group
                        string cleanLabel = !string.IsNullOrEmpty(aumid)
                            ? ExtractFriendlyFromAumid(aumid)
                            : (!string.IsNullOrEmpty(procName) && !isUwpHost ? procName : label);
                        if (cleanLabel.Length > 26) cleanLabel = cleanLabel.Substring(0, 26);

                        var entry = new TaskbarApp
                        {
                            Label = string.IsNullOrWhiteSpace(cleanLabel) ? label : cleanLabel,
                            AppUserModelId = aumid,
                            ExePath = exePath,
                            ProcessName = procName,
                            Window = hwnd,
                            ProcessId = pid,
                            IsActive = isFg,
                            PinnedIndex = -1,
                            Accent = AccentFor(label)
                        };
                        entry.Windows.Add(hwnd);
                        groups[groupKey] = entry;
                        nextCached.Add(entry);
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            foreach (TaskbarApp app in nextCached)
            {
                app.UnreadCount = CountUnreadNotifications(app.Label, app.ProcessName);
            }

            // Preserve exact Taskband pinned order first, then unpinned running apps in z-order.
            nextCached.Sort((a, b) =>
            {
                if (a.PinnedIndex >= 0 && b.PinnedIndex >= 0) return a.PinnedIndex.CompareTo(b.PinnedIndex);
                if (a.PinnedIndex >= 0) return -1;
                if (b.PinnedIndex >= 0) return 1;
                return 0;
            });

            string nextFp = BuildFingerprint(nextCached);
            bool changed;
            lock (RefreshLock)
            {
                changed = !string.Equals(_lastFingerprint, nextFp, StringComparison.Ordinal);
                _lastFingerprint = nextFp;
                Cached.Clear();
                Cached.AddRange(nextCached);
            }
            return changed;
        }

        public static List<TaskbarApp> DockItems(int max)
        {
            lock (RefreshLock)
            {
                int count = max > 0 ? Math.Min(max, Cached.Count) : Cached.Count;
                var result = new List<TaskbarApp>(count);
                for (int i = 0; i < count; ++i) result.Add(Cached[i]);
                return result;
            }
        }

        public static List<TaskbarApp> All(int max)
        {
            lock (RefreshLock)
            {
                int count = max > 0 ? Math.Min(max, Cached.Count) : Cached.Count;
                var result = new List<TaskbarApp>(count);
                for (int i = 0; i < count; ++i) result.Add(Cached[i]);
                return result;
            }
        }

        public static void ActivateWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                if (Win32Layered.IsIconic(hwnd))
                    Win32Layered.ShowWindow(hwnd, 9 /* SW_RESTORE */);

                if (Win32Layered.SetForegroundWindow(hwnd)) return;

                // Safe non-blocking fallback without AttachThreadInput (which would freeze our UI thread if target is hung)
                try
                {
                    BringWindowToTop(hwnd);
                    Win32Layered.SetForegroundWindow(hwnd);
                }
                catch { }
            }
            catch { }
        }

        public static bool LaunchApp(TaskbarApp app)
        {
            if (app == null) return false;
            try
            {
                if (!string.IsNullOrWhiteSpace(app.LaunchPath) && File.Exists(app.LaunchPath))
                {
                    Process.Start(new ProcessStartInfo(app.LaunchPath) { UseShellExecute = true });
                    return true;
                }
                if (!string.IsNullOrWhiteSpace(app.AppUserModelId))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.AppUserModelId}") { UseShellExecute = true });
                    return true;
                }
                if (!string.IsNullOrWhiteSpace(app.ExePath) && File.Exists(app.ExePath))
                {
                    Process.Start(new ProcessStartInfo(app.ExePath) { UseShellExecute = true });
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static string ResolveExecutablePath(TaskbarApp app)
        {
            if (app == null) return "";
            if (!string.IsNullOrWhiteSpace(app.ExePath) && File.Exists(app.ExePath))
                return app.ExePath;
            if (!string.IsNullOrWhiteSpace(app.LaunchPath) && File.Exists(app.LaunchPath))
            {
                if (app.LaunchPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return app.LaunchPath;
                if (app.LaunchPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    TryReadShortcutDetails(app.LaunchPath, out string targetExe, out _, out _);
                    if (!string.IsNullOrWhiteSpace(targetExe) && File.Exists(targetExe))
                        return targetExe;
                }
            }
            return "";
        }

        public static bool CanRunAsAdmin(TaskbarApp app)
        {
            string exe = ResolveExecutablePath(app);
            if (string.IsNullOrEmpty(exe)) return false;
            if (exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return false;
            return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        public static bool RunAsAdministrator(TaskbarApp app)
        {
            string exe = ResolveExecutablePath(app);
            if (string.IsNullOrEmpty(exe)) return false;
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                if (!string.IsNullOrWhiteSpace(app.Arguments))
                    psi.Arguments = app.Arguments;
                Process.Start(psi);
                return true;
            }
            catch { return false; }
        }

        public static bool CanOpenFileLocation(TaskbarApp app)
        {
            string exe = ResolveExecutablePath(app);
            if (!string.IsNullOrEmpty(exe)) return true;
            return app != null && !string.IsNullOrWhiteSpace(app.LaunchPath) && File.Exists(app.LaunchPath);
        }

        public static bool OpenFileLocation(TaskbarApp app)
        {
            string target = ResolveExecutablePath(app);
            if (string.IsNullOrEmpty(target) && app != null && !string.IsNullOrWhiteSpace(app.LaunchPath) && File.Exists(app.LaunchPath))
                target = app.LaunchPath;
            if (string.IsNullOrEmpty(target)) return false;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        public static void Activate(TaskbarApp app, bool forceNewInstance = false)
        {
            if (app == null) return;
            try
            {
                if (forceNewInstance || !app.Running)
                {
                    LaunchApp(app);
                    return;
                }

                IntPtr target = app.Window;
                if (app.Windows.Count > 1)
                {
                    IntPtr fg = Win32Layered.GetForegroundWindow();
                    int idx = app.Windows.IndexOf(fg);
                    if (idx >= 0)
                    {
                        target = app.Windows[(idx + 1) % app.Windows.Count];
                        app.Window = target;
                    }
                }
                ActivateWindow(target);
            }
            catch { }
        }

        private static Color AccentFor(string label)
        {
            unchecked
            {
                int hash = 17;
                foreach (char c in label) hash = hash * 31 + char.ToUpperInvariant(c);
                return Palette[Math.Abs(hash) % Palette.Length];
            }
        }
    }
}
