using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    /// <summary>
    /// Self-hosted GitHub Releases auto-updater targeting VanshdeepSi/meniq only.
    /// Verifies SHA256SUMS.txt when published alongside the release binary and applies
    /// atomic restarts via a detached cmd script.
    /// </summary>
    public static class AutoUpdater
    {
        public const string UpdateRepoOwner = "VanshdeepSi";
        public const string UpdateRepoName = "meniq";
        public const string CurrentVersion = OpenPixel.Core.AppVersion.Value;

        public static string AvailableVersion { get; private set; } = "";
        public static bool HasStagedUpdate { get; private set; }
        public static bool IsChecking { get; private set; }
        public static string StatusMessage { get; private set; } = "";

        private static string _stagedExePath = "";
        private static int _loopStarted;

        private static string UpdateDataRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "meniq");

        public static void ShowInstalledUpdateNotice(GlobalAppState state)
        {
            CleanupAnyStagedUpdates();
            if (state == null) return;
            lock (state.SyncRoot)
            {
                state.ToastPopupType = TopPopupType.Notice;
                state.ToastTitle = $"Updated to meniq {CurrentVersion}";
                state.ToastSubtitle = "Latest release installed cleanly";
                state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                state.ToastIsReminder = false;
                state.ToastActive = true;
                state.ToastExpireMs = ConfigManager.GetTickMs() + 5000;
            }
            WindowsSystemHooks.RequestUiWake();
        }

        public static void StartBackgroundLoop(GlobalAppState state, Action notifyUiWake, Action requestGracefulExit)
        {
            CleanupAnyStagedUpdates();
            if (Interlocked.Exchange(ref _loopStarted, 1) == 1) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
                    while (true)
                    {
                        if (state?.Settings?.AutoCheckUpdates == true)
                        {
                            await CheckAndDownloadAsync(
                                state, notifyUiWake, requestGracefulExit,
                                autoApply: state.Settings.AutoInstallUpdates,
                                manualCheck: false).ConfigureAwait(false);
                        }
                        await Task.Delay(TimeSpan.FromHours(6)).ConfigureAwait(false);
                    }
                }
                catch { }
            });
        }

        public static async Task CheckAndDownloadAsync(
            GlobalAppState state, Action notifyUiWake, Action requestGracefulExit, bool autoApply, bool manualCheck = false)
        {
            if (IsChecking) return;
            IsChecking = true;
            StatusMessage = "Checking GitHub releases…";
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd($"meniq/{CurrentVersion}");
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                string url = $"https://api.github.com/repos/{UpdateRepoOwner}/{UpdateRepoName}/releases/latest";
                using var resp = await http.GetAsync(url).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    StatusMessage = manualCheck ? $"No releases found ({(int)resp.StatusCode})" : "";
                    return;
                }

                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
                if (!IsNewerVersion(tag, CurrentVersion))
                {
                    AvailableVersion = "";
                    HasStagedUpdate = false;
                    StatusMessage = $"Up to date ({CurrentVersion})";
                    if (manualCheck && state != null)
                        PushToast(state, "meniq is up to date", $"Running latest {CurrentVersion}", Color.FromArgb(255, 48, 209, 88), notifyUiWake);
                    return;
                }

                string exeAssetUrl = "";
                string exeAssetName = "";
                string zipAssetUrl = "";
                string zipAssetName = "";
                string shaAssetUrl = "";
                int bestPriority = int.MaxValue;
                if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement asset in assetsEl.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                        string dl = asset.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                        if (string.IsNullOrEmpty(dl)) continue;
                        if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            shaAssetUrl = dl;
                            continue;
                        }
                        if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                            continue; // Installer EXE is for fresh installs; background updater swaps the standalone binary
                        int prio = name.Equals("meniq-Portable-x64.exe", StringComparison.OrdinalIgnoreCase) ? 1
                                 : name.Equals("meniq-win-x64.exe", StringComparison.OrdinalIgnoreCase) ? 2
                                 : name.Equals("meniq.exe", StringComparison.OrdinalIgnoreCase) ? 3
                                 : int.MaxValue;
                        if (prio < bestPriority)
                        {
                            bestPriority = prio;
                            exeAssetUrl = dl;
                            exeAssetName = name;
                        }
                        else if (string.IsNullOrEmpty(zipAssetUrl) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            zipAssetUrl = dl;
                            zipAssetName = name;
                        }
                    }
                }
                if (string.IsNullOrEmpty(exeAssetUrl) && !string.IsNullOrEmpty(zipAssetUrl))
                {
                    exeAssetUrl = zipAssetUrl;
                    exeAssetName = zipAssetName;
                }

                if (string.IsNullOrEmpty(exeAssetUrl))
                {
                    StatusMessage = $"Update {tag} found (no binary asset)";
                    return;
                }

                string updatesDir = Path.Combine(UpdateDataRoot, "updates");
                Directory.CreateDirectory(updatesDir);
                string dlPath = Path.Combine(updatesDir, exeAssetName);
                StatusMessage = $"Downloading {tag}…";

                using (var dlResp = await http.GetAsync(exeAssetUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    dlResp.EnsureSuccessStatusCode();
                    await using var fs = File.Create(dlPath);
                    await dlResp.Content.CopyToAsync(fs).ConfigureAwait(false);
                }

                if (!string.IsNullOrEmpty(shaAssetUrl))
                {
                    string sumsText = await http.GetStringAsync(shaAssetUrl).ConfigureAwait(false);
                    string expectedHash = ParseExpectedSha256(sumsText, exeAssetName);
                    if (!string.IsNullOrEmpty(expectedHash))
                    {
                        byte[] fileBytes = await File.ReadAllBytesAsync(dlPath).ConfigureAwait(false);
                        string actualHash = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
                        if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                        {
                            try { File.Delete(dlPath); } catch { }
                            StatusMessage = "Update SHA256 verification failed";
                            return;
                        }
                    }
                }

                string stagedExe = Path.Combine(updatesDir, "meniq-next.exe");
                if (exeAssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var arc = ZipFile.OpenRead(dlPath);
                    var entry = arc.Entries.FirstOrDefault(e => e.Name.Equals("meniq.exe", StringComparison.OrdinalIgnoreCase) ||
                                                              e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    if (entry == null) { StatusMessage = "No executable in release archive"; return; }
                    entry.ExtractToFile(stagedExe, overwrite: true);
                    try { File.Delete(dlPath); } catch { }
                }
                else
                {
                    File.Move(dlPath, stagedExe, overwrite: true);
                }

                _stagedExePath = stagedExe;
                AvailableVersion = tag.TrimStart('v', 'V');
                HasStagedUpdate = true;
                StatusMessage = $"Ready to install v{AvailableVersion}";

                if (autoApply)
                {
                    ApplyStagedUpdateAndRestart(requestGracefulExit);
                }
                else if (state != null)
                {
                    PushToast(state, $"meniq v{AvailableVersion} ready", "Open Settings → About to install & restart", Color.FromArgb(255, 88, 166, 255), notifyUiWake);
                }
            }
            catch (Exception ex)
            {
                StatusMessage = manualCheck ? $"Update check failed: {ex.Message}" : "";
            }
            finally
            {
                IsChecking = false;
            }
        }

        public static void ApplyStagedUpdateAndRestart(Action requestGracefulExit)
        {
            try
            {
                if (!HasStagedUpdate || string.IsNullOrEmpty(_stagedExePath) || !File.Exists(_stagedExePath))
                    return;
                string currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
                if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe)) return;

                string updatesDir = Path.Combine(UpdateDataRoot, "updates");
                Directory.CreateDirectory(updatesDir);
                string cmdPath = Path.Combine(updatesDir, "apply_update.cmd");
                int pid = Environment.ProcessId;

                string script =
                    "@echo off\r\n" +
                    "setlocal\r\n" +
                    ":waitloop\r\n" +
                    $"tasklist /FI \"PID eq {pid}\" 2>NUL | find /I \"{pid}\" >NUL\r\n" +
                    "if \"%ERRORLEVEL%\"==\"0\" (\r\n" +
                    "  timeout /t 1 /nobreak >NUL\r\n" +
                    "  goto waitloop\r\n" +
                    ")\r\n" +
                    $"copy /Y \"{_stagedExePath}\" \"{currentExe}\" >NUL\r\n" +
                    $"start \"\" \"{currentExe}\" --updated\r\n" +
                    "del \"%~f0\" >NUL 2>&1\r\n";

                File.WriteAllText(cmdPath, script);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{cmdPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                requestGracefulExit?.Invoke();
            }
            catch { }
        }

        public static void CleanupAnyStagedUpdates()
        {
            try
            {
                string root = UpdateDataRoot;
                string updatesDir = Path.Combine(root, "updates");
                if (Directory.Exists(updatesDir))
                    Directory.Delete(updatesDir, recursive: true);
                foreach (string file in new[] { "last_update.txt", "last_attempt.txt" })
                {
                    string p = Path.Combine(root, file);
                    if (File.Exists(p)) File.Delete(p);
                }
            }
            catch { }
        }

        public static bool IsNewerVersion(string remoteTag, string localVersion)
        {
            static Version ParseVer(string s)
            {
                string clean = (s ?? "").Trim().TrimStart('v', 'V').Split('-')[0];
                return Version.TryParse(clean, out var v) ? v : new Version(0, 0, 0);
            }
            return ParseVer(remoteTag) > ParseVer(localVersion);
        }

        private static string ParseExpectedSha256(string sumsText, string fileName)
        {
            foreach (string rawLine in sumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
                {
                    int sp = line.IndexOf(' ');
                    if (sp > 10) return line.Substring(0, sp).Trim();
                }
            }
            return "";
        }

        private static void PushToast(GlobalAppState state, string title, string sub, Color accent, Action notifyUiWake)
        {
            lock (state.SyncRoot)
            {
                state.ToastPopupType = TopPopupType.Notice;
                state.ToastTitle = title;
                state.ToastSubtitle = sub;
                state.ToastAccent = accent;
                state.ToastIsReminder = false;
                state.ToastActive = true;
                state.ToastExpireMs = ConfigManager.GetTickMs() + 5500;
            }
            (notifyUiWake ?? WindowsSystemHooks.RequestUiWake).Invoke();
        }
    }
}
