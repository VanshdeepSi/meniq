using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace OpenPixel.UI
{
    // ========================================================================
    // High-DPI application icons for the bottom Liquid Glass taskbar & Start Menu.
    //
    // Supports Win32 shortcuts (.lnk/.exe), UWP / MSIX / Store AppUserModelIDs
    // (shell:AppsFolder\<AUMID> via IShellItemImageFactory + AppxManifest fallback),
    // and live top-level/ApplicationFrameHost windows. Every native HICON and
    // HBITMAP is deterministically destroyed after Normalise(64x64 ARGB).
    // ========================================================================
    public static class AppIcons
    {
        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000;
        private const uint SHGFI_SMALLICON = 0x000000001;
        private const int WM_GETICON = 0x007F;
        private const int ICON_SMALL = 0;
        private const int ICON_BIG = 1;
        private const int ICON_SMALL2 = 2;
        private const int GCLP_HICON = -14;
        private const int GCLP_HICONSM = -34;
        private const int SIIGBF_RESIZETOFIT = 0x00;
        private const int SIIGBF_BIGGERSIZEOK = 0x01;
        private const int SIIGBF_ICONONLY = 0x04;

        private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;
            public int bmWidthBytes;
            public ushort bmPlanes;
            public ushort bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("gdi32.dll")]
        private static extern int GetObjectW(IntPtr hObject, int cbBuffer, out BITMAP lpvObject);

        [DllImport("gdi32.dll")]
        private static extern int GetBitmapBits(IntPtr hbmp, int cbBuffer, byte[] lpvBits);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private const uint SMTO_NORMAL = 0x0000;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
        private static IntPtr SafeGetWindowIcon(IntPtr hwnd, int iconKind)
        {
            IntPtr r = SendMessageTimeoutW(hwnd, WM_GETICON, new IntPtr(iconKind), IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_NORMAL, 40, out IntPtr res);
            return r != IntPtr.Zero ? res : IntPtr.Zero;
        }
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtrW(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        private const int MaxCacheEntries = 160;
        private const long MissRetryMs = 30_000;

        private sealed class LruIconEntry
        {
            public string Key = "";
            public Bitmap Icon;
            public SKImage SkIcon;
            public long CachedMs;
            public LinkedListNode<string> LruNode;
        }

        private static readonly Dictionary<string, LruIconEntry> LruCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> LruOrder = new();
        private static readonly List<(Bitmap Bmp, SKImage Sk, long RetiredMs)> RetiredIcons = new();
        private static readonly HashSet<string> PendingPreloadKeys = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new();

        private static void RetireEntryLocked(LruIconEntry entry, long nowMs)
        {
            if (entry == null) return;
            if (entry.Icon != null || entry.SkIcon != null)
                RetiredIcons.Add((entry.Icon, entry.SkIcon, nowMs));
        }

        private static void DrainRetiredLocked(long nowMs, bool forceAll = false)
        {
            for (int i = RetiredIcons.Count - 1; i >= 0; --i)
            {
                if (forceAll || (nowMs - RetiredIcons[i].RetiredMs) >= 6000)
                {
                    try { RetiredIcons[i].Sk?.Dispose(); } catch { }
                    try { RetiredIcons[i].Bmp?.Dispose(); } catch { }
                    RetiredIcons.RemoveAt(i);
                }
            }
        }

        private static SKImage CreateSkImageFromBitmap(Bitmap bmp)
        {
            if (bmp == null) return null;
            try
            {
                int w = bmp.Width;
                int h = bmp.Height;
                if (w <= 0 || h <= 0) return null;
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                    return SKImage.FromPixelCopy(info, bd.Scan0, bd.Stride);
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
            }
            catch { return null; }
        }

        private static bool TryGetCachedEntryLocked(string key, out LruIconEntry entry)
        {
            entry = null;
            if (string.IsNullOrEmpty(key) || !LruCache.TryGetValue(key, out LruIconEntry found)) return false;
            long now = Environment.TickCount64;
            if (found.Icon == null && (now - found.CachedMs) >= MissRetryMs)
                return false;
            if (found.LruNode != null)
            {
                LruOrder.Remove(found.LruNode);
                LruOrder.AddFirst(found.LruNode);
            }
            entry = found;
            return true;
        }

        private static bool TryGetCachedLocked(string key, out Bitmap bmp)
        {
            bmp = null;
            if (!TryGetCachedEntryLocked(key, out LruIconEntry entry)) return false;
            bmp = entry.Icon;
            return true;
        }

        private static void PutCacheLocked(string key, Bitmap bmp)
        {
            if (string.IsNullOrEmpty(key)) return;
            long now = Environment.TickCount64;
            DrainRetiredLocked(now);
            SKImage sk = bmp != null ? CreateSkImageFromBitmap(bmp) : null;
            if (LruCache.TryGetValue(key, out var existing))
            {
                if (!ReferenceEquals(existing.Icon, bmp))
                {
                    RetireEntryLocked(existing, now);
                    existing.Icon = bmp;
                    existing.SkIcon = sk;
                }
                else if (existing.SkIcon == null && sk != null)
                {
                    existing.SkIcon = sk;
                }
                else
                {
                    sk?.Dispose();
                }
                existing.CachedMs = now;
                if (existing.LruNode != null)
                {
                    LruOrder.Remove(existing.LruNode);
                    LruOrder.AddFirst(existing.LruNode);
                }
                return;
            }

            while (LruCache.Count >= MaxCacheEntries && LruOrder.Last != null)
            {
                string evictKey = LruOrder.Last.Value;
                LruOrder.RemoveLast();
                if (LruCache.TryGetValue(evictKey, out var evicted))
                {
                    LruCache.Remove(evictKey);
                    RetireEntryLocked(evicted, now);
                }
            }

            var node = LruOrder.AddFirst(key);
            LruCache[key] = new LruIconEntry
            {
                Key = key,
                Icon = bmp,
                SkIcon = sk,
                CachedMs = now,
                LruNode = node
            };
        }

        private static void PruneDeadWindowEntriesLocked()
        {
            if (LruCache.Count < 48) return;
            var toRemove = new List<string>();
            foreach (var kv in LruCache)
            {
                if (!kv.Key.StartsWith("win:", StringComparison.Ordinal) &&
                    !kv.Key.StartsWith("uwphwnd:", StringComparison.Ordinal))
                    continue;
                int colon = kv.Key.IndexOf(':');
                if (colon > 0 && long.TryParse(kv.Key.AsSpan(colon + 1), out long rawHwnd))
                {
                    if (!IsWindow(new IntPtr(rawHwnd)))
                        toRemove.Add(kv.Key);
                }
            }
            long now = Environment.TickCount64;
            foreach (string k in toRemove)
            {
                if (LruCache.TryGetValue(k, out var e))
                {
                    if (e.LruNode != null) LruOrder.Remove(e.LruNode);
                    LruCache.Remove(k);
                    RetireEntryLocked(e, now);
                }
            }
        }

        private static string GetPrimaryTaskbarKey(TaskbarApp app)
        {
            if (app == null) return "";
            if (!string.IsNullOrWhiteSpace(app.AppUserModelId))
                return "aumid:" + app.AppUserModelId.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(app.LaunchPath))
                return "sc:" + app.LaunchPath.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(app.ExePath))
                return "sc:" + app.ExePath.Trim().ToLowerInvariant();
            if (app.Window != IntPtr.Zero)
                return "win:" + app.Window.ToInt64();
            return "";
        }

        /// <summary>
        /// Lock-fast UI-thread lookup: returns a cached SKImage in O(1) without ever running
        /// COM, Shell, disk I/O, or cross-process SendMessageW on the UI render thread.
        /// </summary>
        public static SKImage ForTaskbarAppSkiaCached(TaskbarApp app, Action onLoaded = null)
        {
            if (app == null) return null;
            string key = GetPrimaryTaskbarKey(app);
            if (string.IsNullOrEmpty(key)) return null;

            lock (Sync)
            {
                if (TryGetCachedEntryLocked(key, out LruIconEntry hit))
                {
                    if (hit.SkIcon == null && hit.Icon != null) hit.SkIcon = CreateSkImageFromBitmap(hit.Icon);
                    if (hit.SkIcon != null) return hit.SkIcon;
                }
                if (!string.IsNullOrWhiteSpace(app.ExePath) && TryGetCachedEntryLocked("sc:" + app.ExePath.Trim().ToLowerInvariant(), out LruIconEntry exeHit))
                {
                    if (exeHit.SkIcon == null && exeHit.Icon != null) exeHit.SkIcon = CreateSkImageFromBitmap(exeHit.Icon);
                    if (exeHit.SkIcon != null) return exeHit.SkIcon;
                }
                if (app.Window != IntPtr.Zero && TryGetCachedEntryLocked("win:" + app.Window.ToInt64(), out LruIconEntry winHit))
                {
                    if (winHit.SkIcon == null && winHit.Icon != null) winHit.SkIcon = CreateSkImageFromBitmap(winHit.Icon);
                    if (winHit.SkIcon != null) return winHit.SkIcon;
                }
                if (!PendingPreloadKeys.Add(key))
                    return null;
            }

            Task.Run(() =>
            {
                try
                {
                    Bitmap extracted = ForTaskbarApp(app);
                    lock (Sync)
                    {
                        if (extracted != null)
                            PutCacheLocked(key, extracted);
                    }
                    if (extracted != null) onLoaded?.Invoke();
                }
                catch { }
                finally
                {
                    lock (Sync) { PendingPreloadKeys.Remove(key); }
                }
            });
            return null;
        }

        /// <summary>
        /// Lock-fast UI-thread lookup: returns a cached Bitmap in O(1) without ever running
        /// COM, Shell, disk I/O, or cross-process SendMessageW on the UI render thread.
        /// </summary>
        public static Bitmap ForTaskbarAppCached(TaskbarApp app, Action onLoaded = null)
        {
            if (app == null) return null;
            string key = GetPrimaryTaskbarKey(app);
            if (string.IsNullOrEmpty(key)) return null;

            lock (Sync)
            {
                if (TryGetCachedLocked(key, out Bitmap hit))
                    return hit;
                if (!string.IsNullOrWhiteSpace(app.ExePath) && TryGetCachedLocked("sc:" + app.ExePath.Trim().ToLowerInvariant(), out Bitmap exeHit))
                    return exeHit;
                if (app.Window != IntPtr.Zero && TryGetCachedLocked("win:" + app.Window.ToInt64(), out Bitmap winHit))
                    return winHit;
                if (!PendingPreloadKeys.Add(key))
                    return null;
            }

            Task.Run(() =>
            {
                try
                {
                    Bitmap extracted = ForTaskbarApp(app);
                    lock (Sync)
                    {
                        if (extracted != null)
                            PutCacheLocked(key, extracted);
                    }
                    if (extracted != null) onLoaded?.Invoke();
                }
                catch { }
                finally
                {
                    lock (Sync) { PendingPreloadKeys.Remove(key); }
                }
            });
            return null;
        }

        public static void QueuePreload(IReadOnlyList<TaskbarApp> apps, Action onAnyLoaded = null)
        {
            if (apps == null || apps.Count == 0) return;
            var snapshot = new List<TaskbarApp>(apps.Count);
            lock (Sync)
            {
                for (int i = 0; i < apps.Count; ++i)
                {
                    TaskbarApp a = apps[i];
                    if (a == null) continue;
                    string key = GetPrimaryTaskbarKey(a);
                    if (string.IsNullOrEmpty(key)) continue;
                    if (TryGetCachedLocked(key, out _)) continue;
                    if (PendingPreloadKeys.Add(key))
                        snapshot.Add(a);
                }
            }
            if (snapshot.Count == 0) return;

            Task.Run(() =>
            {
                bool anyLoaded = false;
                try
                {
                    foreach (TaskbarApp a in snapshot)
                    {
                        string key = GetPrimaryTaskbarKey(a);
                        try
                        {
                            Bitmap bmp = ForTaskbarApp(a);
                            lock (Sync)
                            {
                                if (bmp != null)
                                {
                                    PutCacheLocked(key, bmp);
                                    anyLoaded = true;
                                }
                            }
                        }
                        catch { }
                        finally
                        {
                            lock (Sync) { PendingPreloadKeys.Remove(key); }
                        }
                    }
                }
                finally
                {
                    if (anyLoaded) onAnyLoaded?.Invoke();
                }
            });
        }

        public static void Shutdown()
        {
            lock (Sync)
            {
                foreach (var kv in LruCache)
                    RetireEntryLocked(kv.Value, 0);
                LruCache.Clear();
                LruOrder.Clear();
                PendingPreloadKeys.Clear();
                DrainRetiredLocked(0, forceAll: true);
            }
        }

        public static Bitmap ForTaskbarApp(TaskbarApp app)
        {
            if (app == null) return null;
            if (!string.IsNullOrWhiteSpace(app.AppUserModelId))
            {
                Bitmap byAumid = ForAumid(app.AppUserModelId, app.ExePath);
                if (byAumid != null) return byAumid;
            }
            if (app.Window != IntPtr.Zero)
            {
                Bitmap live = ForWindow(app.Window);
                if (live != null) return live;
            }
            if (!string.IsNullOrWhiteSpace(app.LaunchPath))
            {
                Bitmap sc = ForShortcut(app.LaunchPath);
                if (sc != null) return sc;
            }
            if (!string.IsNullOrWhiteSpace(app.ExePath))
                return ForShortcut(app.ExePath);
            return null;
        }

        public static Bitmap ForAppsFolderId(string appsFolderId, string fallbackPath = "")
        {
            if (string.IsNullOrWhiteSpace(appsFolderId))
                return string.IsNullOrWhiteSpace(fallbackPath) ? null : ForShortcut(fallbackPath);

            string id = appsFolderId.Trim();
            string cacheKey = "appsf:" + id.ToLowerInvariant();
            lock (Sync)
            {
                if (TryGetCachedLocked(cacheKey, out Bitmap cached)) return cached;
            }

            Bitmap bmp = ExtractViaShellImageFactory("shell:AppsFolder\\" + id, iconOnly: false);
            if (bmp == null && id.Contains('!'))
                bmp = TryExtractAppxLogoFromAumid(id);
            if (bmp == null && File.Exists(id))
                bmp = ExtractFromShell(id);
            if (bmp == null && !string.IsNullOrWhiteSpace(fallbackPath))
                bmp = ExtractFromShell(fallbackPath);

            lock (Sync)
            {
                PutCacheLocked(cacheKey, bmp);
            }
            return bmp;
        }

        public static Bitmap ForAumid(string aumid, string exePath = "")
        {
            if (string.IsNullOrWhiteSpace(aumid)) return null;
            string cacheKey = "aumid:" + aumid.Trim().ToLowerInvariant();
            lock (Sync)
            {
                if (TryGetCachedLocked(cacheKey, out Bitmap cached)) return cached;
            }

            // Try high-DPI shell AppsFolder factory first (resolves Store, MSIX, UWP, PWA plates natively)
            Bitmap bmp = ExtractViaShellImageFactory("shell:AppsFolder\\" + aumid, iconOnly: false);
            if (bmp == null && !string.IsNullOrWhiteSpace(exePath))
            {
                bmp = TryExtractAppxLogo(Path.GetDirectoryName(exePath)) ?? ExtractFromShell(exePath);
            }
            if (bmp == null)
            {
                bmp = TryExtractAppxLogoFromAumid(aumid);
            }

            lock (Sync)
            {
                PutCacheLocked(cacheKey, bmp);
            }
            return bmp;
        }

        public static Bitmap ForShortcut(string shortcutOrExePath)
        {
            if (string.IsNullOrWhiteSpace(shortcutOrExePath)) return null;
            string cacheKey = "sc:" + shortcutOrExePath.Trim().ToLowerInvariant();
            lock (Sync)
            {
                if (TryGetCachedLocked(cacheKey, out Bitmap cached)) return cached;
            }

            Bitmap bitmap = ExtractFromShell(shortcutOrExePath);
            lock (Sync)
            {
                PutCacheLocked(cacheKey, bitmap);
            }
            return bitmap;
        }

        public static Bitmap ForWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return null;
            string key = "win:" + hwnd.ToInt64();
            lock (Sync)
            {
                PruneDeadWindowEntriesLocked();
                if (TryGetCachedLocked(key, out Bitmap cached)) return cached;
            }

            Bitmap result = null;
            try
            {
                IntPtr icon = SafeGetWindowIcon(hwnd, ICON_BIG);
                if (icon == IntPtr.Zero) icon = GetClassLongPtrW(hwnd, GCLP_HICON);
                if (icon == IntPtr.Zero) icon = SafeGetWindowIcon(hwnd, ICON_SMALL2);
                if (icon == IntPtr.Zero) icon = SafeGetWindowIcon(hwnd, ICON_SMALL);
                if (icon == IntPtr.Zero) icon = GetClassLongPtrW(hwnd, GCLP_HICONSM);
                if (icon != IntPtr.Zero)
                {
                    using Icon managed = Icon.FromHandle(icon);
                    using Bitmap raw = managed.ToBitmap();
                    result = Normalise(raw);
                }
                else
                {
                    result = TryExtractUwpWindowIcon(hwnd);
                }
            }
            catch { }
            lock (Sync)
            {
                PutCacheLocked(key, result);
            }
            return result;
        }

        private static Bitmap TryExtractUwpWindowIcon(IntPtr hwnd)
        {
            string key = "uwphwnd:" + hwnd.ToInt64();
            lock (Sync)
            {
                if (TryGetCachedLocked(key, out Bitmap cached)) return cached;
            }

            try
            {
                GetWindowThreadProcessId(hwnd, out uint hostPid);
                uint targetPid = hostPid;

                EnumChildWindows(hwnd, (child, _) =>
                {
                    var cls = new StringBuilder(64);
                    GetClassNameW(child, cls, cls.Capacity);
                    if (cls.ToString().Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                    {
                        GetWindowThreadProcessId(child, out uint cpid);
                        if (cpid != 0 && cpid != hostPid)
                        {
                            targetPid = cpid;
                            return false;
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                string exePath = QueryProcessPathFast(targetPid);
                Bitmap bmp = null;
                if (!string.IsNullOrEmpty(exePath))
                {
                    bmp = TryExtractAppxLogo(Path.GetDirectoryName(exePath)) ?? ExtractFromShell(exePath);
                }

                if (bmp != null)
                {
                    lock (Sync) { PutCacheLocked(key, bmp); }
                }
                return bmp;
            }
            catch { return null; }
        }

        private static string QueryProcessPathFast(uint pid)
        {
            if (pid == 0) return "";
            IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (int)pid);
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

        private static Bitmap TryExtractAppxLogoFromAumid(string aumid)
        {
            try
            {
                int bang = aumid.IndexOf('!');
                string pfn = bang > 0 ? aumid.Substring(0, bang) : aumid;
                int under = pfn.IndexOf('_');
                string pkgPrefix = under > 0 ? pfn.Substring(0, under) : pfn;
                string winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                if (!Directory.Exists(winApps)) return null;
                foreach (string dir in Directory.EnumerateDirectories(winApps, pkgPrefix + "*"))
                {
                    Bitmap logo = TryExtractAppxLogo(dir);
                    if (logo != null) return logo;
                }
            }
            catch { }
            return null;
        }

        private static Bitmap TryExtractAppxLogo(string appDir)
        {
            if (string.IsNullOrEmpty(appDir) || !Directory.Exists(appDir)) return null;
            try
            {
                string manifest = Path.Combine(appDir, "AppxManifest.xml");
                if (!File.Exists(manifest)) return null;
                string xml = File.ReadAllText(manifest);
                var m = System.Text.RegularExpressions.Regex.Match(xml, @"(?:Square44x44Logo|Square150x150Logo|Logo)\s*=\s*""([^""]+)""");
                if (!m.Success) return null;
                string rel = m.Groups[1].Value.Replace('/', '\\');
                string basePath = Path.Combine(appDir, rel);
                string dir = Path.GetDirectoryName(basePath);
                string stem = Path.GetFileNameWithoutExtension(basePath);
                string ext = Path.GetExtension(basePath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

                string best = File.Exists(basePath) ? basePath : null;
                foreach (string f in Directory.EnumerateFiles(dir, stem + "*" + ext))
                {
                    string name = Path.GetFileName(f);
                    if (name.Contains("contrast-black", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("altform-unplated", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("targetsize-48", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("scale-200", StringComparison.OrdinalIgnoreCase))
                    {
                        best = f;
                        break;
                    }
                    if (best == null) best = f;
                }
                if (string.IsNullOrEmpty(best) || !File.Exists(best)) return null;
                using var img = Image.FromFile(best);
                using var raw = new Bitmap(img);
                return Normalise(raw);
            }
            catch { return null; }
        }

        public static Bitmap ForPinnedShortcut(string shortcutPath, IntPtr runningWindow)
        {
            if (runningWindow != IntPtr.Zero)
            {
                Bitmap live = ForWindow(runningWindow);
                if (live != null) return live;
            }
            return ForShortcut(shortcutPath);
        }

        private static readonly Dictionary<string, string[]> AppNameAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Claude Code"] = new[] { "claude", "claude-code" },
            ["Claude"] = new[] { "claude" },
            ["Codex"] = new[] { "codex", "openai-codex" },
            ["Free Buff"] = new[] { "freebuff", "free-buff", "buff" },
            ["Freebuff"] = new[] { "freebuff", "free-buff", "buff" },
            ["Antigravity"] = new[] { "antigravity" },
            ["Hermes"] = new[] { "hermes" }
        };

        private static readonly Dictionary<string, (Bitmap Icon, long CheckedMs)> AppNameCache = new(StringComparer.OrdinalIgnoreCase);
        private const long AppNameMissRetryMs = 15000;

        public static Bitmap ForAppName(string appName, int processId = 0)
        {
            if (processId > 0)
            {
                Bitmap byPid = ForProcessId((uint)processId);
                if (byPid != null) return byPid;
            }

            if (string.IsNullOrWhiteSpace(appName)) return null;
            string key = appName.Trim();
            long now = Environment.TickCount64;

            lock (Sync)
            {
                if (AppNameCache.TryGetValue(key, out var cached))
                {
                    if (cached.Icon != null) return cached.Icon;
                    if (now - cached.CheckedMs < AppNameMissRetryMs) return null;
                }
            }

            Bitmap found = null;
            string[] candidates = AppNameAliases.TryGetValue(key, out string[] mapped)
                ? mapped
                : new[] { key, key.Replace(" ", ""), key.Replace(" ", "-") };

            foreach (string cand in candidates)
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(cand))
                    {
                        using (p)
                        {
                            if (found == null)
                            {
                                string path = null;
                                try { path = p.MainModule?.FileName; } catch { }
                                if (!string.IsNullOrEmpty(path)) found = ForShortcut(path);
                            }
                        }
                    }
                    if (found != null) break;
                }
                catch { }
            }

            if (found == null)
            {
                foreach (var app in TaskbarApps.All(24))
                {
                    if (app.Label.Contains(key, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(app.ProcessName) && app.ProcessName.Contains(key, StringComparison.OrdinalIgnoreCase)))
                    {
                        found = ForTaskbarApp(app);
                        if (found != null) break;
                    }
                }
            }

            if (found == null)
            {
                string[] menuDirs =
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
                };
                foreach (string dir in menuDirs)
                {
                    if (!Directory.Exists(dir)) continue;
                    try
                    {
                        foreach (string cand in candidates)
                        {
                            foreach (string lnk in Directory.EnumerateFiles(dir, $"*{cand}*.lnk", SearchOption.AllDirectories))
                            {
                                found = ForShortcut(lnk);
                                if (found != null) break;
                            }
                            if (found != null) break;
                        }
                    }
                    catch { }
                    if (found != null) break;
                }
            }

            if (found == null)
            {
                string localApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
                if (Directory.Exists(localApps))
                {
                    try
                    {
                        foreach (string cand in candidates)
                        {
                            string sub = Path.Combine(localApps, cand);
                            if (Directory.Exists(sub))
                            {
                                foreach (string exe in Directory.EnumerateFiles(sub, "*.exe", SearchOption.TopDirectoryOnly))
                                {
                                    found = ForShortcut(exe);
                                    if (found != null) break;
                                }
                            }
                            if (found != null) break;
                        }
                    }
                    catch { }
                }
            }

            lock (Sync)
            {
                AppNameCache[key] = (found, now);
            }
            return found;
        }

        public static Bitmap ForProcessId(uint pid)
        {
            if (pid == 0) return null;
            string path = QueryProcessPathFast(pid);
            return string.IsNullOrEmpty(path) ? null : ForShortcut(path);
        }

        private static string ResolveShortcutTargetForIcon(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                return path;
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return path;
                dynamic shell = Activator.CreateInstance(t);
                dynamic sc = null;
                try
                {
                    sc = shell.CreateShortcut(path);
                    string target = (string)sc.TargetPath;
                    if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
                        return target;
                    string iconLoc = (string)sc.IconLocation;
                    if (!string.IsNullOrWhiteSpace(iconLoc))
                    {
                        int comma = iconLoc.LastIndexOf(',');
                        string iconFile = comma > 0 ? iconLoc.Substring(0, comma).Trim() : iconLoc.Trim();
                        if (!string.IsNullOrWhiteSpace(iconFile) && File.Exists(iconFile))
                            return iconFile;
                    }
                }
                finally
                {
                    if (sc != null) try { Marshal.ReleaseComObject(sc); } catch { }
                    if (shell != null) try { Marshal.ReleaseComObject(shell); } catch { }
                }
            }
            catch { }
            return path;
        }

        private static Bitmap ExtractViaShellImageFactory(string parsingName, bool iconOnly)
        {
            if (string.IsNullOrWhiteSpace(parsingName)) return null;
            IShellItemImageFactory factory = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                Guid iid = IID_IShellItemImageFactory;
                if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out factory) != 0 || factory == null)
                    return null;

                int flags = SIIGBF_BIGGERSIZEOK | SIIGBF_RESIZETOFIT | (iconOnly ? SIIGBF_ICONONLY : 0);
                int hr = factory.GetImage(new SIZE { cx = 64, cy = 64 }, flags, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero)
                {
                    hr = factory.GetImage(new SIZE { cx = 48, cy = 48 }, SIIGBF_BIGGERSIZEOK, out hbm);
                }
                if (hr != 0 || hbm == IntPtr.Zero) return null;

                return BitmapFrom32bppHBitmap(hbm);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }

        private static Bitmap BitmapFrom32bppHBitmap(IntPtr hbm)
        {
            if (GetObjectW(hbm, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
                return null;

            if (bm.bmBitsPixel == 32)
            {
                int w = bm.bmWidth;
                int h = Math.Abs(bm.bmHeight);
                int stride = bm.bmWidthBytes > 0 ? bm.bmWidthBytes : w * 4;
                byte[] pixels = new byte[stride * h];
                if (GetBitmapBits(hbm, pixels.Length, pixels) > 0)
                {
                    bool anyAlpha = false;
                    for (int y = 0; y < h && !anyAlpha; ++y)
                    {
                        int rowStart = y * stride;
                        for (int x = 0; x < w; ++x)
                        {
                            if (pixels[rowStart + x * 4 + 3] != 0)
                            {
                                anyAlpha = true;
                                break;
                            }
                        }
                    }

                    using var tmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    BitmapData bd = tmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        byte[] dst = new byte[Math.Abs(bd.Stride) * h];
                        for (int y = 0; y < h; ++y)
                        {
                            int srcRow = y * stride;
                            int dstRow = y * Math.Abs(bd.Stride);
                            Buffer.BlockCopy(pixels, srcRow, dst, dstRow, Math.Min(stride, w * 4));
                            if (!anyAlpha)
                            {
                                // 32bpp DIB without alpha channel (e.g., GDI-drawn plate): treat RGB as opaque
                                for (int x = 0; x < w; ++x)
                                    dst[dstRow + x * 4 + 3] = 255;
                            }
                        }
                        Marshal.Copy(dst, 0, bd.Scan0, dst.Length);
                    }
                    finally
                    {
                        tmp.UnlockBits(bd);
                    }
                    return Normalise(tmp);
                }
            }

            using var raw = Image.FromHbitmap(hbm);
            return Normalise(raw);
        }

        private static Bitmap ExtractFromShell(string path)
        {
            try
            {
                // Resolve .lnk shortcuts to target .exe (unless custom icon badge or non-exe)
                string resolved = ResolveShortcutTargetForIcon(path);
                if (resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    Bitmap appx = TryExtractAppxLogo(Path.GetDirectoryName(resolved));
                    if (appx != null) return appx;
                }

                // Prefer IShellItemImageFactory 64x64 high-DPI icon first (preserve custom .lnk icons if target == path)
                Bitmap hiDpi = ExtractViaShellImageFactory(resolved, iconOnly: true)
                            ?? ExtractViaShellImageFactory(path, iconOnly: false);
                if (hiDpi != null) return hiDpi;

                var info = new SHFILEINFO();
                uint flags = SHGFI_ICON | SHGFI_LARGEICON;
                IntPtr result = SHGetFileInfoW(resolved, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
                if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
                {
                    flags = SHGFI_ICON | SHGFI_SMALLICON;
                    result = SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
                }
                if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

                try
                {
                    using Icon icon = Icon.FromHandle(info.hIcon);
                    using Bitmap raw = icon.ToBitmap();
                    return Normalise(raw);
                }
                finally
                {
                    DestroyIcon(info.hIcon);
                }
            }
            catch
            {
                return null;
            }
        }

        // Crisp 64x64 ARGB for sharp rendering across 100/125/150% DPI & macOS dock magnification.
        private static Bitmap Normalise(Bitmap source)
        {
            const int size = 64;
            var target = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(target))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, size, size));
            }
            return target;
        }
    }
}
