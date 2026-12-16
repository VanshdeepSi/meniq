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
            string shortRaw = string.IsNullOrWhiteSpace(pcName) ? "PC" : pcName.Trim().Split(new[] { '-', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? pcName.Trim();
            if (shortRaw.Length > 8) shortRaw = shortRaw.Substring(0, 8);
            string safeShortPc = WebUtility.HtmlEncode(shortRaw.ToUpperInvariant());
            string safeTok = WebUtility.HtmlEncode(initialToken ?? "");
            string manifestHref = string.IsNullOrEmpty(initialToken)
                ? "/manifest.webmanifest?v=5"
                : $"/manifest.webmanifest?token={Uri.EscapeDataString(initialToken)}&v=5";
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
<meta name="theme-color" content="#0A0B0D">
<link rel="apple-touch-icon" sizes="180x180" href="/icons/apple-touch-icon.png?v=meniq4">
<link rel="icon" type="image/png" sizes="192x192" href="/icons/icon-192.png?v=meniq4">
<link rel="icon" href="/favicon.ico?v=meniq4">
<link rel="manifest" id="manifestLink" href="{{manifestHref}}">
<title>meniq Link</title>
<style>
  :root {
    --chassis: #0A0B0D;
    --well: #060709;
    --keycap: linear-gradient(180deg, #1A1C22 0%, #121419 100%);
    --keycap-press: linear-gradient(180deg, #101217 0%, #16181F 100%);
    --groove: rgba(255, 255, 255, 0.065);
    --spec: rgba(255, 255, 255, 0.09);
    --catch: rgba(255, 255, 255, 0.05);
    --ink: #EFECE6;
    --titanium: #7B818E;
    --orange: #FF5500;
    --emerald: #22C55E;
    --crimson: #E11D48;
    --safe-top: env(safe-area-inset-top, 10px);
    --safe-bot: env(safe-area-inset-bottom, 14px);
    --mono: ui-monospace, "SF Mono", "JetBrains Mono", Menlo, Consolas, monospace;
    --sans: -apple-system, BlinkMacSystemFont, "SF Pro Display", "SF Pro Text", sans-serif;
  }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  html, body {
    margin: 0; padding: 0; width: 100%; height: 100dvh; overflow: hidden;
    background: var(--chassis); color: var(--ink);
    font-family: var(--sans); overscroll-behavior: none;
    -webkit-font-smoothing: antialiased;
  }
  svg { display: block; flex-shrink: 0; }
  button, input { font-family: inherit; }

  .grain {
    position: fixed; inset: 0; z-index: 1; pointer-events: none; opacity: 0.028;
    background-image: url("data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='160' height='160'><filter id='n'><feTurbulence type='fractalNoise' baseFrequency='0.85' numOctaves='2' stitchTiles='stitch'/></filter><rect width='160' height='160' filter='url(%23n)'/></svg>");
  }

  .shell {
    position: relative; z-index: 2; max-width: 560px; width: 100%; height: 100dvh;
    margin: 0 auto; display: flex; flex-direction: column; overflow: hidden; min-width: 0;
  }

  .mono { font-family: var(--mono); font-variant-numeric: tabular-nums; letter-spacing: 0.06em; }
  .engraved {
    font-family: var(--mono); font-size: 9.5px; font-weight: 600;
    letter-spacing: 0.08em; text-transform: uppercase; color: var(--titanium);
  }
  .led-pin {
    width: 5px; height: 5px; border-radius: 50%; flex: 0 0 auto;
    background: rgba(255,255,255,0.14); box-shadow: inset 0 1px 1px rgba(0,0,0,0.8);
    transition: background .14s ease, box-shadow .14s ease;
  }
  .led-pin.orange { background: var(--orange); box-shadow: 0 0 7px rgba(255,85,0,0.85); }
  .led-pin.green { background: var(--emerald); box-shadow: 0 0 7px rgba(34,197,94,0.85); }

  /* Engraved Minimal Top Strip */
  .topbar {
    flex: 0 0 auto; width: 100%; min-width: 0;
    display: grid; grid-template-columns: 1fr auto 1fr; align-items: center; gap: 6px;
    padding: max(8px, var(--safe-top)) 14px 8px;
    min-height: calc(44px + var(--safe-top));
    border-bottom: 1px solid var(--groove);
    background: rgba(10, 11, 13, 0.92);
  }
  .brand-row { display: flex; align-items: center; gap: 7px; min-width: 0; }
  .brand-title { font-size: 13px; font-weight: 650; letter-spacing: -0.02em; color: var(--ink); }
  .brand-tag {
    font-family: var(--mono); font-size: 9.5px; letter-spacing: 0.07em; color: var(--titanium);
    padding: 2px 5px; border-radius: 4px; background: var(--well); border: 1px solid var(--groove);
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  }

  .hud-slot {
    display: inline-flex; align-items: center; justify-content: center; gap: 6px;
    min-width: 82px; height: 22px; padding: 0 10px; border-radius: 999px;
    background: var(--well); border: 1px solid rgba(255,85,0,0.28);
    font-family: var(--mono); font-size: 9.5px; font-weight: 600; letter-spacing: 0.08em;
    color: var(--ink); opacity: 0; transform: scale(0.95);
    transition: opacity .16s ease, transform .16s ease; pointer-events: none;
  }
  .hud-slot.show { opacity: 1; transform: scale(1); }

  .conn-btn {
    justify-self: end; border: 1px solid var(--groove); background: var(--well);
    border-radius: 999px; padding: 4px 9px; cursor: pointer;
    display: inline-flex; align-items: center; gap: 6px;
    font-family: var(--mono); font-size: 9.5px; color: var(--titanium);
    letter-spacing: 0.06em; font-variant-numeric: tabular-nums;
  }
  .conn-btn:active { transform: scale(0.96); }
  .conn-btn.live .led-pin {
    background: var(--emerald); box-shadow: 0 0 7px rgba(34,197,94,0.8);
    animation: pulseLed 2.8s ease-in-out infinite;
  }
  .conn-btn.warn .led-pin { background: var(--orange); box-shadow: 0 0 7px rgba(255,85,0,0.85); }
  .conn-btn.warn { color: #FFB38A; border-color: rgba(255,85,0,0.34); }
  @keyframes pulseLed { 0%, 100% { opacity: 1; } 50% { opacity: 0.48; } }

  /* Viewport Stage */
  .stage {
    flex: 1 1 auto; min-height: 0; min-width: 0; width: 100%;
    overflow: hidden; padding: 10px 14px 10px;
    display: flex; flex-direction: column;
  }
  .tab-pane {
    display: none; flex-direction: column; width: 100%; max-width: 100%;
    min-width: 0; min-height: 0; flex: 1 1 auto;
  }
  .tab-pane.active {
    display: flex;
    animation: tabIn 140ms cubic-bezier(0.2, 0.8, 0.2, 1);
  }
  @keyframes tabIn { from { opacity: 0; transform: translateX(4px); } to { opacity: 1; transform: none; } }

  .hw-btn {
    background: var(--keycap); border: 1px solid rgba(255,255,255,0.06);
    border-top-color: var(--spec); color: var(--ink);
    box-shadow: 0 4px 12px rgba(0,0,0,0.45);
    cursor: pointer; user-select: none; -webkit-user-select: none;
    transition: transform 110ms cubic-bezier(0.2, 0.8, 0.2, 1), box-shadow 110ms ease, border-color 110ms ease;
  }
  .hw-btn:active {
    transform: scale(0.96) translateY(1px);
    background: var(--keycap-press);
    box-shadow: 0 1px 4px rgba(0,0,0,0.6), inset 0 1px 3px rgba(0,0,0,0.5);
  }

  .recessed {
    background: var(--well); border: 1px solid rgba(255,255,255,0.045);
    border-bottom-color: var(--catch);
    box-shadow: inset 0 2px 8px rgba(0,0,0,0.85);
  }

  /* TAB 1: DECK */
  #tab-deck.active { justify-content: space-between; gap: 10px; }
  .oled-window {
    position: relative; overflow: hidden; border-radius: 16px; padding: 12px 13px 10px;
    background: var(--well); border: 1px solid rgba(255,255,255,0.07);
    border-bottom-color: var(--catch);
    box-shadow: inset 0 2px 12px rgba(0,0,0,0.92), 0 6px 16px rgba(0,0,0,0.45);
    flex: 0 0 auto;
  }
  .oled-glow {
    position: absolute; inset: -30px; z-index: 0; pointer-events: none;
    background-size: cover; background-position: center;
    filter: blur(40px) saturate(1.1); opacity: 0; transition: opacity .35s ease;
  }
  .oled-inner { position: relative; z-index: 1; display: flex; flex-direction: column; gap: 9px; }
  .oled-meta {
    display: flex; align-items: center; justify-content: space-between; gap: 8px; min-width: 0;
  }
  .oled-route-btn {
    border: none; background: transparent; padding: 0; margin: 0; cursor: pointer;
    display: inline-flex; align-items: center; gap: 5px; min-width: 0; max-width: 82%;
    font-family: var(--mono); font-size: 9.5px; font-weight: 600; letter-spacing: 0.07em;
    color: var(--titanium); text-transform: uppercase;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  }
  .oled-route-btn b { color: var(--ink); font-weight: 600; }
  .oled-body { display: flex; align-items: center; gap: 11px; min-width: 0; }
  .oled-art {
    width: 56px; height: 56px; border-radius: 10px; overflow: hidden; flex: 0 0 auto;
    background: #0F1116; border: 1px solid rgba(255,255,255,0.09);
    display: flex; align-items: center; justify-content: center;
  }
  .oled-art img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .vinyl-disc {
    width: 38px; height: 38px; border-radius: 50%;
    background: repeating-radial-gradient(circle at 50% 50%, #1C1F28 0 2px, #090A0D 2px 4px);
    border: 1px solid rgba(255,255,255,0.12);
    display: flex; align-items: center; justify-content: center;
  }
  .vinyl-disc::after { content: ''; width: 8px; height: 8px; border-radius: 50%; background: var(--orange); }
  .oled-track { font-size: 15px; font-weight: 650; letter-spacing: -0.02em; color: var(--ink); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .oled-artist { font-size: 12px; color: var(--titanium); margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .oled-lyric { font-size: 11px; color: #CFCBC4; margin-top: 3px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; min-height: 14px; }
  .ruler-wrap { display: flex; flex-direction: column; gap: 3px; }
  .ruler-track { position: relative; height: 20px; display: flex; align-items: center; cursor: pointer; touch-action: none; }
  .ruler-canvas { width: 100%; height: 18px; display: block; }
  .ruler-times {
    display: flex; justify-content: space-between; font-family: var(--mono);
    font-size: 9.5px; color: var(--titanium); font-variant-numeric: tabular-nums; letter-spacing: 0.06em;
  }

  /* Wheel Stage with 4 Diagonal Corner Keys */
  .wheel-stage {
    position: relative; width: 100%; max-width: 320px; height: 224px;
    margin: 0 auto; display: flex; align-items: center; justify-content: center; flex: 0 0 auto;
  }
  .corner-key {
    position: absolute; width: 44px; height: 44px; border-radius: 50%;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px;
    font-family: var(--mono); font-size: 8px; font-weight: 600; letter-spacing: 0.06em; color: var(--titanium);
  }
  .corner-key .led-pin { position: absolute; top: 7px; right: 7px; width: 4px; height: 4px; }
  .corner-key.tl { top: 4px; left: 4px; }
  .corner-key.tr { top: 4px; right: 4px; }
  .corner-key.bl { bottom: 4px; left: 4px; }
  .corner-key.br { bottom: 4px; right: 4px; }

  .click-wheel {
    position: relative; width: 196px; height: 196px; border-radius: 50%;
    background:
      repeating-conic-gradient(from 0deg, rgba(255,255,255,0.018) 0deg 2deg, transparent 2deg 5deg),
      radial-gradient(115% 115% at 30% 20%, #262933 0%, #14161D 52%, #0C0D11 90%);
    border: 1px solid rgba(255,255,255,0.12);
    box-shadow: inset 0 1px 2px rgba(255,255,255,0.14), inset 0 -4px 12px rgba(0,0,0,0.7), 0 16px 32px rgba(0,0,0,0.65);
    display: flex; align-items: center; justify-content: center;
    touch-action: none; user-select: none; -webkit-user-select: none;
  }
  .click-wheel::before {
    content: ''; position: absolute; inset: 14px; border-radius: 50%; pointer-events: none;
    border: 1px solid rgba(255,255,255,0.045);
  }
  .click-wheel.spinning { border-color: rgba(255,85,0,0.45); }
  .wheel-dir {
    position: absolute; border: none; background: transparent; color: var(--ink);
    width: 56px; height: 40px; border-radius: 14px; cursor: pointer;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 1px;
    font-family: var(--mono); font-size: 9px; font-weight: 650; letter-spacing: 0.06em;
  }
  .wheel-dir:active { color: var(--orange); background: rgba(255,255,255,0.06); }
  .wheel-n { top: 8px; left: 50%; transform: translateX(-50%); font-size: 14px; }
  .wheel-s { bottom: 8px; left: 50%; transform: translateX(-50%); font-size: 14px; }
  .wheel-w { left: 6px; top: 50%; transform: translateY(-50%); }
  .wheel-e { right: 6px; top: 50%; transform: translateY(-50%); }
  .wheel-center {
    position: relative; z-index: 2; width: 74px; height: 74px; border-radius: 50%;
    background: radial-gradient(circle at 38% 30%, #15171D 0%, #08090C 82%);
    border: 1px solid rgba(255,255,255,0.14);
    box-shadow: inset 0 2px 6px rgba(0,0,0,0.85), 0 4px 14px rgba(0,0,0,0.55);
    color: var(--ink); cursor: pointer;
    display: flex; align-items: center; justify-content: center;
    transition: transform 110ms cubic-bezier(0.2, 0.8, 0.2, 1), border-color 110ms ease;
  }
  .wheel-center:active { transform: scale(0.94); border-color: rgba(255,85,0,0.55); }

  .deck-sub-pills {
    display: grid; grid-template-columns: 1fr 1fr; gap: 8px; width: 100%; max-width: 320px; margin: 0 auto; flex: 0 0 auto;
  }
  .deck-pill {
    border-radius: 11px; padding: 8px 12px; display: flex; align-items: center; justify-content: center; gap: 7px;
    font-family: var(--mono); font-size: 10px; font-weight: 600; letter-spacing: 0.08em;
  }

  /* 4-Col Telemetry Strip (Zero Overlap) */
  .telem-strip {
    display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 8px;
    padding: 8px 10px; border-radius: 13px; flex: 0 0 auto;
  }
  .telem-cell { display: flex; flex-direction: column; gap: 4px; min-width: 0; }
  .telem-top { display: flex; justify-content: space-between; align-items: baseline; gap: 2px; font-family: var(--mono); font-size: 9px; letter-spacing: 0.05em; }
  .telem-k { color: var(--titanium); }
  .telem-v { color: var(--ink); font-weight: 650; font-variant-numeric: tabular-nums; }
  .telem-rail { height: 4px; border-radius: 2px; background: #14161C; overflow: hidden; position: relative; }
  .telem-fill {
    height: 100%; width: 0%;
    background: repeating-linear-gradient(90deg, #EFECE6 0 3px, transparent 3px 4px);
    transition: width .22s ease;
  }
  .telem-fill.hot { background: repeating-linear-gradient(90deg, #FF5500 0 3px, transparent 3px 4px); }

  /* TAB 2: PAD */
  #tab-pad.active { gap: 8px; }
  .mouse-chassis {
    flex: 1 1 auto; min-height: 0; width: 100%;
    display: flex; flex-direction: column; border-radius: 20px; overflow: hidden;
    background: linear-gradient(180deg, #13151B 0%, #090A0D 100%);
    border: 1px solid rgba(255,255,255,0.08);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.08), 0 12px 28px rgba(0,0,0,0.6);
  }
  .mouse-chassis.bottom-clicks { flex-direction: column-reverse; }
  .mouse-head {
    flex: 0 0 60px; width: 100%;
    display: grid; grid-template-columns: minmax(0, 1fr) 54px minmax(0, 1fr);
    background: linear-gradient(180deg, #1B1E25 0%, #12141A 100%);
    border-bottom: 1px solid var(--groove);
  }
  .mouse-chassis.bottom-clicks .mouse-head {
    border-bottom: none; border-top: 1px solid var(--groove);
    background: linear-gradient(180deg, #12141A 0%, #1B1E25 100%);
  }
  .trigger-btn {
    border: none; background: transparent; color: var(--titanium);
    font-family: var(--mono); font-size: 11px; font-weight: 650; letter-spacing: 0.08em;
    cursor: pointer; touch-action: manipulation; user-select: none; -webkit-user-select: none;
    transition: transform 80ms ease, background 80ms ease, color 80ms ease;
  }
  .trigger-btn:active { background: rgba(255,255,255,0.06); color: var(--ink); transform: translateY(1.5px); }
  .scroll-cyl {
    position: relative; overflow: hidden;
    border-left: 1px solid var(--groove); border-right: 1px solid var(--groove);
    background: linear-gradient(90deg, #0D0F13 0%, #232732 50%, #0D0F13 100%);
    box-shadow: inset 0 3px 8px rgba(0,0,0,0.85), inset 0 -3px 8px rgba(0,0,0,0.85);
    display: flex; align-items: center; justify-content: center;
    touch-action: none; cursor: ns-resize;
  }
  .scroll-knurl {
    position: absolute; inset: 4px 10px; border-radius: 6px; pointer-events: none;
    background-image: repeating-linear-gradient(180deg, rgba(255,255,255,0.22) 0 1px, rgba(0,0,0,0.65) 1px 5px);
    background-position: 0 0;
  }
  .scroll-mark { width: 18px; height: 2px; background: var(--orange); border-radius: 1px; position: relative; z-index: 2; box-shadow: 0 0 6px rgba(255,85,0,0.7); }

  .touch-deck {
    position: relative; flex: 1 1 auto; min-height: 180px;
    background: #07080A;
    touch-action: none; overscroll-behavior: none; user-select: none; -webkit-user-select: none;
    overflow: hidden;
  }
  .reticle-cross {
    position: absolute; left: 50%; top: 50%; width: 22px; height: 22px;
    transform: translate(-50%, -50%); pointer-events: none; opacity: 0.06;
  }
  .reticle-cross::before, .reticle-cross::after {
    content: ''; position: absolute; background: var(--ink);
  }
  .reticle-cross::before { left: 10px; top: 0; width: 2px; height: 22px; }
  .reticle-cross::after { top: 10px; left: 0; width: 22px; height: 2px; }
  .deck-tick { position: absolute; width: 10px; height: 10px; pointer-events: none; border-color: rgba(255,255,255,0.10); border-style: solid; }
  .dt-tl { top: 10px; left: 10px; border-width: 1px 0 0 1px; }
  .dt-tr { top: 10px; right: 10px; border-width: 1px 1px 0 0; }
  .dt-bl { bottom: 10px; left: 10px; border-width: 0 0 1px 1px; }
  .dt-br { bottom: 10px; right: 10px; border-width: 0 1px 1px 0; }

  .pad-gear-btn {
    position: absolute; top: 10px; left: 12px; z-index: 6;
    width: 26px; height: 26px; border-radius: 7px; border: 1px solid var(--groove);
    background: rgba(14,16,20,0.88); color: var(--titanium);
    display: flex; align-items: center; justify-content: center; cursor: pointer;
  }
  .pad-gear-btn.active { border-color: rgba(255,85,0,0.45); color: var(--orange); }
  .pad-status-tag {
    position: absolute; top: 12px; right: 14px; z-index: 6; pointer-events: none;
    font-family: var(--mono); font-size: 9.5px; font-weight: 600; letter-spacing: 0.08em;
    color: var(--titanium); transition: color .12s ease;
  }
  .pad-status-tag.live { color: var(--orange); }
  .pad-halo {
    position: absolute; width: 112px; height: 112px; border-radius: 50%; pointer-events: none;
    background: radial-gradient(circle, rgba(239,236,230,0.16) 0%, rgba(255,85,0,0.09) 42%, transparent 72%);
    transform: translate(-50%,-50%); opacity: 0; transition: opacity .15s ease;
  }
  .pad-ripple {
    position: absolute; width: 34px; height: 34px; border-radius: 50%; pointer-events: none;
    border: 1px solid rgba(255,85,0,0.75); transform: translate(-50%,-50%) scale(0.45); opacity: 0.85;
    animation: rip .3s ease-out forwards;
  }
  @keyframes rip { to { transform: translate(-50%,-50%) scale(1.9); opacity: 0; } }

  /* 5 Equal-Width Machined Keycaps (Zero Horizontal Overflow) */
  .fn-bar {
    flex: 0 0 auto; display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 6px; width: 100%;
  }
  .fn-key {
    border-radius: 10px; padding: 9px 2px; min-width: 0;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 3px;
    font-family: var(--mono); font-size: 8.5px; font-weight: 600; letter-spacing: 0.05em; color: var(--ink);
  }
  .fn-key.active { border-color: rgba(255,85,0,0.48); color: var(--orange); }
  .pad-popover, .kbd-drawer {
    flex: 0 0 auto; display: none; flex-direction: column; gap: 8px; padding: 10px;
    border-radius: 14px; background: #111318; border: 1px solid var(--spec);
  }
  .pad-popover.open, .kbd-drawer.open { display: flex; }
  .pill-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; min-width: 0; }
  .pill-key {
    border: 1px solid var(--groove); background: var(--well); color: var(--titanium);
    border-radius: 8px; padding: 6px 10px; font-family: var(--mono); font-size: 10px;
    font-weight: 600; letter-spacing: 0.05em; cursor: pointer; white-space: nowrap;
  }
  .pill-key.active { border-color: rgba(255,85,0,0.48); color: var(--ink); }
  .text-bar { display: flex; gap: 6px; width: 100%; min-width: 0; align-items: center; }
  .text-in {
    flex: 1 1 0; width: 0; min-width: 0; padding: 9px 11px; border-radius: 10px;
    border: 1px solid var(--groove); background: var(--well); color: var(--ink);
    font-size: 13px; outline: none;
  }
  .text-in:focus { border-color: rgba(255,85,0,0.45); }

  /* TAB 3: DROP */
  #tab-clip.active { gap: 10px; }
  .drop-hero {
    flex: 0 0 auto; display: grid; grid-template-columns: 54% 1fr; gap: 10px; width: 100%;
  }
  .drop-disc-bay {
    border-radius: 16px; padding: 10px; min-height: 146px;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 6px;
    cursor: pointer; border: 1px solid rgba(255,255,255,0.06);
  }
  .drop-disc-bay:active { transform: scale(0.98); }
  .disc-svg-wrap { position: relative; width: 88px; height: 88px; display: flex; align-items: center; justify-content: center; }
  .drop-sub { font-family: var(--mono); font-size: 8.5px; letter-spacing: 0.06em; color: var(--titanium); text-align: center; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 100%; }

  .clip-unit { display: flex; flex-direction: column; gap: 8px; min-width: 0; }
  .send-clip-btn {
    flex: 1 1 auto; border-radius: 14px; padding: 12px 10px; cursor: pointer;
    background: linear-gradient(180deg, #F3F0EA 0%, #DFDBD2 100%);
    border: 1px solid rgba(255,255,255,0.5); color: #0A0B0D;
    box-shadow: 0 4px 12px rgba(0,0,0,0.45);
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px;
    font-family: var(--mono); font-size: 10.5px; font-weight: 700; letter-spacing: 0.08em;
  }
  .send-clip-btn:active { transform: scale(0.96); }
  .mech-toggle-box {
    border-radius: 12px; padding: 8px 10px;
    display: flex; flex-direction: column; gap: 6px;
  }
  .mech-row { display: flex; align-items: center; justify-content: space-between; gap: 6px; }
  .mech-switch {
    width: 34px; height: 18px; border-radius: 999px; border: 1px solid rgba(255,255,255,0.12);
    background: var(--well); position: relative; cursor: pointer; padding: 0;
  }
  .mech-knob {
    position: absolute; top: 2px; left: 2px; width: 12px; height: 12px; border-radius: 50%;
    background: var(--titanium); transition: transform 140ms ease, background 140ms ease;
  }
  .mech-switch.on .mech-knob { transform: translateX(16px); background: var(--orange); box-shadow: 0 0 6px rgba(255,85,0,0.7); }
  .shortcut-link {
    border: none; background: transparent; padding: 0; color: var(--titanium); cursor: pointer;
    font-family: var(--mono); font-size: 8.5px; letter-spacing: 0.06em; text-align: left;
  }

  .term-bar {
    flex: 0 0 auto; display: flex; align-items: center; gap: 6px;
    padding: 4px 6px 4px 11px; border-radius: 12px;
  }
  .term-in {
    flex: 1 1 0; width: 0; min-width: 0; border: none; background: transparent;
    color: var(--ink); font-size: 13px; outline: none; padding: 6px 0;
  }
  .term-btn {
    width: 32px; height: 32px; border-radius: 8px; display: flex; align-items: center; justify-content: center;
    font-family: var(--mono); font-size: 13px; font-weight: 700;
  }

  .drawer-tray {
    flex: 1 1 auto; min-height: 0; border-radius: 16px; padding: 9px;
    display: flex; flex-direction: column; gap: 8px; overflow: hidden;
  }
  .drawer-seg {
    flex: 0 0 auto; display: grid; grid-template-columns: 1fr 1fr; gap: 4px;
    padding: 3px; border-radius: 10px; background: #0D0F13; border: 1px solid var(--groove);
  }
  .drawer-seg-btn {
    border: none; background: transparent; color: var(--titanium); border-radius: 7px;
    padding: 6px 6px; font-family: var(--mono); font-size: 9.5px; font-weight: 600;
    letter-spacing: 0.06em; cursor: pointer; display: flex; align-items: center; justify-content: center; gap: 5px;
  }
  .drawer-seg-btn.active { background: #1B1E26; color: var(--ink); box-shadow: inset 0 1px 0 var(--spec); }
  .count-chip {
    padding: 1px 5px; border-radius: 4px; background: var(--well); font-size: 8.5px; color: var(--orange);
  }
  .drawer-scroll {
    flex: 1 1 auto; min-height: 0; overflow-y: auto; overflow-x: hidden;
    -webkit-overflow-scrolling: touch;
  }
  .drawer-scroll::-webkit-scrollbar { display: none; }
  .shelf-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; }
  .shelf-card {
    background: #101218; border: 1px solid var(--groove); border-radius: 11px; padding: 7px;
    display: flex; flex-direction: column; gap: 5px; min-width: 0;
  }
  .shelf-thumb {
    width: 100%; height: 74px; border-radius: 7px; background: var(--well);
    display: flex; align-items: center; justify-content: center; overflow: hidden;
  }
  .shelf-thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .clip-row {
    display: flex; align-items: center; justify-content: space-between; gap: 8px;
    padding: 9px 4px; border-bottom: 1px solid rgba(255,255,255,0.05);
  }
  .clip-row:last-child { border-bottom: none; }
  .empty-reticle {
    height: 100%; min-height: 140px; display: flex; flex-direction: column;
    align-items: center; justify-content: center; gap: 7px; text-align: center; padding: 12px;
  }

  /* TAB 4: CTRL (Single-Screen Studio Console) */
  #tab-ctrl.active { justify-content: space-between; gap: 8px; }
  .ctrl-top {
    flex: 0 0 auto; display: grid; grid-template-columns: 44% 1fr; gap: 10px; width: 100%;
  }
  .fader-pair { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
  .fader-chan {
    position: relative; height: 164px; border-radius: 14px; overflow: hidden;
    touch-action: none; user-select: none; -webkit-user-select: none; cursor: ns-resize;
    display: flex; flex-direction: column; justify-content: space-between; align-items: center;
    padding: 8px 4px;
  }
  .fader-chan.disabled { opacity: 0.42; cursor: not-allowed; }
  .fader-scale {
    position: absolute; top: 28px; bottom: 32px; right: 5px; width: 6px; pointer-events: none;
    background: repeating-linear-gradient(180deg, rgba(255,255,255,0.16) 0 1px, transparent 1px 7px);
  }
  .fader-col-fill {
    position: absolute; left: 0; right: 0; bottom: 0; height: 50%; pointer-events: none;
    background: linear-gradient(180deg, rgba(239,236,230,0.22) 0%, rgba(123,129,142,0.09) 100%);
    border-top: 2px solid var(--orange);
    box-shadow: 0 -2px 8px rgba(255,85,0,0.45);
    transition: height 35ms linear;
  }
  .fader-chan.muted .fader-col-fill { border-top-color: var(--titanium); box-shadow: none; opacity: 0.45; }
  .fader-top-val { position: relative; z-index: 2; font-family: var(--mono); font-size: 10px; font-weight: 700; color: var(--ink); letter-spacing: 0.04em; }
  .fader-bot-cap {
    position: relative; z-index: 2; border: none; background: transparent; color: var(--titanium);
    padding: 2px 4px; cursor: pointer; display: flex; flex-direction: column; align-items: center; gap: 2px;
    font-family: var(--mono); font-size: 8.5px; letter-spacing: 0.06em;
  }

  .keycap-2x2 { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
  .mech-cap {
    position: relative; border-radius: 14px; padding: 10px; height: 78px;
    display: flex; flex-direction: column; justify-content: space-between; align-items: flex-start;
  }
  .mech-cap .led-pin { position: absolute; top: 10px; right: 10px; }
  .mech-cap-lbl { font-family: var(--mono); font-size: 10px; font-weight: 700; letter-spacing: 0.08em; color: var(--ink); }
  .mech-cap-sub { font-family: var(--mono); font-size: 8.5px; letter-spacing: 0.06em; color: var(--titanium); }
  .mech-cap.flash { border-color: rgba(239,236,230,0.65); }

  .util-pair { flex: 0 0 auto; display: grid; grid-template-columns: 58% 1fr; gap: 8px; }
  .util-bar {
    border-radius: 11px; padding: 10px 10px; min-width: 0;
    display: flex; align-items: center; justify-content: space-between; gap: 6px;
  }
  .util-txt { font-family: var(--mono); font-size: 9.5px; font-weight: 600; letter-spacing: 0.05em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; color: var(--ink); }
  .quick-3 { flex: 0 0 auto; display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 7px; }
  .quick-cap {
    border-radius: 10px; padding: 9px 4px; position: relative;
    display: flex; align-items: center; justify-content: center; gap: 5px;
    font-family: var(--mono); font-size: 9px; font-weight: 600; letter-spacing: 0.05em; color: var(--ink);
  }

  .pwr-row { flex: 0 0 auto; display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); gap: 6px; }
  .pwr-key {
    position: relative; overflow: hidden; border-radius: 11px; padding: 9px 2px;
    display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px;
    font-family: var(--mono); font-size: 8px; font-weight: 650; letter-spacing: 0.05em; color: var(--ink);
  }
  .pwr-key.safety::after {
    content: ''; position: absolute; top: 0; right: 0; width: 12px; height: 12px;
    background: repeating-linear-gradient(-45deg, var(--orange) 0 2px, transparent 2px 4px);
    opacity: 0.85;
  }

  .timer-ruler {
    flex: 0 0 auto; border-radius: 12px; padding: 6px 8px;
    display: flex; align-items: center; justify-content: space-between; gap: 6px;
  }
  .timer-steps { display: flex; align-items: center; gap: 4px; }
  .timer-seg {
    border: 1px solid transparent; background: transparent; color: var(--titanium);
    border-radius: 6px; padding: 5px 7px; font-family: var(--mono); font-size: 9.5px; font-weight: 650; cursor: pointer;
  }
  .timer-seg.active { background: #1B1E26; border-color: rgba(255,85,0,0.45); color: var(--orange); }
  .timer-mode-pill {
    border: 1px solid var(--groove); background: #14161B; color: var(--ink);
    border-radius: 6px; padding: 5px 8px; font-family: var(--mono); font-size: 9px; font-weight: 650;
    letter-spacing: 0.06em; cursor: pointer; white-space: nowrap;
  }
  .timer-live { font-family: var(--mono); font-size: 9.5px; font-weight: 700; color: var(--orange); white-space: nowrap; }

  /* Flush Anodized Bottom Rail with Sliding Signal Orange Indicator */
  .dock-rail {
    flex: 0 0 auto; position: relative; width: 100%;
    padding: 4px 12px max(14px, var(--safe-bot));
    background: #08090B; border-top: 1px solid var(--groove);
  }
  .dock-track {
    position: relative; display: grid; grid-template-columns: repeat(4, 1fr);
    max-width: 460px; margin: 0 auto;
  }
  .dock-indicator {
    position: absolute; top: -4px; left: 0; width: 25%; height: 2px;
    display: flex; justify-content: center; pointer-events: none;
    transition: transform 220ms cubic-bezier(0.2, 0.8, 0.2, 1);
  }
  .dock-indicator::after {
    content: ''; width: 30px; height: 2px; border-radius: 2px;
    background: var(--orange); box-shadow: 0 0 8px rgba(255,85,0,0.85);
  }
  .dock-detent {
    border: none; background: transparent; color: var(--titanium); cursor: pointer;
    padding: 6px 4px 2px; display: flex; flex-direction: column; align-items: center; gap: 3px;
    font-family: var(--mono); font-size: 9px; font-weight: 650; letter-spacing: 0.08em;
    transition: color 120ms ease, transform 110ms ease;
  }
  .dock-detent:active { transform: scale(0.94); }
  .dock-detent.active { color: var(--ink); }

  /* Frosted Obsidian Bottom Sheets & Modals */
  .sheet-bg, .modal-bg {
    position: fixed; inset: 0; z-index: 110; background: rgba(0,0,0,0.68);
    backdrop-filter: blur(24px); -webkit-backdrop-filter: blur(24px);
    display: none; align-items: flex-end; justify-content: center;
    padding: 14px 14px max(16px, var(--safe-bot));
  }
  .modal-bg { align-items: center; }
  .sheet-bg.open, .modal-bg.open { display: flex; animation: sheetFade 140ms ease-out; }
  @keyframes sheetFade { from { opacity: 0; } to { opacity: 1; } }
  .sheet-box { width: 100%; max-width: 440px; display: flex; flex-direction: column; gap: 8px; }
  .sheet-card {
    background: rgba(16, 18, 23, 0.94); border: 1px solid rgba(255,255,255,0.10);
    border-radius: 20px; padding: 12px 16px 16px;
    box-shadow: 0 20px 50px rgba(0,0,0,0.75);
  }
  .drag-pill { width: 36px; height: 4px; border-radius: 2px; background: rgba(255,255,255,0.2); margin: 0 auto 12px; }
  .sheet-title { font-size: 15px; font-weight: 650; letter-spacing: -0.02em; text-align: center; }
  .sheet-sub { font-size: 12px; color: var(--titanium); text-align: center; margin: 5px 0 14px; line-height: 1.4; }
  .sheet-confirm {
    width: 100%; padding: 12px; border-radius: 12px; border: none;
    background: var(--crimson); color: #FFFFFF; font-size: 13.5px; font-weight: 650; cursor: pointer;
  }
  .sheet-confirm.orange { background: var(--orange); color: #0A0B0D; }
  .sheet-cancel {
    width: 100%; padding: 12px; border-radius: 14px; border: 1px solid var(--spec);
    background: #13151B; color: var(--ink); font-size: 13.5px; font-weight: 600; cursor: pointer;
  }
  .modal-card {
    width: 100%; max-width: 500px; background: #111318; border: 1px solid var(--spec);
    border-radius: 18px; padding: 14px; text-align: center;
  }
  .modal-card img { width: 100%; max-height: 60vh; object-fit: contain; border-radius: 10px; border: 1px solid var(--groove); }
  .btn-alabaster {
    padding: 9px 14px; border-radius: 10px; border: none; background: var(--ink); color: #0A0B0D;
    font-family: var(--mono); font-size: 10.5px; font-weight: 700; letter-spacing: 0.06em;
    text-decoration: none; cursor: pointer; display: inline-flex; align-items: center; justify-content: center;
  }
  input[type=range].studio-range {
    -webkit-appearance: none; appearance: none; flex: 1; height: 4px;
    border-radius: 2px; background: rgba(255,255,255,0.14); outline: none; touch-action: none;
  }
  input[type=range].studio-range::-webkit-slider-thumb {
    -webkit-appearance: none; width: 14px; height: 14px; border-radius: 50%;
    background: var(--ink); border: 2px solid var(--orange);
  }
</style>
</head>
<body>
<div class="grain"></div>

<!-- Screenshot Modal -->
<div id="shotModal" class="modal-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="modal-card">
    <div style="display:flex;align-items:center;justify-content:space-between;margin-bottom:10px;">
      <span class="engraved">CAPTURE FRAME</span>
      <button class="pill-key" onclick="document.getElementById('shotModal').classList.remove('open')">CLOSE</button>
    </div>
    <img id="shotImg" src="" alt="Capture">
    <div style="display:flex;gap:8px;justify-content:center;margin-top:12px;">
      <a id="shotDl" class="btn-alabaster" download="meniq-capture.jpg" href="#">SAVE PHOTO</a>
      <button class="pill-key" onclick="copyShotImg()">COPY IMAGE</button>
    </div>
  </div>
</div>

<!-- Audio & App Mixer Bottom Sheet -->
<div id="audioSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div class="sheet-title" style="margin-bottom:10px;">Audio Output &amp; App Mixer</div>
      <div class="engraved" style="margin-bottom:6px;">OUTPUT DEVICES</div>
      <div id="audioSheetList" style="display:flex;flex-direction:column;gap:6px;margin-bottom:12px;"></div>
      <div class="engraved" style="margin-bottom:6px;">ACTIVE STREAMS</div>
      <div id="mixerList" style="max-height:190px;overflow-y:auto;display:flex;flex-direction:column;gap:8px;"></div>
    </div>
    <button class="sheet-cancel" onclick="document.getElementById('audioSheet').classList.remove('open')">Done</button>
  </div>
</div>

<!-- Active Window Bottom Sheet -->
<div id="winSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div id="winSheetTitle" class="sheet-title">Active Window</div>
      <div class="sheet-sub" id="winSheetSub">Focused application control</div>
      <div style="display:grid;grid-template-columns:repeat(4,1fr);gap:7px;">
        <button class="hw-btn quick-cap" onclick="winAct('minimize');closeWinSheet();">MIN</button>
        <button class="hw-btn quick-cap" onclick="winAct('maximize');closeWinSheet();">MAX</button>
        <button class="hw-btn quick-cap" onclick="winAct('switch');closeWinSheet();">SWITCH</button>
        <button class="hw-btn quick-cap" style="color:#FF738B;border-color:rgba(225,29,72,0.4);" onclick="closeWinSheet();openWinCloseSheet();">CLOSE</button>
      </div>
    </div>
    <button class="sheet-cancel" onclick="closeWinSheet()">Cancel</button>
  </div>
</div>

<!-- Connection / Re-link Sheet -->
<div id="connSheet" class="sheet-bg" onclick="if(event.target===this)this.classList.remove('open')">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div class="sheet-title">{{safePc}}</div>
      <div id="connSheetSub" class="sheet-sub">Live WebSocket hardware link</div>
      <div style="display:flex;flex-direction:column;gap:8px;margin-bottom:10px;">
        <div class="text-bar">
          <input id="pinInput" class="text-in mono" type="tel" inputmode="numeric" maxlength="6" placeholder="6-DIGIT PIN" onkeydown="if(event.key==='Enter'){submitRelinkPin();}">
          <button class="btn-alabaster" onclick="submitRelinkPin()">PAIR</button>
        </div>
        <div id="pinErr" class="mono" style="display:none;font-size:10px;color:#FF738B;text-align:center;"></div>
      </div>
      <button class="hw-btn quick-cap" style="width:100%;" onclick="forceReconnectNow();pollState();document.getElementById('connSheet').classList.remove('open');">RECONNECT SOCKET</button>
    </div>
    <button class="sheet-cancel" onclick="document.getElementById('connSheet').classList.remove('open')">Close</button>
  </div>
</div>

<!-- Power / Window Confirmation Sheet -->
<div id="confirmSheet" class="sheet-bg" onclick="if(event.target===this)closeSheet()">
  <div class="sheet-box">
    <div class="sheet-card">
      <div class="drag-pill"></div>
      <div id="sheetTitle" class="sheet-title">Confirm</div>
      <div id="sheetSub" class="sheet-sub">Runs immediately on your PC.</div>
      <button id="sheetConfirmBtn" class="sheet-confirm" onclick="runSheetAction()">Confirm</button>
    </div>
    <button class="sheet-cancel" onclick="closeSheet()">Cancel</button>
  </div>
</div>

<div class="shell">
  <header class="topbar">
    <div class="brand-row">
      <svg width="16" height="16" viewBox="0 0 24 24" fill="none">
        <path d="M4 17C4 9 8.4 7.5 11.2 12.2C12.2 14 13.4 14 14.4 12.2C17.2 7.5 20 9.2 20 17" stroke="#EFECE6" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>
        <circle cx="12" cy="7" r="1.5" fill="#FF5500"/>
      </svg>
      <span class="brand-title">meniq</span>
      <span class="brand-tag">{{safeShortPc}}</span>
    </div>

    <div id="hudSlot" class="hud-slot">
      <span class="led-pin orange"></span>
      <span id="hudTxt">READY</span>
    </div>

    <button id="connPill" class="conn-btn warn" onclick="openConnSheet()">
      <span class="led-pin"></span>
      <span id="connTxt">SYNC</span>
    </button>
  </header>

  <main class="stage">
    <!-- TAB 1: DECK -->
    <section id="tab-deck" class="tab-pane active">
      <div class="oled-window">
        <div id="npGlow" class="oled-glow"></div>
        <div class="oled-inner">
          <div class="oled-meta">
            <button class="oled-route-btn" onclick="openAudioSheet()">
              <span id="npApp">AUDIO</span>
              <span>&middot;</span>
              <b id="outDevPill">DEFAULT</b>
              <span>&#9662;</span>
            </button>
            <span id="oledPlayState" class="engraved" style="font-size:8.5px;">IDLE</span>
          </div>
          <div class="oled-body">
            <div id="npArt" class="oled-art"><div class="vinyl-disc"></div></div>
            <div style="min-width:0;flex:1;">
              <div id="npTitle" class="oled-track">Nothing Playing</div>
              <div id="npArtist" class="oled-artist">Standby</div>
              <div id="npLyric" class="oled-lyric"></div>
            </div>
          </div>
          <div class="ruler-wrap">
            <div id="scrubTrack" class="ruler-track">
              <canvas id="oledWaveCanvas" class="ruler-canvas" width="640" height="36"></canvas>
            </div>
            <div class="ruler-times"><span id="posTxt">0:00</span><span id="durTxt">0:00</span></div>
          </div>
        </div>
      </div>

      <div class="wheel-stage">
        <button id="muteOutBtn" class="hw-btn corner-key tl" onclick="act('mute_out')" aria-label="Mute">
          <span class="led-pin"></span>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/></svg>
          <span>MUTE</span>
        </button>
        <button class="hw-btn corner-key tr" onclick="mediaRemote('fullscreen')" aria-label="Fullscreen">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polyline points="15 3 21 3 21 9"/><polyline points="9 21 3 21 3 15"/><line x1="21" y1="3" x2="14" y2="10"/><line x1="3" y1="21" x2="10" y2="14"/></svg>
          <span>FULL</span>
        </button>
        <button class="hw-btn corner-key bl" onclick="act('prev')" aria-label="Previous">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><polygon points="19 20 9 12 19 4 19 20"/><line x1="5" y1="19" x2="5" y2="5"/></svg>
          <span>PREV</span>
        </button>
        <button class="hw-btn corner-key br" onclick="act('next')" aria-label="Next">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><polygon points="5 4 15 12 5 20 5 4"/><line x1="19" y1="5" x2="19" y2="19"/></svg>
          <span>NEXT</span>
        </button>

        <div id="clickWheel" class="click-wheel">
          <button class="wheel-dir wheel-n" aria-label="Volume Up" onclick="stepVol(6)">+</button>
          <button class="wheel-dir wheel-s" aria-label="Volume Down" onclick="stepVol(-6)">&minus;</button>
          <button class="wheel-dir wheel-w" aria-label="Back 10s" onclick="mediaRemote('back10')">-10S</button>
          <button class="wheel-dir wheel-e" aria-label="Forward 10s" onclick="mediaRemote('fwd10')">+10S</button>
          <button id="playBtn" class="wheel-center" aria-label="Play or Pause" onclick="act('playpause')">
            <svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><polygon points="7 5 19 12 7 19 7 5"/></svg>
          </button>
        </div>
      </div>

      <div class="deck-sub-pills">
        <button class="hw-btn deck-pill" onclick="captureShot()">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>
          <span>CAPTURE</span>
        </button>
        <button id="deckMicTile" class="hw-btn deck-pill" onclick="act('mute_mic')">
          <span class="led-pin green"></span>
          <span id="deckMicLbl">MIC LIVE</span>
        </button>
      </div>

      <div class="telem-strip recessed">
        <div class="telem-cell">
          <div class="telem-top"><span class="telem-k">CPU</span><span id="ledCpuTxt" class="telem-v">0%</span></div>
          <div class="telem-rail"><div id="ledCpuBar" class="telem-fill"></div></div>
        </div>
        <div class="telem-cell">
          <div class="telem-top"><span class="telem-k">GPU</span><span id="ledGpuTxt" class="telem-v">0%</span></div>
          <div class="telem-rail"><div id="ledGpuBar" class="telem-fill"></div></div>
        </div>
        <div class="telem-cell">
          <div class="telem-top"><span class="telem-k">RAM</span><span id="ledRamTxt" class="telem-v">0%</span></div>
          <div class="telem-rail"><div id="ledRamBar" class="telem-fill"></div></div>
        </div>
        <div class="telem-cell">
          <div class="telem-top"><span class="telem-k">BAT</span><span id="ledBatTxt" class="telem-v">--</span></div>
          <div class="telem-rail"><div id="ledBatBar" class="telem-fill"></div></div>
        </div>
      </div>
    </section>

    <!-- TAB 2: PAD -->
    <section id="tab-pad" class="tab-pane">
      <div id="padChassis" class="mouse-chassis">
        <div class="mouse-head">
          <button class="trigger-btn" onclick="sendPad('lclick')">L</button>
          <div id="wheelStrip" class="scroll-cyl" title="Scroll or tap for Middle Click">
            <div id="scrollKnurl" class="scroll-knurl"></div>
            <div class="scroll-mark"></div>
          </div>
          <button class="trigger-btn" onclick="sendPad('rclick')">R</button>
        </div>
        <div id="padSurface" class="touch-deck">
          <div class="reticle-cross"></div>
          <div class="deck-tick dt-tl"></div>
          <div class="deck-tick dt-tr"></div>
          <div class="deck-tick dt-bl"></div>
          <div class="deck-tick dt-br"></div>
          <button id="padCfgBtn" class="pad-gear-btn" onclick="togglePadSettings()" aria-label="Trackpad Settings">
            <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06A1.65 1.65 0 0 0 4.68 15a1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06A1.65 1.65 0 0 0 9 4.68a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06A1.65 1.65 0 0 0 19.4 9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
          </button>
          <div id="padGestureBadge" class="pad-status-tag">READY</div>
          <div id="padHalo" class="pad-halo"></div>
          <div id="padHalo2" class="pad-halo"></div>
        </div>
      </div>

      <div id="padSettingsPopover" class="pad-popover">
        <div style="display:flex;align-items:center;justify-content:space-between;">
          <span class="engraved">PERIPHERAL TUNING</span>
          <button class="pill-key" onclick="togglePadSettings()">DONE</button>
        </div>
        <div class="pill-row">
          <button id="sensBtn" class="pill-key active" onclick="cycleSens()">SPEED 1.4X</button>
          <button id="invScrollBtn" class="pill-key" onclick="toggleInvertScroll()">INVERT SCROLL</button>
          <button id="clickPosBtn" class="pill-key" onclick="toggleClicksPos()">BUTTONS: TOP</button>
        </div>
      </div>

      <div id="kbdDrawer" class="kbd-drawer">
        <div class="pill-row">
          <button class="pill-key" onclick="sendPad('key',0,0,'ctrl_z')">UNDO</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'ctrl_y')">REDO</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'esc')">ESC</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'win')">WIN</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'tab')">TAB</button>
          <button class="pill-key" onclick="act('task_view')">TASK VIEW</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'enter')">ENTER</button>
          <button class="pill-key" onclick="sendPad('key',0,0,'backspace')">DEL</button>
        </div>
        <div class="text-bar">
          <input id="padTypeIn" class="text-in" type="text" placeholder="Type onto PC..." onkeydown="if(event.key==='Enter'){sendTypedText();}">
          <button class="btn-alabaster" onclick="sendTypedText()">SEND</button>
        </div>
      </div>

      <div class="fn-bar">
        <button class="hw-btn fn-key" onclick="act('alt_back')">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polyline points="15 18 9 12 15 6"/></svg>
          <span>BACK</span>
        </button>
        <button class="hw-btn fn-key" onclick="act('switch')">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="4" width="13" height="12" rx="2"/><path d="M8 20h11a2 2 0 0 0 2-2V9"/></svg>
          <span>APP</span>
        </button>
        <button class="hw-btn fn-key" onclick="sendPad('key',0,0,'ctrl_c')">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
          <span>COPY</span>
        </button>
        <button class="hw-btn fn-key" onclick="sendPad('key',0,0,'ctrl_v')">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/></svg>
          <span>PASTE</span>
        </button>
        <button id="kbdToggleBtn" class="hw-btn fn-key" onclick="toggleKbd()">
          <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="2" y="6" width="20" height="12" rx="2"/><path d="M6 10h.01M10 10h.01M14 10h.01M18 10h.01M8 14h8"/></svg>
          <span>KEYS</span>
        </button>
      </div>
    </section>

    <!-- TAB 3: DROP -->
    <section id="tab-clip" class="tab-pane">
      <div class="drop-hero">
        <button class="drop-disc-bay recessed" onclick="document.getElementById('filePick').click()">
          <div class="disc-svg-wrap">
            <svg width="88" height="88" viewBox="0 0 88 88">
              <circle cx="44" cy="44" r="40" fill="none" stroke="rgba(255,255,255,0.08)" stroke-width="1" stroke-dasharray="2 4"/>
              <circle cx="44" cy="44" r="30" fill="none" stroke="rgba(255,255,255,0.06)" stroke-width="1"/>
              <circle id="dropProgRing" cx="44" cy="44" r="39" fill="none" stroke="#FF5500" stroke-width="2.5" stroke-linecap="round"
                stroke-dasharray="245.04" stroke-dashoffset="245.04" transform="rotate(-90 44 44)" style="transition:stroke-dashoffset 90ms linear, stroke 180ms ease;"/>
              <path d="M44 54V33M37 40l7-7 7 7" fill="none" stroke="#EFECE6" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
            </svg>
          </div>
          <span class="engraved" style="color:var(--ink);">DROP FILES</span>
          <span id="upStatus" class="drop-sub">HEIC / PHOTO / FILE</span>
        </button>
        <input id="filePick" type="file" multiple style="display:none" onchange="uploadPickedFiles(this.files)">

        <div class="clip-unit">
          <button class="send-clip-btn" onclick="pasteFromIphone()">
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="#0A0B0D" stroke-width="2" stroke-linecap="round"><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/><rect x="8" y="2" width="8" height="4" rx="1"/></svg>
            <span>SEND CLIP</span>
          </button>
          <div class="mech-toggle-box recessed">
            <div class="mech-row">
              <div style="display:flex;align-items:center;gap:5px;">
                <span id="autoPasteLed" class="led-pin orange"></span>
                <span class="engraved" style="font-size:8.5px;">AUTO-PASTE</span>
              </div>
              <button id="autoPastePill" class="mech-switch on" onclick="toggleAutoPaste()" aria-label="Auto-Paste"><span class="mech-knob"></span></button>
            </div>
            <button class="shortcut-link" onclick="copyShortcutUrl()">SHORTCUT &#8599;</button>
          </div>
        </div>
      </div>

      <div class="term-bar recessed">
        <input id="clipInput" class="term-in" type="text" placeholder="Type note or paste URL..." onpaste="handleDirectPaste(event)" onkeydown="if(event.key==='Enter'){sendManualClip();}">
        <button class="hw-btn term-btn" style="color:var(--orange);" onclick="openInputLinkOnPc()" title="Open URL on PC">&#8599;</button>
        <button class="hw-btn term-btn" onclick="sendManualClip()" title="Send to Clipboard">&#8629;</button>
      </div>

      <div class="drawer-tray recessed">
        <div class="drawer-seg">
          <button id="segShelfBtn" class="drawer-seg-btn active" onclick="setSyncView('shelf')">
            <span>NOTCH SHELF</span>
            <span id="shelfCountChip" class="count-chip">00</span>
          </button>
          <button id="segClipBtn" class="drawer-seg-btn" onclick="setSyncView('clip')">
            <span>PC CLIPBOARD</span>
            <span id="clipCountChip" class="count-chip">00</span>
          </button>
        </div>
        <div class="drawer-scroll">
          <div id="shelfList" class="shelf-grid"></div>
          <div id="clipList" style="display:none;"></div>
        </div>
      </div>
    </section>

    <!-- TAB 4: CTRL -->
    <section id="tab-ctrl" class="tab-pane">
      <div class="ctrl-top">
        <div class="fader-pair">
          <div id="ccBrightPill" class="fader-chan recessed">
            <div class="fader-scale"></div>
            <div id="ccBrightFill" class="fader-col-fill" style="height:80%"></div>
            <span id="brightNum" class="fader-top-val">80%</span>
            <div class="fader-bot-cap">
              <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32l1.41 1.41M2 12h2m16 0h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"/></svg>
              <span>BRT</span>
            </div>
            <input id="brightSlider" type="range" min="0" max="100" value="80" style="display:none">
          </div>

          <div id="ccVolPill" class="fader-chan recessed">
            <div class="fader-scale"></div>
            <div id="ccVolFill" class="fader-col-fill" style="height:50%"></div>
            <span id="ctrlVolNum" class="fader-top-val">50%</span>
            <button class="fader-bot-cap" onclick="event.stopPropagation();act('mute_out');" title="Toggle Mute">
              <svg id="volFaderIco" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/></svg>
              <span>VOL</span>
            </button>
            <input id="ctrlVolSlider" type="range" min="0" max="100" value="50" style="display:none">
          </div>
        </div>

        <div class="keycap-2x2">
          <button id="ctrlMicBtn" class="hw-btn mech-cap" onclick="act('mute_mic')">
            <span id="ctrlMicLed" class="led-pin green"></span>
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M12 1a3 3 0 0 0-3 3v8a3 3 0 0 0 6 0V4a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="23"/></svg>
            <div><div class="mech-cap-lbl">MIC</div><div id="ctrlMicSub" class="mech-cap-sub">LIVE</div></div>
          </button>

          <button id="dndToggleBtn" class="hw-btn mech-cap" onclick="toggleDnd()">
            <span id="dndLed" class="led-pin"></span>
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>
            <div><div class="mech-cap-lbl">DND</div><div id="dndSub" class="mech-cap-sub">OFF</div></div>
          </button>

          <button id="awakeTileBtn" class="hw-btn mech-cap" onclick="act('awake')">
            <span id="awakeLed" class="led-pin"></span>
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>
            <div><div class="mech-cap-lbl">AWAKE</div><div id="awakeSub" class="mech-cap-sub">OFF</div></div>
          </button>

          <button id="snapFlashBtn" class="hw-btn mech-cap" onclick="triggerSnapFlash()">
            <span class="led-pin"></span>
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>
            <div><div class="mech-cap-lbl">SNAP</div><div class="mech-cap-sub">CAPTURE</div></div>
          </button>
        </div>
      </div>

      <div class="util-pair">
        <button class="hw-btn util-bar" onclick="openAudioSheet()">
          <span class="util-txt"><span style="color:var(--titanium);">AUDIO &middot; </span><span id="ctrlOutName">DEFAULT</span></span>
          <span style="color:var(--titanium);font-size:10px;">&#9662;</span>
        </button>
        <button class="hw-btn util-bar" onclick="openWinSheet()">
          <span class="util-txt"><span style="color:var(--titanium);">WIN &middot; </span><span id="fgWinTitle">DESKTOP</span></span>
          <span style="color:var(--titanium);font-size:10px;">&#9662;</span>
        </button>
      </div>

      <div class="quick-3">
        <button id="nightLightBtn" class="hw-btn quick-cap" onclick="act('nightlight')">
          <span id="nightLed" class="led-pin"></span>
          <span>NIGHT LIGHT</span>
        </button>
        <button class="hw-btn quick-cap" onclick="act('show_desktop')"><span>DESKTOP</span></button>
        <button class="hw-btn quick-cap" onclick="act('task_view')"><span>TASK VIEW</span></button>
      </div>

      <div class="pwr-row">
        <button class="hw-btn pwr-key" onclick="pwrCmd('lock')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
          <span>LOCK</span>
        </button>
        <button class="hw-btn pwr-key" onclick="pwrCmd('display_off')">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
          <span>DISPLAY</span>
        </button>
        <button class="hw-btn pwr-key" onclick="openPowerSheet('sleep','Put {{safePc}} to sleep?','Suspends session to RAM.',true)">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>
          <span>SLEEP</span>
        </button>
        <button class="hw-btn pwr-key" onclick="openPowerSheet('restart','Restart {{safePc}}?','Closes active apps and reboots Windows.',true)">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><path d="M21 2v6h-6"/><path d="M21 13a9 9 0 1 1-3-7.7L21 8"/></svg>
          <span>REBOOT</span>
        </button>
        <button class="hw-btn pwr-key safety" onclick="openPowerSheet('shutdown','Shut down {{safePc}}?','Turns off your PC completely.',false)">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="#EFECE6" stroke-width="1.6" stroke-linecap="round"><path d="M18.36 6.64a9 9 0 1 1-12.73 0"/><line x1="12" y1="2" x2="12" y2="12"/></svg>
          <span>POWER</span>
        </button>
      </div>

      <div class="timer-ruler recessed">
        <div class="timer-steps">
          <button class="timer-seg" data-min="0" onclick="setPwrTimer(0)">OFF</button>
          <button class="timer-seg" data-min="15" onclick="setPwrTimer(15)">15M</button>
          <button class="timer-seg" data-min="30" onclick="setPwrTimer(30)">30M</button>
          <button class="timer-seg" data-min="60" onclick="setPwrTimer(60)">1H</button>
          <button class="timer-seg" data-min="120" onclick="setPwrTimer(120)">2H</button>
        </div>
        <span id="pwrTimerLive" class="timer-live" style="display:none;"></span>
        <button id="timerModeBtn" class="timer-mode-pill" onclick="toggleTimerMode()">SLEEP</button>
      </div>
    </section>
  </main>

  <nav class="dock-rail">
    <div class="dock-track">
      <div id="dockIndicator" class="dock-indicator"></div>
      <button class="dock-detent active" onclick="switchTab('deck',0,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="9"/><polygon points="10 8.5 16 12 10 15.5 10 8.5"/></svg>
        <span>DECK</span>
      </button>
      <button class="dock-detent" onclick="switchTab('pad',1,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="3"/><line x1="3" y1="15" x2="21" y2="15"/><line x1="12" y1="15" x2="12" y2="20"/></svg>
        <span>PAD</span>
      </button>
      <button class="dock-detent" onclick="switchTab('clip',2,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><path d="M12 17V3"/><polyline points="7 8 12 3 17 8"/><path d="M5 17v2a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-2"/></svg>
        <span>DROP</span>
      </button>
      <button class="dock-detent" onclick="switchTab('ctrl',3,this)">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/></svg>
        <span>CTRL</span>
      </button>
    </div>
  </nav>
</div>

<script>
const URL_PARAMS = new URLSearchParams(location.search);
const SVG_PLAY = '<svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><polygon points="7 5 19 12 7 19 7 5"/></svg>';
const SVG_PAUSE = '<svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><rect x="6" y="5" width="4" height="14" rx="1"/><rect x="14" y="5" width="4" height="14" rx="1"/></svg>';
const SVG_VOL_ON = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/>';
const SVG_VOL_MUTE = '<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/>';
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
  if (ml) ml.href = '/manifest.webmanifest?token=' + encodeURIComponent(tok) + '&v=5';
}
let tok = URL_PARAMS.get('token') || URL_PARAMS.get('tok') || (() => { try { return localStorage.getItem('meniq_tok'); } catch { return ''; } })() || getCookieTok('meniq_tok') || "{{safeTok}}";
if (tok) persistToken(tok);
let authFailed = !tok && !{{localFlag}};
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
let syncTab = 'shelf';

function hudToast(msg) {
  const slot = document.getElementById('hudSlot');
  const txt = document.getElementById('hudTxt');
  if (!slot || !txt) return;
  txt.textContent = (msg || '').toUpperCase();
  slot.classList.add('show');
  clearTimeout(slot._t);
  slot._t = setTimeout(() => slot.classList.remove('show'), 2000);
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
function switchTab(id, idx, btn) {
  document.querySelectorAll('.tab-pane').forEach(p => p.classList.remove('active'));
  document.querySelectorAll('.dock-detent').forEach(b => b.classList.remove('active'));
  const pane = document.getElementById('tab-' + id);
  if (pane) pane.classList.add('active');
  if (btn) btn.classList.add('active');
  const ind = document.getElementById('dockIndicator');
  if (ind) ind.style.transform = `translateX(${idx * 100}%)`;
}
function setSyncView(which) {
  syncTab = which;
  document.getElementById('segShelfBtn').classList.toggle('active', which === 'shelf');
  document.getElementById('segClipBtn').classList.toggle('active', which === 'clip');
  document.getElementById('shelfList').style.display = which === 'shelf' ? 'grid' : 'none';
  document.getElementById('clipList').style.display = which === 'clip' ? 'block' : 'none';
}
function updatePrefPills() {
  document.getElementById('invScrollBtn').classList.toggle('active', invertScroll);
  document.getElementById('sensBtn').textContent = 'SPEED ' + speeds[speedIdx] + 'X';
  document.getElementById('clickPosBtn').textContent = clicksBottom ? 'BUTTONS: BOT' : 'BUTTONS: TOP';
  document.getElementById('padChassis').classList.toggle('bottom-clicks', clicksBottom);
  document.getElementById('autoPastePill').classList.toggle('on', autoPaste);
  document.getElementById('autoPasteLed').classList.toggle('orange', autoPaste);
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

function setVol(v, silentHud) {
  curVol = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('ctrlVolSlider').value = curVol;
  document.getElementById('ctrlVolNum').textContent = curVol + '%';
  document.getElementById('ccVolFill').style.height = curVol + '%';
  if (!silentHud) hudToast('VOL ' + curVol + '%');
  clearTimeout(window._vt);
  window._vt = setTimeout(() => act('vol', curVol), 42);
}
function stepVol(delta) { setVol(curVol + delta); }

function setBrightness(v) {
  const iv = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('brightSlider').value = iv;
  document.getElementById('brightNum').textContent = iv + '%';
  document.getElementById('ccBrightFill').style.height = iv + '%';
  hudToast('BRT ' + iv + '%');
  clearTimeout(window._bt);
  window._bt = setTimeout(() => api('/api/system/brightness?level=' + iv, { method: 'POST' }), 55);
}

(function initFaderChannels() {
  function bindChan(elId, getDisabled, onChange, setDrag) {
    const el = document.getElementById(elId);
    if (!el) return;
    let active = false;
    function applyY(clientY) {
      if (getDisabled()) return;
      const r = el.getBoundingClientRect();
      const padT = 26, padB = 30;
      const usable = Math.max(1, r.height - padT - padB);
      const pct = Math.max(0, Math.min(100, Math.round((((r.bottom - padB) - clientY) / usable) * 100)));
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
  bindChan('ccBrightPill', () => document.getElementById('brightSlider').disabled, setBrightness, v => { draggingBright = v; });
  bindChan('ccVolPill', () => false, setVol, v => { draggingVol = v; });
})();

/* Precision Audio-Ruler Scrubber */
let curScrubPct = 0, curIsPlaying = false;
function drawRuler() {
  const cv = document.getElementById('oledWaveCanvas');
  if (!cv) return;
  const ctx = cv.getContext('2d');
  const w = cv.width, h = cv.height, cy = h * 0.52;
  ctx.clearRect(0, 0, w, h);
  const splitX = Math.max(0, Math.min(w - 2, curScrubPct * w));
  const step = 10;
  for (let i = 0, x = 4; x <= w - 4; x += step, ++i) {
    const major = (i % 5) === 0;
    const tickH = major ? 13 : 7;
    ctx.strokeStyle = x <= splitX ? 'rgba(239,236,230,0.88)' : 'rgba(123,129,142,0.28)';
    ctx.lineWidth = major ? 2 : 1.4;
    ctx.beginPath();
    ctx.moveTo(x, cy - tickH * 0.5);
    ctx.lineTo(x, cy + tickH * 0.5);
    ctx.stroke();
  }
  // Signal Orange Playhead Needle
  const nx = Math.max(3, Math.min(w - 3, splitX));
  ctx.fillStyle = '#FF5500';
  ctx.fillRect(nx - 1.5, 2, 3, h - 4);
}
drawRuler();

(function initScrub() {
  const track = document.getElementById('scrubTrack');
  if (!track) return;
  let down = false;
  function seekAt(clientX) {
    if (curDurSec <= 0.5) return;
    const r = track.getBoundingClientRect();
    const pct = Math.max(0, Math.min(1, (clientX - r.left) / Math.max(1, r.width)));
    curScrubPct = pct;
    drawRuler();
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

/* Circular Click-Wheel Thumb Drag Rotation */
(function initClickWheelRotate() {
  const wheel = document.getElementById('clickWheel');
  if (!wheel) return;
  let tracking = false, lastAng = 0, accum = 0, spun = false;
  function getAngle(cx, cy) {
    const r = wheel.getBoundingClientRect();
    return Math.atan2(cy - (r.top + r.height * 0.5), cx - (r.left + r.width * 0.5));
  }
  function isInRing(cx, cy) {
    const r = wheel.getBoundingClientRect();
    const d = Math.hypot(cx - (r.left + r.width * 0.5), cy - (r.top + r.height * 0.5));
    return d >= 38 && d <= r.width * 0.54;
  }
  wheel.addEventListener('touchstart', e => {
    if (e.touches.length !== 1) return;
    const t = e.touches[0];
    if (!isInRing(t.clientX, t.clientY)) return;
    tracking = true; spun = false; accum = 0;
    lastAng = getAngle(t.clientX, t.clientY);
  }, { passive: true });
  wheel.addEventListener('touchmove', e => {
    if (!tracking || e.touches.length !== 1) return;
    const t = e.touches[0];
    const ang = getAngle(t.clientX, t.clientY);
    let dAng = ang - lastAng;
    if (dAng > Math.PI) dAng -= Math.PI * 2;
    if (dAng < -Math.PI) dAng += Math.PI * 2;
    lastAng = ang;
    accum += dAng;
    if (Math.abs(accum) > 0.24) {
      e.preventDefault();
      if (!spun) { spun = true; wheel.classList.add('spinning'); }
      const steps = Math.trunc(accum / 0.24);
      accum -= steps * 0.24;
      setVol(curVol + steps * 2);
    }
  }, { passive: false });
  const stopSpin = e => {
    if (spun && e.cancelable) e.preventDefault();
    tracking = false; spun = false; accum = 0;
    wheel.classList.remove('spinning');
  };
  wheel.addEventListener('touchend', stopSpin, { passive: false });
  wheel.addEventListener('touchcancel', stopSpin);
})();

/* Knurled Scroll Cylinder */
(function initWheel() {
  const wheel = document.getElementById('wheelStrip');
  const knurl = document.getElementById('scrollKnurl');
  if (!wheel) return;
  let lastY = 0, moved = 0, down = false, knurlPos = 0;
  wheel.addEventListener('touchstart', e => {
    e.preventDefault();
    down = true; moved = 0; lastY = e.touches[0].clientY;
  }, { passive: false });
  wheel.addEventListener('touchmove', e => {
    if (!down) return;
    e.preventDefault();
    const y = e.touches[0].clientY;
    const dy = y - lastY; lastY = y; moved += Math.abs(dy);
    knurlPos = (knurlPos + dy) % 30;
    if (knurl) knurl.style.backgroundPosition = `0 ${knurlPos.toFixed(1)}px`;
    const out = invertScroll ? -dy * 5.0 : dy * 5.0;
    if (Math.abs(out) >= 1) sendPad('fscroll', 0, out);
  }, { passive: false });
  wheel.addEventListener('touchend', e => {
    e.preventDefault();
    if (down && moved < 6) sendPad('mclick');
    down = false;
  }, { passive: false });
})();

/* Precision 60-120Hz Trackpad */
(function initTrackpad() {
  const pad = document.getElementById('padSurface');
  const halo1 = document.getElementById('padHalo');
  const halo2 = document.getElementById('padHalo2');
  const gBadge = document.getElementById('padGestureBadge');
  function setGestureBadge(txt, live) {
    if (!gBadge) return;
    gBadge.textContent = txt.toUpperCase();
    gBadge.classList.toggle('live', !!live);
  }
  let mode = '', maxTouches = 0, t0Ms = 0, lastTapMs = 0, moved = 0;
  let lastPt = null, lastMid = null, lastDist = 0, s0Mid = null;
  let velX = 0, velY = 0, rafId = 0;
  let moveBufX = 0, moveBufY = 0, moveScheduled = false;

  function placeHalo(el, cx, cy, show) {
    if (!el) return;
    if (!show) { el.style.opacity = '0'; return; }
    const r = pad.getBoundingClientRect();
    el.style.left = (cx - r.left) + 'px';
    el.style.top = (cy - r.top) + 'px';
    el.style.opacity = '1';
  }
  function ripple(clientX, clientY) {
    const r = pad.getBoundingClientRect();
    const el = document.createElement('div');
    el.className = 'pad-ripple';
    el.style.left = (clientX - r.left) + 'px';
    el.style.top = (clientY - r.top) + 'px';
    pad.appendChild(el);
    setTimeout(() => el.remove(), 340);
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
    if (e.target.closest('button')) return;
    e.preventDefault();
    stopInertia();
    const n = e.touches.length;
    maxTouches = Math.max(maxTouches, n);
    if (n === 1 && mode === '') {
      t0Ms = performance.now(); moved = 0;
      lastPt = { x: e.touches[0].clientX, y: e.touches[0].clientY };
      placeHalo(halo1, lastPt.x, lastPt.y, true);
      placeHalo(halo2, 0, 0, false);
      if (t0Ms - lastTapMs < 240) { mode = 'drag1'; sendPad('drag_start'); setGestureBadge('DRAG', true); }
      else { mode = 'move1'; setGestureBadge('CURSOR', true); }
    } else if (n === 2) {
      if (mode === 'drag1') sendPad('drag_end');
      mode = 'scroll2'; t0Ms = performance.now(); moved = 0;
      lastMid = mid(e.touches[0], e.touches[1]);
      lastDist = dist(e.touches[0], e.touches[1]);
      placeHalo(halo1, e.touches[0].clientX, e.touches[0].clientY, true);
      placeHalo(halo2, e.touches[1].clientX, e.touches[1].clientY, true);
      setGestureBadge('SCROLL', true);
      velX = 0; velY = 0;
    } else if (n >= 3) {
      mode = 'swipe3'; t0Ms = performance.now(); moved = 0;
      s0Mid = mid(e.touches[0], e.touches[1]);
      setGestureBadge('3F SWIPE', true);
    }
  }, { passive: false });

  pad.addEventListener('touchmove', e => {
    if (mode === '') return;
    e.preventDefault();
    const spd = speeds[speedIdx];
    if (e.touches.length === 1 && (mode === 'move1' || mode === 'drag1') && lastPt) {
      const cx = e.touches[0].clientX, cy = e.touches[0].clientY;
      const dx = cx - lastPt.x, dy = cy - lastPt.y;
      lastPt = { x: cx, y: cy };
      placeHalo(halo1, cx, cy, true);
      moved += Math.hypot(dx, dy);
      const gain = spd * (1.0 + Math.min(1.6, Math.hypot(dx, dy) * 0.035));
      moveBufX += dx * gain; moveBufY += dy * gain;
      if (!moveScheduled) { moveScheduled = true; requestAnimationFrame(flushMove); }
    } else if (e.touches.length === 2 && mode === 'scroll2' && lastMid) {
      const curMid = mid(e.touches[0], e.touches[1]);
      const curDist = dist(e.touches[0], e.touches[1]);
      const dx = curMid.x - lastMid.x, dy = curMid.y - lastMid.y;
      const dd = curDist - lastDist;
      moved += Math.hypot(dx, dy);
      lastMid = curMid; lastDist = curDist;
      placeHalo(halo1, e.touches[0].clientX, e.touches[0].clientY, true);
      placeHalo(halo2, e.touches[1].clientX, e.touches[1].clientY, true);

      if (Math.abs(dd) > 7 && Math.abs(dd) > Math.hypot(dx, dy) * 1.35) {
        setGestureBadge('ZOOM', true);
        sendPad('pinch', 0, Math.round(dd * 4));
      } else {
        setGestureBadge('SCROLL', true);
        const wheelY = dy * 4.2, wheelX = dx * 3.4;
        velX = wheelX; velY = wheelY;
        const outY = invertScroll ? -wheelY : wheelY;
        const outX = invertScroll ? -wheelX : wheelX;
        if (Math.abs(outY) >= 1 || Math.abs(outX) >= 1) sendPad('fscroll', outX, outY);
      }
    }
  }, { passive: false });

  pad.addEventListener('touchend', e => {
    if (mode === '') return;
    e.preventDefault();
    const dt = performance.now() - t0Ms;
    if (e.touches.length === 0) {
      placeHalo(halo1, 0, 0, false);
      placeHalo(halo2, 0, 0, false);
      setGestureBadge('READY', false);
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
        if (Math.abs(dx) > 45 && Math.abs(dx) > Math.abs(dy)) sendPad(dx > 0 ? 'app_next' : 'app_prev');
        else if (dy < -45) sendPad('task_view');
      }
      mode = ''; maxTouches = 0; lastPt = null; lastMid = null; s0Mid = null;
    }
  }, { passive: false });
})();

/* Clipboard & Magnetic File Drop */
async function pushClipboardText(text, useAutoPaste) {
  if (!text) return;
  const r = await api('/api/clipboard', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ text, autoPaste: useAutoPaste })
  });
  hudToast(r.ok ? (useAutoPaste ? 'PASTED' : 'COPIED') : 'SYNC ERR');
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
  hudToast('PASTE HERE');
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
          hudToast(r.ok ? 'IMG SENT' : 'SEND ERR');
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
  if (!u) { hudToast('NO URL'); inp.focus(); return; }
  const r = await api('/api/open-url', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url: u })
  });
  if (r.ok) { inp.value = ''; hudToast('URL OPENED'); }
  else hudToast('BAD URL');
}
async function openPcClipUrl(idx) {
  if (!st || !st.clipboard[idx]) return;
  const u = (st.clipboard[idx].text || '').trim();
  const r = await api('/api/open-url', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url: u })
  });
  if (r.ok) hudToast('URL OPENED');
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
function isLikelyUrl(s) { return /^https?:\/\/\S+/i.test((s || '').trim()); }
function copyShortcutUrl() {
  const url = location.origin + '/api/clipboard?autoPaste=true&' + tokQS();
  if (navigator.clipboard) navigator.clipboard.writeText(url).then(() => hudToast('URL COPIED')).catch(() => prompt('Shortcut URL:', url));
  else prompt('Shortcut URL:', url);
}
async function copyPcClip(idx) {
  if (!st || !st.clipboard[idx]) return;
  const txt = st.clipboard[idx].text || '';
  if (navigator.clipboard) {
    try { await navigator.clipboard.writeText(txt); hudToast('COPIED'); return; } catch {}
  }
  prompt('Copy:', txt);
}

function setDropRing(pct, done) {
  const ring = document.getElementById('dropProgRing');
  if (!ring) return;
  const circ = 245.04;
  ring.style.strokeDashoffset = (circ * (1 - Math.max(0, Math.min(1, pct)))).toFixed(2);
  ring.style.stroke = done ? '#22C55E' : '#FF5500';
}
function uploadSingleXhr(file, idx, total) {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    const sep = '/api/files/upload?name=' + encodeURIComponent(file.name);
    xhr.open('POST', sep + (tok ? '&' + tokQS() : ''), true);
    xhr.upload.onprogress = e => {
      if (e.lengthComputable && e.total > 0) {
        const overall = (idx + e.loaded / e.total) / total;
        setDropRing(overall, false);
      }
    };
    xhr.onload = () => (xhr.status >= 200 && xhr.status < 300) ? resolve() : reject(new Error('HTTP ' + xhr.status));
    xhr.onerror = () => reject(new Error('Network error'));
    xhr.send(file);
  });
}
async function uploadPickedFiles(files) {
  if (!files || !files.length) return;
  const stEl = document.getElementById('upStatus');
  try {
    for (let i = 0; i < files.length; ++i) {
      stEl.textContent = `${i + 1}/${files.length} · ${files[i].name.slice(0,14).toUpperCase()}`;
      await uploadSingleXhr(files[i], i, files.length);
    }
    setDropRing(1, true);
    stEl.textContent = `DELIVERED (${files.length})`;
    hudToast('DELIVERED');
    pollState();
    setTimeout(() => { setDropRing(0, false); stEl.textContent = 'HEIC / PHOTO / FILE'; }, 1600);
  } catch {
    setDropRing(0, false);
    stEl.textContent = 'TRANSFER FAILED';
    hudToast('DROP ERR');
  }
}

/* Sheets & Actions */
function captureShot() {
  hudToast('CAPTURE');
  const url = '/api/screenshot?' + tokQS() + '&t=' + Date.now();
  document.getElementById('shotImg').src = url;
  document.getElementById('shotDl').href = url;
  document.getElementById('shotModal').classList.add('open');
}
function triggerSnapFlash() {
  const b = document.getElementById('snapFlashBtn');
  if (b) { b.classList.add('flash'); setTimeout(() => b.classList.remove('flash'), 220); }
  captureShot();
}
async function copyShotImg() {
  try {
    const img = document.getElementById('shotImg');
    const r = await fetch(img.src);
    const blob = await r.blob();
    if (navigator.clipboard && window.ClipboardItem) {
      await navigator.clipboard.write([new ClipboardItem({ [blob.type || 'image/png']: blob })]);
      hudToast('COPIED');
      return;
    }
  } catch {}
  hudToast('SAVE PHOTO');
}
function openAudioSheet() { document.getElementById('audioSheet').classList.add('open'); }
function openWinSheet() { document.getElementById('winSheet').classList.add('open'); }
function closeWinSheet() { document.getElementById('winSheet').classList.remove('open'); }
function openConnSheet() { document.getElementById('connSheet').classList.add('open'); }
async function selectAudioDev(id) {
  await api('/api/audio/select?id=' + encodeURIComponent(id));
  document.getElementById('audioSheet').classList.remove('open');
  hudToast('AUDIO SW');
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
  document.getElementById('timerModeBtn').textContent = timerMode === 'shutdown' ? 'OFF' : 'SLEEP';
}
async function pwrCmd(cmd) {
  await api('/api/power/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' });
  hudToast(cmd.replace('_', ' '));
  setTimeout(pollState, 350);
}
function openPowerSheet(cmd, title, sub, isOrange) {
  document.getElementById('sheetTitle').textContent = title;
  document.getElementById('sheetSub').textContent = sub;
  const btn = document.getElementById('sheetConfirmBtn');
  btn.textContent = title.replace('?', '');
  btn.className = isOrange ? 'sheet-confirm orange' : 'sheet-confirm';
  _sheetAction = () => pwrCmd(cmd);
  document.getElementById('confirmSheet').classList.add('open');
}
function openWinCloseSheet() {
  const title = (st && st.activeWindow && st.activeWindow.title) ? st.activeWindow.title : 'Active Window';
  document.getElementById('sheetTitle').textContent = 'Close Active App?';
  document.getElementById('sheetSub').textContent = `Sends close signal to "${title}".`;
  const btn = document.getElementById('sheetConfirmBtn');
  btn.textContent = 'Close App';
  btn.className = 'sheet-confirm';
  _sheetAction = () => winAct('close');
  document.getElementById('confirmSheet').classList.add('open');
}
function closeSheet() { _sheetAction = null; document.getElementById('confirmSheet').classList.remove('open'); }
function runSheetAction() { const fn = _sheetAction; closeSheet(); if (fn) fn(); }
async function setPwrTimer(minutes) {
  await api(`/api/power/timer?minutes=${minutes}&mode=${encodeURIComponent(timerMode)}`, { method: 'POST' });
  hudToast(minutes > 0 ? `${timerMode === 'shutdown' ? 'OFF' : 'SLEEP'} ${minutes}M` : 'TIMER OFF');
  pollState();
}
async function toggleDnd() { await api('/api/system/dnd', { method: 'POST' }); pollState(); }
async function mediaRemote(cmd) { await api('/api/media/remote?cmd=' + encodeURIComponent(cmd), { method: 'POST' }); }
async function winAct(cmd) { await api('/api/window/action?cmd=' + encodeURIComponent(cmd), { method: 'POST' }); setTimeout(pollState, 240); }
function fmtClockSec(sec) {
  sec = Math.max(0, Math.floor(sec || 0));
  const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return h > 0 ? `${h}:${String(m).padStart(2,'0')}:${String(s).padStart(2,'0')}` : `${m}:${String(s).padStart(2,'0')}`;
}

function renderState(data) {
  st = data;
  const m = data.media || {};
  document.getElementById('npTitle').textContent = m.hasSession && m.title ? m.title : 'Nothing Playing';
  document.getElementById('npArtist').textContent = m.hasSession && m.artist ? m.artist : 'Standby';
  document.getElementById('npLyric').textContent = m.lyricLine || '';
  document.getElementById('npApp').textContent = (m.app || 'AUDIO').toUpperCase();
  document.getElementById('oledPlayState').textContent = m.isPlaying ? 'PLAY' : (m.hasSession ? 'PAUSE' : 'IDLE');
  document.getElementById('playBtn').innerHTML = m.isPlaying ? SVG_PAUSE : SVG_PLAY;

  curDurSec = Math.max(0, Number(m.durSec || 0));
  curIsPlaying = !!m.isPlaying;
  const pos = Math.max(0, Number(m.posSec || 0));
  document.getElementById('posTxt').textContent = fmtClockSec(pos);
  document.getElementById('durTxt').textContent = fmtClockSec(curDurSec);
  curScrubPct = curDurSec > 0 ? Math.min(1, pos / curDurSec) : 0;
  drawRuler();

  const glow = document.getElementById('npGlow');
  if (m.albumArtB64) {
    document.getElementById('npArt').innerHTML = `<img src="data:image/jpeg;base64,${m.albumArtB64}">`;
    glow.style.backgroundImage = `url("data:image/jpeg;base64,${m.albumArtB64}")`;
    glow.style.opacity = '0.12';
  } else {
    document.getElementById('npArt').innerHTML = SVG_VINYL;
    glow.style.backgroundImage = 'none';
    glow.style.opacity = '0';
  }

  const mOut = document.getElementById('muteOutBtn');
  mOut.querySelector('.led-pin').classList.toggle('orange', !!data.muted);
  document.getElementById('ccVolPill').classList.toggle('muted', !!data.muted);
  document.getElementById('volFaderIco').innerHTML = data.muted ? SVG_VOL_MUTE : SVG_VOL_ON;

  const micMuted = !!data.micMuted;
  const micPin = document.querySelector('#deckMicTile .led-pin');
  micPin.classList.toggle('green', !micMuted);
  micPin.classList.toggle('orange', micMuted);
  document.getElementById('deckMicLbl').textContent = micMuted ? 'MIC MUTED' : 'MIC LIVE';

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
  }

  const cpuV = Math.max(0, Math.min(100, data.cpu || 0));
  const gpuV = Math.max(0, Math.min(100, data.gpu || 0));
  const ramV = Math.max(0, Math.min(100, data.ram || 0));
  const batV = Math.max(0, Math.min(100, data.bat || 0));
  document.getElementById('ledCpuTxt').textContent = cpuV + '%';
  document.getElementById('ledGpuTxt').textContent = gpuV + '%';
  document.getElementById('ledRamTxt').textContent = ramV + '%';
  document.getElementById('ledBatTxt').textContent = data.bat ? (batV + '%' + (data.batChg ? '+' : '')) : '--';
  const setBar = (id, pct) => {
    const el = document.getElementById(id);
    el.style.width = pct + '%';
    el.classList.toggle('hot', pct >= 80);
  };
  setBar('ledCpuBar', cpuV);
  setBar('ledGpuBar', gpuV);
  setBar('ledRamBar', ramV);
  setBar('ledBatBar', data.bat ? batV : 0);

  document.getElementById('ctrlMicLed').className = 'led-pin ' + (micMuted ? 'orange' : 'green');
  document.getElementById('ctrlMicSub').textContent = micMuted ? 'MUTED' : 'LIVE';
  document.getElementById('dndLed').className = 'led-pin' + (data.dndOn ? ' orange' : '');
  document.getElementById('dndSub').textContent = data.dndOn ? 'ON' : 'OFF';
  document.getElementById('awakeLed').className = 'led-pin' + (data.awakeOn ? ' orange' : '');
  document.getElementById('awakeSub').textContent = data.awakeOn ? 'ON' : 'OFF';
  document.getElementById('nightLed').className = 'led-pin' + (data.nightOn ? ' orange' : '');

  const activeOut = (data.audioDevices || []).find(d => d.active);
  const outName = activeOut ? activeOut.name : 'DEFAULT';
  document.getElementById('outDevPill').textContent = outName.toUpperCase();
  document.getElementById('ctrlOutName').textContent = outName.toUpperCase();
  document.getElementById('audioSheetList').innerHTML = (data.audioDevices || []).map(d =>
    `<button class="hw-btn quick-cap" style="width:100%;justify-content:space-between;padding:10px 12px;border-color:${d.active ? 'rgba(255,85,0,0.55)' : 'rgba(255,255,255,0.06)'};" onclick="selectAudioDev('${esc(d.id)}')">
      <span style="overflow:hidden;text-overflow:ellipsis;">${esc(d.name)}</span>
      <span class="led-pin ${d.active ? 'orange' : ''}"></span>
    </button>`
  ).join('') || `<div class="engraved">NO AUDIO DEVICES</div>`;

  const pt = data.powerTimer || {};
  const ptLive = document.getElementById('pwrTimerLive');
  if (pt.active) {
    ptLive.style.display = 'inline';
    ptLive.textContent = (pt.mode === 'shutdown' ? 'OFF ' : 'SLP ') + fmtClockSec(pt.remainingSec);
  } else {
    ptLive.style.display = 'none';
  }
  document.querySelectorAll('.timer-seg').forEach(btn => {
    const mVal = Number(btn.getAttribute('data-min'));
    btn.classList.toggle('active', !pt.active ? mVal === 0 : false);
  });

  const aw = data.activeWindow || {};
  const winTitle = aw.title || 'Desktop';
  document.getElementById('fgWinTitle').textContent = winTitle.toUpperCase();
  document.getElementById('winSheetTitle').textContent = winTitle;

  const clipArr = (data.clipboard || []).slice(0, 12);
  const shelfArr = data.shelf || [];
  document.getElementById('clipCountChip').textContent = String(clipArr.length).padStart(2, '0');
  document.getElementById('shelfCountChip').textContent = String(shelfArr.length).padStart(2, '0');

  document.getElementById('clipList').innerHTML = clipArr.map((c, idx) => {
    const rawT = c.text || '';
    const isUrl = isLikelyUrl(rawT);
    const hasTrack = isUrl && /[?&](utm_|fbclid|gclid|si=|igshid=)/i.test(rawT);
    return `<div class="clip-row">
      ${c.imageB64 ? `<img style="width:36px;height:36px;border-radius:6px;object-fit:cover;flex:0 0 auto;border:1px solid var(--groove);" src="data:image/jpeg;base64,${c.imageB64}">` : ''}
      <div style="min-width:0;flex:1;">
        <div class="mono" style="font-size:11px;color:var(--ink);word-break:break-word;letter-spacing:0.01em;">${esc((rawT || c.preview || 'Image').slice(0,110))}</div>
        <div class="engraved" style="font-size:8px;margin-top:2px;">${esc(c.source || 'CLIP')}</div>
      </div>
      <div style="display:flex;gap:4px;flex:0 0 auto;">
        ${isUrl ? `<button class="pill-key" style="color:var(--orange);" onclick="openPcClipUrl(${idx})">&#8599;</button>` : ''}
        ${hasTrack ? `<button class="pill-key" onclick="cleanClipLink(${idx})">CLN</button>` : ''}
        <button class="pill-key" onclick="copyPcClip(${idx})">COPY</button>
      </div>
    </div>`;
  }).join('') || `<div class="empty-reticle">
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="rgba(123,129,142,0.45)" stroke-width="1.3"><circle cx="12" cy="12" r="9" stroke-dasharray="2 3"/><line x1="12" y1="2" x2="12" y2="22"/><line x1="2" y1="12" x2="22" y2="12"/></svg>
    <span class="engraved" style="color:var(--ink);">WAITING FOR SIGNAL</span>
    <span class="engraved" style="font-size:8.5px;">Copy on PC or tap Drop Files to bridge</span>
  </div>`;

  document.getElementById('shelfList').innerHTML = shelfArr.map(s =>
    `<div class="shelf-card">
      <div class="shelf-thumb">${s.thumbB64 ? `<img src="data:image/jpeg;base64,${s.thumbB64}">` : `<span class="mono" style="font-size:11px;font-weight:700;color:var(--orange);">${esc((s.ext || 'FILE').toUpperCase())}</span>`}</div>
      <div style="min-width:0;">
        <div style="font-size:11px;font-weight:600;color:var(--ink);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${esc(s.name)}</div>
        <div class="engraved" style="font-size:8.5px;margin-top:1px;">${esc(s.size)}</div>
      </div>
      <a class="hw-btn quick-cap" style="text-decoration:none;padding:6px;" href="/api/shelf/download?idx=${s.index}&${tokQS()}" download="${esc(s.name)}">SAVE</a>
    </div>`
  ).join('') || `<div class="empty-reticle" style="grid-column:span 2;">
    <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="rgba(123,129,142,0.45)" stroke-width="1.3"><circle cx="12" cy="12" r="9" stroke-dasharray="2 3"/><line x1="12" y1="2" x2="12" y2="22"/><line x1="2" y1="12" x2="22" y2="12"/></svg>
    <span class="engraved" style="color:var(--ink);">WAITING FOR SIGNAL</span>
    <span class="engraved" style="font-size:8.5px;">Copy on PC or tap Drop Files to bridge</span>
  </div>`;

  document.getElementById('mixerList').innerHTML = (data.mixerApps || []).map(a =>
    `<div style="display:flex;flex-direction:column;gap:5px;padding:6px 0;border-bottom:1px solid rgba(255,255,255,0.05);">
      <div style="display:flex;align-items:center;justify-content:space-between;">
        <span style="font-size:12px;font-weight:550;">${esc(a.name)}</span>
        <button class="pill-key" onclick="muteMixer(${a.pid},'${esc(a.proc)}')">${a.muted ? 'UNMUTE' : 'MUTE'}</button>
      </div>
      <div style="display:flex;align-items:center;gap:8px;">
        <input class="studio-range" type="range" min="0" max="100" value="${a.vol}" oninput="setMixer(${a.pid},'${esc(a.proc)}',this.value)">
        <span class="mono" style="width:32px;text-align:right;font-size:10px;color:var(--titanium);">${a.vol}%</span>
      </div>
    </div>`
  ).join('') || `<div class="engraved">NO ACTIVE AUDIO STREAMS</div>`;
}

function showRelinkCard(msg) {
  authFailed = true;
  wsConnected = false;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  if (ws) { try { ws.onclose = null; ws.close(); } catch {} ws = null; }
  const pill = document.getElementById('connPill');
  const txt = document.getElementById('connTxt');
  if (pill) { pill.classList.remove('live'); pill.classList.add('warn'); }
  if (txt) txt.textContent = 'PAIR';
  const sub = document.getElementById('connSheetSub');
  if (sub) sub.textContent = msg || 'Enter 6-digit PIN shown in Notch Phone tab';
  document.getElementById('connSheet').classList.add('open');
}

async function submitRelinkPin() {
  const pin = (document.getElementById('pinInput').value || '').trim();
  const errEl = document.getElementById('pinErr');
  errEl.style.display = 'none';
  if (!/^\d{6}$/.test(pin)) {
    errEl.textContent = 'ENTER 6-DIGIT PIN FROM NOTCH';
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
      document.getElementById('connSheet').classList.remove('open');
      document.getElementById('pinInput').value = '';
      hudToast('PAIRED');
      forceReconnectNow();
      pollState();
    } else {
      errEl.textContent = (res.error || 'INVALID PIN').toUpperCase();
      errEl.style.display = 'block';
    }
  } catch {
    errEl.textContent = 'PC UNREACHABLE';
    errEl.style.display = 'block';
  }
}

async function pollState() {
  if (authFailed) return;
  try {
    const r = await api('/ios/api/state');
    if (r.status === 401) { showRelinkCard('Re-link required'); return; }
    if (r.ok) renderState(await r.json());
  } catch {}
}

function updateConnPill() {
  if (authFailed) return;
  const pill = document.getElementById('connPill');
  const txt = document.getElementById('connTxt');
  if (wsConnected) {
    pill.classList.remove('warn');
    pill.classList.add('live');
    txt.textContent = latencyMs > 0 ? `${latencyMs}MS` : 'LIVE';
  } else {
    pill.classList.remove('live');
    pill.classList.add('warn');
    txt.textContent = 'SYNC';
  }
}

let wsTimer = 0, pongTimer = 0, retryDelayMs = 0;
function forceReconnectNow() {
  if (authFailed) return;
  clearTimeout(wsTimer);
  clearTimeout(pongTimer);
  if (ws) { try { ws.onclose = null; ws.onerror = null; ws.close(); } catch {} ws = null; }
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
      if (ev && ev.code === 4001) { showRelinkCard('Re-link required'); return; }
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
  const idxMap = { deck: 0, pad: 1, clip: 2, ctrl: 3 };
  const idx = idxMap[initTab] ?? 0;
  switchTab(initTab, idx, document.querySelectorAll('.dock-detent')[idx]);
}
if (authFailed) { showRelinkCard('Enter 6-digit PIN to pair'); }
else {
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
    } catch { forceReconnectNow(); }
  }
}, 4000);
</script>
</body>
</html>
""";
        }
    }
}
