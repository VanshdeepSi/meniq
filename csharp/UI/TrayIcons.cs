using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using OpenPixel.Core;

namespace OpenPixel.UI
{
    public sealed class TrayEntry
    {
        public Bitmap Icon;
        public string Tooltip = "";
        public IntPtr Hwnd = IntPtr.Zero;
        public uint Id;
        public uint CallbackMessage;
        public uint Version;
        public bool Hidden;
    }

    // ========================================================================
    // Real notification-area icons.
    //
    // 1. On Windows 10 / classic Explorer, reads ToolbarWindow32 under TrayNotifyWnd.
    // 2. On Windows 11 (where Explorer replaced ToolbarWindow32 with XAML SystemTray),
    //    runs a non-elevated hidden Shell_TrayWnd WM_COPYDATA listener on a background
    //    thread that captures Shell_NotifyIcon registrations while forwarding every
    //    WM_COPYDATA unchanged to Explorer's real Shell_TrayWnd.
    // ========================================================================
    public static class TrayIcons
    {
        private const int TB_BUTTONCOUNT = 0x0418;
        private const int TB_GETBUTTON = 0x0417;
        private const int TB_GETIMAGELIST = 0x0431;
        private const int TBSTATE_HIDDEN = 0x08;
        private const int BTNS_SEP = 0x01;
        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint PROCESS_VM_WRITE = 0x0020;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint ILD_TRANSPARENT = 0x0001;

        private const int WM_DESTROY = 0x0002;
        private const int WM_COPYDATA = 0x004A;
        private const int WM_USER = 0x0400;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_CONTEXTMENU = 0x007B;
        private const int NIN_SELECT = 0x0400;

        private const uint SHELLTRAY_SIGNATURE = 0x34753423;
        private const uint NIM_ADD = 0;
        private const uint NIM_MODIFY = 1;
        private const uint NIM_DELETE = 2;
        private const uint NIM_SETVERSION = 4;

        private const uint NIF_MESSAGE = 0x01;
        private const uint NIF_ICON = 0x02;
        private const uint NIF_TIP = 0x04;
        private const uint NIF_STATE = 0x08;
        private const uint NIS_HIDDEN = 0x01;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct TBBUTTON
        {
            public int iBitmap;
            public int idCommand;
            public byte fsState;
            public byte fsStyle;
            public byte bReserved0;
            public byte bReserved1;
            public IntPtr dwData;
            public IntPtr iString;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SendNotifyMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int dwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string lpString);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
        [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
        [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandleW(string moduleName);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint type);
        [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, out TBBUTTON buffer, UIntPtr size, out UIntPtr read);
        [DllImport("comctl32.dll")] private static extern IntPtr ImageList_GetIcon(IntPtr himl, int index, uint flags);

        private sealed class CapturedIcon
        {
            public IntPtr Hwnd;
            public uint Id;
            public uint CallbackMessage;
            public uint Version;
            public string Tooltip = "";
            public bool Hidden;
            public Bitmap Icon;
        }

        private static readonly object Sync = new();
        private static TrayEntry[] _cached = Array.Empty<TrayEntry>();
        private static readonly List<(Bitmap Bmp, long RetiredMs)> RetiredIcons = new();
        private static long _lastScanMs;
        private static int _scanning;
        private static long _win11Generation = 1;
        private static long _builtWin11Generation = 0;

        // Windows 11 Shell_TrayWnd WM_COPYDATA listener state
        private static readonly Dictionary<(IntPtr Hwnd, uint Id), CapturedIcon> Win11Icons = new();
        private static Thread _listenerThread;
        private static IntPtr _listenerHwnd = IntPtr.Zero;
        private static IntPtr _realShellTrayHwnd = IntPtr.Zero;
        private static WndProcDelegate _wndProcKeepAlive;
        private static volatile bool _listenerStarted;
        private static volatile bool _shuttingDown;

        private static void RetireBitmapLocked(Bitmap bmp, long nowMs)
        {
            if (bmp != null) RetiredIcons.Add((bmp, nowMs));
        }

        private static void DrainRetiredBitmapsLocked(long nowMs, bool forceAll = false)
        {
            for (int i = RetiredIcons.Count - 1; i >= 0; --i)
            {
                if (forceAll || (nowMs - RetiredIcons[i].RetiredMs) >= 6000)
                {
                    try { RetiredIcons[i].Bmp?.Dispose(); } catch { }
                    RetiredIcons.RemoveAt(i);
                }
            }
        }

        public static IReadOnlyList<Bitmap> Snapshot()
        {
            var entries = SnapshotEntries();
            var list = new List<Bitmap>(entries.Count);
            foreach (var e in entries)
            {
                if (e.Icon != null) list.Add(e.Icon);
            }
            return list;
        }

        public static IReadOnlyList<TrayEntry> SnapshotEntries()
        {
            long now = Environment.TickCount64;
            lock (Sync)
            {
                DrainRetiredBitmapsLocked(now);
                bool stale = (now - _lastScanMs > 3000) || (_builtWin11Generation != _win11Generation);
                if (stale && Interlocked.CompareExchange(ref _scanning, 1, 0) == 0)
                {
                    _lastScanMs = now;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            List<TrayEntry> fresh = ReadClassicToolbar();
                            bool isWin11 = false;
                            long targetGen = 0;
                            if (fresh.Count == 0 && !_shuttingDown)
                            {
                                EnsureWin11ListenerStarted();
                                lock (Sync)
                                {
                                    targetGen = _win11Generation;
                                    if (_builtWin11Generation == targetGen && _cached.Length > 0)
                                        return;
                                }
                                fresh = BuildWin11Snapshot(out targetGen);
                                isWin11 = true;
                            }
                            TrayEntry[] nextArr = fresh.Count == 0 ? Array.Empty<TrayEntry>() : fresh.ToArray();
                            long doneMs = Environment.TickCount64;
                            lock (Sync)
                            {
                                foreach (var old in _cached)
                                    RetireBitmapLocked(old.Icon, doneMs);
                                _cached = nextArr;
                                if (isWin11) _builtWin11Generation = targetGen;
                                DrainRetiredBitmapsLocked(doneMs);
                            }
                        }
                        catch { }
                        finally { Interlocked.Exchange(ref _scanning, 0); }
                    });
                }
                return _cached;
            }
        }

        public static IReadOnlyList<TrayEntry> GetLiveSnapshotImmediate()
        {
            if (_shuttingDown) return Array.Empty<TrayEntry>();
            EnsureWin11ListenerStarted();
            var classic = ReadClassicToolbar();
            if (classic.Count > 0) return classic;
            var fresh = BuildWin11Snapshot(out long targetGen);
            TrayEntry[] arr = fresh.Count == 0 ? Array.Empty<TrayEntry>() : fresh.ToArray();
            long now = Environment.TickCount64;
            lock (Sync)
            {
                foreach (var old in _cached)
                    RetireBitmapLocked(old.Icon, now);
                _cached = arr;
                _builtWin11Generation = targetGen;
                DrainRetiredBitmapsLocked(now);
            }
            return arr;
        }

        public static void InvokeClick(TrayEntry entry, bool rightClick, int screenX, int screenY)
        {
            if (entry == null || entry.Hwnd == IntPtr.Zero || entry.CallbackMessage < WM_USER) return;
            if (!IsWindow(entry.Hwnd)) return;
            try
            {
                GetWindowThreadProcessId(entry.Hwnd, out uint targetPid);
                AllowSetForegroundWindow(targetPid != 0 ? (int)targetPid : -1);
                SetForegroundWindow(entry.Hwnd);
                if (entry.Version >= 4)
                {
                    IntPtr wParam = unchecked((IntPtr)(((screenY & 0xFFFF) << 16) | (screenX & 0xFFFF)));
                    if (rightClick)
                    {
                        IntPtr lpDown = unchecked((IntPtr)(((uint)entry.Id << 16) | WM_RBUTTONDOWN));
                        IntPtr lpUp = unchecked((IntPtr)(((uint)entry.Id << 16) | WM_RBUTTONUP));
                        IntPtr lpCtx = unchecked((IntPtr)(((uint)entry.Id << 16) | WM_CONTEXTMENU));
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wParam, lpDown);
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wParam, lpUp);
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wParam, lpCtx);
                    }
                    else
                    {
                        IntPtr lpDown = unchecked((IntPtr)(((uint)entry.Id << 16) | WM_LBUTTONDOWN));
                        IntPtr lpUp = unchecked((IntPtr)(((uint)entry.Id << 16) | WM_LBUTTONUP));
                        IntPtr lpSel = unchecked((IntPtr)(((uint)entry.Id << 16) | NIN_SELECT));
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wParam, lpDown);
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wParam, lpUp);
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wParam, lpSel);
                    }
                }
                else
                {
                    IntPtr wp = new IntPtr(entry.Id);
                    if (rightClick)
                    {
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wp, new IntPtr(WM_RBUTTONDOWN));
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wp, new IntPtr(WM_RBUTTONUP));
                    }
                    else
                    {
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wp, new IntPtr(WM_LBUTTONDOWN));
                        PostMessageW(entry.Hwnd, entry.CallbackMessage, wp, new IntPtr(WM_LBUTTONUP));
                    }
                }
            }
            catch { }
        }

        public static void Shutdown()
        {
            _shuttingDown = true;
            IntPtr hwnd = _listenerHwnd;
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    SetWindowPos(hwnd, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    PostMessageW(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                }
                catch { }
            }
            lock (Sync)
            {
                foreach (var kv in Win11Icons)
                {
                    try { kv.Value.Icon?.Dispose(); } catch { }
                }
                Win11Icons.Clear();
                foreach (var old in _cached)
                {
                    try { old.Icon?.Dispose(); } catch { }
                }
                _cached = Array.Empty<TrayEntry>();
                DrainRetiredBitmapsLocked(Environment.TickCount64, forceAll: true);
            }
        }

        private static bool IsProcessElevated()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(id);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static void EnsureWin11ListenerStarted()
        {
            if (_listenerStarted || _shuttingDown) return;
            if (IsProcessElevated()) return; // UIPI would block non-elevated apps from sending WM_COPYDATA
            lock (Sync)
            {
                if (_listenerStarted || _shuttingDown) return;
                _listenerStarted = true;
                _listenerThread = new Thread(RunWin11ListenerLoop)
                {
                    IsBackground = true,
                    Name = "OpenPixel.TrayListener"
                };
                _listenerThread.Start();
            }
        }

        private static void RunWin11ListenerLoop()
        {
            try
            {
                // Capture Explorer's real Shell_TrayWnd BEFORE creating our listener window
                _realShellTrayHwnd = FindWindowW("Shell_TrayWnd", null);
                if (_realShellTrayHwnd == IntPtr.Zero) return;

                _wndProcKeepAlive = ListenerWndProc;
                IntPtr hInst = GetModuleHandleW(null);
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = _wndProcKeepAlive,
                    hInstance = hInst,
                    lpszClassName = "Shell_TrayWnd"
                };
                RegisterClassExW(ref wc);

                _listenerHwnd = CreateWindowExW(
                    0x00000088 /* WS_EX_TOOLWINDOW | WS_EX_TOPMOST */,
                    "Shell_TrayWnd",
                    "OpenPixelTrayProxy",
                    0x80000000 /* WS_POPUP */,
                    0, 0, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

                if (_listenerHwnd == IntPtr.Zero) return;

                // Temporarily place our Shell_TrayWnd proxy topmost for 900ms while notifying
                // non-shell tray apps (never Explorer/ShellHost) with TaskbarCreated so they
                // register their icons, then demote behind Explorer's real Shell_TrayWnd so
                // Alt+Tab, Start, and Desktop right-click always resolve to Explorer!
                SetWindowPos(_listenerHwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                SetTimer(_listenerHwnd, new UIntPtr(1), 900, IntPtr.Zero);

                uint taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
                if (taskbarCreatedMsg != 0)
                {
                    int selfPid = Environment.ProcessId;
                    var shellPids = new HashSet<uint>();
                    foreach (string sname in new[] { "explorer", "ShellHost", "StartMenuExperienceHost", "SearchHost", "ShellExperienceHost", "TextInputHost", "SystemSettings", "RuntimeBroker", "ApplicationFrameHost", "dwm" })
                    {
                        try
                        {
                            foreach (var sp in System.Diagnostics.Process.GetProcessesByName(sname))
                            {
                                shellPids.Add((uint)sp.Id);
                                sp.Dispose();
                            }
                        }
                        catch { }
                    }
                    EnumWindows((w, _) =>
                    {
                        if (w == _listenerHwnd || w == _realShellTrayHwnd) return true;
                        GetWindowThreadProcessId(w, out uint wpid);
                        if (wpid == 0 || (int)wpid == selfPid || shellPids.Contains(wpid)) return true;
                        SendNotifyMessageW(w, taskbarCreatedMsg, IntPtr.Zero, IntPtr.Zero);
                        return true;
                    }, IntPtr.Zero);
                }

                while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == 0x0113 /* WM_TIMER */ && msg.wParam == new IntPtr(1) && msg.hwnd == _listenerHwnd)
                    {
                        KillTimer(_listenerHwnd, new UIntPtr(1));
                        SetWindowPos(_listenerHwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                        SetWindowPos(_listenerHwnd, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                        continue;
                    }
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }
            catch { }
            finally
            {
                IntPtr h = _listenerHwnd;
                _listenerHwnd = IntPtr.Zero;
                if (h != IntPtr.Zero)
                {
                    try { DestroyWindow(h); } catch { }
                }
            }
        }

        private static IntPtr ListenerWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_COPYDATA && lParam != IntPtr.Zero)
            {
                try
                {
                    var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                    if (cds.dwData.ToInt64() == 1 && cds.lpData != IntPtr.Zero && cds.cbData >= 36)
                    {
                        ParseShellTrayData(cds.lpData, cds.cbData);
                    }
                }
                catch { }

                // Always forward unchanged to Explorer's real Shell_TrayWnd
                IntPtr real = _realShellTrayHwnd;
                if (real != IntPtr.Zero && real != hWnd && IsWindow(real))
                {
                    SendMessageTimeoutW(real, WM_COPYDATA, wParam, lParam, SMTO_ABORTIFHUNG, 500, out IntPtr fwdResult);
                    return fwdResult;
                }
                return new IntPtr(1);
            }
            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return IntPtr.Zero;
            }
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        private static void ParseShellTrayData(IntPtr ptr, int cbData)
        {
            uint sig = unchecked((uint)Marshal.ReadInt32(ptr, 0));
            if (sig != SHELLTRAY_SIGNATURE) return;

            uint dwMessage = unchecked((uint)Marshal.ReadInt32(ptr, 4));
            // NOTIFYICONDATAW32 starts at offset 8
            uint nidHwnd32 = unchecked((uint)Marshal.ReadInt32(ptr, 12));
            uint uID = unchecked((uint)Marshal.ReadInt32(ptr, 16));
            uint uFlags = unchecked((uint)Marshal.ReadInt32(ptr, 20));
            uint uCallback = unchecked((uint)Marshal.ReadInt32(ptr, 24));
            uint hIcon32 = unchecked((uint)Marshal.ReadInt32(ptr, 28));

            IntPtr targetHwnd = new IntPtr(unchecked((int)nidHwnd32));
            if (targetHwnd == IntPtr.Zero) return;

            // Ignore our own process's tray icon
            GetWindowThreadProcessId(targetHwnd, out uint ownerPid);
            if ((int)ownerPid == Environment.ProcessId) return;

            var key = (targetHwnd, uID);

            if (dwMessage == NIM_DELETE)
            {
                lock (Sync)
                {
                    if (Win11Icons.TryGetValue(key, out var existing))
                    {
                        RetireBitmapLocked(existing.Icon, Environment.TickCount64);
                        Win11Icons.Remove(key);
                        ++_win11Generation;
                    }
                }
                return;
            }

            if (dwMessage != NIM_ADD && dwMessage != NIM_MODIFY && dwMessage != NIM_SETVERSION) return;

            string tip = null;
            if ((uFlags & NIF_TIP) != 0 && cbData >= 32 + 2)
            {
                int maxChars = Math.Min(128, (cbData - 32) / 2);
                tip = ReadNullTerminatedUnicode(IntPtr.Add(ptr, 32), maxChars);
            }

            Bitmap bmp = null;
            if ((uFlags & NIF_ICON) != 0 && hIcon32 != 0)
            {
                try
                {
                    IntPtr hIcon = new IntPtr(unchecked((int)hIcon32));
                    using Icon managed = Icon.FromHandle(hIcon);
                    using Bitmap raw = managed.ToBitmap();
                    bmp = Normalise(raw);
                }
                catch { bmp = null; }
            }

            lock (Sync)
            {
                if (!Win11Icons.TryGetValue(key, out var item))
                {
                    if (dwMessage == NIM_SETVERSION) return;
                    item = new CapturedIcon { Hwnd = targetHwnd, Id = uID };
                    Win11Icons[key] = item;
                }

                if ((uFlags & NIF_MESSAGE) != 0 && uCallback >= WM_USER)
                    item.CallbackMessage = uCallback;

                if (tip != null)
                    item.Tooltip = tip;

                if (bmp == null && item.Icon == null && ownerPid != 0)
                {
                    try { bmp = AppIcons.ForProcessId(ownerPid); } catch { }
                }
                if (bmp != null)
                {
                    RetireBitmapLocked(item.Icon, Environment.TickCount64);
                    item.Icon = bmp;
                }

                if ((uFlags & NIF_STATE) != 0 && cbData >= 296)
                {
                    uint dwState = unchecked((uint)Marshal.ReadInt32(ptr, 288));
                    uint dwStateMask = unchecked((uint)Marshal.ReadInt32(ptr, 292));
                    if ((dwStateMask & NIS_HIDDEN) != 0)
                        item.Hidden = (dwState & NIS_HIDDEN) != 0;
                }

                if (dwMessage == NIM_SETVERSION && cbData >= 812)
                {
                    item.Version = unchecked((uint)Marshal.ReadInt32(ptr, 808));
                }
                ++_win11Generation;
            }
        }

        private static string ReadNullTerminatedUnicode(IntPtr ptr, int maxChars)
        {
            var chars = new char[maxChars];
            int len = 0;
            for (int i = 0; i < maxChars; ++i)
            {
                char c = (char)Marshal.ReadInt16(ptr, i * 2);
                if (c == '\0') break;
                chars[len++] = c;
            }
            return new string(chars, 0, len).Trim();
        }

        private static List<TrayEntry> BuildWin11Snapshot(out long generation)
        {
            var result = new List<TrayEntry>();
            var deadKeys = new List<(IntPtr, uint)>();
            long now = Environment.TickCount64;
            lock (Sync)
            {
                foreach (var kv in Win11Icons)
                {
                    if (!IsWindow(kv.Key.Hwnd))
                    {
                        deadKeys.Add(kv.Key);
                        continue;
                    }
                    var item = kv.Value;
                    if (item.Icon == null) continue;
                    try
                    {
                        result.Add(new TrayEntry
                        {
                            Icon = (Bitmap)item.Icon.Clone(),
                            Tooltip = item.Tooltip ?? "",
                            Hwnd = item.Hwnd,
                            Id = item.Id,
                            CallbackMessage = item.CallbackMessage,
                            Version = item.Version,
                            Hidden = item.Hidden
                        });
                    }
                    catch { }
                    if (result.Count >= 36) break;
                }
                foreach (var dead in deadKeys)
                {
                    if (Win11Icons.TryGetValue(dead, out var d))
                    {
                        RetireBitmapLocked(d.Icon, now);
                        Win11Icons.Remove(dead);
                        ++_win11Generation;
                    }
                }
                generation = _win11Generation;
            }
            return result;
        }

        private static List<TrayEntry> ReadClassicToolbar()
        {
            var icons = new List<TrayEntry>();
            IntPtr toolbar = FindTrayToolbar();
            if (toolbar == IntPtr.Zero) return icons;

            GetWindowThreadProcessId(toolbar, out uint pid);
            if (pid == 0) return icons;

            IntPtr process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
            if (process == IntPtr.Zero) return icons;

            IntPtr remote = VirtualAllocEx(process, IntPtr.Zero, new UIntPtr(0x1000), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            try
            {
                if (remote == IntPtr.Zero) return icons;

                IntPtr himl = IntPtr.Zero;
                SendMessageTimeoutW(toolbar, (uint)TB_GETIMAGELIST, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 30, out himl);
                if (himl == IntPtr.Zero) return icons;

                IntPtr countRes = IntPtr.Zero;
                SendMessageTimeoutW(toolbar, (uint)TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 30, out countRes);
                int count = Math.Min(countRes.ToInt32(), 24);

                for (int i = 0; i < count && icons.Count < 8; ++i)
                {
                    if (SendMessageTimeoutW(toolbar, (uint)TB_GETBUTTON, new IntPtr(i), remote, SMTO_ABORTIFHUNG, 30, out IntPtr btnRes) == IntPtr.Zero || btnRes == IntPtr.Zero)
                        continue;
                    if (!ReadProcessMemory(process, remote, out TBBUTTON button, new UIntPtr((uint)Marshal.SizeOf<TBBUTTON>()), out _)) continue;
                    if ((button.fsState & TBSTATE_HIDDEN) != 0) continue;
                    if ((button.fsStyle & BTNS_SEP) != 0) continue;
                    if (button.iBitmap < 0) continue;

                    IntPtr hIcon = ImageList_GetIcon(himl, button.iBitmap, ILD_TRANSPARENT);
                    if (hIcon == IntPtr.Zero) continue;
                    try
                    {
                        using Icon managed = Icon.FromHandle(hIcon);
                        using Bitmap raw = managed.ToBitmap();
                        icons.Add(new TrayEntry { Icon = Normalise(raw) });
                    }
                    finally
                    {
                        DestroyIcon(hIcon);
                    }
                }
            }
            finally
            {
                if (remote != IntPtr.Zero) VirtualFreeEx(process, remote, UIntPtr.Zero, MEM_RELEASE);
                CloseHandle(process);
            }
            return icons;
        }

        private static IntPtr FindTrayToolbar()
        {
            IntPtr shell = FindWindowW("Shell_TrayWnd", null);
            if (shell == IntPtr.Zero) return IntPtr.Zero;

            IntPtr notify = FindWindowExW(shell, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify == IntPtr.Zero) return IntPtr.Zero;

            IntPtr pager = FindWindowExW(notify, IntPtr.Zero, "SysPager", null);
            IntPtr parent = pager != IntPtr.Zero ? pager : notify;
            IntPtr toolbar = FindWindowExW(parent, IntPtr.Zero, "ToolbarWindow32", null);
            if (toolbar != IntPtr.Zero) return toolbar;

            IntPtr overflow = FindWindowW("NotifyIconOverflowWindow", null);
            if (overflow != IntPtr.Zero)
                toolbar = FindWindowExW(overflow, IntPtr.Zero, "ToolbarWindow32", null);
            return toolbar;
        }

        private static Bitmap Normalise(Bitmap source)
        {
            const int size = 22;
            var target = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(target))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, size, size));
            }
            return target;
        }
    }
}
