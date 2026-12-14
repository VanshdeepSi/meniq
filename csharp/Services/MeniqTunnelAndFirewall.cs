using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    /// <summary>
    /// Windows Defender Firewall helper (check + 1-click allow rule) and
    /// cloudflared Quick Tunnel manager wrapped inside a Win32 Job Object
    /// (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) so zero orphan tunnel processes survive exit.
    /// </summary>
    public static class MeniqTunnelAndFirewall
    {
        private static readonly object TunnelLock = new();
        private static Process _tunnelProc;
        private static IntPtr _jobHandle = IntPtr.Zero;
        private static CancellationTokenSource _tunnelCts;
        private static long _lastFirewallCheckMs;
        private static int _firewallCheckInFlight;

        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            IntPtr hJob, int JobObjectInfoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static string GetBinDir()
        {
            string dir = Path.Combine(ConfigManager.GetAppDataDirectory(), "bin");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static string GetCloudflaredPath()
        {
            string local = Path.Combine(GetBinDir(), "cloudflared.exe");
            if (File.Exists(local)) return local;

            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    string candidate = Path.Combine(part.Trim(), "cloudflared.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }
            return local;
        }

        public static void CheckFirewallAsync(GlobalAppState state, int port, bool force = false)
        {
            if (state == null || port <= 0) return;
            long now = Environment.TickCount64;
            if (!force && (now - Volatile.Read(ref _lastFirewallCheckMs)) < 20_000) return;
            if (Interlocked.CompareExchange(ref _firewallCheckInFlight, 1, 0) != 0) return;

            Task.Run(() =>
            {
                try
                {
                    Volatile.Write(ref _lastFirewallCheckMs, Environment.TickCount64);
                    bool allowed = QueryInboundRuleAllowed(port);
                    lock (state.SyncRoot)
                    {
                        state.FirewallBlockedPort = allowed ? 0 : port;
                    }
                    WindowsSystemHooks.RequestUiWake();
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _firewallCheckInFlight, 0);
                }
            });
        }

        public static bool QueryInboundRuleAllowed(int port)
        {
            try
            {
                string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
                using (Microsoft.Win32.RegistryKey fwKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules"))
                {
                    if (fwKey != null)
                    {
                        string portToken = $"LPort={port}|";
                        foreach (string valName in fwKey.GetValueNames())
                        {
                            string rule = fwKey.GetValue(valName) as string;
                            if (string.IsNullOrEmpty(rule)) continue;
                            if (!rule.Contains("Action=Allow|", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!rule.Contains("Dir=In|", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!rule.Contains("Active=TRUE|", StringComparison.OrdinalIgnoreCase)) continue;
                            bool matchExe = !string.IsNullOrEmpty(exe) && rule.Contains(exe, StringComparison.OrdinalIgnoreCase);
                            bool matchPort = rule.Contains(portToken, StringComparison.OrdinalIgnoreCase) &&
                                             (rule.Contains("Name=meniq", StringComparison.OrdinalIgnoreCase) || matchExe);
                            if (matchExe || matchPort) return true;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = "advfirewall firewall show rule name=\"meniq Link\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p == null) return true;
                string outTxt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2500);
                if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(outTxt)) return false;

                bool enabled = outTxt.Contains("Enabled:", StringComparison.OrdinalIgnoreCase) &&
                               outTxt.IndexOf("Yes", outTxt.IndexOf("Enabled:", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase) >= 0;
                bool allowAct = outTxt.IndexOf("Allow", StringComparison.OrdinalIgnoreCase) >= 0;
                bool portMatch = outTxt.Contains(port.ToString(), StringComparison.Ordinal) ||
                                 outTxt.Contains("Any", StringComparison.OrdinalIgnoreCase);
                return enabled && allowAct && portMatch;
            }
            catch
            {
                return true;
            }
        }

        public static bool RequestAllowFirewallPort(GlobalAppState state, int port)
        {
            try
            {
                string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
                string progArg = !string.IsNullOrWhiteSpace(exe) ? $" program=\"{exe}\"" : "";
                string cmd = $"netsh advfirewall firewall delete rule name=\"meniq Link\" >nul 2>&1 & " +
                             $"netsh advfirewall firewall add rule name=\"meniq Link\" dir=in action=allow protocol=TCP localport={port} profile=private,public{progArg}";

                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c {cmd}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                proc?.WaitForExit(15000);
                bool ok = QueryInboundRuleAllowed(port);
                lock (state.SyncRoot)
                {
                    state.FirewallBlockedPort = ok ? 0 : port;
                }
                WindowsSystemHooks.RequestUiWake();
                return ok;
            }
            catch
            {
                return false;
            }
        }

        public static void ApplyTunnelState(GlobalAppState state)
        {
            if (state == null) return;
            if (state.Settings.HostelTunnelEnabled) StartTunnelAsync(state);
            else StopTunnel(state);
        }

        public static void StartTunnelAsync(GlobalAppState state)
        {
            if (state == null) return;
            lock (TunnelLock)
            {
                if (_tunnelProc != null && !_tunnelProc.HasExited) return;
                _tunnelCts?.Cancel();
                _tunnelCts?.Dispose();
                _tunnelCts = new CancellationTokenSource();
            }

            CancellationToken ct = _tunnelCts.Token;
            lock (state.SyncRoot)
            {
                state.TunnelConnecting = true;
                state.TunnelPublicUrl = "";
                state.TunnelStatusText = "Preparing HTTPS tunnel...";
            }
            WindowsSystemHooks.RequestUiWake();

            Task.Run(async () =>
            {
                try
                {
                    string binPath = GetCloudflaredPath();
                    if (!File.Exists(binPath))
                    {
                        lock (state.SyncRoot) state.TunnelStatusText = "Downloading tunnel helper (~35 MB)...";
                        WindowsSystemHooks.RequestUiWake();

                        string tmp = binPath + ".tmp";
                        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("meniq/1.0");
                        using var resp = await http.GetAsync(
                            "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe",
                            HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();
                        using (var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            await net.CopyToAsync(fs, ct).ConfigureAwait(false);
                        }
                        File.Move(tmp, binPath, overwrite: true);
                    }

                    if (ct.IsCancellationRequested) return;

                    int localPort;
                    string token;
                    lock (state.SyncRoot)
                    {
                        localPort = state.ActiveLinkPort > 0 ? state.ActiveLinkPort : (state.Settings.PcDeckPort > 0 ? state.Settings.PcDeckPort : 47821);
                        token = LocalNetworkServers.EnsurePhoneLinkToken(state);
                        state.TunnelStatusText = "Connecting to Cloudflare edge...";
                    }
                    WindowsSystemHooks.RequestUiWake();

                    var psi = new ProcessStartInfo
                    {
                        FileName = binPath,
                        Arguments = $"tunnel --no-autoupdate --url http://127.0.0.1:{localPort}",
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    var urlRegex = new Regex(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase | RegexOptions.Compiled);

                    void HandleLine(string line)
                    {
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var m = urlRegex.Match(line);
                        if (m.Success)
                        {
                            string baseUrl = m.Value.TrimEnd('/');
                            string tok = LocalNetworkServers.EnsurePhoneLinkToken(state);
                            string fullUrl = $"{baseUrl}/ios?token={Uri.EscapeDataString(tok)}";
                            lock (state.SyncRoot)
                            {
                                state.TunnelPublicUrl = fullUrl;
                                state.TunnelConnecting = false;
                                state.TunnelStatusText = "Hostel HTTPS Tunnel Active";
                            }
                            WindowsSystemHooks.RequestUiWake();
                        }
                    }

                    proc.OutputDataReceived += (_, e) => HandleLine(e.Data);
                    proc.ErrorDataReceived += (_, e) => HandleLine(e.Data);

                    lock (TunnelLock)
                    {
                        if (ct.IsCancellationRequested) return;
                        proc.Start();
                        AttachKillOnCloseJob(proc);
                        _tunnelProc = proc;
                    }
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("CloudflaredTunnel", ex);
                    lock (state.SyncRoot)
                    {
                        state.TunnelConnecting = false;
                        state.TunnelPublicUrl = "";
                        state.TunnelStatusText = "Tunnel unavailable (check internet)";
                    }
                    WindowsSystemHooks.RequestUiWake();
                }
            }, ct);
        }

        private static void AttachKillOnCloseJob(Process proc)
        {
            try
            {
                if (_jobHandle == IntPtr.Zero)
                {
                    _jobHandle = CreateJobObjectW(IntPtr.Zero, null);
                    if (_jobHandle != IntPtr.Zero)
                    {
                        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                        {
                            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                            {
                                LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                            }
                        };
                        SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf(info));
                    }
                }
                if (_jobHandle != IntPtr.Zero && !proc.HasExited)
                    AssignProcessToJobObject(_jobHandle, proc.Handle);
            }
            catch { }
        }

        public static void StopTunnel(GlobalAppState state = null)
        {
            Process toKill;
            CancellationTokenSource oldCts;
            lock (TunnelLock)
            {
                oldCts = _tunnelCts;
                _tunnelCts = null;
                toKill = _tunnelProc;
                _tunnelProc = null;
            }
            try { oldCts?.Cancel(); oldCts?.Dispose(); } catch { }
            if (toKill != null)
            {
                try
                {
                    if (!toKill.HasExited) toKill.Kill(entireProcessTree: true);
                    toKill.Dispose();
                }
                catch { }
            }
            if (state != null)
            {
                lock (state.SyncRoot)
                {
                    state.TunnelPublicUrl = "";
                    state.TunnelConnecting = false;
                    state.TunnelStatusText = "";
                }
                WindowsSystemHooks.RequestUiWake();
            }
        }

        public static void Shutdown(GlobalAppState state = null)
        {
            StopTunnel(state);
            lock (TunnelLock)
            {
                if (_jobHandle != IntPtr.Zero)
                {
                    CloseHandle(_jobHandle);
                    _jobHandle = IntPtr.Zero;
                }
            }
        }
    }
}
