using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPixel.Core;
using OpenPixel.Rendering;

namespace OpenPixel.Services
{
    /// <summary>
    /// Exact 1:1 iOS / iPadOS Liquid Glass Web App (PWA) for meniq Link,
    /// served directly by meniq PC over local Wi-Fi, USB Tether, or HTTPS Tunnel at /ios.
    /// Reuses LocalNetworkServers + MeniqLinkProtocol for real-time WebSocket clipboard,
    /// bidirectional file shelf transfers, media, trackpad, apps, modes, and power control.
    /// </summary>
    public static class IosDeckWebApp
    {
        private static readonly object SessionLock = new();
        private static readonly HashSet<string> AuthorizedTokens = new(StringComparer.Ordinal);

        public static string BuildIosUrl(GlobalAppState state)
            => LocalNetworkServers.BuildPhoneLinkUrl(state);

        public static bool IsIssuedSessionToken(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return false;
            lock (SessionLock) return AuthorizedTokens.Contains(tok);
        }

        private static bool IsAuthorized(GlobalAppState state, string remoteIp, Dictionary<string, string> queryParams, out string issuedToken)
        {
            issuedToken = "";
            if (remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1")
                return true;

            string permTok = LocalNetworkServers.EnsurePhoneLinkToken(state);
            if (queryParams.TryGetValue("token", out string urlTok) && !string.IsNullOrEmpty(urlTok))
            {
                if (string.Equals(urlTok, permTok, StringComparison.Ordinal))
                {
                    issuedToken = urlTok;
                    return true;
                }
            }

            if (queryParams.TryGetValue("tok", out string tok) && !string.IsNullOrEmpty(tok))
            {
                if (string.Equals(tok, permTok, StringComparison.Ordinal)) return true;
                lock (SessionLock)
                {
                    if (AuthorizedTokens.Contains(tok)) return true;
                }
            }

            if (queryParams.TryGetValue("pin", out string pin) && !string.IsNullOrWhiteSpace(pin))
            {
                string expectedPin = LocalNetworkServers.EnsurePhonePairingPin(state);
                if (!string.IsNullOrWhiteSpace(expectedPin) &&
                    string.Equals(pin.Trim(), expectedPin.Trim(), StringComparison.Ordinal))
                {
                    issuedToken = permTok;
                    return true;
                }
            }

            if (queryParams.TryGetValue("_cookieTok", out string cTok) && !string.IsNullOrEmpty(cTok))
            {
                if (string.Equals(cTok, permTok, StringComparison.Ordinal))
                {
                    issuedToken = cTok;
                    return true;
                }
                lock (SessionLock)
                {
                    if (AuthorizedTokens.Contains(cTok)) return true;
                }
            }

            return false;
        }

        public static bool TryHandleRequest(
            GlobalAppState state,
            string path,
            Dictionary<string, string> queryParams,
            string remoteIp,
            out (string Status, string ContentType, byte[] Body, string ExtraHeaders) response)
        {
            response = default;
            if (!path.Equals("/ios", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("/ios/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (path.Equals("/ios/manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                string tokQ = queryParams.TryGetValue("token", out string tq1) && !string.IsNullOrEmpty(tq1)
                    ? tq1.Trim()
                    : (queryParams.TryGetValue("tok", out string tq) ? tq.Trim() : "");
                string startUrl = string.IsNullOrEmpty(tokQ) ? "/ios" : $"/ios?token={Uri.EscapeDataString(tokQ)}";
                string manifest = JsonSerializer.Serialize(new
                {
                    name = "meniq Link",
                    short_name = "meniq",
                    start_url = startUrl,
                    display = "standalone",
                    background_color = "#090A0D",
                    theme_color = "#090A0D",
                    orientation = "portrait",
                    icons = new[]
                    {
                        new { src = "/ios/icon.svg", sizes = "any", type = "image/svg+xml", purpose = "any maskable" }
                    }
                });
                response = ("200 OK", "application/manifest+json", Encoding.UTF8.GetBytes(manifest), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/icon.svg", StringComparison.OrdinalIgnoreCase))
            {
                const string svg = @"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 512 512'>
  <defs><linearGradient id='g' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='#12141C'/><stop offset='100%' stop-color='#08090D'/></linearGradient></defs>
  <rect width='512' height='512' rx='116' fill='url(#g)'/>
  <path d='M104 344 C104 188 188 156 238 242 C264 288 286 286 312 242 C360 158 408 192 408 344' fill='none' stroke='#F4F6FA' stroke-width='46' stroke-linecap='round' stroke-linejoin='round'/>
  <path d='M196 196 C234 252 278 252 316 196' fill='none' stroke='#2BE4EA' stroke-width='18' stroke-linecap='round'/>
</svg>";
                response = ("200 OK", "image/svg+xml", Encoding.UTF8.GetBytes(svg), "");
                return true;
            }

            if (path.Equals("/ios", StringComparison.OrdinalIgnoreCase))
            {
                IsAuthorized(state, remoteIp, queryParams, out string initialToken);
                if (string.IsNullOrEmpty(initialToken) && (remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1"))
                    initialToken = LocalNetworkServers.EnsurePhoneLinkToken(state);
                bool isLocal = remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1";
                string extra = "Cache-Control: no-store\r\n";
                if (!string.IsNullOrEmpty(initialToken))
                    extra += $"Set-Cookie: meniq_tok={Uri.EscapeDataString(initialToken)}; Path=/; Max-Age=31536000; SameSite=Lax\r\n";
                string html = BuildIosHtml(Environment.MachineName, initialToken, isLocal);
                response = ("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), extra);
                return true;
            }

            if (path.Equals("/ios/api/pair", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAuthorized(state, remoteIp, queryParams, out string tok))
                {
                    if (string.IsNullOrEmpty(tok)) tok = LocalNetworkServers.EnsurePhoneLinkToken(state);
                    string json = JsonSerializer.Serialize(new { ok = true, token = tok, pcName = Environment.MachineName });
                    string extra = $"Cache-Control: no-store\r\nSet-Cookie: meniq_tok={Uri.EscapeDataString(tok)}; Path=/; Max-Age=31536000; SameSite=Lax\r\n";
                    response = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), extra);
                }
                else
                {
                    response = ("401 Unauthorized", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Invalid 6-digit PIN\"}"), "");
                }
                return true;
            }

            if (!IsAuthorized(state, remoteIp, queryParams, out _))
            {
                response = ("401 Unauthorized", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"needPin\":true}"), "");
                return true;
            }

            if (path.Equals("/ios/api/state", StringComparison.OrdinalIgnoreCase))
            {
                string json = BuildStateJson(state);
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/pad", StringComparison.OrdinalIgnoreCase))
            {
                string act = queryParams.TryGetValue("a", out string a) ? a : "";
                int.TryParse(queryParams.TryGetValue("dx", out string sdx) ? sdx : "0", out int dx);
                int.TryParse(queryParams.TryGetValue("dy", out string sdy) ? sdy : "0", out int dy);
                string txt = queryParams.TryGetValue("text", out string tx) ? tx : "";
                LocalNetworkServers.ExecutePadCommand(act, dx, dy, txt);
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/otp", StringComparison.OrdinalIgnoreCase))
            {
                string raw = queryParams.TryGetValue("text", out string t) ? t : (queryParams.TryGetValue("code", out string c) ? c : "");
                string src = queryParams.TryGetValue("sender", out string sn) ? sn : (queryParams.TryGetValue("from", out string f) ? f : "iPhone");
                string via = queryParams.TryGetValue("source", out string vs) ? vs : "SMS / Mail";
                bool copied = HandleOtpOrNotify(state, src, via, raw, isOtp: true);
                string json = JsonSerializer.Serialize(new { ok = true, copied });
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/notify", StringComparison.OrdinalIgnoreCase))
            {
                string title = queryParams.TryGetValue("title", out string t) ? t : (queryParams.TryGetValue("app", out string ap) ? ap : "iPhone");
                string body = queryParams.TryGetValue("body", out string b) ? b : (queryParams.TryGetValue("text", out string tx) ? tx : "");
                HandleOtpOrNotify(state, title, "iPhone", body, isOtp: false);
                response = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/ios/api/action", StringComparison.OrdinalIgnoreCase))
            {
                string cmd = queryParams.TryGetValue("cmd", out string c) ? c : "";
                string val = queryParams.TryGetValue("val", out string v) ? v : "";
                string extra = queryParams.TryGetValue("extra", out string ex) ? ex : "";
                var (ok, err) = HandleAction(state, cmd, val, extra);
                string json = ok
                    ? "{\"ok\":true}"
                    : JsonSerializer.Serialize(new { ok = false, error = err });
                response = (ok ? "200 OK" : "400 Bad Request", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            response = ("404 Not Found", "text/plain", Encoding.UTF8.GetBytes("Not found"), "");
            return true;
        }

        private static bool HandleOtpOrNotify(GlobalAppState state, string sender, string source, string text, bool isOtp)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string code = "";
            var m = Regex.Match(text, @"\b\d{4,8}\b");
            if (m.Success) code = m.Value;

            if (isOtp || !string.IsNullOrEmpty(code))
            {
                string copyVal = !string.IsNullOrEmpty(code) ? code : text.Trim();
                string safeSender = string.IsNullOrWhiteSpace(sender) ? "iPhone" : sender.Trim();
                string headerLabel = (!string.IsNullOrEmpty(source) && !safeSender.Equals(source, StringComparison.OrdinalIgnoreCase))
                    ? $"{safeSender} \u00B7 {source}"
                    : safeSender;

                bool copiedNow = SetClipboardSta(copyVal, waitMs: 450);
                long nowMs = ConfigManager.GetTickMs();
                lock (state.SyncRoot)
                {
                    state.SetToastPreviewImage(null);
                    state.ToastPopupType = TopPopupType.VerificationCode;
                    state.ToastAppName = safeSender;
                    state.ToastTitle = headerLabel;
                    state.ToastSubtitle = string.IsNullOrEmpty(source) ? "Verification code" : source;
                    state.ToastOtpCode = copyVal;
                    state.ToastOtpCopied = true;
                    state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                    state.ToastIsReminder = false;
                    state.ToastStartMs = nowMs;
                    state.ToastExpireMs = nowMs + 14_000;
                    state.ToastActive = true;
                }
                WindowsSystemHooks.PushNotification(
                    state,
                    safeSender,
                    $"{headerLabel} \u00B7 {copyVal}",
                    copiedNow ? "Copied to clipboard automatically" : "Verification code received from phone",
                    Color.FromArgb(255, 48, 209, 88),
                    processId: 0,
                    showNotchToast: false);
                WindowsSystemHooks.RequestUiWake();
                return copiedNow;
            }

            WindowsSystemHooks.PushNotification(
                state,
                string.IsNullOrWhiteSpace(sender) ? "iPhone" : sender.Trim(),
                string.IsNullOrWhiteSpace(sender) ? "iPhone" : sender.Trim(),
                text.Trim(),
                Color.FromArgb(255, 88, 166, 255),
                processId: 0,
                showNotchToast: true);
            WindowsSystemHooks.RequestUiWake();
            return false;
        }

        private static bool SetClipboardSta(string text, int waitMs = 300)
        {
            bool ok = false;
            try
            {
                WindowsSystemHooks.SuppressNextClipboardUpdate(1500);
                var th = new System.Threading.Thread(() =>
                {
                    try { System.Windows.Forms.Clipboard.SetText(text); ok = true; } catch { }
                });
                th.SetApartmentState(System.Threading.ApartmentState.STA);
                th.Start();
                if (waitMs > 0) th.Join(waitMs);
            }
            catch { }
            return ok;
        }

        private static (bool Ok, string Error) HandleAction(GlobalAppState state, string cmd, string val, string extra)
        {
            switch (cmd)
            {
                // Media
                case "playpause": WindowsSystemHooks.MediaTogglePlayPause(state); break;
                case "prev": WindowsSystemHooks.MediaPreviousTrack(state); break;
                case "next": WindowsSystemHooks.MediaNextTrack(state); break;
                case "seek":
                    if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sec))
                        WindowsSystemHooks.SeekMediaPosition(state, Math.Max(0.0, sec));
                    break;
                case "mute_out": WindowsSystemHooks.ToggleMasterOutputMute(state, showPopup: true); break;
                case "vol":
                    if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vol))
                        WindowsSystemHooks.SetMasterVolume(state, Math.Clamp(vol, 0, 100), showPopup: true);
                    break;
                case "test_audio":
                    try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
                    break;

                // Modes (identical to Android /deck/mode)
                case "gamebar":
                case "screenshot":
                case "clip":
                case "record":
                case "switch":
                case "mic":
                case "mute_mic":
                case "slide_start":
                case "slide_next":
                case "slide_prev":
                case "slide_black":
                case "slide_end":
                case "movie_play":
                case "movie_back":
                case "movie_fwd":
                case "movie_full":
                case "movie_mute":
                case "work_copy":
                case "work_paste":
                case "work_undo":
                    LocalNetworkServers.ExecuteModeCommand(state, cmd == "mute_mic" ? "mic" : cmd);
                    break;

                case "focus":
                    WindowsSystemHooks.SetFocusModeEnabled(state, !state.FocusModeEnabled);
                    break;
                case "nightlight":
                    state.NightLightEnabled = !state.NightLightEnabled;
                    WindowsSystemHooks.SetNightLightEnabled(state.NightLightEnabled);
                    break;
                case "game_overlay":
                    state.Settings.GameOverlayMasterEnabled = !state.Settings.GameOverlayMasterEnabled;
                    ConfigManager.SaveAtomic(state);
                    break;
                case "awake":
                    FileMagicService.CycleKeepAwake(state);
                    break;
                case "easy_snap":
                    state.Settings.EasySnapEnabled = !state.Settings.EasySnapEnabled;
                    ConfigManager.SaveAtomic(state);
                    break;
                case "show_desktop":
                    LocalNetworkServers.ExecuteActiveWindowCommand("show_desktop");
                    break;
                case "task_view":
                    LocalNetworkServers.ExecuteActiveWindowCommand("task_view");
                    break;
                case "alt_back":
                    LocalNetworkServers.ExecuteActiveWindowCommand("alt_back");
                    break;

                // Apps
                case "launch_app":
                    if (int.TryParse(val, out int slotIdx) && slotIdx >= 0 && slotIdx < state.LauncherSlots.Length)
                    {
                        string target;
                        lock (state.SyncRoot) target = state.LauncherSlots[slotIdx]?.TargetPath ?? "";
                        if (!string.IsNullOrWhiteSpace(target))
                        {
                            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
                        }
                    }
                    break;
                case "add_app":
                    return LocalNetworkServers.ExecuteAddAppSlot(state, val, extra);

                // To-Do / Clipboard / Optimizers
                case "todo_toggle":
                    if (int.TryParse(val, out int tidx))
                    {
                        lock (state.SyncRoot)
                        {
                            if (tidx >= 0 && tidx < state.TodoList.Count)
                                state.TodoList[tidx].Done = !state.TodoList[tidx].Done;
                        }
                        ConfigManager.SaveAtomic(state);
                    }
                    break;
                case "todo_add":
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        string t = val.Trim();
                        if (t.Length > 120) t = t.Substring(0, 120);
                        lock (state.SyncRoot)
                        {
                            state.TodoList.Insert(0, new TodoItem { Text = t, Done = false });
                        }
                        ConfigManager.SaveAtomic(state);
                    }
                    break;
                case "clip_send":
                    if (!string.IsNullOrWhiteSpace(val)) SetClipboardSta(val, waitMs: 250);
                    break;
                case "clean_ram":
                    MemoryOptimizerService.CleanAsync(MemoryCleanAreas.SmartDefault, protectForeground: true);
                    break;
                case "clean_storage":
                    StorageOptimizerService.CleanAsync();
                    break;

                // Power (identical 30s grace & Lid-Close sleep)
                case "power_lock": LocalNetworkServers.ExecutePowerCommand(state, "lock"); break;
                case "power_sleep": LocalNetworkServers.ExecutePowerCommand(state, "sleep"); break;
                case "power_restart": LocalNetworkServers.ExecutePowerCommand(state, "restart"); break;
                case "power_shutdown": LocalNetworkServers.ExecutePowerCommand(state, "shutdown"); break;
                case "power_abort": LocalNetworkServers.ExecutePowerCommand(state, "abort"); break;
            }
            WindowsSystemHooks.RequestUiWake();
            return (true, "");
        }

        internal static string BuildStateJson(GlobalAppState state)
        {
            var mem = MemoryOptimizerService.GetSnapshot(refreshTopApps: false);
            try { WindowsSystemHooks.RefreshAudioEndpoints(state); } catch { }
            try { WindowsSystemHooks.RefreshAppAudioSessions(state); } catch { }
            bool brightSupported = false;
            float curBright = 80.0f;
            try { brightSupported = WindowsSystemHooks.ReadMonitorBrightnessLevel(state, out curBright); } catch { }
            var (fgTitle, fgMax) = LocalNetworkServers.GetForegroundWindowSummary();

            var apps = new List<object>();
            var shelf = MeniqLinkProtocol.BuildShelfListObjects(state);
            var clipboard = MeniqLinkProtocol.BuildClipboardObjects(state);
            var todos = new List<object>();
            var audioDevs = new List<object>();
            var mixerApps = new List<object>();
            var tpls = new List<object>();
            foreach (var t in DesktopTemplateService.GetBuiltInTemplates())
            {
                tpls.Add(new { id = t.Id, name = t.Name, tag = string.IsNullOrWhiteSpace(t.Description) ? "Desktop Template" : t.Description });
            }

            lock (state.SyncRoot)
            {
                for (int i = 0; i < 6 && i < state.LauncherSlots.Length; ++i)
                {
                    var slot = state.LauncherSlots[i];
                    bool cfg = slot != null && !string.IsNullOrEmpty(slot.TargetPath);
                    apps.Add(new
                    {
                        index = i,
                        label = slot?.Label ?? "",
                        configured = cfg,
                        iconB64 = cfg ? LocalNetworkServers.EncodeSlotIconPngBase64(slot.IconPath) : ""
                    });
                }

                for (int i = 0; i < Math.Min(20, state.TodoList.Count); ++i)
                {
                    var ti = state.TodoList[i];
                    if (ti != null)
                    {
                        todos.Add(new { index = i, text = ti.Text ?? "", done = ti.Done });
                    }
                }

                for (int i = 0; i < Math.Min(8, state.AudioOutputDevices.Count); ++i)
                {
                    var d = state.AudioOutputDevices[i];
                    if (d != null)
                    {
                        audioDevs.Add(new
                        {
                            id = d.Id,
                            name = !string.IsNullOrWhiteSpace(d.ShortName) ? d.ShortName : d.FriendlyName,
                            active = d.IsActive
                        });
                    }
                }

                for (int i = 0; i < Math.Min(10, state.AppAudioSessions.Count); ++i)
                {
                    var m = state.AppAudioSessions[i];
                    if (m != null)
                    {
                        mixerApps.Add(new
                        {
                            pid = m.ProcessId,
                            proc = m.ProcessName ?? "",
                            name = !string.IsNullOrWhiteSpace(m.DisplayName) ? m.DisplayName : m.ProcessName,
                            vol = (int)MathF.Round(m.Volume01 * 100.0f),
                            muted = m.Muted
                        });
                    }
                }

                string lyricLine = "";
                if (state.Media.HasSession && state.Media.Lyrics != null && state.Media.Lyrics.Count > 0)
                {
                    int offMs = state.Settings.LyricsStudio?.GetTrackOffsetMs(state.Media.LyricsTrackKey) ?? 0;
                    double pSec = state.Media.GetInterpolatedPositionSec(offMs);
                    for (int li = 0; li < state.Media.Lyrics.Count; ++li)
                    {
                        if (state.Media.Lyrics[li].TimestampSec <= pSec + 0.15)
                            lyricLine = state.Media.Lyrics[li].Text ?? "";
                        else break;
                    }
                }

                int audioLvl = Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(state.AudioPeakSmoothed * 3.8f, 0f, 1f), 0.72f) * 100f), 0, 100);
                ThemeSpec activeTheme = ThemeSpec.Get(state.Settings.Theme);
                Color activeAccent = state.Settings.AccentColorArgb != 0
                    ? Color.FromArgb(255, Color.FromArgb(state.Settings.AccentColorArgb))
                    : activeTheme.Accent;
                bool themeIsLight = state.Settings.Theme == SurfaceTheme.PureWhite
                    || state.Settings.Theme == SurfaceTheme.Rose
                    || state.Settings.Theme == SurfaceTheme.Lavender
                    || state.Settings.Theme == SurfaceTheme.Peach
                    || state.Settings.Theme == SurfaceTheme.Sakura;
                bool themeIsGlass = state.Settings.Theme == SurfaceTheme.LiquidGlass
                    || state.Settings.Theme == SurfaceTheme.CandyGlass
                    || state.Settings.Theme == SurfaceTheme.Acrylic;

                string artB64 = LocalNetworkServers.EncodeAlbumArtJpegBase64(state.Media.AlbumArt);
                string mediaAccentHex = $"#{state.Media.DominantColor.R:X2}{state.Media.DominantColor.G:X2}{state.Media.DominantColor.B:X2}";
                string themeAccentHex = $"#{activeAccent.R:X2}{activeAccent.G:X2}{activeAccent.B:X2}";

                return JsonSerializer.Serialize(new
                {
                    pcName = Environment.MachineName,
                    ip = state.LocalPrivateIp ?? "",
                    port = state.ActiveLinkPort > 0 ? state.ActiveLinkPort : (state.Settings.PcDeckPort > 0 ? state.Settings.PcDeckPort : 47821),
                    adapter = state.SelectedAdapterLabel ?? "LAN",
                    tunnelUrl = state.TunnelPublicUrl ?? "",
                    hostelMode = state.Settings.HostelTunnelEnabled,
                    activeTemplateId = state.Settings.ActiveDesktopTemplateId ?? "",
                    mac = state.LocalMacAddress ?? "",
                    cpu = (int)MathF.Round(state.Telemetry.CpuPercent),
                    gpu = (int)MathF.Round(state.Telemetry.GpuPercent),
                    ram = (int)MathF.Round(mem.LoadPercent),
                    ramFree = MemoryOptimizerService.FormatBytes(mem.AvailableBytes),
                    bat = state.Telemetry.BatteryPercent,
                    batChg = state.Telemetry.IsCharging,
                    cpuTempAvailable = state.Telemetry.CpuTempAvailable,
                    cpuTempC = (int)MathF.Round(state.Telemetry.CpuTempC),
                    gpuTempAvailable = state.Telemetry.GpuTempAvailable,
                    gpuTempC = (int)MathF.Round(state.Telemetry.GpuTempC),
                    recording = state.IsRecordingScreen,
                    recordingSec = state.IsRecordingScreen ? (int)((ConfigManager.GetTickMs() - state.RecordingStartMs) / 1000) : 0,
                    micMuted = state.GlobalMicMuted,
                    volume = (int)MathF.Round(state.MasterVolume),
                    muted = state.MasterOutputMuted,
                    brightness = (int)MathF.Round(curBright),
                    brightnessSupported = brightSupported,
                    dndOn = state.DoNotDisturbEnabled,
                    powerTimer = new
                    {
                        active = state.PowerTimerRemainingSec > 0,
                        mode = state.PowerTimerMode ?? "",
                        remainingSec = state.PowerTimerRemainingSec
                    },
                    activeWindow = new
                    {
                        title = fgTitle,
                        isMaximized = fgMax
                    },
                    focusOn = state.FocusModeEnabled,
                    nightOn = state.NightLightEnabled,
                    awakeOn = FileMagicService.IsKeepAwakeActive,
                    snapOn = state.Settings.EasySnapEnabled,
                    gameOn = state.Settings.GameOverlayMasterEnabled,
                    theme = new
                    {
                        name = state.Settings.Theme.ToString(),
                        isLight = themeIsLight,
                        isGlass = themeIsGlass,
                        blurRadius = (int)state.Settings.GlassBlurRadius,
                        accentHex = themeAccentHex
                    },
                    media = new
                    {
                        hasSession = state.Media.HasSession,
                        isPlaying = state.Media.IsPlaying,
                        title = state.Media.Title ?? "",
                        artist = state.Media.Artist ?? "",
                        lyricLine,
                        app = state.Media.SourceAppName ?? "",
                        posSec = (int)state.Media.PositionSec,
                        durSec = (int)state.Media.DurationSec,
                        accentHex = mediaAccentHex,
                        albumArtB64 = artB64,
                        audioLevel = audioLvl
                    },
                    audioDevices = audioDevs,
                    mixerApps,
                    templates = tpls,
                    apps,
                    shelf,
                    clipboard,
                    todos
                });
            }
        }

        private static string BuildIosHtml(string pcName, string initialToken, bool isLoopback)
        {
            string safePc = WebUtility.HtmlEncode(pcName ?? "Desk PC");
            string safeTok = WebUtility.HtmlEncode(initialToken ?? "");
            string manifestHref = string.IsNullOrEmpty(initialToken)
                ? "/manifest.webmanifest?v=4"
                : $"/manifest.webmanifest?token={Uri.EscapeDataString(initialToken)}&v=4";
            string localFlag = isLoopback ? "true" : "false";

            return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no,viewport-fit=cover">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
<meta name="apple-mobile-web-app-title" content="meniq">
<meta name="theme-color" content="#06070A">
<link rel="apple-touch-icon" sizes="180x180" href="/icons/apple-touch-icon.png?v=meniq4">
<link rel="icon" type="image/png" sizes="192x192" href="/icons/icon-192.png?v=meniq4">
<link rel="icon" href="/favicon.ico?v=meniq4">
<link rel="manifest" id="manifestLink" href="{{manifestHref}}">
<title>meniq Link</title>
<style>
  :root {
    --bg: #050608;
    --surface: #0C0E13;
    --surface-2: #141821;
    --metal: linear-gradient(180deg, #191D27 0%, #0D1016 100%);
    --hair: rgba(255, 255, 255, 0.08);
    --hair-hi: rgba(255, 255, 255, 0.16);
    --ink: #F2F4F8;
    --muted: rgba(203, 210, 224, 0.56);
    --accent: #38BDF8;
    --emerald: #30D158;
    --amber: #FF9F0A;
    --danger: #FF453A;
    --safe-top: env(safe-area-inset-top, 10px);
    --safe-bot: env(safe-area-inset-bottom, 14px);
  }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  html, body {
    margin: 0; padding: 0; width: 100%; height: 100%; overflow: hidden;
    background: radial-gradient(85% 38% at 50% -10%, rgba(56,189,248,0.045), transparent 65%), var(--bg);
    color: var(--ink);
    font-family: -apple-system, BlinkMacSystemFont, "SF Pro Display", "SF Pro Text", "Inter", system-ui, sans-serif;
    overscroll-behavior: none;
    -webkit-font-smoothing: antialiased;
  }
  svg { display: block; flex-shrink: 0; }
  button { font-family: inherit; }

  .shell {
    max-width: 560px; width: 100%; height: 100dvh; margin: 0 auto;
    display: flex; flex-direction: column; overflow: hidden; min-width: 0;
  }

  .topbar {
    flex: 0 0 auto; z-index: 40; width: 100%; max-width: 100%; min-width: 0;
    display: flex; align-items: center; justify-content: space-between; gap: 10px;
    padding: max(10px, var(--safe-top)) 14px 8px;
    border-bottom: 1px solid rgba(255,255,255,0.045);
    background: rgba(7, 8, 10, 0.84);
    backdrop-filter: blur(20px); -webkit-backdrop-filter: blur(20px);
  }
  .brand-row { display: flex; align-items: center; gap: 8px; min-width: 0; flex: 1 1 0; overflow: hidden; }
  .brand-mark {
    width: 24px; height: 24px; border-radius: 7px;
    background: #101218; border: 1px solid var(--hair-hi);
    display: flex; align-items: center; justify-content: center; flex: 0 0 auto;
  }
  .brand-name {
    font-size: 14px; font-weight: 600; letter-spacing: -0.02em;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; min-width: 0;
  }
  .brand-pc { color: var(--muted); font-weight: 400; font-size: 13px; margin-left: 4px; }
  .status-chip {
    display: inline-flex; align-items: center; gap: 6px; flex: 0 0 auto;
    font-size: 11.5px; font-weight: 500; color: var(--muted);
    white-space: nowrap; font-variant-numeric: tabular-nums;
  }
  .sdot { width: 6px; height: 6px; border-radius: 50%; background: var(--emerald); box-shadow: 0 0 8px rgba(48,209,88,0.65); }
  .status-chip.warn .sdot { background: var(--amber); box-shadow: 0 0 8px rgba(255,159,10,0.6); }
  .status-chip.warn { color: #FFD07A; }

  .stage {
    flex: 1 1 auto; min-height: 0; min-width: 0; width: 100%; max-width: 100%;
    overflow-y: auto; overflow-x: hidden;
    -webkit-overflow-scrolling: touch; padding: 10px 14px 18px;
    display: flex; flex-direction: column;
  }
  .stage::-webkit-scrollbar { display: none; }

  .tab-pane { display: none; flex-direction: column; gap: 14px; width: 100%; max-width: 100%; min-width: 0; }
  .tab-pane.active { display: flex; flex: 1 0 auto; animation: fadeIn .16s ease-out; }
  @keyframes fadeIn { from { opacity: 0; transform: translateY(4px); } to { opacity: 1; transform: none; } }

  .section-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; min-width: 0; width: 100%; }
  .quiet-txt { font-size: 12px; color: var(--muted); min-width: 0; }
  .pill-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; min-width: 0; width: 100%; }
  .pill {
    display: inline-flex; align-items: center; gap: 5px; max-width: 100%; min-width: 0;
    overflow: hidden; text-overflow: ellipsis;
    padding: 6px 11px; border-radius: 999px; font-size: 12px; font-weight: 550;
    border: 1px solid var(--hair); background: var(--surface); color: var(--muted);
    cursor: pointer; white-space: nowrap; transition: background .12s ease, color .12s ease, border-color .12s ease;
  }
  .pill:active { transform: scale(0.96); }
  .pill.active { background: var(--surface-2); border-color: var(--hair-hi); color: var(--ink); }
  .pill.danger { background: rgba(255,69,58,0.12); border-color: rgba(255,69,58,0.34); color: #FF8A82; }

  .relink-panel {
    background: var(--surface); border: 1px solid rgba(255,159,10,0.32);
    border-radius: 18px; padding: 14px; margin-bottom: 12px;
  }
  .text-bar { display: flex; gap: 8px; width: 100%; min-width: 0; }
  .text-in {
    flex: 1 1 0; width: 0; min-width: 0; padding: 10px 12px; border-radius: 12px;
    border: 1px solid var(--hair); background: #0B0C10; color: var(--ink);
    font-size: 14px; outline: none;
  }
  .text-in:focus { border-color: var(--hair-hi); }
  .btn-primary {
    padding: 10px 15px; border-radius: 12px; border: none; background: #ECEFF4; color: #07080A;
    font-size: 13px; font-weight: 650; cursor: pointer; white-space: nowrap;
    display: inline-flex; align-items: center; justify-content: center; text-decoration: none;
  }
  .btn-subtle {
    padding: 9px 13px; border-radius: 12px; border: 1px solid var(--hair);
    background: var(--surface-2); color: var(--ink); font-size: 12.5px; font-weight: 550;
    cursor: pointer; white-space: nowrap; text-decoration: none;
  }
  .btn-primary:active, .btn-subtle:active { transform: scale(0.96); }

  #tab-pad.active { flex: 1 1 auto; min-height: 0; gap: 10px; }
  .chassis {
    flex: 1 1 auto; min-height: 320px; width: 100%; max-width: 100%; min-width: 0;
    display: flex; flex-direction: column;
    border-radius: 24px; overflow: hidden;
    background: linear-gradient(180deg, #11141B 0%, #0A0C10 100%);
    border: 1px solid var(--hair);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.08), 0 16px 40px rgba(0,0,0,0.55);
  }
  .chassis.bottom-clicks { flex-direction: column-reverse; }
  .click-arc {
    flex: 0 0 60px; width: 100%; display: grid; grid-template-columns: minmax(0, 1fr) 62px minmax(0, 1fr);
    background: linear-gradient(180deg, #171B24 0%, #11141B 100%);
    border-bottom: 1px solid var(--hair);
  }
  .chassis.bottom-clicks .click-arc {
    border-bottom: none; border-top: 1px solid var(--hair);
    background: linear-gradient(180deg, #11141B 0%, #171B24 100%);
  }
  .mouse-btn {
    border: none; background: transparent; color: rgba(242,244,248,0.68); min-width: 0;
    font-size: 12px; font-weight: 550; letter-spacing: -0.01em; cursor: pointer;
    display: flex; align-items: center; justify-content: center; gap: 5px;
    transition: background .1s ease, color .1s ease; white-space: nowrap;
    touch-action: manipulation; user-select: none; -webkit-user-select: none;
  }
  .mouse-btn + .mouse-btn { border-left: 1px solid var(--hair); }
  .mouse-btn:active { background: rgba(255,255,255,0.08); color: #FFFFFF; }
  .scroll-wheel {
    position: relative; border-left: 1px solid var(--hair); border-right: 1px solid var(--hair);
    background: radial-gradient(circle at 50% 50%, #1F2430, #12151C);
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px;
    touch-action: none; user-select: none; -webkit-user-select: none; cursor: ns-resize;
  }
  .wheel-notch { width: 22px; height: 2px; border-radius: 2px; background: rgba(255,255,255,0.20); }
  .wheel-notch.mid { background: rgba(56,189,248,0.65); width: 26px; }
  .pad-surface {
    position: relative; flex: 1 1 auto; min-height: 220px;
    background-color: #06080B;
    background-image: radial-gradient(rgba(255,255,255,0.065) 1px, transparent 1px);
    background-size: 18px 18px;
    touch-action: none; overscroll-behavior: none; user-select: none; -webkit-user-select: none;
    display: flex; align-items: center; justify-content: center; overflow: hidden;
  }
  .pad-gesture-badge {
    position: absolute; top: 10px; right: 10px; z-index: 5; pointer-events: none;
    padding: 4px 9px; border-radius: 999px;
    background: rgba(12, 14, 20, 0.86); border: 1px solid var(--hair-hi);
    font-size: 10.5px; font-weight: 600; color: var(--muted); letter-spacing: 0.01em;
    font-variant-numeric: tabular-nums; transition: color .14s ease, border-color .14s ease;
  }
  .pad-gesture-badge.live { color: #7DD3FC; border-color: rgba(56,189,248,0.4); }
  .pad-macro-strip {
    display: flex; align-items: center; gap: 6px; overflow-x: auto; padding: 2px 0;
    scrollbar-width: none; -webkit-overflow-scrolling: touch; flex: 0 0 auto;
  }
  .pad-macro-strip::-webkit-scrollbar { display: none; }
  .macro-btn {
    flex: 0 0 auto; padding: 7px 11px; border-radius: 12px;
    border: 1px solid var(--hair); border-top-color: var(--hair-hi);
    background: var(--metal); color: var(--ink); font-size: 11.5px; font-weight: 600;
    cursor: pointer; white-space: nowrap; display: inline-flex; align-items: center; gap: 5px;
    box-shadow: 0 2px 6px rgba(0,0,0,0.45);
  }
  .macro-btn:active { transform: scale(0.95); }
  .macro-btn.active { border-color: rgba(56,189,248,0.42); color: #7DD3FC; }
  .pad-popover {
    display: none; flex-direction: column; gap: 8px; padding: 12px;
    border-radius: 18px; background: #10131B;
    border: 1px solid var(--hair-hi); box-shadow: 0 12px 28px rgba(0,0,0,0.65);
  }
  .pad-popover.open { display: flex; }
  .pad-halo {
    position: absolute; width: 130px; height: 130px; border-radius: 50%; pointer-events: none;
    background: radial-gradient(circle, rgba(255,255,255,0.12) 0%, rgba(56,189,248,0.06) 42%, transparent 72%);
    transform: translate(-50%,-50%); opacity: 0; transition: opacity .18s ease;
  }
  .pad-hint {
    text-align: center; pointer-events: none; padding: 14px 18px; max-width: 90%;
    color: rgba(203,210,224,0.42); font-size: 11.5px; line-height: 1.5; white-space: normal;
    transition: opacity .35s ease;
  }
  .pad-hint.hidden { opacity: 0; }
  .pad-ripple {
    position: absolute; width: 38px; height: 38px; border-radius: 50%; pointer-events: none;
    border: 1px solid rgba(255,255,255,0.6); transform: translate(-50%,-50%) scale(0.45); opacity: 0.8;
    animation: rip .34s ease-out forwards;
  }
  @keyframes rip { to { transform: translate(-50%,-50%) scale(1.9); opacity: 0; } }
  .kbd-drawer {
    display: none; flex-direction: column; gap: 8px;
    padding: 10px 12px; border-radius: 18px;
    background: var(--surface); border: 1px solid var(--hair);
  }
  .kbd-drawer.open { display: flex; }
  .kbd-keys { display: flex; gap: 6px; overflow-x: auto; padding-bottom: 2px; }
  .kbd-keys::-webkit-scrollbar { display: none; }
  .kbtn {
    padding: 7px 11px; border-radius: 9px; border: 1px solid var(--hair);
    background: var(--surface-2); color: var(--ink); font-size: 11.5px; font-weight: 550;
    cursor: pointer; white-space: nowrap; flex: 0 0 auto;
  }
  .kbtn:active { background: rgba(255,255,255,0.16); }

  .media-stage {
    position: relative; overflow: hidden; border-radius: 22px; padding: 15px 16px 13px;
    background: linear-gradient(180deg, #090B0F 0%, #050608 100%);
    border: 1px solid var(--hair); border-top-color: rgba(255,255,255,0.14);
    box-shadow: inset 0 2px 14px rgba(0,0,0,0.85), 0 8px 24px rgba(0,0,0,0.48);
  }
  .np-glow {
    position: absolute; inset: -36px; z-index: 0; pointer-events: none;
    background-size: cover; background-position: center;
    filter: blur(48px) saturate(1.4); opacity: 0; transition: opacity .4s ease;
  }
  .np-content { position: relative; z-index: 1; display: flex; flex-direction: column; gap: 11px; }
  .np-top { display: flex; align-items: center; gap: 13px; }
  .np-art {
    width: 64px; height: 64px; border-radius: 15px; overflow: hidden; flex: 0 0 auto;
    background: radial-gradient(circle at 50% 50%, #1B1F2A 0%, #090A0E 70%);
    border: 1px solid var(--hair-hi);
    display: flex; align-items: center; justify-content: center;
    box-shadow: 0 10px 24px rgba(0,0,0,0.55);
  }
  .np-art img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .vinyl-disc {
    width: 42px; height: 42px; border-radius: 50%;
    background: repeating-radial-gradient(circle at 50% 50%, #1E2330 0 2px, #0C0E13 2px 5px);
    border: 1px solid rgba(255,255,255,0.14);
    display: flex; align-items: center; justify-content: center;
  }
  .vinyl-disc::after { content: ''; width: 9px; height: 9px; border-radius: 50%; background: #07080A; border: 1px solid rgba(255,255,255,0.3); }
  .np-info { min-width: 0; flex: 1; }
  .np-track { font-size: 16px; font-weight: 650; letter-spacing: -0.025em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .np-artist { font-size: 12.5px; color: var(--muted); margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .np-lyric { font-size: 11.5px; color: #7DD3FC; margin-top: 4px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .scrub-wrap { display: flex; flex-direction: column; gap: 4px; }
  .scrub-track { position: relative; height: 22px; display: flex; align-items: center; cursor: pointer; touch-action: none; }
  .oled-wave { width: 100%; height: 20px; display: block; }
  .scrub-times { display: flex; justify-content: space-between; font-size: 10.5px; color: var(--muted); font-variant-numeric: tabular-nums; }

  .puck-section { display: flex; flex-direction: column; align-items: center; gap: 12px; padding: 2px 0; }
  .remote-puck {
    position: relative; width: 206px; height: 206px; border-radius: 50%;
    background:
      repeating-conic-gradient(from 0deg, rgba(255,255,255,0.015) 0deg 2deg, transparent 2deg 6deg),
      radial-gradient(120% 120% at 28% 18%, #282D3B 0%, #141720 45%, #0B0D12 85%);
    border: 1px solid rgba(255,255,255,0.16);
    box-shadow: inset 0 2px 2px rgba(255,255,255,0.14), inset 0 -4px 12px rgba(0,0,0,0.65), 0 18px 34px rgba(0,0,0,0.6);
    display: flex; align-items: center; justify-content: center;
  }
  .remote-puck::before {
    content: ''; position: absolute; inset: 12px; border-radius: 50%; pointer-events: none;
    border: 1px solid rgba(255,255,255,0.045);
  }
  .puck-dir {
    position: absolute; border: none; background: transparent; color: rgba(242,244,248,0.78);
    width: 58px; height: 44px; border-radius: 16px; cursor: pointer;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px;
    font-size: 10px; font-weight: 650; letter-spacing: 0.02em; transition: color .1s ease, background .1s ease;
  }
  .puck-dir:active { color: #FFFFFF; background: rgba(255,255,255,0.1); transform: scale(0.94); }
  .puck-n { top: 8px; left: 50%; transform: translateX(-50%); }
  .puck-s { bottom: 8px; left: 50%; transform: translateX(-50%); }
  .puck-w { left: 8px; top: 50%; transform: translateY(-50%); }
  .puck-e { right: 8px; top: 50%; transform: translateY(-50%); }
  .puck-center {
    width: 78px; height: 78px; border-radius: 50%;
    background: radial-gradient(circle at 35% 28%, #1C202B 0%, #0D0F14 78%);
    border: 1px solid rgba(255,255,255,0.18);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.75), 0 4px 14px rgba(0,0,0,0.55);
    color: var(--ink); cursor: pointer;
    display: flex; align-items: center; justify-content: center;
    transition: transform .1s ease, border-color .15s ease;
  }
  .puck-center:active { transform: scale(0.93); border-color: rgba(56,189,248,0.45); }
  .deck-remote-strip {
    display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 7px; width: 100%;
  }
  .hw-keycap {
    border: 1px solid var(--hair); border-top-color: var(--hair-hi);
    background: var(--metal); color: var(--ink); border-radius: 13px;
    padding: 9px 4px; font-size: 11px; font-weight: 600; cursor: pointer;
    display: flex; align-items: center; justify-content: center; gap: 4px;
    box-shadow: 0 3px 8px rgba(0,0,0,0.45); min-width: 0; white-space: nowrap;
  }
  .hw-keycap:active { transform: scale(0.95); }
  .hw-keycap.danger { border-color: rgba(255,69,58,0.36); color: #FF8A82; background: rgba(255,69,58,0.1); }
  .led-strip {
    display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 8px;
    padding: 9px 11px; border-radius: 16px;
    background: #0A0C10; border: 1px solid var(--hair);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.65);
  }
  .led-cell { display: flex; flex-direction: column; gap: 4px; min-width: 0; }
  .led-hdr { display: flex; justify-content: space-between; font-size: 10.5px; color: var(--muted); font-variant-numeric: tabular-nums; }
  .led-hdr b { color: var(--ink); font-weight: 650; }
  .led-rail { height: 4px; border-radius: 99px; background: rgba(255,255,255,0.08); overflow: hidden; }
  .led-bar { height: 100%; width: 0%; border-radius: 99px; background: var(--accent); transition: width .25s ease; }

  .sync-bento { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 9px; width: 100%; }
  .bento-drop {
    padding: 13px 12px; border-radius: 20px; min-width: 0;
    background: linear-gradient(180deg, #131720 0%, #0A0C10 100%);
    border: 1px dashed rgba(56,189,248,0.36);
    display: flex; flex-direction: column; align-items: flex-start; gap: 8px;
    cursor: pointer; text-align: left; color: var(--ink);
  }
  .bento-drop:active { transform: scale(0.98); background: #161A24; }
  .bento-clip {
    padding: 13px 12px; border-radius: 20px; min-width: 0;
    background: var(--metal); border: 1px solid var(--hair); border-top-color: var(--hair-hi);
    display: flex; flex-direction: column; justify-content: space-between; gap: 8px;
  }
  .led-pill {
    display: inline-flex; align-items: center; gap: 5px; padding: 5px 9px; border-radius: 999px;
    font-size: 11px; font-weight: 600; border: 1px solid var(--hair); background: #0A0C10; color: var(--muted); cursor: pointer;
  }
  .led-dot { width: 6px; height: 6px; border-radius: 50%; background: rgba(255,255,255,0.22); }
  .led-pill.on { color: #86EFAC; border-color: rgba(48,209,88,0.36); }
  .led-pill.on .led-dot { background: var(--emerald); box-shadow: 0 0 8px rgba(48,209,88,0.8); }
  .portal-ring {
    width: 46px; height: 46px; border-radius: 50%; flex: 0 0 auto;
    border: 1px solid var(--hair-hi); background: rgba(56,189,248,0.09); color: #7DD3FC;
    display: flex; align-items: center; justify-content: center;
  }
  .seg-bar {
    display: grid; grid-template-columns: 1fr 1fr; padding: 3px; border-radius: 14px;
    background: var(--surface); border: 1px solid var(--hair); width: 100%;
  }
  .seg-btn { border: none; background: transparent; color: var(--muted); border-radius: 11px; padding: 8px; font-size: 12.5px; font-weight: 600; cursor: pointer; }
  .seg-btn.active { background: var(--surface-2); color: var(--ink); box-shadow: inset 0 1px 0 rgba(255,255,255,0.07); }
  .timeline { display: flex; flex-direction: column; width: 100%; }
  .tl-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; padding: 11px 4px; border-bottom: 1px solid rgba(255,255,255,0.055); }
  .tl-row:last-child { border-bottom: none; }
  .tl-main { min-width: 0; flex: 1; }
  .tl-txt { font-size: 13px; color: var(--ink); word-break: break-word; line-height: 1.35; }
  .tl-sub { font-size: 11px; color: var(--muted); margin-top: 2px; }
  .thumb-sm { width: 40px; height: 40px; border-radius: 9px; object-fit: cover; flex: 0 0 auto; border: 1px solid var(--hair); }
  .shelf-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 9px; width: 100%; }
  .shelf-card {
    background: #0D1016; border: 1px solid var(--hair); border-top-color: rgba(255,255,255,0.12);
    border-radius: 16px; padding: 9px; display: flex; flex-direction: column; gap: 7px; min-width: 0;
  }
  .shelf-thumb {
    width: 100%; height: 84px; border-radius: 11px; object-fit: cover;
    background: #07080B; border: 1px solid rgba(255,255,255,0.06);
    display: flex; align-items: center; justify-content: center; overflow: hidden;
  }
  .shelf-thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .cc-bento { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; width: 100%; }
  .cc-tile {
    padding: 11px 12px; border-radius: 18px; min-width: 0;
    background: var(--metal); border: 1px solid var(--hair); border-top-color: var(--hair-hi);
    display: flex; align-items: center; gap: 10px; cursor: pointer; text-align: left; color: var(--ink);
  }
  .cc-tile:active { transform: scale(0.97); }
  .cc-tile.active { background: linear-gradient(180deg, #16263A 0%, #0E1826 100%); border-color: rgba(56,189,248,0.4); }
  .cc-tile.good { background: linear-gradient(180deg, #132C1E 0%, #0C1B12 100%); border-color: rgba(48,209,88,0.38); }
  .cc-tile.danger { background: linear-gradient(180deg, #32161A 0%, #1F0D10 100%); border-color: rgba(255,69,58,0.4); }
  .cc-ico {
    width: 32px; height: 32px; border-radius: 50%; flex: 0 0 auto;
    background: rgba(255,255,255,0.08); display: flex; align-items: center; justify-content: center;
  }
  .cc-tile.active .cc-ico { background: var(--accent); color: #050608; }
  .cc-tile.good .cc-ico { background: var(--emerald); color: #050608; }
  .cc-tile.danger .cc-ico { background: var(--danger); color: #FFFFFF; }
  .fader-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px; width: 100%; min-width: 0; }
  .fader-well {
    position: relative; height: 158px; border-radius: 26px; overflow: hidden; min-width: 0;
    background: #0A0C11; border: 1px solid var(--hair);
    box-shadow: inset 0 3px 12px rgba(0,0,0,0.8);
    touch-action: none; user-select: none; -webkit-user-select: none; cursor: ns-resize;
  }
  .fader-well.disabled { opacity: 0.42; cursor: not-allowed; }
  .fader-fill {
    position: absolute; left: 0; right: 0; bottom: 0; height: 50%;
    background: linear-gradient(180deg, rgba(226,232,240,0.34) 0%, rgba(148,163,184,0.16) 100%);
    border-top: 1px solid rgba(255,255,255,0.42);
    transition: height 40ms linear; pointer-events: none;
  }
  .fader-ui {
    position: relative; z-index: 2; height: 100%; pointer-events: none;
    display: flex; flex-direction: column; justify-content: space-between; align-items: center;
    padding: 14px 8px;
  }
  .fader-lbl { font-size: 11.5px; font-weight: 550; color: rgba(242,244,248,0.72); white-space: nowrap; }
  .fader-pct { font-size: 14px; font-weight: 650; font-variant-numeric: tabular-nums; color: #FFFFFF; }
  .pwr-bar { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 8px; width: 100%; min-width: 0; }
  .pwr-tile {
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 6px; min-width: 0; overflow: hidden;
    padding: 12px 4px; border-radius: 17px;
    background: var(--surface); border: 1px solid var(--hair);
    color: var(--ink); font-size: 11.5px; font-weight: 550; cursor: pointer; white-space: nowrap;
  }
  .pwr-tile:active { transform: scale(0.95); background: var(--surface-2); }
  .pwr-tile.warn { color: #FFB84D; }
  .pwr-tile.danger { color: #FF7B73; border-color: rgba(255,69,58,0.22); }
  details.clean-fold { background: var(--surface); border: 1px solid var(--hair); border-radius: 18px; padding: 11px 14px; }
  details.clean-fold summary { list-style: none; cursor: pointer; display: flex; align-items: center; justify-content: space-between; font-size: 13px; font-weight: 600; color: var(--ink); }
  details.clean-fold summary::-webkit-details-marker { display: none; }
  .fold-body { margin-top: 12px; display: flex; flex-direction: column; gap: 10px; }
  input[type=range].sleek-range { -webkit-appearance: none; appearance: none; flex: 1; height: 5px; border-radius: 99px; background: rgba(255,255,255,0.14); outline: none; touch-action: none; }
  input[type=range].sleek-range::-webkit-slider-thumb { -webkit-appearance: none; width: 16px; height: 16px; border-radius: 50%; background: #E9ECF2; border: none; }

  .dock-wrap {
    flex: 0 0 auto; z-index: 50; display: flex; justify-content: center;
    padding: 6px 14px max(12px, var(--safe-bot));
    background: rgba(7, 8, 10, 0.92);
    backdrop-filter: blur(22px); -webkit-backdrop-filter: blur(22px);
    border-top: 1px solid rgba(255,255,255,0.065);
  }
  .dock { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 4px; width: 100%; max-width: 440px; padding: 3px; border-radius: 20px; background: var(--surface); border: 1px solid var(--hair); }
  .dock-btn {
    border: none; background: transparent; color: var(--muted); border-radius: 16px;
    min-width: 0; padding: 7px 4px; font-size: 11px; font-weight: 550; cursor: pointer;
    display: flex; flex-direction: column; align-items: center; gap: 3px; white-space: nowrap;
  }
  .dock-btn.active { background: #1B1F29; color: #FFFFFF; box-shadow: inset 0 1px 0 rgba(255,255,255,0.10); }

  .toast {
    position: fixed; left: 50%; top: calc(var(--safe-top) + 52px); transform: translateX(-50%);
    z-index: 95; padding: 8px 15px; border-radius: 999px;
    background: #161922; border: 1px solid var(--hair-hi); color: var(--ink);
    font-size: 12px; font-weight: 550; display: none; box-shadow: 0 10px 26px rgba(0,0,0,0.65); white-space: nowrap;
  }
  .modal-bg { position: fixed; inset: 0; z-index: 100; background: rgba(0,0,0,0.82); backdrop-filter: blur(12px); -webkit-backdrop-filter: blur(12px); display: none; align-items: center; justify-content: center; padding: 18px; }
  .modal-card { width: 100%; max-width: 520px; background: var(--surface); border: 1px solid var(--hair-hi); border-radius: 22px; padding: 16px; text-align: center; }
  .modal-card img { width: 100%; max-height: 62vh; object-fit: contain; border-radius: 14px; border: 1px solid var(--hair); }
  .sheet-bg { position: fixed; inset: 0; z-index: 110; background: rgba(0,0,0,0.66); backdrop-filter: blur(8px); -webkit-backdrop-filter: blur(8px); display: none; align-items: flex-end; justify-content: center; padding: 14px 14px max(16px, var(--safe-bot)); }
  .sheet-bg.open { display: flex; animation: fadeIn .15s ease-out; }
  .sheet-box { width: 100%; max-width: 440px; display: flex; flex-direction: column; gap: 9px; }
  .sheet-card { background: #161921; border: 1px solid var(--hair-hi); border-radius: 22px; padding: 16px; text-align: center; }
  .sheet-title { font-size: 16px; font-weight: 650; letter-spacing: -0.02em; }
  .sheet-sub { font-size: 12.5px; color: var(--muted); margin: 5px 0 14px; line-height: 1.4; }
  .sheet-confirm { width: 100%; padding: 13px; border-radius: 14px; border: none; background: var(--danger); color: #FFFFFF; font-size: 14.5px; font-weight: 650; cursor: pointer; }
  .sheet-confirm.amber { background: var(--amber); color: #07080A; }
  .sheet-cancel { width: 100%; padding: 13px; border-radius: 18px; border: 1px solid var(--hair-hi); background: #161921; color: var(--ink); font-size: 14.5px; font-weight: 600; cursor: pointer; }
</style>
</head>
<body>
<div id="toast" class="toast"></div>

<div id="shotModal" class="modal-bg" onclick="if(event.target===this)this.style.display='none'">
  <div class="modal-card">
    <div class="section-row" style="margin-bottom:10px;"><span style="font-size:13.5px;font-weight:600;">PC Screenshot</span><button class="btn-subtle" onclick="document.getElementById('shotModal').style.display='none'">Close</button></div>
    <img id="shotImg" src="" alt="PC Screenshot">
    <div style="display:flex;gap:8px;justify-content:center;margin-top:12px;">
      <a id="shotDl" class="btn-primary" download="meniq-screen.jpg" href="#">Save Photo</a>
      <button class="btn-subtle" onclick="copyShotImg()">Copy Image</button>
    </div>
  </div>
</div>

<div id="audioSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card" style="text-align:left;">
      <div class="sheet-title" style="margin-bottom:10px;">Audio Output Device</div>
      <div id="audioSheetList" style="display:flex;flex-direction:column;gap:7px;"></div>
    </div>
    <button class="sheet-cancel" onclick="document.getElementById('audioSheet').classList.remove('open')">Done</button>
  </div>
</div>

<div id="confirmSheet" class="sheet-bg" onclick="if(event.target===this)closeSheet()">
  <div class="sheet-box">
    <div class="sheet-card">
      <div id="sheetTitle" class="sheet-title">Confirm Action</div>
      <div id="sheetSub" class="sheet-sub">Runs immediately on your PC.</div>
      <button id="sheetConfirmBtn" class="sheet-confirm" onclick="runSheetAction()">Confirm</button>
    </div>
    <button class="sheet-cancel" onclick="closeSheet()">Cancel</button>
  </div>
</div>

<div class="shell">
  <header class="topbar">
    <div class="brand-row">
      <div class="brand-mark">
        <svg width="14" height="14" viewBox="0 0 24 24" fill="none"><path d="M4 17C4 9 8.4 7.5 11.2 12.2C12.2 14 13.4 14 14.4 12.2C17.2 7.5 20 9.2 20 17" stroke="#F2F4F8" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/><path d="M9.6 10.6C11.4 13.4 13.8 13.4 15.6 10.6" stroke="#38BDF8" stroke-width="1.5" stroke-linecap="round"/></svg>
      </div>
      <div class="brand-name">meniq<span class="brand-pc">&middot; {{safePc}}</span></div>
    </div>
    <div id="connPill" class="status-chip warn"><span class="sdot"></span><span id="connTxt">Syncing</span></div>
  </header>

  <main class="stage">
    <div id="relinkCard" class="relink-panel" style="display:none;">
      <div class="section-row" style="margin-bottom:6px;">
        <span style="font-size:13.5px;font-weight:600;color:#FFB84D;">Re-link PC</span>
        <span class="quiet-txt">6-digit PIN from Notch &rarr; Phone</span>
      </div>
      <div class="text-bar">
        <input id="pinInput" class="text-in" type="tel" inputmode="numeric" maxlength="6" placeholder="6-digit PIN" onkeydown="if(event.key==='Enter'){submitRelinkPin();}">
        <button class="btn-primary" onclick="submitRelinkPin()">Pair</button>
      </div>
      <div id="pinErr" style="display:none;margin-top:6px;font-size:11.5px;color:#FF7B73;"></div>
    </div>

    <!-- TAB 1: DECK (Recessed OLED Bezel + Brushed-Metal iPod Click Wheel + LED Telemetry) -->
    <section id="tab-deck" class="tab-pane active">
      <div class="media-stage">
        <div id="npGlow" class="np-glow"></div>
        <div class="np-content">
          <div class="section-row">
            <span id="npApp" class="quiet-txt">Desktop Audio</span>
            <button id="outDevPill" class="pill" style="padding:4px 10px;font-size:11px;max-width:58%;" onclick="openAudioSheet()">Audio Output</button>
          </div>
          <div class="np-top">
            <div id="npArt" class="np-art"><div class="vinyl-disc"></div></div>
            <div class="np-info">
              <div id="npTitle" class="np-track">Nothing Playing</div>
              <div id="npArtist" class="np-artist">Start playback on PC</div>
              <div id="npLyric" class="np-lyric"></div>
            </div>
          </div>
          <div class="scrub-wrap">
            <div id="scrubTrack" class="scrub-track">
              <canvas id="oledWaveCanvas" class="oled-wave" width="600" height="40"></canvas>
            </div>
            <div class="scrub-times"><span id="posTxt">0:00</span><span id="durTxt">0:00</span></div>
          </div>
        </div>
      </div>

      <div class="puck-section">
        <div class="remote-puck">
          <button class="puck-dir puck-n" aria-label="Volume Up" onclick="stepVol(8)">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>
            <span>VOL</span>
          </button>
          <button class="puck-dir puck-s" aria-label="Volume Down" onclick="stepVol(-8)">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><line x1="5" y1="12" x2="19" y2="12"/></svg>
            <span>VOL</span>
          </button>
          <button class="puck-dir puck-w" aria-label="Rewind 10s" onclick="mediaRemote('back10')">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polyline points="11 17 6 12 11 7"/><polyline points="18 17 13 12 18 7"/></svg>
            <span>10s</span>
          </button>
          <button class="puck-dir puck-e" aria-label="Forward 10s" onclick="mediaRemote('fwd10')">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polyline points="13 17 18 12 13 7"/><polyline points="6 17 11 12 6 7"/></svg>
            <span>10s</span>
          </button>
          <button id="playBtn" class="puck-center" aria-label="Play or Pause" onclick="act('playpause')">
            <svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor"><polygon points="7 5 19 12 7 19 7 5"/></svg>
          </button>
        </div>

        <div class="pill-row" style="justify-content:center;">
          <button class="hw-keycap" style="padding:6px 14px;" onclick="act('prev')" aria-label="Previous Track">Prev Track</button>
          <button class="hw-keycap" style="padding:6px 14px;" onclick="act('next')" aria-label="Next Track">Next Track</button>
        </div>

        <div class="deck-remote-strip">
          <button id="muteOutBtn" class="hw-keycap" onclick="act('mute_out')">Mute</button>
          <button class="hw-keycap" onclick="mediaRemote('fullscreen')">Fullscreen</button>
          <button class="hw-keycap" onclick="captureShot()">Screenshot</button>
          <button id="deckMicTile" class="hw-keycap" onclick="act('mute_mic')">Mic</button>
        </div>
      </div>

      <div class="led-strip">
        <div class="led-cell">
          <div class="led-hdr"><span>CPU</span><b id="ledCpuTxt">0%</b></div>
          <div class="led-rail"><div id="ledCpuBar" class="led-bar"></div></div>
        </div>
        <div class="led-cell">
          <div class="led-hdr"><span>GPU</span><b id="ledGpuTxt">0%</b></div>
          <div class="led-rail"><div id="ledGpuBar" class="led-bar"></div></div>
        </div>
        <div class="led-cell">
          <div class="led-hdr"><span>RAM <span id="ledBatBadge" style="opacity:0.65;"></span></span><b id="ledRamTxt">0%</b></div>
          <div class="led-rail"><div id="ledRamBar" class="led-bar"></div></div>
        </div>
      </div>
      <div id="appSlots" class="pill-row" style="justify-content:center;"></div>
    </section>

    <!-- TAB 2: TRACKPAD (Ergonomic Mouse Head + Ribbed Metallic Scroll Wheel + Macro Rail) -->
    <section id="tab-pad" class="tab-pane">
      <div id="padChassis" class="chassis">
        <div class="click-arc">
          <button class="mouse-btn" onclick="sendPad('lclick')">Left Click</button>
          <div id="wheelStrip" class="scroll-wheel" title="Drag up/down to scroll or tap for middle click">
            <span class="wheel-notch"></span>
            <span class="wheel-notch mid"></span>
            <span class="wheel-notch"></span>
          </div>
          <button class="mouse-btn" onclick="sendPad('rclick')">Right Click</button>
        </div>
        <div id="padSurface" class="pad-surface">
          <div id="padGestureBadge" class="pad-gesture-badge">Ready</div>
          <div id="padHalo" class="pad-halo"></div>
          <div id="padHint" class="pad-hint">Touch anywhere &middot; 2-finger scroll &middot; Pinch zoom &middot; 3-finger switch</div>
        </div>
      </div>

      <div id="padSettingsPopover" class="pad-popover">
        <div class="section-row">
          <span style="font-size:12.5px;font-weight:650;">Trackpad Settings</span>
          <button class="btn-subtle" style="padding:4px 9px;font-size:11px;" onclick="togglePadSettings()">Done</button>
        </div>
        <div class="pill-row">
          <button id="sensBtn" class="pill active" onclick="cycleSens()">1.4x</button>
          <button id="invScrollBtn" class="pill" onclick="toggleInvertScroll()">Natural Scroll</button>
          <button id="clickPosBtn" class="pill" onclick="toggleClicksPos()">Clicks: Top</button>
        </div>
      </div>

      <div class="pad-macro-strip">
        <button class="macro-btn" onclick="act('alt_back')">Back</button>
        <button class="macro-btn" onclick="act('switch')">Alt+Tab</button>
        <button class="macro-btn" onclick="act('task_view')">Task View</button>
        <button class="macro-btn" onclick="sendPad('key',0,0,'ctrl_c')">Copy</button>
        <button class="macro-btn" onclick="sendPad('key',0,0,'ctrl_v')">Paste</button>
        <button class="macro-btn" onclick="sendPad('key',0,0,'ctrl_z')">Undo</button>
        <button id="kbdToggleBtn" class="macro-btn" onclick="toggleKbd()">Keys</button>
        <button id="padCfgBtn" class="macro-btn" onclick="togglePadSettings()">&#9881;</button>
      </div>

      <div id="kbdDrawer" class="kbd-drawer">
        <div class="kbd-keys">
          <button class="kbtn" onclick="sendPad('key',0,0,'esc')">Esc</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'tab')">Tab</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'win')">Win</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'enter')">Enter</button>
          <button class="kbtn" aria-label="Backspace" onclick="sendPad('key',0,0,'backspace')">Del</button>
        </div>
        <div class="text-bar">
          <input id="padTypeIn" class="text-in" type="text" placeholder="Type directly on PC..." onkeydown="if(event.key==='Enter'){sendTypedText();}">
          <button class="btn-primary" onclick="sendTypedText()">Send</button>
        </div>
      </div>
    </section>

    <!-- TAB 3: SYNC (2-Col AirBeam + Clipboard Bento + Send/Open Bar + 2-Col Shelf Grid) -->
    <section id="tab-clip" class="tab-pane">
      <div class="sync-bento">
        <button class="bento-drop" onclick="document.getElementById('filePick').click()">
          <div style="display:flex;align-items:center;gap:8px;">
            <div class="portal-ring" style="width:34px;height:34px;">
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 17V3"/><polyline points="7 8 12 3 17 8"/><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/></svg>
            </div>
            <span style="font-size:13.5px;font-weight:650;">AirBeam Drop</span>
          </div>
          <div id="upStatus" class="quiet-txt" style="font-size:11px;line-height:1.35;">Send photos, HEIC, videos &amp; files to Notch</div>
        </button>

        <div class="bento-clip">
          <div>
            <div style="font-size:13.5px;font-weight:650;">Clipboard Beam</div>
            <div class="quiet-txt" style="font-size:11px;margin-top:2px;">Instant iPhone &rarr; PC</div>
          </div>
          <button class="btn-primary" style="width:100%;padding:8px 10px;font-size:12px;" onclick="pasteFromIphone()">Paste Clipboard</button>
          <div style="display:flex;gap:5px;flex-wrap:wrap;">
            <button id="autoPastePill" class="led-pill on" onclick="toggleAutoPaste()"><span class="led-dot"></span><span>Auto-Paste</span></button>
            <button class="pill" style="padding:4px 8px;font-size:10.5px;" onclick="copyShortcutUrl()">Back-Tap</button>
          </div>
        </div>
      </div>
      <input id="filePick" type="file" multiple style="display:none" onchange="uploadPickedFiles(this.files)">

      <div style="display:flex;flex-direction:column;gap:7px;">
        <div class="text-bar">
          <input id="clipInput" class="text-in" type="text" placeholder="Paste text, link, or image..." onpaste="handleDirectPaste(event)" onkeydown="if(event.key==='Enter'){sendManualClip();}">
          <button class="btn-primary" style="padding:9px 12px;font-size:12px;" onclick="sendManualClip()">Send Text</button>
          <button class="btn-subtle" style="padding:9px 11px;font-size:12px;color:#7DD3FC;border-color:rgba(56,189,248,0.34);" onclick="openInputLinkOnPc()">Open Link</button>
        </div>
      </div>

      <div class="seg-bar">
        <button id="segClipBtn" class="seg-btn active" onclick="setSyncView('clip')">PC Clipboard</button>
        <button id="segShelfBtn" class="seg-btn" onclick="setSyncView('shelf')">Notch Shelf</button>
      </div>

      <div id="clipList" class="timeline"></div>
      <div id="shelfList" class="shelf-grid" style="display:none;"></div>
    </section>

    <!-- TAB 4: CONTROLS (iOS 18 2x2 Bento + Squircle Vertical Faders + Sculpted Power Console) -->
    <section id="tab-ctrl" class="tab-pane">
      <div class="cc-bento">
        <button id="ctrlMicBtn" class="cc-tile good" onclick="act('mute_mic')">
          <div class="cc-ico"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M12 1a3 3 0 0 0-3 3v8a3 3 0 0 0 6 0V4a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="23"/></svg></div>
          <div style="min-width:0;"><div style="font-size:12.5px;font-weight:650;">Mic</div><div id="ctrlMicSub" class="quiet-txt" style="font-size:11px;">Live</div></div>
        </button>
        <button id="dndToggleBtn" class="cc-tile" onclick="toggleDnd()">
          <div class="cc-ico"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/><line x1="2" y1="2" x2="22" y2="22"/></svg></div>
          <div style="min-width:0;"><div style="font-size:12.5px;font-weight:650;">Focus DND</div><div id="dndSub" class="quiet-txt" style="font-size:11px;">Off</div></div>
        </button>
        <button id="awakeTileBtn" class="cc-tile" onclick="act('awake')">
          <div class="cc-ico"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M18 8h1a4 4 0 0 1 0 8h-1"/><path d="M2 8h16v9a4 4 0 0 1-4 4H6a4 4 0 0 1-4-4V8z"/><line x1="6" y1="1" x2="6" y2="4"/><line x1="10" y1="1" x2="10" y2="4"/><line x1="14" y1="1" x2="14" y2="4"/></svg></div>
          <div style="min-width:0;"><div style="font-size:12.5px;font-weight:650;">Keep Awake</div><div id="awakeSub" class="quiet-txt" style="font-size:11px;">Off</div></div>
        </button>
        <button id="snapTileBtn" class="cc-tile" onclick="act('easy_snap')">
          <div class="cc-ico"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><rect x="3" y="3" width="8" height="8" rx="1.5"/><rect x="13" y="3" width="8" height="8" rx="1.5"/><rect x="3" y="13" width="8" height="8" rx="1.5"/><rect x="13" y="13" width="8" height="8" rx="1.5"/></svg></div>
          <div style="min-width:0;"><div style="font-size:12.5px;font-weight:650;">Easy Snap</div><div id="snapSub" class="quiet-txt" style="font-size:11px;">On</div></div>
        </button>
      </div>

      <div class="fader-grid">
        <div id="ccBrightPill" class="fader-well">
          <div id="ccBrightFill" class="fader-fill" style="height:80%"></div>
          <div class="fader-ui">
            <span class="fader-lbl">Display</span>
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="rgba(242,244,248,0.88)" stroke-width="1.5" stroke-linecap="round"><circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32l1.41 1.41M2 12h2m16 0h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"/></svg>
            <span id="brightNum" class="fader-pct">80%</span>
          </div>
          <input id="brightSlider" type="range" min="0" max="100" value="80" style="display:none">
        </div>
        <div id="ccVolPill" class="fader-well">
          <div id="ccVolFill" class="fader-fill" style="height:50%"></div>
          <div class="fader-ui">
            <span class="fader-lbl">Master Volume</span>
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="rgba(242,244,248,0.88)" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>
            <span id="ctrlVolNum" class="fader-pct">50%</span>
          </div>
          <input id="ctrlVolSlider" type="range" min="0" max="100" value="50" style="display:none">
        </div>
      </div>

      <div class="section-row" style="gap:8px;">
        <button id="ctrlMuteBtn" class="pill" onclick="act('mute_out')">Speaker On</button>
        <button id="ctrlOutBtn" class="pill" style="flex:1;justify-content:space-between;" onclick="openAudioSheet()"><span>Audio Output</span><span id="ctrlOutName" class="quiet-txt">Switch</span></button>
      </div>
      <div id="brightNote" class="quiet-txt"></div>

      <div class="deck-remote-strip">
        <button id="nightLightBtn" class="hw-keycap" onclick="act('nightlight')">Night Light</button>
        <button class="hw-keycap" onclick="act('show_desktop')">Desktop</button>
        <button class="hw-keycap" onclick="act('task_view')">Task View</button>
        <button class="hw-keycap" onclick="pwrCmd('lock')">Lock PC</button>
      </div>

      <details class="clean-fold">
        <summary>
          <span>Active Window &amp; App Mixer</span>
          <span id="fgWinTitle" class="quiet-txt" style="max-width:52%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">Desktop</span>
        </summary>
        <div class="fold-body">
          <div class="pill-row">
            <button class="btn-subtle" onclick="winAct('minimize')">Min</button>
            <button class="btn-subtle" onclick="winAct('maximize')">Max</button>
            <button class="btn-subtle" onclick="winAct('switch')">Switch</button>
            <button class="btn-subtle" style="color:#FF7B73;" onclick="openWinCloseSheet()">Close</button>
          </div>
          <div id="mixerList" class="timeline"></div>
        </div>
      </details>

      <div class="pwr-bar" style="grid-template-columns:repeat(4,minmax(0,1fr));">
        <button class="pwr-tile" onclick="pwrCmd('display_off')">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
          <span>Screen Off</span>
        </button>
        <button class="pwr-tile warn" onclick="openPowerSheet('sleep','Put PC to Sleep?','Suspends your PC to RAM cleanly.',true)">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>
          <span>Sleep</span>
        </button>
        <button class="pwr-tile warn" onclick="openPowerSheet('restart','Restart PC?','Closes running apps and reboots Windows.',true)">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M21 2v6h-6"/><path d="M21 13a9 9 0 1 1-3-7.7L21 8"/></svg>
          <span>Restart</span>
        </button>
        <button class="pwr-tile danger" onclick="openPowerSheet('shutdown','Shut Down PC?','Turns off your PC completely.',false)">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M18.36 6.64a9 9 0 1 1-12.73 0"/><line x1="12" y1="2" x2="12" y2="12"/></svg>
          <span>Shut Down</span>
        </button>
      </div>

      <div class="section-row">
        <span id="pwrTimerBadge" class="quiet-txt">Sleep Timer: Off</span>
        <button id="timerModeBtn" class="pill active" style="padding:4px 10px;font-size:11px;" onclick="toggleTimerMode()">Action: Sleep</button>
      </div>
      <div class="pill-row">
        <button class="pill" onclick="setPwrTimer(0)">Off</button>
        <button class="pill" onclick="setPwrTimer(15)">15m</button>
        <button class="pill" onclick="setPwrTimer(30)">30m</button>
        <button class="pill" onclick="setPwrTimer(60)">1h</button>
        <button class="pill" onclick="setPwrTimer(120)">2h</button>
      </div>
    </section>
  </main>

  <nav class="dock-wrap">
    <div class="dock">
      <button class="dock-btn active" onclick="switchTab('deck',this)">
        <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><polygon points="10 8.5 16 12 10 15.5 10 8.5"/></svg>
        <span>Deck</span>
      </button>
      <button class="dock-btn" onclick="switchTab('pad',this)">
        <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="3"/><line x1="3" y1="15" x2="21" y2="15"/><line x1="12" y1="15" x2="12" y2="20"/></svg>
        <span>Trackpad</span>
      </button>
      <button class="dock-btn" onclick="switchTab('clip',this)">
        <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M12 17V3"/><polyline points="7 8 12 3 17 8"/><path d="M5 17v2a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-2"/></svg>
        <span>Sync</span>
      </button>
      <button class="dock-btn" onclick="switchTab('ctrl',this)">
        <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/></svg>
        <span>Controls</span>
      </button>
    </div>
  </nav>
</div>

<script>
const URL_PARAMS = new URLSearchParams(location.search);
const SVG_PLAY = '<svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor"><polygon points="7 5 19 12 7 19 7 5"/></svg>';
const SVG_PAUSE = '<svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor"><rect x="6" y="5" width="4" height="14" rx="1"/><rect x="14" y="5" width="4" height="14" rx="1"/></svg>';
const SVG_VINYL = '<div class="vinyl-disc"></div>';

function getCookieTok(name) {
  const m = document.cookie.match(new RegExp('(?:^|; )' + name + '=([^;]*)'));
  return m ? decodeURIComponent(m[1]) : '';
}
function persistToken(t) {
  tok = (t || '').trim();
  if (!tok) return;
  try { localStorage.setItem('meniq_tok', tok); } catch {}
  try { document.cookie = 'meniq_tok=' + encodeURIComponent(tok) + '; path=/; max-age=31536000; SameSite=Lax'; } catch {}
  const ml = document.getElementById('manifestLink');
  if (ml) ml.href = '/manifest.webmanifest?token=' + encodeURIComponent(tok) + '&v=4';
}
let tok = URL_PARAMS.get('token') || URL_PARAMS.get('tok') || (() => { try { return localStorage.getItem('meniq_tok'); } catch { return ''; } })() || getCookieTok('meniq_tok') || "{{safeTok}}";
if (tok) persistToken(tok);
let authFailed = !tok && !{{localFlag}};
if (authFailed) {
  const rc = document.getElementById('relinkCard');
  if (rc) rc.style.display = 'block';
}
let st = null;
let ws = null;
let wsConnected = false;
let latencyMs = 0;
let invertScroll = localStorage.getItem('meniq_inv_scroll') === '1';
let clicksBottom = localStorage.getItem('meniq_clicks_bot') === '1';
let autoPaste = localStorage.getItem('meniq_autopaste') !== '0';
const speeds = [1.0, 1.4, 2.0, 2.6];
let speedIdx = parseInt(localStorage.getItem('meniq_speed_idx') || '1', 10) % speeds.length;
let draggingBright = false, draggingVol = false, curVol = 50, curDurSec = 0;
let syncTab = 'clip';

function toast(msg) {
  const el = document.getElementById('toast');
  el.textContent = msg; el.style.display = 'block';
  clearTimeout(el._t); el._t = setTimeout(() => el.style.display = 'none', 2300);
}
function esc(s) {
  const m = { '&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;' };
  return (s||'').replace(/[&<>"']/g, ch => m[ch]);
}
function tokQS() { return tok ? ('token=' + encodeURIComponent(tok)) : ''; }
async function api(url, opts) {
  const sep = url.includes('?') ? '&' : '?';
  return fetch(url + (tok ? sep + tokQS() : ''), opts);
}
async function act(cmd, val='', extra='') {
  try { await api('/ios/api/action?cmd=' + encodeURIComponent(cmd) + '&val=' + encodeURIComponent(val) + '&extra=' + encodeURIComponent(extra)); } catch {}
}
function sendPad(a, dx=0, dy=0, text='') {
  const msg = { type: 'pad', a, dx: Math.round(dx), dy: Math.round(dy), text };
  if (ws && ws.readyState === WebSocket.OPEN) {
    try { ws.send(JSON.stringify(msg)); return; } catch {}
  }
  api('/ios/api/pad?a=' + encodeURIComponent(a) + '&dx=' + Math.round(dx) + '&dy=' + Math.round(dy) + '&text=' + encodeURIComponent(text)).catch(()=>{});
}
function switchTab(id, btn) {
  document.querySelectorAll('.tab-pane').forEach(p => p.classList.remove('active'));
  document.querySelectorAll('.dock-btn').forEach(b => b.classList.remove('active'));
  document.getElementById('tab-' + id).classList.add('active');
  if (btn) btn.classList.add('active');
}
function setSyncView(which) {
  syncTab = which;
  document.getElementById('segClipBtn').classList.toggle('active', which === 'clip');
  document.getElementById('segShelfBtn').classList.toggle('active', which === 'shelf');
  document.getElementById('clipList').style.display = which === 'clip' ? 'flex' : 'none';
  document.getElementById('shelfList').style.display = which === 'shelf' ? 'grid' : 'none';
}
function updatePrefPills() {
  document.getElementById('invScrollBtn').classList.toggle('active', invertScroll);
  document.getElementById('sensBtn').textContent = speeds[speedIdx] + 'x';
  document.getElementById('clickPosBtn').textContent = clicksBottom ? 'Clicks: Bot' : 'Clicks: Top';
  document.getElementById('padChassis').classList.toggle('bottom-clicks', clicksBottom);
  document.getElementById('autoPastePill').classList.toggle('on', autoPaste);
}
function togglePadSettings() {
  const p = document.getElementById('padSettingsPopover');
  p.classList.toggle('open');
  document.getElementById('padCfgBtn').classList.toggle('active', p.classList.contains('open'));
}
function toggleInvertScroll() { invertScroll = !invertScroll; localStorage.setItem('meniq_inv_scroll', invertScroll ? '1' : '0'); updatePrefPills(); }
function toggleClicksPos() { clicksBottom = !clicksBottom; localStorage.setItem('meniq_clicks_bot', clicksBottom ? '1' : '0'); updatePrefPills(); }
function cycleSens() { speedIdx = (speedIdx + 1) % speeds.length; localStorage.setItem('meniq_speed_idx', String(speedIdx)); updatePrefPills(); }
function toggleAutoPaste() { autoPaste = !autoPaste; localStorage.setItem('meniq_autopaste', autoPaste ? '1' : '0'); updatePrefPills(); }
function toggleKbd() {
  const d = document.getElementById('kbdDrawer');
  d.classList.toggle('open');
  document.getElementById('kbdToggleBtn').classList.toggle('active', d.classList.contains('open'));
  if (d.classList.contains('open')) setTimeout(() => document.getElementById('padTypeIn').focus(), 60);
}
function sendTypedText() {
  const inp = document.getElementById('padTypeIn');
  if (!inp.value) return;
  sendPad('type', 0, 0, inp.value);
  inp.value = '';
}
function setVol(v) {
  curVol = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('ctrlVolSlider').value = curVol;
  document.getElementById('ctrlVolNum').textContent = curVol + '%';
  document.getElementById('ccVolFill').style.height = curVol + '%';
  clearTimeout(window._vt);
  window._vt = setTimeout(() => act('vol', curVol), 45);
}
function stepVol(delta) {
  setVol(curVol + delta);
  toast('Volume ' + curVol + '%');
}
function setBrightness(v) {
  const iv = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('brightSlider').value = iv;
  document.getElementById('brightNum').textContent = iv + '%';
  document.getElementById('ccBrightFill').style.height = iv + '%';
  clearTimeout(window._bt);
  window._bt = setTimeout(() => api('/api/system/brightness?level=' + iv, { method: 'POST' }), 55);
}
(function initControlCapsules() {
  function bindCapsule(elId, getDisabled, onChange, setDrag) {
    const el = document.getElementById(elId);
    if (!el) return;
    let active = false;
    function applyY(clientY) {
      if (getDisabled()) return;
      const r = el.getBoundingClientRect();
      const pct = Math.max(0, Math.min(100, Math.round(((r.bottom - clientY) / Math.max(1, r.height)) * 100)));
      onChange(pct);
    }
    el.addEventListener('pointerdown', e => {
      if (getDisabled()) return;
      active = true; setDrag(true);
      try { el.setPointerCapture(e.pointerId); } catch {}
      applyY(e.clientY);
    });
    el.addEventListener('pointermove', e => { if (active) applyY(e.clientY); });
    const end = () => { if (active) { active = false; setDrag(false); } };
    el.addEventListener('pointerup', end);
    el.addEventListener('pointercancel', end);
  }
  bindCapsule('ccBrightPill', () => document.getElementById('brightSlider').disabled, setBrightness, v => { draggingBright = v; });
  bindCapsule('ccVolPill', () => false, setVol, v => { draggingVol = v; });
})();

let curScrubPct = 0, curIsPlaying = false, wavePhase = 0;
function drawOledWave() {
  const cv = document.getElementById('oledWaveCanvas');
  if (!cv) return;
  const ctx = cv.getContext('2d');
  const w = cv.width, h = cv.height, cy = h * 0.5;
  ctx.clearRect(0, 0, w, h);
  const splitX = Math.max(0, Math.min(w, curScrubPct * w));
  const amp = curIsPlaying ? 5.2 : 1.0;

  // Unplayed calm track
  ctx.beginPath();
  ctx.strokeStyle = 'rgba(255,255,255,0.16)';
  ctx.lineWidth = 3;
  ctx.lineCap = 'round';
  ctx.moveTo(splitX, cy);
  ctx.lineTo(w - 2, cy);
  ctx.stroke();

  // Played wavy OLED glow line
  if (splitX > 2) {
    ctx.beginPath();
    ctx.strokeStyle = '#E9ECF2';
    ctx.lineWidth = 3.2;
    for (let x = 2; x <= splitX; x += 3) {
      const y = cy + Math.sin(x * 0.085 - wavePhase) * amp * Math.min(1, x / 16);
      if (x === 2) ctx.moveTo(x, y); else ctx.lineTo(x, y);
    }
    ctx.stroke();
  }
  ctx.fillStyle = '#38BDF8';
  ctx.beginPath();
  ctx.arc(Math.max(4, Math.min(w - 4, splitX)), cy, 4.5, 0, Math.PI * 2);
  ctx.fill();
}
setInterval(() => {
  const deckOn = document.getElementById('tab-deck').classList.contains('active');
  if (deckOn && curIsPlaying && !document.hidden) {
    wavePhase += 0.22;
    drawOledWave();
  }
}, 42);

(function initScrub() {
  const track = document.getElementById('scrubTrack');
  if (!track) return;
  let down = false;
  function seekAt(clientX) {
    if (curDurSec <= 0.5) return;
    const r = track.getBoundingClientRect();
    const pct = Math.max(0, Math.min(1, (clientX - r.left) / Math.max(1, r.width)));
    curScrubPct = pct;
    drawOledWave();
    const targetSec = pct * curDurSec;
    document.getElementById('posTxt').textContent = fmtClockSec(targetSec);
    clearTimeout(window._skt);
    window._skt = setTimeout(() => act('seek', targetSec.toFixed(1)), 50);
  }
  track.addEventListener('pointerdown', e => { down = true; try { track.setPointerCapture(e.pointerId); } catch {} seekAt(e.clientX); });
  track.addEventListener('pointermove', e => { if (down) seekAt(e.clientX); });
  const end = () => { down = false; };
  track.addEventListener('pointerup', end); track.addEventListener('pointercancel', end);
})();

(function initWheel() {
  const wheel = document.getElementById('wheelStrip');
  if (!wheel) return;
  let lastY = 0, moved = 0, down = false;
  wheel.addEventListener('touchstart', e => {
    e.preventDefault();
    down = true; moved = 0; lastY = e.touches[0].clientY;
  }, { passive: false });
  wheel.addEventListener('touchmove', e => {
    if (!down) return;
    e.preventDefault();
    const y = e.touches[0].clientY;
    const dy = y - lastY; lastY = y; moved += Math.abs(dy);
    const out = invertScroll ? -dy * 5.0 : dy * 5.0;
    if (Math.abs(out) >= 1) sendPad('fscroll', 0, out);
  }, { passive: false });
  wheel.addEventListener('touchend', e => {
    e.preventDefault();
    if (down && moved < 6) sendPad('mclick');
    down = false;
  }, { passive: false });
})();

(function initTrackpad() {
  const pad = document.getElementById('padSurface');
  const halo = document.getElementById('padHalo');
  const hint = document.getElementById('padHint');
  const gBadge = document.getElementById('padGestureBadge');
  function setGestureBadge(txt, live) {
    if (!gBadge) return;
    gBadge.textContent = txt;
    gBadge.classList.toggle('live', !!live);
  }
  let mode = '';
  let maxTouches = 0;
  let t0Ms = 0, lastTapMs = 0;
  let moved = 0;
  let lastPt = null, lastMid = null, lastDist = 0, s0Mid = null;
  let velX = 0, velY = 0, rafId = 0;
  let moveBufX = 0, moveBufY = 0, moveScheduled = false;

  function placeHalo(cx, cy, show) {
    if (!halo) return;
    if (!show) { halo.style.opacity = '0'; return; }
    const r = pad.getBoundingClientRect();
    halo.style.left = (cx - r.left) + 'px';
    halo.style.top = (cy - r.top) + 'px';
    halo.style.opacity = '1';
  }
  function ripple(clientX, clientY) {
    const r = pad.getBoundingClientRect();
    const el = document.createElement('div');
    el.className = 'pad-ripple';
    el.style.left = (clientX - r.left) + 'px';
    el.style.top = (clientY - r.top) + 'px';
    pad.appendChild(el);
    setTimeout(() => el.remove(), 380);
  }
  function flushMove() {
    moveScheduled = false;
    if (Math.abs(moveBufX) >= 1 || Math.abs(moveBufY) >= 1) {
      const dx = Math.trunc(moveBufX), dy = Math.trunc(moveBufY);
      moveBufX -= dx; moveBufY -= dy;
      if (dx || dy) sendPad('move', dx, dy);
    }
  }
  function dist(t1, t2) { return Math.hypot(t1.clientX - t2.clientX, t1.clientY - t2.clientY); }
  function mid(t1, t2) { return { x: (t1.clientX + t2.clientX) * 0.5, y: (t1.clientY + t2.clientY) * 0.5 }; }
  function stopInertia() { if (rafId) { cancelAnimationFrame(rafId); rafId = 0; } }
  function startInertia() {
    stopInertia();
    function step() {
      velX *= 0.89; velY *= 0.89;
      if (Math.abs(velX) < 1.2 && Math.abs(velY) < 1.2) return;
      const sx = Math.round(velX), sy = Math.round(velY);
      if (sx || sy) sendPad('fscroll', invertScroll ? -sx : sx, invertScroll ? -sy : sy);
      rafId = requestAnimationFrame(step);
    }
    if (Math.abs(velX) >= 3 || Math.abs(velY) >= 3) rafId = requestAnimationFrame(step);
  }

  pad.addEventListener('touchstart', e => {
    e.preventDefault();
    if (hint && !hint.classList.contains('hidden')) hint.classList.add('hidden');
    stopInertia();
    const n = e.touches.length;
    maxTouches = Math.max(maxTouches, n);
    if (n === 1 && mode === '') {
      t0Ms = performance.now(); moved = 0;
      lastPt = { x: e.touches[0].clientX, y: e.touches[0].clientY };
      placeHalo(lastPt.x, lastPt.y, true);
      if (t0Ms - lastTapMs < 240) { mode = 'drag1'; sendPad('drag_start'); setGestureBadge('Drag', true); }
      else { mode = 'move1'; setGestureBadge('Cursor', true); }
    } else if (n === 2) {
      if (mode === 'drag1') sendPad('drag_end');
      mode = 'scroll2'; t0Ms = performance.now(); moved = 0;
      lastMid = mid(e.touches[0], e.touches[1]);
      lastDist = dist(e.touches[0], e.touches[1]);
      placeHalo(lastMid.x, lastMid.y, true);
      setGestureBadge('2F Scroll', true);
      velX = 0; velY = 0;
    } else if (n >= 3) {
      mode = 'swipe3'; t0Ms = performance.now(); moved = 0;
      s0Mid = mid(e.touches[0], e.touches[1]);
      setGestureBadge('3F Switch', true);
    }
  }, { passive: false });

  pad.addEventListener('touchmove', e => {
    e.preventDefault();
    const spd = speeds[speedIdx];
    if (e.touches.length === 1 && (mode === 'move1' || mode === 'drag1') && lastPt) {
      const cx = e.touches[0].clientX, cy = e.touches[0].clientY;
      const dx = cx - lastPt.x;
      const dy = cy - lastPt.y;
      lastPt = { x: cx, y: cy };
      placeHalo(cx, cy, true);
      moved += Math.hypot(dx, dy);
      const gain = spd * (1.0 + Math.min(1.6, Math.hypot(dx, dy) * 0.035));
      moveBufX += dx * gain; moveBufY += dy * gain;
      if (!moveScheduled) { moveScheduled = true; requestAnimationFrame(flushMove); }
    } else if (e.touches.length === 2 && mode === 'scroll2' && lastMid) {
      const curMid = mid(e.touches[0], e.touches[1]);
      const curDist = dist(e.touches[0], e.touches[1]);
      const dx = curMid.x - lastMid.x;
      const dy = curMid.y - lastMid.y;
      const dd = curDist - lastDist;
      moved += Math.hypot(dx, dy);
      lastMid = curMid; lastDist = curDist;
      placeHalo(curMid.x, curMid.y, true);

      if (Math.abs(dd) > 7 && Math.abs(dd) > Math.hypot(dx, dy) * 1.35) {
        setGestureBadge('Pinch Zoom', true);
        sendPad('pinch', 0, Math.round(dd * 4));
      } else {
        setGestureBadge('2F Scroll', true);
        const wheelY = dy * 4.2;
        const wheelX = dx * 3.4;
        velX = wheelX; velY = wheelY;
        const outY = invertScroll ? -wheelY : wheelY;
        const outX = invertScroll ? -wheelX : wheelX;
        if (Math.abs(outY) >= 1 || Math.abs(outX) >= 1)
          sendPad('fscroll', outX, outY);
      }
    }
  }, { passive: false });

  pad.addEventListener('touchend', e => {
    e.preventDefault();
    const dt = performance.now() - t0Ms;
    if (e.touches.length === 0) {
      placeHalo(0, 0, false);
      setGestureBadge('Ready', false);
      if (mode === 'drag1') sendPad('drag_end');
      else if (mode === 'move1' && maxTouches === 1 && dt < 220 && moved < 10) {
        sendPad('lclick');
        lastTapMs = performance.now();
        if (e.changedTouches[0]) ripple(e.changedTouches[0].clientX, e.changedTouches[0].clientY);
      } else if (mode === 'scroll2' && maxTouches === 2 && dt < 190 && moved < 18) {
        sendPad('rclick');
        if (e.changedTouches[0]) ripple(e.changedTouches[0].clientX, e.changedTouches[0].clientY);
      } else if (mode === 'scroll2') {
        startInertia();
      } else if (mode === 'swipe3' && s0Mid && e.changedTouches[0]) {
        const dx = e.changedTouches[0].clientX - s0Mid.x;
        const dy = e.changedTouches[0].clientY - s0Mid.y;
        if (Math.abs(dx) > 45 && Math.abs(dx) > Math.abs(dy)) {
          sendPad(dx > 0 ? 'app_next' : 'app_prev');
        } else if (dy < -45) {
          sendPad('task_view');
        }
      }
      mode = ''; maxTouches = 0; lastPt = null; lastMid = null; s0Mid = null;
    }
  }, { passive: false });
})();

async function pushClipboardText(text, useAutoPaste) {
  if (!text) return;
  const r = await api('/api/clipboard', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ text, autoPaste: useAutoPaste })
  });
  if (r.ok) toast(useAutoPaste ? 'Pasted into laptop app' : 'Copied to laptop');
  else toast('Clipboard sync failed');
}
async function pasteFromIphone() {
  if (navigator.clipboard && navigator.clipboard.readText) {
    try {
      const txt = await navigator.clipboard.readText();
      if (txt) { await pushClipboardText(txt, autoPaste); return; }
    } catch {}
  }
  const inp = document.getElementById('clipInput');
  inp.focus();
  toast('Tap Paste inside the input bar');
}
async function handleDirectPaste(ev) {
  const cd = ev.clipboardData || window.clipboardData;
  if (!cd) return;
  if (cd.items) {
    for (const it of cd.items) {
      if (it.type && it.type.startsWith('image/')) {
        ev.preventDefault();
        const blob = it.getAsFile();
        const fr = new FileReader();
        fr.onload = async () => {
          const r = await api('/api/clipboard', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ imageDataUrl: fr.result, autoPaste })
          });
          toast(r.ok ? 'Image sent to laptop clipboard' : 'Image send failed');
        };
        fr.readAsDataURL(blob);
        return;
      }
    }
  }
  const txt = cd.getData('text');
  if (txt) {
    ev.preventDefault();
    document.getElementById('clipInput').value = '';
    await pushClipboardText(txt, autoPaste);
  }
}
async function sendManualClip() {
  const inp = document.getElementById('clipInput');
  if (!inp.value.trim()) return;
  const t = inp.value; inp.value = '';
  await pushClipboardText(t, autoPaste);
}
async function openInputLinkOnPc() {
  const inp = document.getElementById('clipInput');
  const u = (inp.value || '').trim();
  if (!u) { toast('Paste a URL first'); inp.focus(); return; }
  const r = await api('/api/open-url', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url: u })
  });
  if (r.ok) { inp.value = ''; toast('Opened link on PC'); }
  else toast('Invalid URL');
}
async function openPcClipUrl(idx) {
  if (!st || !st.clipboard[idx]) return;
  const u = (st.clipboard[idx].text || '').trim();
  const r = await api('/api/open-url', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url: u })
  });
  if (r.ok) toast('Opened link on PC');
}
function cleanClipLink(idx) {
  if (!st || !st.clipboard[idx]) return;
  let txt = (st.clipboard[idx].text || '').trim();
  try {
    const u = new URL(txt.includes('://') ? txt : ('https://' + txt));
    ['utm_source','utm_medium','utm_campaign','utm_term','utm_content','fbclid','gclid','si','igshid','ref'].forEach(k => u.searchParams.delete(k));
    txt = u.toString();
  } catch {}
  pushClipboardText(txt, false);
}
function isLikelyUrl(s) {
  return /^https?:\/\/\S+/i.test((s || '').trim());
}
function copyShortcutUrl() {
  const url = location.origin + '/api/clipboard?autoPaste=true&' + tokQS();
  if (navigator.clipboard) navigator.clipboard.writeText(url).then(() => toast('Shortcut URL copied')).catch(() => prompt('Copy Shortcut URL:', url));
  else prompt('Copy Shortcut URL:', url);
}
async function copyPcClip(idx) {
  if (!st || !st.clipboard[idx]) return;
  const txt = st.clipboard[idx].text || '';
  if (navigator.clipboard) {
    try { await navigator.clipboard.writeText(txt); toast('Copied to iPhone'); return; } catch {}
  }
  prompt('Copy from PC:', txt);
}

async function uploadPickedFiles(files) {
  if (!files || !files.length) return;
  const stEl = document.getElementById('upStatus');
  for (let i = 0; i < files.length; ++i) {
    const f = files[i];
    stEl.textContent = `Sending ${i + 1}/${files.length}: ${f.name}`;
    await api('/api/files/upload?name=' + encodeURIComponent(f.name), { method: 'POST', body: f });
  }
  stEl.textContent = `Delivered ${files.length} file(s) to PC Shelf`;
  toast(`Sent ${files.length} file(s)`);
  pollState();
}

async function captureShot() {
  toast('Capturing PC screen...');
  const url = '/api/screenshot?' + tokQS() + '&t=' + Date.now();
  document.getElementById('shotImg').src = url;
  document.getElementById('shotDl').href = url;
  document.getElementById('shotModal').style.display = 'flex';
}
async function copyShotImg() {
  try {
    const img = document.getElementById('shotImg');
    const r = await fetch(img.src);
    const blob = await r.blob();
    if (navigator.clipboard && window.ClipboardItem) {
      await navigator.clipboard.write([new ClipboardItem({ [blob.type || 'image/png']: blob })]);
      toast('Screenshot copied to iPhone');
      return;
    }
  } catch {}
  toast('Long-press photo to copy or tap Save');
}
function openAudioSheet() {
  document.getElementById('audioSheet').classList.add('open');
}
async function selectAudioDev(id) {
  await api('/api/audio/select?id=' + encodeURIComponent(id));
  document.getElementById('audioSheet').classList.remove('open');
  toast('Audio output switched');
  pollState();
}
async function setMixer(pid, proc, vol) {
  await api('/api/mixer/set?pid=' + pid + '&proc=' + encodeURIComponent(proc) + '&vol=' + vol);
}
async function muteMixer(pid, proc) {
  await api('/api/mixer/set?pid=' + pid + '&proc=' + encodeURIComponent(proc) + '&act=mute');
  pollState();
}
let timerMode = 'sleep';
let _sheetAction = null;
function toggleTimerMode() {
  timerMode = timerMode === 'sleep' ? 'shutdown' : 'sleep';
  document.getElementById('timerModeBtn').textContent = 'Action: ' + (timerMode === 'shutdown' ? 'Shut Down' : 'Sleep');
}
async function pwrCmd(cmd) {
  await api('/api/power/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' });
  toast('Sent: ' + cmd.replace('_', ' '));
  setTimeout(pollState, 350);
}
function openPowerSheet(cmd, title, sub, isAmber) {
  document.getElementById('sheetTitle').textContent = title;
  document.getElementById('sheetSub').textContent = sub;
  const btn = document.getElementById('sheetConfirmBtn');
  btn.textContent = title.replace('?', '');
  btn.className = isAmber ? 'sheet-confirm amber' : 'sheet-confirm';
  _sheetAction = () => pwrCmd(cmd);
  document.getElementById('confirmSheet').classList.add('open');
}
function openWinCloseSheet() {
  const title = (st && st.activeWindow && st.activeWindow.title) ? st.activeWindow.title : 'Active Window';
  document.getElementById('sheetTitle').textContent = 'Close Active App?';
  document.getElementById('sheetSub').textContent = `Sends close signal to "${title}". Unsaved edits may prompt on screen.`;
  const btn = document.getElementById('sheetConfirmBtn');
  btn.textContent = 'Close Window';
  btn.className = 'sheet-confirm';
  _sheetAction = () => winAct('close');
  document.getElementById('confirmSheet').classList.add('open');
}
function closeSheet() {
  _sheetAction = null;
  document.getElementById('confirmSheet').classList.remove('open');
}
function runSheetAction() {
  const fn = _sheetAction;
  closeSheet();
  if (fn) fn();
}
async function setPwrTimer(minutes) {
  await api(`/api/power/timer?minutes=${minutes}&mode=${encodeURIComponent(timerMode)}`, { method: 'POST' });
  toast(minutes > 0 ? `${timerMode === 'shutdown' ? 'Shutdown' : 'Sleep'} timer set: ${minutes}m` : 'Power timer cancelled');
  pollState();
}
async function toggleDnd() {
  await api('/api/system/dnd', { method: 'POST' });
  pollState();
}
async function mediaRemote(cmd) {
  await api('/api/media/remote?cmd=' + encodeURIComponent(cmd), { method: 'POST' });
}
async function winAct(cmd) {
  await api('/api/window/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' });
  setTimeout(pollState, 240);
}
function fmtClockSec(sec) {
  sec = Math.max(0, Math.floor(sec || 0));
  const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return h > 0 ? `${h}:${String(m).padStart(2,'0')}:${String(s).padStart(2,'0')}` : `${m}:${String(s).padStart(2,'0')}`;
}

function renderState(data) {
  st = data;
  const m = data.media || {};
  document.getElementById('npTitle').textContent = m.hasSession && m.title ? m.title : 'Nothing Playing';
  document.getElementById('npArtist').textContent = m.hasSession && m.artist ? m.artist : 'Start playback on PC';
  document.getElementById('npLyric').textContent = m.lyricLine || '';
  document.getElementById('npApp').textContent = m.app || 'Desktop Audio';
  document.getElementById('playBtn').innerHTML = m.isPlaying ? SVG_PAUSE : SVG_PLAY;

  curDurSec = Math.max(0, Number(m.durSec || 0));
  curIsPlaying = !!m.isPlaying;
  const pos = Math.max(0, Number(m.posSec || 0));
  document.getElementById('posTxt').textContent = fmtClockSec(pos);
  document.getElementById('durTxt').textContent = fmtClockSec(curDurSec);
  curScrubPct = curDurSec > 0 ? Math.min(1, pos / curDurSec) : 0;
  drawOledWave();

  const glow = document.getElementById('npGlow');
  if (m.albumArtB64) {
    document.getElementById('npArt').innerHTML = `<img src="data:image/jpeg;base64,${m.albumArtB64}">`;
    glow.style.backgroundImage = `url("data:image/jpeg;base64,${m.albumArtB64}")`;
    glow.style.opacity = '0.24';
  } else {
    document.getElementById('npArt').innerHTML = SVG_VINYL;
    glow.style.backgroundImage = 'none';
    glow.style.opacity = '0';
  }

  const mOut = document.getElementById('muteOutBtn');
  mOut.textContent = data.muted ? 'Muted' : 'Mute';
  mOut.classList.toggle('danger', !!data.muted);
  const micDeck = document.getElementById('deckMicTile');
  micDeck.textContent = data.micMuted ? 'Mic Muted' : 'Mic';
  micDeck.classList.toggle('danger', !!data.micMuted);

  if (!draggingVol) {
    curVol = Math.max(0, Math.min(100, Math.round(data.volume || 0)));
    document.getElementById('ctrlVolSlider').value = curVol;
    document.getElementById('ctrlVolNum').textContent = curVol + '%';
    document.getElementById('ccVolFill').style.height = curVol + '%';
  }
  if (!draggingBright) {
    const bs = document.getElementById('brightSlider');
    const br = Math.max(0, Math.min(100, Math.round(data.brightness ?? 80)));
    bs.value = br;
    bs.disabled = data.brightnessSupported === false;
    document.getElementById('ccBrightPill').classList.toggle('disabled', data.brightnessSupported === false);
    document.getElementById('brightNum').textContent = data.brightnessSupported === false ? '--' : (br + '%');
    document.getElementById('ccBrightFill').style.height = (data.brightnessSupported === false ? 0 : br) + '%';
    document.getElementById('brightNote').textContent = data.brightnessSupported === false ? 'External monitor (brightness unavailable)' : '';
  }

  const cpuV = Math.max(0, Math.min(100, data.cpu || 0));
  const gpuV = Math.max(0, Math.min(100, data.gpu || 0));
  const ramV = Math.max(0, Math.min(100, data.ram || 0));
  document.getElementById('ledCpuTxt').textContent = cpuV + '%';
  document.getElementById('ledGpuTxt').textContent = gpuV + '%';
  document.getElementById('ledRamTxt').textContent = ramV + '%';
  document.getElementById('ledCpuBar').style.width = cpuV + '%';
  document.getElementById('ledGpuBar').style.width = gpuV + '%';
  document.getElementById('ledRamBar').style.width = ramV + '%';
  document.getElementById('ledBatBadge').textContent = data.bat ? (' · ' + data.bat + '%' + (data.batChg ? '+' : '')) : '';
  document.getElementById('appSlots').innerHTML = (data.apps || []).filter(a => a.configured).map(a =>
    `<button class="pill" style="padding:4px 9px;font-size:11px;" onclick="act('launch_app','${a.index}')">${esc(a.label || 'App')}</button>`
  ).join('');

  const dndBtn = document.getElementById('dndToggleBtn');
  dndBtn.classList.toggle('active', !!data.dndOn);
  document.getElementById('dndSub').textContent = data.dndOn ? 'On' : 'Off';

  const cmBtn = document.getElementById('ctrlMuteBtn');
  cmBtn.textContent = data.muted ? 'Speaker Muted' : 'Speaker On';
  cmBtn.classList.toggle('danger', !!data.muted);

  const cmicBtn = document.getElementById('ctrlMicBtn');
  cmicBtn.classList.toggle('good', !data.micMuted);
  cmicBtn.classList.toggle('danger', !!data.micMuted);
  document.getElementById('ctrlMicSub').textContent = data.micMuted ? 'Muted' : 'Live';

  const awBtn = document.getElementById('awakeTileBtn');
  awBtn.classList.toggle('active', !!data.awakeOn);
  document.getElementById('awakeSub').textContent = data.awakeOn ? 'On' : 'Off';

  const snBtn = document.getElementById('snapTileBtn');
  snBtn.classList.toggle('active', data.snapOn !== false);
  document.getElementById('snapSub').textContent = data.snapOn !== false ? 'On' : 'Off';

  const nlBtn = document.getElementById('nightLightBtn');
  nlBtn.classList.toggle('danger', false);
  nlBtn.style.borderColor = data.nightOn ? 'rgba(255,159,10,0.45)' : '';
  nlBtn.style.color = data.nightOn ? '#FFD07A' : '';

  const activeOut = (data.audioDevices || []).find(d => d.active);
  document.getElementById('outDevPill').textContent = activeOut ? activeOut.name : 'Audio Output';
  document.getElementById('ctrlOutName').textContent = activeOut ? activeOut.name : 'Switch';
  document.getElementById('audioSheetList').innerHTML = (data.audioDevices || []).map(d =>
    `<button class="pill ${d.active ? 'active' : ''}" style="width:100%;justify-content:space-between;padding:11px 14px;" onclick="selectAudioDev('${esc(d.id)}')">
      <span>${esc(d.name)}</span><span class="quiet-txt">${d.active ? 'Active' : ''}</span>
    </button>`
  ).join('') || `<div class="quiet-txt">No audio devices reported</div>`;

  const pt = data.powerTimer || {};
  const ptBadge = document.getElementById('pwrTimerBadge');
  ptBadge.textContent = pt.active ? `Sleep Timer: ${pt.mode === 'shutdown' ? 'Shut Down' : 'Sleep'} in ${fmtClockSec(pt.remainingSec)}` : 'Sleep Timer: Off';
  ptBadge.style.color = pt.active ? '#FFB84D' : '';

  const aw = data.activeWindow || {};
  document.getElementById('fgWinTitle').textContent = aw.title || 'Desktop';

  document.getElementById('clipList').innerHTML = (data.clipboard || []).slice(0, 10).map((c, idx) => {
    const rawT = c.text || '';
    const isUrl = isLikelyUrl(rawT);
    const hasTrack = isUrl && /[?&](utm_|fbclid|gclid|si=|igshid=)/i.test(rawT);
    return `<div class="tl-row">
      ${c.imageB64 ? `<img class="thumb-sm" src="data:image/jpeg;base64,${c.imageB64}">` : ''}
      <div class="tl-main"><div class="tl-txt">${esc((rawT || c.preview || 'Image').slice(0,120))}</div><div class="tl-sub">${esc(c.source || '')}</div></div>
      <div style="display:flex;gap:5px;flex:0 0 auto;">
        ${isUrl ? `<button class="btn-subtle" style="padding:5px 8px;font-size:11px;color:#7DD3FC;" onclick="openPcClipUrl(${idx})">Open</button>` : ''}
        ${hasTrack ? `<button class="btn-subtle" style="padding:5px 8px;font-size:11px;" onclick="cleanClipLink(${idx})">Clean</button>` : ''}
        <button class="btn-subtle" style="padding:5px 9px;font-size:11px;" onclick="copyPcClip(${idx})">Copy</button>
      </div>
    </div>`;
  }).join('') || `<div class="quiet-txt" style="padding:12px 2px;">Clipboard history empty</div>`;

  document.getElementById('shelfList').innerHTML = (data.shelf || []).map(s =>
    `<div class="shelf-card">
      <div class="shelf-thumb">${s.thumbB64 ? `<img src="data:image/jpeg;base64,${s.thumbB64}">` : `<span style="font-size:12px;font-weight:700;color:#7DD3FC;letter-spacing:0.06em;">${esc((s.ext || 'FILE').toUpperCase())}</span>`}</div>
      <div style="min-width:0;">
        <div class="tl-txt" style="font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${esc(s.name)}</div>
        <div class="tl-sub" style="font-size:10.5px;">${esc(s.size)}</div>
      </div>
      <a class="btn-subtle" style="width:100%;text-align:center;padding:6px 8px;font-size:11px;" href="/api/shelf/download?idx=${s.index}&${tokQS()}" download="${esc(s.name)}">Save</a>
    </div>`
  ).join('') || `<div class="quiet-txt" style="grid-column:span 2;padding:12px 2px;">PC Shelf empty</div>`;

  document.getElementById('mixerList').innerHTML = (data.mixerApps || []).map(a =>
    `<div class="tl-row" style="flex-direction:column;align-items:stretch;gap:6px;">
      <div class="section-row">
        <span style="font-size:12.5px;font-weight:500;">${esc(a.name)}</span>
        <button class="btn-subtle" style="padding:4px 9px;font-size:11px;" onclick="muteMixer(${a.pid},'${esc(a.proc)}')">${a.muted ? 'Unmute' : 'Mute'}</button>
      </div>
      <div style="display:flex;align-items:center;gap:10px;">
        <input class="sleek-range" type="range" min="0" max="100" value="${a.vol}" oninput="setMixer(${a.pid},'${esc(a.proc)}',this.value)">
        <span class="quiet-txt" style="width:32px;text-align:right;font-variant-numeric:tabular-nums;">${a.vol}%</span>
      </div>
    </div>`
  ).join('') || `<div class="quiet-txt">No active audio streams</div>`;
}

function showRelinkCard(msg) {
  authFailed = true;
  wsConnected = false;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  if (ws) { try { ws.onclose = null; ws.close(); } catch {} ws = null; }
  const rc = document.getElementById('relinkCard');
  if (rc) rc.style.display = 'block';
  const pill = document.getElementById('connPill');
  const txt = document.getElementById('connTxt');
  if (pill) pill.classList.add('warn');
  if (txt) txt.textContent = msg || 'Pairing Required';
}

async function submitRelinkPin() {
  const pin = (document.getElementById('pinInput').value || '').trim();
  const errEl = document.getElementById('pinErr');
  errEl.style.display = 'none';
  if (!/^\d{6}$/.test(pin)) {
    errEl.textContent = 'Enter the 6-digit PIN from PC Notch -> Phone tab.';
    errEl.style.display = 'block';
    return;
  }
  try {
    const r = await fetch('/ios/api/pair?pin=' + encodeURIComponent(pin));
    const res = await r.json().catch(() => ({}));
    if (r.ok && res.token) {
      persistToken(res.token);
      authFailed = false;
      retryDelayMs = 0;
      document.getElementById('relinkCard').style.display = 'none';
      document.getElementById('pinInput').value = '';
      toast('Paired to ' + (res.pcName || 'PC'));
      forceReconnectNow();
      pollState();
    } else {
      errEl.textContent = res.error || 'Invalid 6-digit PIN.';
      errEl.style.display = 'block';
    }
  } catch {
    errEl.textContent = 'Unable to reach PC over network.';
    errEl.style.display = 'block';
  }
}

async function pollState() {
  if (authFailed) return;
  try {
    const r = await api('/ios/api/state');
    if (r.status === 401) { showRelinkCard('Re-link Required'); return; }
    if (r.ok) renderState(await r.json());
  } catch {}
}

function updateConnPill() {
  if (authFailed) return;
  const pill = document.getElementById('connPill');
  const txt = document.getElementById('connTxt');
  if (wsConnected) {
    pill.classList.remove('warn');
    txt.textContent = latencyMs > 0 ? `Connected · ${latencyMs}ms` : 'Connected';
  } else {
    pill.classList.add('warn');
    txt.textContent = 'Reconnecting';
  }
}

let wsTimer = 0, pongTimer = 0, retryDelayMs = 0;
function forceReconnectNow() {
  if (authFailed) return;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  if (ws) {
    try { ws.onclose = null; ws.onerror = null; ws.close(); } catch {}
    ws = null;
  }
  wsConnected = false;
  retryDelayMs = 0;
  updateConnPill();
  connectWs();
}

function connectWs() {
  if (authFailed) return;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  try {
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const sock = new WebSocket(`${proto}//${location.host}/ws?${tokQS()}`);
    ws = sock;
    sock.onopen = () => {
      if (ws !== sock) return;
      wsConnected = true;
      retryDelayMs = 0;
      updateConnPill();
      try { sock.send(JSON.stringify({ type: 'ping', ts: Date.now() })); } catch {}
      pushPhoneBattery(sock);
    };
    sock.onmessage = ev => {
      if (ws !== sock) return;
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === 'pong') {
          clearTimeout(pongTimer);
          if (msg.ts) latencyMs = Math.max(1, Date.now() - msg.ts);
          updateConnPill();
        } else if (msg.type === 'sync' && msg.state) {
          renderState(msg.state);
        }
      } catch {}
    };
    sock.onclose = ev => {
      if (ws !== sock) return;
      clearTimeout(pongTimer);
      wsConnected = false;
      if (ev && ev.code === 4001) {
        showRelinkCard('Re-link Required');
        return;
      }
      updateConnPill();
      retryDelayMs = retryDelayMs ? Math.min(3500, Math.round(retryDelayMs * 1.5)) : 400;
      wsTimer = setTimeout(connectWs, retryDelayMs);
    };
  } catch {
    retryDelayMs = retryDelayMs ? Math.min(3500, retryDelayMs * 1.5) : 700;
    wsTimer = setTimeout(connectWs, retryDelayMs);
  }
}

['visibilitychange', 'pageshow', 'focus', 'online'].forEach(evName => {
  window.addEventListener(evName, () => {
    if (!document.hidden && !authFailed) {
      forceReconnectNow();
      pollState();
    }
  });
});

let batMonitorAttached = false;
function pushPhoneBattery(targetWs) {
  if (!navigator.getBattery) return;
  navigator.getBattery().then(b => {
    const emit = () => {
      const s = targetWs && targetWs.readyState === WebSocket.OPEN ? targetWs : ws;
      if (!s || s.readyState !== WebSocket.OPEN) return;
      try {
        s.send(JSON.stringify({
          type: 'phone_battery',
          level: Math.round((b.level || 0) * 100),
          charging: !!b.charging,
          device: /iPhone|iPad/i.test(navigator.userAgent || '') ? 'iPhone' : 'Mobile'
        }));
      } catch {}
    };
    emit();
    if (!batMonitorAttached) {
      batMonitorAttached = true;
      try { b.addEventListener('levelchange', emit); } catch {}
      try { b.addEventListener('chargingchange', emit); } catch {}
    }
  }).catch(() => {});
}

updatePrefPills();
const initTab = URL_PARAMS.get('tab');
if (initTab && document.getElementById('tab-' + initTab)) {
  const idxMap = { pad: 0, deck: 1, clip: 2, ctrl: 3 };
  switchTab(initTab, document.querySelectorAll('.dock-btn')[idxMap[initTab] ?? 0]);
}
if (!authFailed) {
  pollState();
  connectWs();
}
setInterval(() => { if (!wsConnected && !authFailed) pollState(); }, 2500);
setInterval(() => {
  if (authFailed || document.hidden) return;
  if (ws && ws.readyState === WebSocket.OPEN) {
    try {
      clearTimeout(pongTimer);
      ws.send(JSON.stringify({ type: 'ping', ts: Date.now() }));
      pongTimer = setTimeout(() => {
        if (!authFailed && !document.hidden) forceReconnectNow();
      }, 3000);
    } catch {
      forceReconnectNow();
    }
  }
}, 4000);
</script>
</body>
</html>
""";
        }
    }
}
